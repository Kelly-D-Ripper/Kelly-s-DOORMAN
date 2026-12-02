using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Bootstrap;

namespace KellysJOINCHECK
{
    internal sealed class HostModScanResult
    {
        internal DoormanSource[] Sources=Array.Empty<DoormanSource>();
        internal Dictionary<string,string> Hashes=new Dictionary<string,string>(StringComparer.Ordinal);
        // Custom terrain keys used by the dedicated server's mission rotation.
        internal string[] Maps=Array.Empty<string>();
        internal readonly List<string> Notes=new List<string>();
    }

    // Server only. Collects mod-declared GitHub sources and plugin DLL hashes
    // once, after the gameplay inventory is complete. Capture() runs on the
    // main thread (plugin and resource lookups); Run() runs on a worker
    // thread (file reads and hashing). No network access.
    internal sealed class HostModSourceScanner
    {
        private sealed class LoadedPlugin {internal string Guid="",Location="";}
        private readonly LoadedPlugin[] plugins;
        private readonly List<DoormanSource> embedded;
        private readonly HashSet<string> hashTargets;
        private readonly string pluginRoot;
        private readonly bool automatic;
        private string[] missionFiles=Array.Empty<string>();
        internal const long MaxMissionBytes=32L*1024*1024;
        private static readonly Regex MapKeyPattern=new Regex("\"MapKey\"\\s*:\\s*\\{[^{}]{0,512}?\"Path\"\\s*:\\s*\"([^\"\\\\]{1,96})\"",RegexOptions.CultureInvariant);
        internal const string PublishedFileName="DOORMAN-host-mod-links.published.json";

        private HostModSourceScanner(LoadedPlugin[] plugins,List<DoormanSource> embedded,HashSet<string> hashTargets,string pluginRoot,bool automatic)
        {this.plugins=plugins;this.embedded=embedded;this.hashTargets=hashTargets;this.pluginRoot=pluginRoot;this.automatic=automatic;}

        internal static HostModSourceScanner Capture(bool automatic,HostModLinkSet? host,List<string> notes)
        {
            var loaded=new List<LoadedPlugin>();var embedded=new List<DoormanSource>();
            foreach(var group in Chainloader.PluginInfos.Values.Where(i=>i?.Instance!=null&&!string.IsNullOrEmpty(i.Location)).GroupBy(i=>i.Instance.GetType().Assembly))
            {
                var infos=group.ToArray();
                foreach(var info in infos)loaded.Add(new LoadedPlugin {Guid=info.Metadata.GUID,Location=info.Location});
                if(!automatic)continue;
                byte[]? json;
                try{json=Resource(group.Key);}
                catch(Exception ex)when(ex is IOException||ex is NotSupportedException||ex is FileLoadException||ex is BadImageFormatException){notes.Add("Could not read the doorman.json embedded in "+Path.GetFileName(infos[0].Location)+".");continue;}
                if(json==null)continue;
                // A doorman.json without "plugin" names its DLL's only plugin.
                var source=HostModSources.ParseDoorman(json,infos.Length==1?infos[0].Metadata.GUID:"","embedded in "+Path.GetFileName(infos[0].Location));
                if(source!=null)embedded.Add(source);
            }
            var targets=new HashSet<string>(StringComparer.Ordinal);
            var guids=new HashSet<string>(loaded.Select(p=>p.Guid),StringComparer.Ordinal);
            foreach(var link in host?.Links??Array.Empty<HostModLink>())if(guids.Contains(link.Id))targets.Add(link.Id);
            var scanner=new HostModSourceScanner(loaded.ToArray(),embedded,targets,Paths.PluginPath,automatic);
            if(automatic)scanner.missionFiles=RotationFiles(notes);
            return scanner;
        }
        // Mission files of the dedicated server's rotation (main thread: the
        // game's mission groups resolve paths). Built-in missions use built-in
        // maps and have no file; hosted lobbies have no rotation.
        private static string[] RotationFiles(List<string> notes)
        {
            var files=new List<string>();
            try
            {
                var rotation=NuclearOption.DedicatedServer.DedicatedServerManager.Instance?.Config?.MissionRotation;
                if(rotation==null)return Array.Empty<string>();
                foreach(var option in rotation.Take(512))
                {
                    if(!option.Key.TryGetKey(out var key)||key.Group==null)continue;
                    if(key.Group.TryGetFilePath(key,out var path)&&!string.IsNullOrEmpty(path))files.Add(path);
                }
            }
            catch(Exception ex){notes.Add("Could not read the mission rotation ("+ex.GetType().Name+"); rotation maps are not advertised.");}
            return files.Distinct(StringComparer.Ordinal).ToArray();
        }
        // The custom terrain a mission file names, if any.
        internal static string MissionMap(string json)
        {
            var match=MapKeyPattern.Match(json??"");
            return match.Success&&HostModLinks.ValidMapKey(match.Groups[1].Value)?match.Groups[1].Value:"";
        }
        private static byte[]? Resource(Assembly assembly)
        {
            if(assembly.IsDynamic)return null;
            using var stream=assembly.GetManifestResourceStream("doorman.json");
            if(stream==null)return null;
            if(stream.Length>HostModSources.MaxDoormanBytes)throw new IOException("doorman.json is too large.");
            var bytes=new byte[stream.Length];int offset=0,read;
            while(offset<bytes.Length&&(read=stream.Read(bytes,offset,bytes.Length-offset))>0)offset+=read;
            return offset==bytes.Length?bytes:null;
        }

