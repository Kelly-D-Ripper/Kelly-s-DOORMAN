using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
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
        // Host mod links: parsed and encoded once at startup, never re-read by
        // advertisement callbacks. Lowest rule-budget priority.
        private HostModLinkSet? hostLinks;
        private Advertisement? linkInline,linkPointer;
        private readonly PublicationState dedicatedLinks=new PublicationState(),hostedLinks=new PublicationState();
        private bool linkTargetsChecked;
        private string linkBudgetState="";
        private static readonly string[] linkKeys=CreateLinkKeys();
        private static string[] CreateLinkKeys()
        {
            var keys=new string[HostModLinkProtocol.MaxChunks];
            for(int i=0;i<keys.Length;i++)keys[i]=HostModLinkProtocol.Key(i);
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
            LoadHostLinks();
            inventory.Start(harmony);
            Patch(typeof(HostedLobbyInstance),"SetData",nameof(HostedPostfix));
            Patch(typeof(DedicatedServerKeyValues),"ApplyValuesToSteam",nameof(DedicatedPostfix));
            Patch(typeof(DedicatedServerManager),"SteamLogOn",nameof(SessionPrefix),true);
            Patch(typeof(SteamGameServer),"ClearAllKeyValues",nameof(ClearPostfix));
            Logger.LogInfo("DOORMAN Server 1.2.0 loaded. Cached audited gameplay fingerprints; startup/event hashing runs off-thread, with no gameplay update loop or join-rule changes. Host mod links are optional and read once at startup.");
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
            if(hostLinks==null)return;
            try{linkInline=new Advertisement(HostModLinkProtocol.EncodeInline(hostLinks),HostModLinkProtocol.Header);}
            catch(InvalidDataException){linkInline=null;}
            var pointer=HostModLinkProtocol.EncodePointer(hostLinks);
            linkPointer=pointer==null?null:new Advertisement(pointer,HostModLinkProtocol.Header);
            Logger.LogInfo("Host mod links: "+hostLinks.Links.Length+" link(s) loaded from "+HostModLinks.FileName+" (digest "+hostLinks.Digest.Substring(0,HostModLinks.ShortDigestLength)+"). Inline frame "
                +(linkInline==null?"too large":linkInline.Bytes+" bytes")+(linkPointer==null?"; no published copy.":"; published copy "+HostModLinks.PublishedCopyAddress(hostLinks.PublishedCopy)+" ("+linkPointer.Bytes+" bytes). Keep that file identical in its links to this one."));
            if(linkInline==null&&linkPointer==null)Logger.LogWarning("Host mod links: the list is too large to advertise. Add a \"publishedCopy\" repository link.");
        }
        // Once per completed inventory: tell the host which linked IDs this
        // server does not load, because clients will never ask for them.
        private void CheckHostLinkTargets()
        {
            if(hostLinks==null||inventory==null||linkTargetsChecked)return;
            var snapshot=inventory.ForWire(inventory.CurrentWire);
            if(!snapshot.Ready||!snapshot.Complete)return;
            linkTargetsChecked=true;
            foreach(var id in HostModLinks.Unmatched(hostLinks,snapshot,Chainloader.PluginInfos.Keys))
                Logger.LogWarning("Host mod links: \""+id+"\" is not a content ID or plugin GUID loaded on this server; clients will not use its link.");
        }
        // Logs only when links move between inline, published copy and
        // unpublished. Other rule values change length, so per-call byte
        // figures would otherwise repeat in the log.
        private void WarnLinkBudget(Advertisement? selected,int available)
        {
            string state=selected==null?"none":ReferenceEquals(selected,linkInline)?"inline":"pointer";
            if(state==linkBudgetState)return;
            bool first=linkBudgetState.Length==0;linkBudgetState=state;
            if(state=="inline"){if(!first)Logger.LogInfo("Host mod links: the inline list fits the spare server-rule budget again.");return;}
            if(state=="pointer"){if(linkInline!=null||!first)Logger.LogInfo("Host mod links: advertising the published-copy pointer ("+available+" spare server-rule bytes before it).");return;}
            if(linkPointer==null)Logger.LogWarning("Host mod links: not advertised; "+available+" spare server-rule bytes, inline list needs "+(linkInline?.Bytes.ToString()??"more than the transport limit")+". Add a \"publishedCopy\" repository link.");
            else Logger.LogWarning("Host mod links: not advertised; the "+linkPointer.Bytes+"-byte published-copy pointer does not fit beside the gameplay fingerprints ("+available+" spare server-rule bytes).");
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
                CheckHostLinkTargets();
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
            {hostedId=host.Id.m_SteamID;hosted.Reset();hostedFingerprints.Reset();hostedLinks.Reset();hostedMarker=false;}
            hostedOwner=host;hostedWire=wire;ObserveWire(wire);
            // This tiny marker survives pending/withdrawn fingerprint headers.
            if(!hostedMarker)
            {if(!SteamMatchmaking.SetLobbyData(host.Id,GameplayPublicationBudget.Marker,GameplayFingerprintPolicy.Scope))return;hostedMarker=true;}
            PublishHosted(host,hosted,Legacy(wire),Protocol.Header,chunkKeys);
            PublishHosted(host,hostedFingerprints,fingerprintCache?.Get(wire),GameplayFingerprintProtocol.Header,fingerprintKeys);
            // Lobby metadata is not bound by the dedicated A2S rule budget.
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
            {dedicatedOwner=owner;dedicated.Clear();dedicatedFingerprints.Clear();dedicatedLinks.Clear();dedicatedMarker=false;}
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
            // With a host file, the dml header key exists once published; count it
            // (and any stale chunk keys) before choosing other frames.
            int linkFloor=hostLinks!=null||dedicatedLinks.Slots>0?HostModLinkProtocol.EmptyBytes(dedicatedLinks.Slots):0;
            var unavailable=fingerprintCache?.BudgetUnavailable(wire!);
            var budget=GameplayPublicationBudget.Select(existing,value,fingerprints,unavailable,dedicated.Slots,dedicatedFingerprints.Slots,compact,linkFloor);
            int linkAvailable=GameplayPublicationBudget.Limit-budget.Bytes+linkFloor;
            bool legacyBefore=budget.Legacy!=null;
            var links=HostModLinkBudget.Choose(budget,linkFloor,dedicatedLinks.Slots,linkInline,linkPointer,compact,out int displaceReserve);
            if(displaceReserve>0)
            {
                var withPointer=GameplayPublicationBudget.Select(existing,null,fingerprints,unavailable,dedicated.Slots,dedicatedFingerprints.Slots,compact,displaceReserve);
                if(HostModLinkBudget.Accepts(budget,withPointer,fingerprints,compact))budget=withPointer;else links=null;
            }
            if(legacyBefore&&budget.Legacy==null)Warn("Legacy compatibility details yield to the host mod link pointer; only older DOORMAN clients lose those details.");
            else if(value!=null&&budget.Legacy==null)Warn("Legacy compatibility details exceed the spare server-rule budget; updated clients use the complete gameplay inventory when available.");
            if(fingerprints!=null&&!ReferenceEquals(budget.Fingerprints,fingerprints)&&!ReferenceEquals(budget.Fingerprints,compact))Warn("Exact gameplay fingerprints exceed the spare server-rule budget; complete verification unavailable.");
            if(budget.HasMarker!=dedicatedMarker)
            {SteamGameServer.SetKeyValue(GameplayPublicationBudget.Marker,budget.HasMarker?GameplayFingerprintPolicy.Scope:"");dedicatedMarker=budget.HasMarker;}
            PublishDedicated(dedicated,budget.Legacy,Protocol.Header,chunkKeys);
            PublishDedicated(dedicatedFingerprints,budget.Fingerprints,GameplayFingerprintProtocol.Header,fingerprintKeys);
            if(hostLinks!=null)WarnLinkBudget(links,linkAvailable);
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
        {if(instance==null)return;instance.dedicated.Clear();instance.dedicatedFingerprints.Clear();instance.dedicatedLinks.Clear();instance.dedicatedMarker=false;}
        private static void ClearPostfix()
        {if(instance==null)return;instance.dedicated.Reset();instance.dedicatedFingerprints.Reset();instance.dedicatedLinks.Reset();instance.dedicatedMarker=false;}
        private void OnDestroy()
        {inventory?.Dispose();harmony?.UnpatchSelf();if(instance==this)instance=null;}
    }
}
