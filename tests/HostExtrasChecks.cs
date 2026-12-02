using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using KellysJOINCHECK;

// Rotation maps and optional client add-ons carried in the server's links.
internal static class HostExtrasChecks
{
    private static byte[] B(string text) => Encoding.UTF8.GetBytes(text);
    private static string Root([CallerFilePath] string file = "") => Path.GetDirectoryName(Path.GetDirectoryName(file))!;

    internal static void Run(Action<bool, string> check)
    {
        var notes = new List<string>();
        string json = "{\"schema\":1,\"mods\":[]," +
            "\"maps\":[\"cm.swissalps.3363c1ec\",\"IronjawSound\",\"cm.kellys-wake-island.dc9ed557\",\"Heartland\",\"cm.Bad.12345678\",\"cm.swissalps.3363c1ec\"]," +
            "\"optional\":[" +
            "{\"name\":\"TALON Client UI\",\"github\":\"https://github.com/Kelly-D-Ripper/KellysTALONPublicUI/releases/tag/v0.8.8\",\"description\":\"Optional AI wingman command panel\",\"plugin\":\"kelly.talon.ui\"}," +
            "{\"name\":\"Airborne Resupply\",\"github\":\"https://github.com/Appulcake/NO_AirborneResupply/releases/download/v0.34.3.1/AirborneResupply.zip\"}," +
            "{\"name\":\"\",\"github\":\"https://github.com/O/R\"}," +
            "{\"name\":\"Elsewhere\",\"github\":\"https://example.com/x\"}," +
            "{\"name\":\"#hidden\",\"github\":\"https://github.com/O/R\"}," +
            "{\"name\":\"Long\",\"github\":\"https://github.com/O/R\",\"description\":\"" + new string('d', 161) + "\"}]}";
        var set = HostModLinks.Parse(B(json), notes);
        check(set != null && set.Links.Length == 0 && set.Maps.SequenceEqual(new[] { "IronjawSound", "cm.kellys-wake-island.dc9ed557", "cm.swissalps.3363c1ec" }),
            "maps are custom terrain keys, sorted and de-duplicated; built-in and malformed names are skipped");
        check(set!.Optional.Select(o => o.Name).SequenceEqual(new[] { "Airborne Resupply", "TALON Client UI" }) && notes.Count(n => n.StartsWith("Map ")) == 2
            && notes.Count(n => n.StartsWith("Optional add-on")) == 4, "optional add-ons need a name, a GitHub link and a short description; problems are reported");
        var talon = set.Optional.Single(o => o.Name == "TALON Client UI");
        check(talon.Repository == "Kelly-D-Ripper/KellysTALONPublicUI" && talon.Tag == "v0.8.8" && talon.Plugin == "kelly.talon.ui"
            && talon.Url == "https://github.com/Kelly-D-Ripper/KellysTALONPublicUI/releases/tag/v0.8.8"
            && set.Optional.Single(o => o.Name == "Airborne Resupply").Url == "https://github.com/Appulcake/NO_AirborneResupply/releases/download/v0.34.3.1/AirborneResupply.zip",
            "optional add-ons keep the exact release link the host chose");
        check(set.Payload.Contains("\n#map\tcm.swissalps.3363c1ec\n") && set.Payload.Contains("\n#optional\tTALON Client UI\tKelly-D-Ripper/KellysTALONPublicUI\tv0.8.8\t\tkelly.talon.ui\tOptional AI wingman command panel\n"),
            "maps and add-ons are part of the canonical payload and its digest");
        var decoded = HostModLinkProtocol.Decode(key => HostModLinkProtocol.EncodeInline(set).TryGetValue(key, out var v) ? v : "");
        check(decoded?.Inline?.Payload == set.Payload, "maps and add-ons survive the inline frame");
        var round = HostModLinks.Parse(B(HostModLinks.PublishedJson(set)), new List<string>());
        check(round?.Payload == set.Payload, "the generated published copy carries maps and add-ons exactly");
        check(HostModLinks.FromPayload("dml1\n#map\tcm.a.12345678\na\tO/R\t1\t\t\t\n") == null, "link lines may not follow map or add-on lines");
        check(HostModLinks.FromPayload("dml1\n#map\tHeartland\n") == null && HostModLinks.FromPayload("dml1\n#optional\tX\tO/R\t\t\t\t\n") != null
            && HostModLinks.FromPayload("dml1\n#optional\tX\tO/R\t\ta.dll\t\t\n") == null && HostModLinks.FromPayload("dml1\n") == null,
            "the strict reader applies the same map and add-on rules");
        check(!HostModLinks.ValidId("#map") && HostModLinks.ValidMapKey("cm.kellys-wake-island.dc9ed557") && !HostModLinks.ValidMapKey("cm.x.1234567")
            && !HostModLinks.ValidMapKey("cm.-x.12345678") && !HostModLinks.ValidMapKey("cm.swissalps.3363C1EC"), "map keys and link IDs cannot be confused");

        // Server merge: host maps plus the rotation's, host add-ons.
        var snapshot = new GameplayFingerprintSnapshot { Ready = true, Complete = true, LoaderVersion = "2.1.2", Records = Array.Empty<GameplayFileRecord>() };
        var merged = HostModSources.Build(set, Array.Empty<DoormanSource>(), new Dictionary<string, string>(), snapshot, new List<string>(), out _, out _,
            new[] { "cm.swissalps.3363c1ec", "cm.newmap.0badf00d", "Heartland" });
        check(merged != null && merged.Maps.SequenceEqual(new[] { "IronjawSound", "cm.kellys-wake-island.dc9ed557", "cm.newmap.0badf00d", "cm.swissalps.3363c1ec" }) && merged.Optional.Length == 2,
            "the server advertises its rotation's custom maps beside the host's and keeps the host's add-ons");
        check(HostModSources.Build(null, Array.Empty<DoormanSource>(), new Dictionary<string, string>(), snapshot, new List<string>(), out _, out _, new[] { "cm.swissalps.3363c1ec" })?.Maps.Single() == "cm.swissalps.3363c1ec",
            "rotation maps are advertised without any host file");

        // Mission files name their terrain in MapKey.Path.
        check(HostModSourceScanner.MissionMap("{\"JsonVersion\":6,\"MapKey\": {\n  \"Type\": \"GameWorldPrefab\",\n  \"Path\": \"cm.swissalps.3363c1ec\"\n},\"x\":1}") == "cm.swissalps.3363c1ec"
            && HostModSourceScanner.MissionMap("{\"MapKey\":{\"Type\":\"GameWorldPrefab\",\"Path\":\"IronjawSound\"}}") == "IronjawSound"
            && HostModSourceScanner.MissionMap("{\"MapKey\":{\"Type\":\"BuiltinScene\",\"Path\":\"Heartland\"}}") == ""
            && HostModSourceScanner.MissionMap("{\"Name\":\"no map\"}") == "", "a mission's custom terrain key is read from MapKey.Path");
        string staged = Path.GetFullPath(Path.Combine(Root(), "..", "..", "..", "server-maintenance", "staged", "event-rotation-20261108"));
        if (Directory.Exists(staged))
        {
            var found = Directory.GetFiles(staged, "*.json", SearchOption.AllDirectories).Where(f => new FileInfo(f).Length < HostModSourceScanner.MaxMissionBytes)
                .Select(f => HostModSourceScanner.MissionMap(File.ReadAllText(f))).Where(m => m.Length > 0).Distinct().OrderBy(m => m, StringComparer.Ordinal).ToArray();
            check(found.Contains("cm.swissalps.3363c1ec"), "real staged rotation missions yield their custom maps (" + string.Join(", ", found) + ")");
        }
        else Console.WriteLine("Host extras: staged rotation missions not present; real mission check skipped.");

        // A newer GitHub map release inherits the loader requirement of the newest catalogued one.
        var record = new NommRecord { Id = "NOCustomMaps.SwissAlps", Name = "Swiss Alps", Artifacts = new[] {
            new NommArtifact { Version = "0.3.0", Extends = new NommDependency { Id = "NOCustomMaps", Version = "1.2.0" } },
            new NommArtifact { Version = "0.4.0", Extends = new NommDependency { Id = "NOCustomMaps", Version = "1.3.0" } },
            new NommArtifact { Version = "0.2.0" } } };
        check(ServerMapResolver.NewestExtends(record)?.Version == "1.3.0" && ServerMapResolver.NewestExtends(new NommRecord()) == null,
            "a map's newest loader requirement is used for an uncatalogued newer release");

        // Size of the live server's expected list: F-15EX, three maps, five add-ons.
        var live = new HostModLinkSet(new[] { new HostModLink { Id = "local.f15ex.mtd", Repository = "Cola-Kerman/F-15EX-SMTD", Tag = "1.0.25", Asset = "F15EX.MTD_v1.0.25.7z", Password = "0123456789abcdef",
            Sha256 = "474ccebb44539676bef1dcde5090862e363d1aee1419adeddf3a0cadb89e10e0" } }, "",
            new[] { "IronjawSound", "cm.kellys-wake-island.dc9ed557", "cm.swissalps.3363c1ec" },
            Enumerable.Range(0, 5).Select(i => new HostModOptional { Name = "Client add-on " + i, Repository = "Kelly-D-Ripper/Client-Addon-" + i, Tag = "v0." + i, Description = "An optional client panel number " + i, Plugin = "kelly.addon" + i }));
        Console.WriteLine("Host extras: F-15EX + 3 maps + 5 add-ons -> inline " + new Advertisement(HostModLinkProtocol.EncodeInline(live), HostModLinkProtocol.Header).Bytes + " bytes.");
    }
}