        internal HostModScanResult Run()
        {
            var result=new HostModScanResult();
            var sources=new List<DoormanSource>(embedded);
            if(automatic)
                try
                {
                    var root=Path.GetFullPath(pluginRoot);
                    foreach(var path in Directory.EnumerateFiles(root,"*.doorman.json",SearchOption.AllDirectories).Take(HostModSources.MaxDoormanFiles))
                    {
                        try
                        {
                            var info=new FileInfo(path);
                            if(info.Length>HostModSources.MaxDoormanBytes||(info.Attributes&FileAttributes.ReparsePoint)!=0)continue;
                            string folder=Path.GetDirectoryName(Path.GetFullPath(path))??"";
                            var owners=plugins.Where(p=>string.Equals(Path.GetDirectoryName(Path.GetFullPath(p.Location)),folder,StringComparison.OrdinalIgnoreCase)).Select(p=>p.Guid).Distinct(StringComparer.Ordinal).Take(2).ToArray();
                            var source=HostModSources.ParseDoorman(File.ReadAllBytes(path),owners.Length==1?owners[0]:"",Path.GetFileName(path));
                            if(source!=null)sources.Add(source);
                        }
                        catch(Exception ex)when(ex is IOException||ex is UnauthorizedAccessException||ex is ArgumentException||ex is NotSupportedException){result.Notes.Add("Could not read "+Path.GetFileName(path)+".");}
                    }
                }
                catch(Exception ex)when(ex is IOException||ex is UnauthorizedAccessException||ex is ArgumentException||ex is NotSupportedException){result.Notes.Add("Could not search the plugins folder for doorman.json files ("+ex.GetType().Name+").");}
            result.Sources=sources.ToArray();
            var maps=new SortedSet<string>(StringComparer.Ordinal);
            foreach(var file in missionFiles)
            {
                try
                {
                    var info=new FileInfo(file);
                    if(!info.Exists||info.Length>MaxMissionBytes)continue;
                    string map=MissionMap(File.ReadAllText(file));
                    if(map.Length>0)maps.Add(map);
                }
                catch(Exception ex)when(ex is IOException||ex is UnauthorizedAccessException||ex is ArgumentException||ex is NotSupportedException){result.Notes.Add("Could not read rotation mission "+Path.GetFileName(file)+".");}
            }
            result.Maps=maps.Take(HostModLinks.MaxMaps).ToArray();
            var targets=new HashSet<string>(hashTargets,StringComparer.Ordinal);
            foreach(var source in sources)if(source.Plugin.Length>0)targets.Add(source.Plugin);
            foreach(var guid in targets.OrderBy(g=>g,StringComparer.Ordinal))
            {
                var owner=plugins.Where(p=>p.Guid==guid).Take(2).ToArray();
                if(owner.Length!=1)continue;
                try{result.Hashes[guid]=Sha256(owner[0].Location);}
                catch(Exception ex)when(ex is IOException||ex is UnauthorizedAccessException||ex is ArgumentException||ex is NotSupportedException){result.Notes.Add("Could not hash the DLL of "+guid+" ("+ex.GetType().Name+").");}
            }
            return result;
        }
        private static string Sha256(string path)
        {
            using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,64*1024,FileOptions.SequentialScan);
            using var sha=SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","").ToLowerInvariant();
        }

        // The generated copy a host uploads for the published-copy pointer.
        internal static string? WritePublished(string configRoot,HostModLinkSet set)
        {
            string path=Path.Combine(configRoot,PublishedFileName),temporary=path+".tmp";
            try
            {
                File.WriteAllText(temporary,HostModLinks.PublishedJson(set),new System.Text.UTF8Encoding(false));
                if(File.Exists(path))File.Replace(temporary,path,null);else File.Move(temporary,path);
                return path;
            }
            catch(Exception ex)when(ex is IOException||ex is UnauthorizedAccessException||ex is ArgumentException||ex is NotSupportedException)
            {
                try{if(File.Exists(temporary))File.Delete(temporary);}catch(Exception cleanup)when(cleanup is IOException||cleanup is UnauthorizedAccessException){}
                return null;
            }
        }
    }
}
