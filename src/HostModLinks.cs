using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace KellysJOINCHECK
{
    // A server host's own GitHub links for content that has no doorman.json
    // or catalogue record. These are download HINTS supplied by the host, not
    // verification. A client may only use one for a github.com release asset of
    // the named repository, after the player agrees, and must still prove the
    // downloaded bytes against the server's exact gameplay fingerprints
    // (ServerDownloadProof) before anything is staged or installed.
    [DataContract]
    internal sealed class HostModLinkFileEntry
    {
        [DataMember(Name="id")] public string Id="";
        [DataMember(Name="github")] public string GitHub="";
        // Optional archive password, published with the link. Only for a
        // pinned .7z/.zip release download whose author allows sharing it.
        [DataMember(Name="password")] public string Password="";
        // Written by DOORMAN Server into the generated published copy: the
        // SHA-256 of a linked plugin DLL exactly as the server loaded it.
        [DataMember(Name="sha256")] public string Sha256="";
    }
    [DataContract]
    internal sealed class HostModLinkFile
    {
        [DataMember(Name="schema")] public int Schema=0;
        // A https://github.com/Owner/Repo link whose default branch holds this
        // same file, named DOORMAN-host-mod-links.json, in its top folder.
        [DataMember(Name="publishedCopy")] public string PublishedCopy="";
        [DataMember(Name="mods")] public HostModLinkFileEntry[] Mods=Array.Empty<HostModLinkFileEntry>();
        // Custom terrains players need (DOORMAN Server adds its rotation's).
        [DataMember(Name="maps")] public string[] Maps=Array.Empty<string>();
        // Client add-ons the host offers; players choose whether to install.
        [DataMember(Name="optional")] public HostModOptionalEntry[] Optional=Array.Empty<HostModOptionalEntry>();
    }
    [DataContract]
    internal sealed class HostModOptionalEntry
    {
        [DataMember(Name="name")] public string Name="";
        [DataMember(Name="github")] public string GitHub="";
        [DataMember(Name="description")] public string Description="";
        // BepInEx plugin GUID, so players' DOORMAN can tell it is installed.
        [DataMember(Name="plugin")] public string Plugin="";
    }
    // An optional client add-on offered by the host. Never required to join.
    internal sealed class HostModOptional
    {
        internal string Name="",Repository="",Tag="",Asset="",Description="",Plugin="";
        internal string Url=>"https://github.com/"+Repository+(Tag.Length==0?"":Asset.Length>0?"/releases/download/"+Uri.EscapeDataString(Tag)+"/"+Uri.EscapeDataString(Asset):"/releases/tag/"+Uri.EscapeDataString(Tag));
    }

    internal sealed class HostModLink
    {
        // Id is the server's gameplay content ID or BepInEx plugin GUID.
        // Repository/Tag/Asset carry exactly the client's GitHubInstallLink fields.
        // Password opens that one archive asset; it is public, not a secret.
        // Sha256 (plugin links only, set by the server) is the loaded DLL's hash.
        internal string Id="",Repository="",Tag="",Asset="",Password="",Sha256="";
        internal HostModLink Copy()=>new HostModLink {Id=Id,Repository=Repository,Tag=Tag,Asset=Asset,Password=Password,Sha256=Sha256};
    }

    internal sealed class HostModLinkSet
    {
        internal readonly HostModLink[] Links;
        internal readonly string[] Maps;
        internal readonly HostModOptional[] Optional;
        // Canonical text covering the links, maps and optional add-ons, never
        // the published-copy repository or file formatting. Its SHA-256 binds
        // inline and published copies.
        internal readonly string Payload,Digest;
        // "Owner/Repo" holding the published copy, or empty.
        internal readonly string PublishedCopy;
        internal HostModLinkSet(HostModLink[] links,string publishedCopy,IEnumerable<string>? maps=null,IEnumerable<HostModOptional>? optional=null)
        {
            Links=links.OrderBy(l=>l.Id,StringComparer.Ordinal).ToArray();
            Maps=(maps??Array.Empty<string>()).Distinct(StringComparer.Ordinal).OrderBy(m=>m,StringComparer.Ordinal).ToArray();
            Optional=(optional??Array.Empty<HostModOptional>()).OrderBy(o=>o.Name,StringComparer.Ordinal).ToArray();
            if(Maps.Length>HostModLinks.MaxMaps||Optional.Length>HostModLinks.MaxOptional)throw new InvalidDataException("The host mod link list is too large.");
            var text=new StringBuilder(HostModLinks.PayloadHeader).Append('\n');
            foreach(var link in Links)text.Append(link.Id).Append('\t').Append(link.Repository).Append('\t').Append(link.Tag).Append('\t').Append(link.Asset).Append('\t').Append(link.Password).Append('\t').Append(link.Sha256).Append('\n');
            foreach(var map in Maps)text.Append(HostModLinks.MapLine).Append('\t').Append(map).Append('\n');
            foreach(var item in Optional)text.Append(HostModLinks.OptionalLine).Append('\t').Append(item.Name).Append('\t').Append(item.Repository).Append('\t').Append(item.Tag).Append('\t').Append(item.Asset).Append('\t').Append(item.Plugin).Append('\t').Append(item.Description).Append('\n');
            Payload=text.ToString();
            if(Encoding.UTF8.GetByteCount(Payload)>HostModLinks.MaxPayloadBytes)throw new InvalidDataException("The host mod link list is too large.");
            Digest=HostModLinks.Sha256(Encoding.UTF8.GetBytes(Payload));
            PublishedCopy=publishedCopy;
        }
        internal bool Empty=>Links.Length==0&&Maps.Length==0&&Optional.Length==0;
    }

    internal static class HostModLinks
    {
        internal const string FileName="DOORMAN-host-mod-links.json";
        internal const string PayloadHeader="dml1";
        internal const int Schema=1,MaxLinks=128,MaxFileBytes=65536,MaxPayloadBytes=32768,MaxMaps=32,MaxOptional=16,MaxName=48,MaxDescription=160;
        internal const string MapLine="#map",OptionalLine="#optional";
        // The pointer carries a digest prefix: 96 bits still makes a forged or
        // stale copy that matches it impractical, and keeps the frame short.
        internal const int ShortDigestLength=24;
        private static readonly UTF8Encoding utf8=new UTF8Encoding(false,true);

        // Server startup only. A missing file is the normal "feature off" state
        // and is silent; any other problem is reported to the host's log.
        internal static HostModLinkSet? LoadConfigured(string configRoot,List<string> notes)
        {
            string path=Path.Combine(configRoot,FileName);
            if(!File.Exists(path))return null;
            byte[] bytes;
            try
            {
                if(new FileInfo(path).Length>MaxFileBytes){notes.Add(FileName+" is larger than 64 KiB and was ignored.");return null;}
                bytes=File.ReadAllBytes(path);
            }
            catch(Exception ex)when(ex is IOException||ex is UnauthorizedAccessException)
            {notes.Add(FileName+" could not be read ("+ex.GetType().Name+").");return null;}
            return Parse(bytes,notes);
        }

        // Shared by the server (local file) and a client (published copy), so
        // both derive the same canonical links and digest from the same bytes.
        internal static HostModLinkSet? Parse(byte[] bytes,List<string> notes)
        {
            HostModLinkFile file;
            try
            {
                if(bytes.Length>MaxFileBytes)throw new InvalidDataException("larger than 64 KiB");
                string text=utf8.GetString(bytes).TrimStart('﻿');
                using var stream=new MemoryStream(Encoding.UTF8.GetBytes(text));
                var serializer=new DataContractJsonSerializer(typeof(HostModLinkFile),new DataContractJsonSerializerSettings {MaxItemsInObjectGraph=4096});
                file=(HostModLinkFile)serializer.ReadObject(stream)!;
                if(file==null)throw new InvalidDataException("empty document");
            }
            catch(Exception ex)when(ex is SerializationException||ex is InvalidDataException||ex is ArgumentException||ex is DecoderFallbackException||ex is InvalidCastException||ex is System.Xml.XmlException)
            {notes.Add(FileName+" is not valid JSON ("+ex.Message.Split('\n')[0].Trim()+").");return null;}
            if(file.Schema!=Schema){notes.Add(FileName+" needs \"schema\": 1.");return null;}
            string published="";
            if(!string.IsNullOrEmpty(file.PublishedCopy))
            {
                published=PublishedRepository(file.PublishedCopy);
                if(published.Length==0)notes.Add("\"publishedCopy\" must be a https://github.com/Owner/Repository link (repository name up to 69 characters) whose default branch holds this file as "+FileName+"; it was ignored.");
            }
            var entries=file.Mods??Array.Empty<HostModLinkFileEntry>();
            if(entries.Length>MaxLinks)notes.Add("Only the first "+MaxLinks.ToString(CultureInfo.InvariantCulture)+" of "+entries.Length.ToString(CultureInfo.InvariantCulture)+" mod links are used.");
            var accepted=new List<HostModLink>();
            for(int i=0;i<entries.Length&&i<MaxLinks;i++)
            {
                var entry=entries[i];string at="Mod link "+(i+1).ToString(CultureInfo.InvariantCulture);
                if(entry==null){notes.Add(at+" is empty and was skipped.");continue;}
                string id=entry.Id??"";
                if(!ValidId(id)){notes.Add(at+" has a missing or invalid \"id\" and was skipped.");continue;}
                at+=" ("+id+")";
                HostModLink value;
                try{value=ParseGitHub(entry.GitHub??"");value.Id=id;}
                catch(InvalidDataException ex){notes.Add(at+": "+ex.Message+" It was skipped.");continue;}
                value.Password=entry.Password??"";
                if(value.Password.Length>0&&!ArchiveAsset(value.Asset)){notes.Add(at+" has a password but its link is not a .7z or .zip release download; it was skipped.");continue;}
                if(!ValidPassword(value.Password)){notes.Add(at+" has a password longer than "+MaxPassword.ToString(CultureInfo.InvariantCulture)+" characters or with control characters; it was skipped.");continue;}
                value.Sha256=entry.Sha256??"";
                if(value.Sha256.Length>0&&!Hex(value.Sha256)){notes.Add(at+" has an invalid \"sha256\" (64 lowercase hex characters); it was skipped.");continue;}
                if(!ValidLink(value)){notes.Add(at+" cannot be advertised safely and was skipped.");continue;}
                if(value.Tag.Length==0)notes.Add(at+" names no release; clients must search the repository's releases for the server's exact file.");
                accepted.Add(value);
            }
            // An ID listed twice is ambiguous; neither copy is trusted.
            var duplicates=accepted.GroupBy(l=>l.Id,StringComparer.Ordinal).Where(g=>g.Count()>1).Select(g=>g.Key).ToArray();
            foreach(var id in duplicates)notes.Add("\""+id+"\" is listed more than once; all of its links were skipped.");
            var links=accepted.Where(l=>!duplicates.Contains(l.Id,StringComparer.Ordinal)).ToArray();
            var maps=new List<string>();
            foreach(var map in (file.Maps??Array.Empty<string>()).Take(MaxMaps+1))
            {
                if(maps.Count==MaxMaps){notes.Add("Only "+MaxMaps.ToString(CultureInfo.InvariantCulture)+" maps are advertised.");break;}
                if(ValidMapKey(map))maps.Add(map);
                else notes.Add("Map \""+Clean(map??"")+"\" is not a custom map key such as cm.swissalps.3363c1ec or IronjawSound; it was skipped.");
            }
            var optional=new List<HostModOptional>();
            var offered=file.Optional??Array.Empty<HostModOptionalEntry>();
            for(int i=0;i<offered.Length;i++)
            {
                var entry=offered[i];string at="Optional add-on "+(i+1).ToString(CultureInfo.InvariantCulture);
                if(entry==null){notes.Add(at+" is empty and was skipped.");continue;}
                if(optional.Count==MaxOptional){notes.Add("Only "+MaxOptional.ToString(CultureInfo.InvariantCulture)+" optional add-ons are offered.");break;}
                string name=(entry.Name??"").Trim(),description=(entry.Description??"").Trim(),plugin=(entry.Plugin??"").Trim();
                if(!ValidText(name,MaxName)||name.StartsWith("#",StringComparison.Ordinal)){notes.Add(at+" needs a \"name\" of up to "+MaxName.ToString(CultureInfo.InvariantCulture)+" characters; it was skipped.");continue;}
                at+=" ("+name+")";
                if(description.Length>0&&!ValidText(description,MaxDescription)){notes.Add(at+" has a \"description\" longer than "+MaxDescription.ToString(CultureInfo.InvariantCulture)+" characters or with control characters; it was skipped.");continue;}
                if(plugin.Length>0&&!ValidId(plugin)){notes.Add(at+" has an invalid \"plugin\" GUID; it was skipped.");continue;}
                HostModLink parsed;
                try{parsed=ParseGitHub(entry.GitHub??"");}
                catch(InvalidDataException ex){notes.Add(at+": "+ex.Message+" It was skipped.");continue;}
                if(!ValidLink(parsed)){notes.Add(at+" cannot be offered safely and was skipped.");continue;}
                if(optional.Any(o=>o.Name==name)){notes.Add(at+" repeats a name; it was skipped.");continue;}
                optional.Add(new HostModOptional {Name=name,Repository=parsed.Repository,Tag=parsed.Tag,Asset=parsed.Asset,Description=description,Plugin=plugin});
            }
            if(links.Length==0&&maps.Count==0&&optional.Count==0){notes.Add(FileName+" contains no usable mod links.");return null;}
            try{return new HostModLinkSet(links,published,maps,optional);}
            catch(InvalidDataException ex){notes.Add(ex.Message);return null;}
        }

        // A client accepts a fetched published copy only if its links produce
        // the digest the server advertised (full, or the pointer's prefix).
        internal static HostModLinkSet? FromPublishedCopy(byte[] bytes,string digest)
        {
            if(bytes==null||!(Hex(digest)||ShortHex(digest)))return null;
            var set=Parse(bytes,new List<string>());
            return set!=null&&set.Digest.StartsWith(digest,StringComparison.Ordinal)?set:null;
        }

        // Strict reader for the advertised canonical payload: sorted, unique
        // and individually valid, or rejected entirely.
        internal static HostModLinkSet? FromPayload(string payload)
        {
            if(payload==null||Encoding.UTF8.GetByteCount(payload)>MaxPayloadBytes||!payload.EndsWith("\n",StringComparison.Ordinal))return null;
            var lines=payload.Substring(0,payload.Length-1).Split('\n');
            if(lines[0]!=PayloadHeader||lines.Length<2)return null;
            var links=new List<HostModLink>();var maps=new List<string>();var optional=new List<HostModOptional>();
            for(int i=1;i<lines.Length;i++)
            {
                var fields=lines[i].Split('\t');
                if(fields[0]==MapLine)
                {
                    if(fields.Length!=2||!ValidMapKey(fields[1]))return null;
                    maps.Add(fields[1]);continue;
                }
                if(fields[0]==OptionalLine)
                {
                    if(fields.Length!=7)return null;
                    var item=new HostModOptional {Name=fields[1],Repository=fields[2],Tag=fields[3],Asset=fields[4],Plugin=fields[5],Description=fields[6]};
                    if(!ValidText(item.Name,MaxName)||item.Name.StartsWith("#",StringComparison.Ordinal)||item.Description.Length>0&&!ValidText(item.Description,MaxDescription)
                        ||item.Plugin.Length>0&&!ValidId(item.Plugin)||!ValidLink(new HostModLink {Repository=item.Repository,Tag=item.Tag,Asset=item.Asset}))return null;
                    optional.Add(item);continue;
                }
                if(fields.Length!=6||maps.Count>0||optional.Count>0)return null;
                var link=new HostModLink {Id=fields[0],Repository=fields[1],Tag=fields[2],Asset=fields[3],Password=fields[4],Sha256=fields[5]};
                if(!ValidId(link.Id)||!ValidLink(link))return null;
                links.Add(link);
            }
            if(links.Count>MaxLinks||maps.Count>MaxMaps||optional.Count>MaxOptional)return null;
            if(links.Select(l=>l.Id).Distinct(StringComparer.Ordinal).Count()!=links.Count||optional.Select(o=>o.Name).Distinct(StringComparer.Ordinal).Count()!=optional.Count)return null;
            try
            {
                var set=new HostModLinkSet(links.ToArray(),"",maps,optional);
                return set.Payload==payload&&!set.Empty?set:null;
            }
            catch(InvalidDataException){return null;}
        }

        // "Owner/Repo" from a plain repository link, or empty. The repository
        // must fit the one-value pointer frame read by clients.
        internal static string PublishedRepository(string? text)
        {
            HostModLink link;
            try{link=ParseGitHub(text??"");}
            catch(InvalidDataException){return "";}
            if(link.Tag.Length!=0||link.Asset.Length!=0)return "";
            return HostModLinkProtocol.PointerHeader(link.Repository,new string('0',ShortDigestLength)).Length<=HostModLinkProtocol.ChunkSize?link.Repository:"";
        }
        // The file a host uploads for the pointer: generated by the server, so
        // it also carries doorman.json links and plugin hashes. Parsing it
        // yields exactly the advertised canonical payload.
        internal static string PublishedJson(HostModLinkSet set)
        {
            var text=new StringBuilder("{\n  \"_help\": [\"Generated by DOORMAN Server. Upload this file unchanged as ")
                .Append(FileName).Append(" to the top folder of ").Append(Json(set.PublishedCopy.Length>0?set.PublishedCopy:"your repository"))
                .Append("'s default branch. Regenerated at every server start; re-upload it when it changes.\"],\n  \"schema\": 1,\n  \"publishedCopy\": \"")
                .Append(set.PublishedCopy.Length>0?"https://github.com/"+set.PublishedCopy:"").Append("\",\n  \"mods\": [");
            for(int i=0;i<set.Links.Length;i++)
            {
                var link=set.Links[i];
                string github="https://github.com/"+link.Repository;
                if(link.Tag.Length>0)github+=link.Asset.Length>0?"/releases/download/"+Uri.EscapeDataString(link.Tag)+"/"+Uri.EscapeDataString(link.Asset):"/releases/tag/"+Uri.EscapeDataString(link.Tag);
                text.Append(i==0?"\n":",\n").Append("    { \"id\": \"").Append(Json(link.Id)).Append("\", \"github\": \"").Append(Json(github)).Append('"');
                if(link.Password.Length>0)text.Append(", \"password\": \"").Append(Json(link.Password)).Append('"');
                if(link.Sha256.Length>0)text.Append(", \"sha256\": \"").Append(link.Sha256).Append('"');
                text.Append(" }");
            }
            text.Append("\n  ],\n  \"maps\": [").Append(string.Join(", ",set.Maps.Select(m=>"\""+Json(m)+"\""))).Append("],\n  \"optional\": [");
            for(int i=0;i<set.Optional.Length;i++)
            {
                var item=set.Optional[i];
                text.Append(i==0?"\n":",\n").Append("    { \"name\": \"").Append(Json(item.Name)).Append("\", \"github\": \"").Append(Json(item.Url)).Append('"');
                if(item.Plugin.Length>0)text.Append(", \"plugin\": \"").Append(Json(item.Plugin)).Append('"');
                if(item.Description.Length>0)text.Append(", \"description\": \"").Append(Json(item.Description)).Append('"');
                text.Append(" }");
            }
            return text.Append(set.Optional.Length>0?"\n  ]\n}\n":"]\n}\n").ToString();
        }
        private static string Json(string value)
        {
            var text=new StringBuilder(value.Length+8);
            foreach(char c in value)
            {
                if(c=='"'||c=='\\')text.Append('\\').Append(c);
                else if(c<0x20||c==0x2028||c==0x2029)text.Append("\\u").Append(((int)c).ToString("x4",CultureInfo.InvariantCulture));
                else text.Append(c);
            }
            return text.ToString();
        }

        // Where clients fetch the published copy: the top folder of the
        // repository's default branch, always with the standard file name.
        internal static string PublishedCopyAddress(string repository)
            =>ValidRepository(repository)?"https://raw.githubusercontent.com/"+repository+"/HEAD/"+FileName:"";

        // IDs the host linked that this server has not loaded. Clients only
        // ask for links to content the server's fingerprints require.
        internal static string[] Unmatched(HostModLinkSet set,GameplayFingerprintSnapshot snapshot,IEnumerable<string> pluginIds)
        {
            var known=new HashSet<string>(pluginIds??Array.Empty<string>(),StringComparer.Ordinal);
            foreach(var record in snapshot.Records??Array.Empty<GameplayFileRecord>())if(record!=null)known.Add(record.Id);
            foreach(var content in snapshot.ContentSelection??Array.Empty<GameplayContentVersion>())if(content!=null)known.Add(content.Id);
            return set.Links.Where(l=>!known.Contains(l.Id)).Select(l=>l.Id).ToArray();
        }

        internal static bool ValidId(string? id)=>GameplayFingerprintPolicy.Text(id,GameplayFingerprintPolicy.MaxId)&&!id!.StartsWith("#",StringComparison.Ordinal)&&id.IndexOf('\t')<0;
        internal static bool ValidText(string? text,int max)=>text!=null&&text.Length>0&&text.Length<=max&&text==text.Trim()&&!text.Any(char.IsControl);
        private static string Clean(string text)=>new string(text.Where(c=>!char.IsControl(c)).Take(64).ToArray());
        // Custom terrain keys as the game requests them: cm.<id>.<hash8>
        // (NOCustomMaps) or IronjawSound (NOMapLoader).
        private static readonly Regex MapPattern=new Regex(@"^cm\.[a-z0-9](?:[a-z0-9-]{0,30}[a-z0-9])?\.[0-9a-f]{8}$",RegexOptions.CultureInvariant);
        internal static bool ValidMapKey(string? key)=>key!=null&&(key=="IronjawSound"||MapPattern.IsMatch(key));
        // Mirrors GitHubRepository and GitHubInstallLink.Parse (client-only
        // ModUpdateData.cs, which the startup helper also compiles and must not
        // change). Tests pin both parsers to identical results.
        private static readonly Regex RepositoryPattern=new Regex(@"^[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_.-]{1,100}$",RegexOptions.CultureInvariant);
        internal static bool ValidRepository(string? repository)=>repository!=null&&RepositoryPattern.IsMatch(repository)&&repository.Split('/')[1]!="."&&repository.Split('/')[1]!="..";
        internal static HostModLink ParseGitHub(string text)
        {
            if(string.IsNullOrWhiteSpace(text)||text.Length>2048||!Uri.TryCreate(text.Trim(),UriKind.Absolute,out var uri)||uri.Query.Length>0||uri.Fragment.Length>0)
                throw new InvalidDataException("Paste a GitHub repository or release link.");
            if(uri.Scheme!="https"||!uri.Host.Equals("github.com",StringComparison.OrdinalIgnoreCase)||!uri.IsDefaultPort||uri.UserInfo.Length!=0)
                throw new InvalidDataException("Use an https://github.com repository or release link.");
            string[] parts=uri.AbsolutePath.Trim('/').Split('/');
            if(parts.Length<2)throw new InvalidDataException("Use an https://github.com repository or release link.");
            string repository=parts[0]+"/"+parts[1];
            if(repository.EndsWith(".git",StringComparison.OrdinalIgnoreCase))repository=repository.Substring(0,repository.Length-4);
            if(!ValidRepository(repository))throw new InvalidDataException("Use an https://github.com repository or release link.");
            var result=new HostModLink {Repository=repository};
            if(parts.Length==2||(parts.Length==3&&parts[2]=="releases")||(parts.Length==4&&parts[2]=="releases"&&parts[3]=="latest"))return result;
            if((parts.Length==5||parts.Length==6)&&parts[2]=="releases"&&(parts[3]=="tag"&&parts.Length==5||parts[3]=="download"&&parts.Length==6))
            {
                result.Tag=Uri.UnescapeDataString(parts[4]);
                if(result.Tag.Length==0||result.Tag.Length>128||result.Tag.Any(c=>!(char.IsLetterOrDigit(c)||"._+-".Contains(c))))throw new InvalidDataException("That release tag needs manual installation.");
                if(parts.Length==6){result.Asset=Uri.UnescapeDataString(parts[5]);if(result.Asset.Length==0||result.Asset.Length>160||result.Asset.Any(c=>char.IsControl(c)||c=='/'||c=='\\'||c==':'))throw new InvalidDataException("Invalid release asset name.");}
                return result;
            }
            throw new InvalidDataException("Use a repository, release page or release download link.");
        }
        private static bool ValidLink(HostModLink link)
        {
            if(!ValidRepository(link.Repository))return false;
            if(link.Tag.Length>128||link.Tag.Any(c=>!(char.IsLetterOrDigit(c)||"._+-".IndexOf(c)>=0)))return false;
            if(link.Asset.Length>160||link.Asset.Any(c=>char.IsControl(c)||c=='/'||c=='\\'||c==':')||link.Asset!=link.Asset.Trim())return false;
            if(!ValidPassword(link.Password)||link.Password.Length>0&&!ArchiveAsset(link.Asset))return false;
            if(link.Sha256.Length>0&&!Hex(link.Sha256))return false;
            return link.Asset.Length==0||link.Tag.Length>0;
        }
        internal const int MaxPassword=128;
        private static bool ValidPassword(string? password)=>password!=null&&password.Length<=MaxPassword&&!password.Any(char.IsControl);
        private static bool ArchiveAsset(string asset)=>asset.EndsWith(".7z",StringComparison.OrdinalIgnoreCase)||asset.EndsWith(".zip",StringComparison.OrdinalIgnoreCase);
        internal static bool Hex(string? text)=>text!=null&&text.Length==64&&text.All(HexDigit);
        internal static bool ShortHex(string? text)=>text!=null&&text.Length==ShortDigestLength&&text.All(HexDigit);
        private static bool HexDigit(char c)=>c>='0'&&c<='9'||c>='a'&&c<='f';
        internal static string Sha256(byte[] bytes)
        {
            using var sha=SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
        }
    }

    internal sealed class HostModLinkAdvertisement
    {
        internal HostModLinkSet? Inline;
        // Pointer frames: "Owner/Repo" and the 24-hex digest prefix. Inline
        // frames: the full digest.
        internal string PublishedRepository="",Digest="";
        internal string PublishedCopyAddress=>HostModLinks.PublishedCopyAddress(PublishedRepository);
    }

    // Wire format, published after (and never instead of) fingerprints:
    //   dml   = "1:<chunks>:<sha256>"    inline: dml00..dml31 hold 96-character
    //                                     chunks of base64(deflate(payload));
    //                                     the header is written last.
    //           "g:<Owner/Repo>:<hex24>"  pointer, header only: the published
    //                                     copy is the repository's default-branch
    //                                     DOORMAN-host-mod-links.json.
    // The digest is always over the canonical payload, so a client verifies an
    // inline frame and a fetched published copy in exactly the same way.
    internal static class HostModLinkProtocol
    {
        public const string Header="dml";
        public const int MaxChunks=32,ChunkSize=96;
        private static readonly UTF8Encoding utf8=new UTF8Encoding(false,true);
        public static string Key(int index)
        {
            if(index<0||index>=MaxChunks)throw new ArgumentOutOfRangeException(nameof(index));
            return Header+index.ToString("D2",CultureInfo.InvariantCulture);
        }
        public static bool IsKey(string key)
        {
            if(key==Header)return true;
            if(key==null||key.Length!=5||!key.StartsWith(Header,StringComparison.Ordinal))return false;
            return int.TryParse(key.Substring(3),NumberStyles.None,CultureInfo.InvariantCulture,out int index)&&index<MaxChunks;
        }
        // Bytes an emptied frame keeps occupying in the server's rules.
        public static int EmptyBytes(int slots)=>Header.Length+Math.Max(0,slots)*5;

        public static Dictionary<string,string> EncodeInline(HostModLinkSet set)
        {
            byte[] bytes=utf8.GetBytes(set.Payload);
            using var stream=new MemoryStream();
            using(var zip=new DeflateStream(stream,CompressionLevel.Optimal,true))zip.Write(bytes,0,bytes.Length);
            return Frame("1",Convert.ToBase64String(stream.ToArray()),set.Digest);
        }
        public static Dictionary<string,string>? EncodePointer(HostModLinkSet set)
        {
            if(set.PublishedCopy.Length==0)return null;
            string header=PointerHeader(set.PublishedCopy,set.Digest.Substring(0,HostModLinks.ShortDigestLength));
            if(header.Length>ChunkSize)return null;
            return new Dictionary<string,string>(StringComparer.Ordinal){{Header,header}};
        }
        internal static string PointerHeader(string repository,string shortDigest)=>"g:"+repository+":"+shortDigest;
        private static Dictionary<string,string> Frame(string kind,string body,string digest)
        {
            int count=(body.Length+ChunkSize-1)/ChunkSize;
            if(count<1||count>MaxChunks)throw new InvalidDataException("Host mod links exceed the metadata transport limit.");
            var result=new Dictionary<string,string>(StringComparer.Ordinal);
            for(int i=0;i<count;i++)result.Add(Key(i),body.Substring(i*ChunkSize,Math.Min(ChunkSize,body.Length-i*ChunkSize)));
            result.Add(Header,kind+":"+count.ToString(CultureInfo.InvariantCulture)+":"+digest);
            return result;
        }

        public static HostModLinkAdvertisement? Decode(Func<string,string> read)
        {
            if(read==null)return null;
            try
            {
                string header=read(Header)??"";
                if(header.Length==0||header.Length>127)return null;
                var frame=header.Split(':');
                if(frame.Length==3&&frame[0]=="g")
                    return header.Length<=ChunkSize&&HostModLinks.ValidRepository(frame[1])&&HostModLinks.ShortHex(frame[2])
                        ?new HostModLinkAdvertisement {PublishedRepository=frame[1],Digest=frame[2]}:null;
                if(frame.Length!=3||frame[0]!="1"||!int.TryParse(frame[1],NumberStyles.None,CultureInfo.InvariantCulture,out int count)
                    ||count<1||count>MaxChunks||frame[1]!=count.ToString(CultureInfo.InvariantCulture)||!HostModLinks.Hex(frame[2]))return null;
                var body=new StringBuilder();
                for(int i=0;i<count;i++)
                {
                    string part=read(Key(i))??"";
                    if(part.Length==0||part.Length>ChunkSize||i<count-1&&part.Length!=ChunkSize)return null;
                    body.Append(part);
                }
                // A changed header means the chunks may mix two generations.
                if(read(Header)!=header)return null;
                byte[] compressed=Convert.FromBase64String(body.ToString());
                if(Convert.ToBase64String(compressed)!=body.ToString())return null;
                using var input=new MemoryStream(compressed);
                using var zip=new DeflateStream(input,CompressionMode.Decompress);
                using var output=new MemoryStream();
                var buffer=new byte[512];int n;
                while((n=zip.Read(buffer,0,buffer.Length))>0)
                {
                    if(output.Length+n>HostModLinks.MaxPayloadBytes)return null;
                    output.Write(buffer,0,n);
                }
                byte[] payload=output.ToArray();
                if(HostModLinks.Sha256(payload)!=frame[2])return null;
                var set=HostModLinks.FromPayload(utf8.GetString(payload));
                return set==null?null:new HostModLinkAdvertisement {Inline=set,Digest=set.Digest};
            }
            catch(Exception ex)when(ex is IOException||ex is InvalidDataException||ex is FormatException||ex is ArgumentException||ex is DecoderFallbackException){return null;}
        }
    }

    // Content sources, published beside the fingerprints:
    //   dmh = "1:<chunks>:<content-set hash, first 24 hex>"
    //   dmh00..dmh15 = base64 of a 4-byte SHA-256 prefix per content file, in
    //   ordinal content-ID order.
    // The prefixes let a client pick the exact NOMNOM release artifact for each
    // server content file without NOSMR, aliases or a server network request.
    // A prefix only chooses what to download; the downloaded bytes must still
    // pass ServerDownloadProof against the server's fingerprints.
    internal static class ContentSourceProtocol
    {
        public const string Header="dmh";
        public const int MaxChunks=16,ChunkSize=96,PrefixBytes=4,BindingLength=24;
        public static string Key(int index)
        {
            if(index<0||index>=MaxChunks)throw new ArgumentOutOfRangeException(nameof(index));
            return Header+index.ToString("D2",CultureInfo.InvariantCulture);
        }
        public static bool IsKey(string key)
        {
            if(key==Header)return true;
            if(key==null||key.Length!=5||!key.StartsWith(Header,StringComparison.Ordinal))return false;
            return int.TryParse(key.Substring(3),NumberStyles.None,CultureInfo.InvariantCulture,out int index)&&index<MaxChunks;
        }
        public static int EmptyBytes(int slots)=>Header.Length+Math.Max(0,slots)*5;

        // Server: a complete, uncompacted inventory with at least one content file.
        public static Dictionary<string,string>? Encode(GameplayFingerprintSnapshot snapshot)
        {
            if(snapshot==null||!snapshot.Ready||!snapshot.Complete||snapshot.ContentSetHash.Length>0)return null;
            var content=(snapshot.Records??Array.Empty<GameplayFileRecord>()).Where(r=>r!=null&&r.Kind=="content").OrderBy(r=>r.Id,StringComparer.Ordinal).ToArray();
            if(content.Length==0)return null;
            string binding;
            try{binding=GameplayFingerprintPolicy.ContentHash(content).ToLowerInvariant();}
            catch(InvalidDataException){return null;}
            if(binding.Length<BindingLength)return null;
            var bytes=new byte[content.Length*PrefixBytes];
            for(int i=0;i<content.Length;i++)
                for(int b=0;b<PrefixBytes;b++)bytes[i*PrefixBytes+b]=byte.Parse(content[i].Hash.Substring(b*2,2),NumberStyles.HexNumber,CultureInfo.InvariantCulture);
            string body=Convert.ToBase64String(bytes);
            int count=(body.Length+ChunkSize-1)/ChunkSize;
            if(count>MaxChunks)return null;
            var result=new Dictionary<string,string>(StringComparer.Ordinal);
            for(int i=0;i<count;i++)result.Add(Key(i),body.Substring(i*ChunkSize,Math.Min(ChunkSize,body.Length-i*ChunkSize)));
            result.Add(Header,"1:"+count.ToString(CultureInfo.InvariantCulture)+":"+binding.Substring(0,BindingLength));
            return result;
        }

        // Client: content ID -> 8 lowercase hex characters, for exactly the
        // server content described by its fingerprint frame (full or compact).
        public static Dictionary<string,string>? Decode(Func<string,string> read,GameplayFingerprintSnapshot remote)
        {
            if(read==null||remote==null)return null;
            try
            {
                if(!GameplayFingerprintPolicy.Normalize(remote,out var wanted,out _)||!wanted.Ready||!wanted.Complete)return null;
                var ids=GameplayFingerprintPolicy.SelectedContent(wanted).Select(c=>c.Id).OrderBy(id=>id,StringComparer.Ordinal).ToArray();
                if(ids.Length==0)return null;
                string binding=(wanted.ContentSetHash.Length>0?wanted.ContentSetHash:GameplayFingerprintPolicy.ContentHash(wanted.Records)).ToLowerInvariant();
                string header=read(Header)??"";
                var frame=header.Split(':');
                if(frame.Length!=3||frame[0]!="1"||!int.TryParse(frame[1],NumberStyles.None,CultureInfo.InvariantCulture,out int count)||count<1||count>MaxChunks
                    ||frame[1]!=count.ToString(CultureInfo.InvariantCulture)||frame[2].Length!=BindingLength||!frame[2].All(c=>c>='0'&&c<='9'||c>='a'&&c<='f'))return null;
                if(binding.Length<BindingLength||!binding.StartsWith(frame[2],StringComparison.Ordinal))return null;
                var body=new StringBuilder();
                for(int i=0;i<count;i++)
                {
                    string part=read(Key(i))??"";
                    if(part.Length==0||part.Length>ChunkSize||i<count-1&&part.Length!=ChunkSize)return null;
                    body.Append(part);
                }
                if(read(Header)!=header)return null;
                byte[] bytes=Convert.FromBase64String(body.ToString());
                if(Convert.ToBase64String(bytes)!=body.ToString()||bytes.Length!=ids.Length*PrefixBytes)return null;
                var result=new Dictionary<string,string>(StringComparer.Ordinal);
                for(int i=0;i<ids.Length;i++)result.Add(ids[i],BitConverter.ToString(bytes,i*PrefixBytes,PrefixBytes).Replace("-","").ToLowerInvariant());
                return result;
            }
            catch(Exception ex)when(ex is FormatException||ex is InvalidDataException||ex is ArgumentException){return null;}
        }
    }
}
