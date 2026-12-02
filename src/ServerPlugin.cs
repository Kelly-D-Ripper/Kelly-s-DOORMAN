using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;
using NuclearOption.DedicatedServer;
using NuclearOption.Networking.Lobbies;
using Steamworks;

namespace KellysJOINCHECK
{
    [BepInPlugin(Id, "Kelly's DOORMAN Server", "1.2.0")]
    [BepInDependency("com.nikkorap.blueprinter", BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class ServerPlugin : BaseUnityPlugin
    {
        public const string Id="kelly.nuclearoption.joincheck.server";
        private static ServerPlugin? instance;
        private Harmony? harmony;
        private GameplayFingerprintInventory? inventory;
        private GameplayAdvertisementCache? fingerprintCache;
        private string hostedWire="",requestedWire="";
        private readonly HashSet<string> warnings=new HashSet<string>(StringComparer.Ordinal);
        private FieldInfo? keyValuesField,tagsField;
        private readonly AdvertisementCache cache=new AdvertisementCache(Compatibility.Expanded);
        private readonly PublicationState dedicated=new PublicationState(),dedicatedFingerprints=new PublicationState();
        private readonly PublicationState hosted=new PublicationState(),hostedFingerprints=new PublicationState();
        private DedicatedServerKeyValues? dedicatedOwner;
        private HostedLobbyInstance? hostedOwner;
        private ulong hostedId;
        private bool dedicatedMarker,hostedMarker;
        // Host mod links (dml): the host's file, read once at startup, merged
        // once with mod doorman.json sources and plugin hashes collected off
        // the advertisement path after the inventory completes.
        private bool automatic=true;
        private HostModLinkSet? hostLinks,linkSet;
        private Advertisement? linkInline,linkPointer;
        private readonly PublicationState dedicatedLinks=new PublicationState(),hostedLinks=new PublicationState();
        private bool sourceScanStarted;
        private string linkBudgetState="";
        // Content sources (dmh): per-file hash prefixes, re-encoded only when
        // the inventory snapshot object changes.
        private Advertisement? contentSources;
        private GameplayFingerprintSnapshot? contentSourcesFor;
        private readonly PublicationState dedicatedSources=new PublicationState(),hostedSources=new PublicationState();
        private readonly LinkBudgetInput budgetInput=new LinkBudgetInput();
        private static readonly string[] linkKeys=CreateLinkKeys(),sourceKeys=CreateSourceKeys();
        private static string[] CreateLinkKeys()
        {
            var keys=new string[HostModLinkProtocol.MaxChunks];
            for(int i=0;i<keys.Length;i++)keys[i]=HostModLinkProtocol.Key(i);
            return keys;
        }
        private static string[] CreateSourceKeys()
        {
            var keys=new string[ContentSourceProtocol.MaxChunks];
            for(int i=0;i<keys.Length;i++)keys[i]=ContentSourceProtocol.Key(i);
            return keys;
        }
        private static readonly string[] chunkKeys=CreateKeys(false),fingerprintKeys=CreateKeys(true);
        private static string[] CreateKeys(bool fingerprints)
        {
            int count=fingerprints?GameplayFingerprintProtocol.MaxChunks:Protocol.MaxChunks;
            var keys=new string[count];
            for(int i=0;i<count;i++)keys[i]=fingerprints?GameplayFingerprintProtocol.Key(i):Protocol.Key(i);
            return keys;
        }
        private void Awake()
        {
            instance=this;
            keyValuesField=AccessTools.Field(typeof(DedicatedServerKeyValues),"keyValues");
            tagsField=AccessTools.Field(typeof(DedicatedServerKeyValues),"tags");
            harmony=new Harmony(Id);
            inventory=new GameplayFingerprintInventory(this,message=>Warn(message),InventoryChanged);
            fingerprintCache=new GameplayAdvertisementCache(inventory.ForWire);
            automatic=Config.Bind("Mod sources","AdvertiseModSources",true,"Publish each running mod file's hash prefix and its doorman.json GitHub link, so players' DOORMAN can find downloads. "+HostModLinks.FileName+" in this folder is used either way.").Value;
            LoadHostLinks();
            inventory.Start(harmony);
            Patch(typeof(HostedLobbyInstance),"SetData",nameof(HostedPostfix));
            Patch(typeof(DedicatedServerKeyValues),"ApplyValuesToSteam",nameof(DedicatedPostfix));
            Patch(typeof(DedicatedServerManager),"SteamLogOn",nameof(SessionPrefix),true);
            Patch(typeof(SteamGameServer),"ClearAllKeyValues",nameof(ClearPostfix));
            Logger.LogInfo("DOORMAN Server 1.2.0 loaded. Cached audited gameplay fingerprints; startup/event hashing runs off-thread, with no gameplay update loop or join-rule changes. Mod sources "+(automatic?"are advertised":"are off (AdvertiseModSources=false)")+"; "+HostModLinks.FileName+" is optional and read once at startup.");
        }
        private void Patch(Type type,string name,string callback,bool prefix=false)
        {
            try
            {
                var method=AccessTools.Method(type,name)??throw new MissingMethodException(type.FullName,name);
                var hook=new HarmonyMethod(AccessTools.Method(typeof(ServerPlugin),callback));
                if(prefix)harmony!.Patch(method,prefix:hook);else harmony!.Patch(method,postfix:hook);
                Logger.LogInfo("Patched "+type.Name+"."+name);
            }
            catch(Exception ex){Logger.LogWarning("Advertisement hook unavailable: "+type.Name+"."+name+" ("+ex.GetType().Name+")");}
        }
        private void LoadHostLinks()
        {
            var notes=new List<string>();
            hostLinks=HostModLinks.LoadConfigured(Paths.ConfigPath,notes);
            foreach(var note in notes)Logger.LogWarning("Host mod links: "+note);
            if(hostLinks!=null)Logger.LogInfo("Host mod links: "+hostLinks.Links.Length+" link(s) read from "+HostModLinks.FileName+"; they are advertised once the server's mod inventory is complete.");
        }
        // Once, for the first complete inventory: plugins are loaded by then.
        private void StartSourceScan(GameplayFingerprintSnapshot snapshot)
        {
            if(sourceScanStarted||!snapshot.Ready||!snapshot.Complete||!automatic&&hostLinks==null)return;
            sourceScanStarted=true;
            var notes=new List<string>();
            HostModSourceScanner scanner;
            try{scanner=HostModSourceScanner.Capture(automatic,hostLinks,notes);}
            catch(Exception ex){notes.Add("plugin metadata unavailable ("+ex.GetType().Name+"); only "+HostModLinks.FileName+" links are advertised.");BuildLinks(new HostModScanResult(),notes);return;}
            StartCoroutine(AwaitSourceScan(Task.Run(new Func<HostModScanResult>(scanner.Run)),notes));
        }
        // Waits for the worker without a recurring timer; ends when it does.
        private IEnumerator AwaitSourceScan(Task<HostModScanResult> scan,List<string> notes)
        {
            while(!scan.IsCompleted)yield return null;
            HostModScanResult result;
            if(scan.Status==TaskStatus.RanToCompletion)result=scan.Result;
            else{result=new HostModScanResult();notes.Add("mod source scan failed ("+(scan.Exception?.GetBaseException().GetType().Name??"cancelled")+"); only "+HostModLinks.FileName+" links are advertised.");}
            BuildLinks(result,notes);
        }
        private void BuildLinks(HostModScanResult scan,List<string> notes)
        {
            if(inventory==null)return;
            var snapshot=inventory.ForWire(inventory.CurrentWire);
            notes.AddRange(scan.Notes);
            linkSet=HostModSources.Build(hostLinks,scan.Sources,scan.Hashes,snapshot,notes,out int fromHost,out int fromDoorman,scan.Maps);
            foreach(var note in notes)Logger.LogWarning("Mod sources: "+note);
            if(hostLinks!=null&&snapshot.Ready&&snapshot.Complete)
                foreach(var id in HostModLinks.Unmatched(hostLinks,snapshot,Chainloader.PluginInfos.Keys))
                    Logger.LogWarning("Host mod links: \""+id+"\" is not a content ID or plugin GUID loaded on this server; clients will not use its link.");
            linkInline=null;linkPointer=null;
            if(linkSet!=null)
            {
                try{linkInline=new Advertisement(HostModLinkProtocol.EncodeInline(linkSet),HostModLinkProtocol.Header);}
                catch(InvalidDataException){linkInline=null;}
                var pointer=HostModLinkProtocol.EncodePointer(linkSet);
                linkPointer=pointer==null?null:new Advertisement(pointer,HostModLinkProtocol.Header);
                Logger.LogInfo("Mod sources: "+linkSet.Links.Length+" GitHub link(s) ("+fromHost+" from "+HostModLinks.FileName+", "+fromDoorman+" from mod doorman.json files), "
                    +linkSet.Maps.Length+" map(s)"+(linkSet.Maps.Length>0?" ("+string.Join(", ",linkSet.Maps)+")":"")+", "+linkSet.Optional.Length+" optional add-on(s); digest "+linkSet.Digest.Substring(0,HostModLinks.ShortDigestLength)
                    +". Inline frame "+(linkInline==null?"too large":linkInline.Bytes+" bytes")+(linkPointer==null?"; no published copy.":"; published-copy pointer "+linkPointer.Bytes+" bytes."));
                if(linkSet.PublishedCopy.Length>0)
                {
                    var written=HostModSourceScanner.WritePublished(Paths.ConfigPath,linkSet);
                    if(written==null)Logger.LogWarning("Mod sources: could not write "+HostModSourceScanner.PublishedFileName+"; clients reject the published copy until it matches this server's links.");
                    else Logger.LogInfo("Mod sources: for the pointer, upload "+written+" unchanged as "+HostModLinks.FileName+" to the top folder of github.com/"+linkSet.PublishedCopy+" (default branch) whenever it changes.");
                }
            }
            if(automatic&&scan.Maps.Length==0&&hostLinks?.Maps.Length>0!=true)Logger.LogInfo("Mod sources: the mission rotation uses no custom maps (or none could be read).");
            if(automatic&&snapshot.Ready&&snapshot.Complete)
            {
                var others=HostModSources.Uncovered(linkSet,snapshot);
                if(others.Length>0)Logger.LogInfo("Mod sources: players' DOORMAN finds these by file hash in the NOMNOM mod index: "+string.Join(", ",others)+". If players report one as unavailable, add its GitHub link to "+HostModLinks.FileName+".");
            }
            Republish();
        }
        private void Republish()
        {
            try
            {
                if(hostedOwner.HasValue&&hostedOwner.Value.Id.m_SteamID==hostedId)AdvertiseHosted(hostedOwner.Value,hostedWire);
                if(dedicatedOwner!=null)AdvertiseDedicated(dedicatedOwner);
            }
            catch(Exception ex){Warn("Mod source publication unavailable ("+ex.GetType().Name+").");}
        }
        private Advertisement? ContentSources(string wire)
        {
            if(!automatic||inventory==null)return null;
            var snapshot=inventory.ForWire(wire);
            if(ReferenceEquals(snapshot,contentSourcesFor))return contentSources;
            contentSourcesFor=snapshot;
            var frame=ContentSourceProtocol.Encode(snapshot);
            return contentSources=frame==null?null:new Advertisement(frame,ContentSourceProtocol.Header);
        }
        // Logs only when the published frames change, not per callback.
        private void WarnLinkBudget(Advertisement? sources,Advertisement? links,int spare)
        {
            if(contentSources==null&&linkSet==null)return;
            string state=(sources!=null?"sources":"no-sources")+"/"+(links==null?(linkSet==null?"none":"dropped"):ReferenceEquals(links,linkInline)?"inline":"pointer");
            if(state==linkBudgetState)return;
            linkBudgetState=state;
            if(contentSources!=null&&sources==null)Logger.LogWarning("Mod sources: file hash prefixes do not fit the server rules ("+spare+" spare bytes); players' DOORMAN cannot look mods up by hash.");
            if(linkSet==null)return;
            if(links==null)Logger.LogWarning("Mod sources: GitHub links not advertised; "+spare+" spare server-rule bytes, inline list needs "+(linkInline?.Bytes.ToString()??"more than the transport limit")
                +(linkPointer==null?". Set \"publishedCopy\" in "+HostModLinks.FileName+" to a GitHub repository for a short pointer.":", pointer "+linkPointer.Bytes+"."));
            else if(ReferenceEquals(links,linkPointer))Logger.LogInfo("Mod sources: advertising the published-copy pointer; the inline list does not fit.");
            else Logger.LogInfo("Mod sources: advertising "+linkSet.Links.Length+" GitHub link(s) inline.");
        }
        private void Warn(string warning)
        {if(warnings.Add(warning))Logger.LogWarning(warning);}
        private void ObserveWire(string wire)
        {
            if(requestedWire==wire)return;
            requestedWire=wire;warnings.Clear();
            if(inventory!=null&&inventory.CurrentWire!=wire)inventory.RequestRefresh();
        }
        private Advertisement? Legacy(string wire)
        {
            try{return cache.Get(wire);}
            catch(Exception ex){Warn("Readable compatibility metadata unavailable ("+ex.GetType().Name+").");return null;}
        }
        private void InventoryChanged()
        {
            try
            {
                if(hostedOwner.HasValue&&hostedOwner.Value.Id.m_SteamID==hostedId)AdvertiseHosted(hostedOwner.Value,hostedWire);
                if(dedicatedOwner!=null)AdvertiseDedicated(dedicatedOwner);
                if(inventory!=null)StartSourceScan(inventory.ForWire(inventory.CurrentWire));
            }
            catch(Exception ex){Warn("Gameplay fingerprint publication unavailable ("+ex.GetType().Name+").");}
        }
        private static void HostedPostfix(HostedLobbyInstance __instance,string __0,string __1)
        {
            if(__0!=LobbyInstance.HOST_VERSION_KEY||instance==null)return;
            try{instance.AdvertiseHosted(__instance,__1);}
            catch(Exception ex){instance.Warn("Compatibility advertisement unavailable: "+ex.GetType().Name);}
        }
        private void AdvertiseHosted(HostedLobbyInstance host,string wire)
        {
            if(hostedId!=host.Id.m_SteamID)
            {hostedId=host.Id.m_SteamID;hosted.Reset();hostedFingerprints.Reset();hostedLinks.Reset();hostedSources.Reset();hostedMarker=false;}
            hostedOwner=host;hostedWire=wire;ObserveWire(wire);
            // This tiny marker survives pending/withdrawn fingerprint headers.
            if(!hostedMarker)
            {if(!SteamMatchmaking.SetLobbyData(host.Id,GameplayPublicationBudget.Marker,GameplayFingerprintPolicy.Scope))return;hostedMarker=true;}
            PublishHosted(host,hosted,Legacy(wire),Protocol.Header,chunkKeys);
            PublishHosted(host,hostedFingerprints,fingerprintCache?.Get(wire),GameplayFingerprintProtocol.Header,fingerprintKeys);
            // Lobby metadata is not bound by the dedicated A2S rule budget.
            PublishHosted(host,hostedSources,ContentSources(wire),ContentSourceProtocol.Header,sourceKeys);
            PublishHosted(host,hostedLinks,linkInline??linkPointer,HostModLinkProtocol.Header,linkKeys);
        }
        private static void PublishHosted(HostedLobbyInstance host,PublicationState state,Advertisement? value,string header,string[] keys)
        {
            var operation=state.DecidePrepared(value);
            if(operation==Publication.Keep)return;
            if(!SteamMatchmaking.SetLobbyData(host.Id,header,""))return;
            int start=operation==Publication.Clear?0:value!.Chunks.Length;
            for(int i=start;i<state.Slots;i++)if(!SteamMatchmaking.SetLobbyData(host.Id,keys[i],""))return;
            state.Clear();
            if(operation==Publication.Clear)return;
            foreach(var pair in value!.Chunks)if(!SteamMatchmaking.SetLobbyData(host.Id,pair.Key,pair.Value))return;
            if(SteamMatchmaking.SetLobbyData(host.Id,header,value.Header))state.Commit(value);
        }
        private static void DedicatedPostfix(DedicatedServerKeyValues __instance)
        {
            if(instance==null)return;
            try{instance.AdvertiseDedicated(__instance);}
            catch(Exception ex){instance.Warn("Compatibility advertisement unavailable: "+ex.GetType().Name);}
        }
        private void AdvertiseDedicated(DedicatedServerKeyValues owner)
        {
            if(!ReferenceEquals(owner,dedicatedOwner))
            {dedicatedOwner=owner;dedicated.Clear();dedicatedFingerprints.Clear();dedicatedLinks.Clear();dedicatedSources.Clear();dedicatedMarker=false;}
            var existing=keyValuesField?.GetValue(owner) as Dictionary<string,string>;
            var tags=tagsField?.GetValue(owner);
            string? wire=null;
            // 0.34.5 switched the dedicated tag dictionary from string keys to char keys;
            // both versions use the same documented host-version tag 'v'.
            if(tags is Dictionary<string,string> oldTags) oldTags.TryGetValue("v",out wire);
            else if(tags is Dictionary<char,string> newTags) newTags.TryGetValue('v',out wire);
            if(existing==null||string.IsNullOrEmpty(wire))return;
            ObserveWire(wire!);
            var value=Legacy(wire!);var fingerprints=fingerprintCache?.Get(wire!);var compact=fingerprintCache?.GetCompact(wire!);
            var sources=ContentSources(wire!);
            // A family's header key exists once published; count it (and any
            // stale chunk keys) before choosing other frames.
            int linkFloor=linkSet!=null||dedicatedLinks.Slots>0?HostModLinkProtocol.EmptyBytes(dedicatedLinks.Slots):0;
            int sourceFloor=sources!=null||dedicatedSources.Slots>0?ContentSourceProtocol.EmptyBytes(dedicatedSources.Slots):0;
            budgetInput.Set(existing,value,fingerprints,fingerprintCache?.BudgetUnavailable(wire!),compact,dedicated.Slots,dedicatedFingerprints.Slots);
            var budget=HostModLinkBudget.Plan(budgetInput,sourceFloor,dedicatedSources.Slots,sources,linkFloor,dedicatedLinks.Slots,linkInline,linkPointer,
                out var selectedSources,out var links,out int spare,out bool legacyDisplaced);
            if(legacyDisplaced)Warn("Legacy compatibility details yield to mod sources; only pre-fingerprint DOORMAN clients lose those details.");
            else if(value!=null&&budget.Legacy==null)Warn("Legacy compatibility details exceed the spare server-rule budget; updated clients use the complete gameplay inventory when available.");
            if(fingerprints!=null&&!ReferenceEquals(budget.Fingerprints,fingerprints)&&!ReferenceEquals(budget.Fingerprints,compact))Warn("Exact gameplay fingerprints exceed the spare server-rule budget; complete verification unavailable.");
            if(budget.HasMarker!=dedicatedMarker)
            {SteamGameServer.SetKeyValue(GameplayPublicationBudget.Marker,budget.HasMarker?GameplayFingerprintPolicy.Scope:"");dedicatedMarker=budget.HasMarker;}
            PublishDedicated(dedicated,budget.Legacy,Protocol.Header,chunkKeys);
            PublishDedicated(dedicatedFingerprints,budget.Fingerprints,GameplayFingerprintProtocol.Header,fingerprintKeys);
            WarnLinkBudget(selectedSources,links,spare);
            PublishDedicated(dedicatedSources,selectedSources,ContentSourceProtocol.Header,sourceKeys);
            PublishDedicated(dedicatedLinks,links,HostModLinkProtocol.Header,linkKeys);
        }
        private static void PublishDedicated(PublicationState state,Advertisement? value,string header,string[] keys)
        {
            var operation=state.DecidePrepared(value);
            if(operation==Publication.Keep)return;
            SteamGameServer.SetKeyValue(header,"");
            int start=operation==Publication.Clear?0:value!.Chunks.Length;
            for(int i=start;i<state.Slots;i++)SteamGameServer.SetKeyValue(keys[i],"");
            state.Clear();
            if(operation==Publication.Clear)return;
            foreach(var pair in value!.Chunks)SteamGameServer.SetKeyValue(pair.Key,pair.Value);
            SteamGameServer.SetKeyValue(header,value.Header);state.Commit(value);
        }
        // Only event invalidation; no gameplay or filesystem polling loop.
        private static void SessionPrefix()
        {if(instance==null)return;instance.dedicated.Clear();instance.dedicatedFingerprints.Clear();instance.dedicatedLinks.Clear();instance.dedicatedSources.Clear();instance.dedicatedMarker=false;}
        private static void ClearPostfix()
        {if(instance==null)return;instance.dedicated.Reset();instance.dedicatedFingerprints.Reset();instance.dedicatedLinks.Reset();instance.dedicatedSources.Reset();instance.dedicatedMarker=false;}
        private void OnDestroy()
        {inventory?.Dispose();harmony?.UnpatchSelf();if(instance==this)instance=null;}
    }
}
