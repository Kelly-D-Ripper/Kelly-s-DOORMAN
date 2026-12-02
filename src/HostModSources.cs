using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace KellysJOINCHECK
{
    // The download-relevant part of a mod's doorman.json (docs/DEVELOPER.md).
    [DataContract]
    internal sealed class DoormanSourceLink
    {
        [DataMember(Name="label")] public string Label="";
        [DataMember(Name="url")] public string Url="";
    }
    [DataContract]
    internal sealed class DoormanSourceUpdate
    {
        [DataMember(Name="repository")] public string Repository="";
    }
    [DataContract]
    internal sealed class DoormanSourceFile
    {
        [DataMember(Name="bundle")] public string Bundle="";
        [DataMember(Name="plugin")] public string Plugin="";
        [DataMember(Name="links")] public DoormanSourceLink[] Links=Array.Empty<DoormanSourceLink>();
        [DataMember(Name="update")] public DoormanSourceUpdate? Update=null;
    }

    // A GitHub source declared by a mod's own doorman.json, for a content
    // bundle or for the plugin DLL that wraps content.
    internal sealed class DoormanSource
    {
        internal string Bundle="",Plugin="",Origin="";
        internal HostModLink Link=new HostModLink();
    }

    // Server-side merge of everything players' DOORMAN cannot learn by itself:
    // the host's file (wins), then each running content's own doorman.json.
    // Pure: inputs are collected by HostModSourceScanner.
    internal static class HostModSources
    {
        internal const int MaxDoormanFiles=512,MaxDoormanBytes=65536;
        private static readonly UTF8Encoding utf8=new UTF8Encoding(false,true);

        // impliedPlugin is the owning plugin GUID for an embedded doorman.json,
        // which may omit "plugin" in a single-plugin DLL.
        internal static DoormanSource? ParseDoorman(byte[] bytes,string impliedPlugin,string origin)
        {
            DoormanSourceFile file;
            try
            {
                if(bytes==null||bytes.Length>MaxDoormanBytes)return null;
                string text=utf8.GetString(bytes).TrimStart('﻿');
                using var stream=new MemoryStream(Encoding.UTF8.GetBytes(text));
                file=(DoormanSourceFile)new DataContractJsonSerializer(typeof(DoormanSourceFile),new DataContractJsonSerializerSettings {MaxItemsInObjectGraph=1024}).ReadObject(stream)!;
                if(file==null)return null;
            }
            catch(Exception ex)when(ex is SerializationException||ex is InvalidDataException||ex is ArgumentException||ex is DecoderFallbackException||ex is InvalidCastException||ex is System.Xml.XmlException){return null;}
            string bundle=(file.Bundle??"").Trim(),plugin=(file.Plugin??"").Trim();
            if(bundle.Length==0&&plugin.Length==0)plugin=impliedPlugin??"";
            if(bundle.Length>0&&!HostModLinks.ValidId(bundle)||plugin.Length>0&&!HostModLinks.ValidId(plugin)||bundle.Length==0&&plugin.Length==0)return null;
            HostModLink? link=null;
            string repository=(file.Update?.Repository??"").Trim();
            if(HostModLinks.ValidRepository(repository))link=new HostModLink {Repository=repository};
            else foreach(var entry in (file.Links??Array.Empty<DoormanSourceLink>()).Where(l=>l!=null).Take(16))
            {
                try{link=HostModLinks.ParseGitHub(entry.Url??"");break;}
                catch(InvalidDataException){}
            }
            return link==null?null:new DoormanSource {Bundle=bundle,Plugin=plugin,Origin=origin??"",Link=link};
        }

        // host: the host's file (may be null). doorman: parsed sources.
        // hashes: loaded plugin GUID -> SHA-256 of its DLL, for host-linked
        // plugins and doorman.json wrapper plugins. Content inside a wrapper
        // DLL is recognised by its fingerprint hash equalling the DLL's hash.
        internal static HostModLinkSet? Build(HostModLinkSet? host,IEnumerable<DoormanSource> doorman,IDictionary<string,string> hashes,GameplayFingerprintSnapshot snapshot,List<string> notes,out int fromHost,out int fromDoorman,IEnumerable<string>? rotationMaps=null)
        {
            fromHost=0;fromDoorman=0;
            var links=new Dictionary<string,HostModLink>(StringComparer.Ordinal);
            var content=(snapshot?.Records??Array.Empty<GameplayFileRecord>()).Where(r=>r!=null&&r.Kind=="content").ToArray();
            var contentIds=new HashSet<string>(content.Select(r=>r.Id),StringComparer.Ordinal);
            foreach(var link in host?.Links??Array.Empty<HostModLink>())
            {
                var copy=link.Copy();
                // Content is covered by the fingerprints; plugin links carry
                // the server's own DLL hash so clients can verify the download.
                copy.Sha256=!contentIds.Contains(copy.Id)&&hashes!=null&&hashes.TryGetValue(copy.Id,out var hash)&&HostModLinks.Hex(hash)?hash:"";
                links[copy.Id]=copy;fromHost++;
            }
            var claimed=new Dictionary<string,List<DoormanSource>>(StringComparer.Ordinal);
            foreach(var source in doorman??Array.Empty<DoormanSource>())
            {
                if(source==null)continue;
                var targets=new List<string>();
                if(source.Bundle.Length>0&&contentIds.Contains(source.Bundle))targets.Add(source.Bundle);
                else if(source.Plugin.Length>0&&hashes!=null&&hashes.TryGetValue(source.Plugin,out var wrapper)&&HostModLinks.Hex(wrapper))
                    targets.AddRange(content.Where(r=>string.Equals(r.Hash,wrapper,StringComparison.OrdinalIgnoreCase)).Select(r=>r.Id));
                foreach(var id in targets)
                {
                    if(!claimed.TryGetValue(id,out var list))claimed[id]=list=new List<DoormanSource>();
                    list.Add(source);
                }
            }
            foreach(var pair in claimed.OrderBy(p=>p.Key,StringComparer.Ordinal))
            {
                if(links.ContainsKey(pair.Key))continue;
                var repositories=pair.Value.Select(s=>s.Link.Repository+"\t"+s.Link.Tag+"\t"+s.Link.Asset).Distinct(StringComparer.Ordinal).ToArray();
                if(repositories.Length>1){notes.Add("Content \""+pair.Key+"\" has conflicting doorman.json GitHub links; none is advertised. Add it to "+HostModLinks.FileName+".");continue;}
                var link=pair.Value[0].Link.Copy();link.Id=pair.Key;link.Password="";link.Sha256="";
                links[pair.Key]=link;fromDoorman++;
            }
            var maps=(host?.Maps??Array.Empty<string>()).Concat((rotationMaps??Array.Empty<string>()).Where(HostModLinks.ValidMapKey)).Distinct(StringComparer.Ordinal).ToArray();
            if(maps.Length>HostModLinks.MaxMaps){notes.Add("Only "+HostModLinks.MaxMaps.ToString(CultureInfo.InvariantCulture)+" maps are advertised.");maps=maps.OrderBy(m=>m,StringComparer.Ordinal).Take(HostModLinks.MaxMaps).ToArray();}
            var optional=host?.Optional??Array.Empty<HostModOptional>();
            if(links.Count==0&&maps.Length==0&&optional.Length==0)return null;
            var ordered=links.Values.OrderBy(l=>l.Id,StringComparer.Ordinal).ToArray();
            if(ordered.Length>HostModLinks.MaxLinks)
            {
                notes.Add("Only "+HostModLinks.MaxLinks.ToString(CultureInfo.InvariantCulture)+" of "+ordered.Length.ToString(CultureInfo.InvariantCulture)+" mod links are advertised.");
                ordered=ordered.Take(HostModLinks.MaxLinks).ToArray();
            }
            try{return new HostModLinkSet(ordered,host?.PublishedCopy??"",maps,optional);}
            catch(InvalidDataException ex){notes.Add(ex.Message);return null;}
        }

        // Content the server runs that no host link or doorman.json covers.
        // Clients still find most of it in NOMNOM through the content hash
        // prefixes; this list is for the host's log only.
        internal static string[] Uncovered(HostModLinkSet? set,GameplayFingerprintSnapshot snapshot)
        {
            var linked=new HashSet<string>((set?.Links??Array.Empty<HostModLink>()).Select(l=>l.Id),StringComparer.Ordinal);
            return (snapshot?.Records??Array.Empty<GameplayFileRecord>()).Where(r=>r!=null&&r.Kind=="content"&&!linked.Contains(r.Id))
                .Select(r=>r.Id+" "+r.Version).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
        }
    }
}
