using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using KellysJOINCHECK;

// Host-supplied GitHub links for server content that has no doorman.json.
internal static class HostModLinkChecks
{
    private static byte[] B(string text) => Encoding.UTF8.GetBytes(text);
    private static string Json(string mods, string extra = "") =>
        "{\"schema\":1" + extra + ",\"mods\":[" + mods + "]}";
    private static string Mod(string id, string github) =>
        "{\"id\":\"" + id + "\",\"github\":\"" + github + "\"}";
    private const string Chimera = "https://github.com/Aryx3D/Aryx-MC260-Chimera/releases/download/1.2.4/Aryx_MC260_Chimera_1.2.4.dll";
    private const string Su30 = "https://github.com/Owner/SolarSu30/releases/tag/v1.0.1";
    private const string Repo = "https://github.com/Owner/Server-Links";
    private const string F15 = "https://github.com/Cola-Kerman/F-15EX-SMTD/releases/download/1.0.25/F15EX.MTD_v1.0.25.7z";
    private static string ModPw(string id, string github, string password) => "{\"id\":\"" + id + "\",\"github\":\"" + github + "\",\"password\":\"" + password + "\"}";

    private static string SourceRoot([CallerFilePath] string file = "") => Path.GetDirectoryName(Path.GetDirectoryName(file))!;
    internal static void Run(Action<bool, string> check)
    {
        // Shipped example parses, ignores _help, and needs no edits to be valid.
        var notes = new List<string>();
        var example = HostModLinks.Parse(File.ReadAllBytes(Path.Combine(SourceRoot(), "metadata", "server", "DOORMAN-host-mod-links.example.json")), notes);
        check(example != null && example.Links.Length == 2 && example.PublishedCopy.Length == 0 && notes.Count == 0,
            "shipped host-link example is valid and its help text is ignored");

        // Field mapping from the client's existing GitHub link parser.
        notes.Clear();
        var set = HostModLinks.Parse(B(Json(Mod("aryx_cargoplane1", Chimera) + "," + Mod("kyleisred.nuclearoption.solarsu30", Su30))), notes)!;
        var chimera = set.Links.Single(l => l.Id == "aryx_cargoplane1");
        check(chimera.Repository == "Aryx3D/Aryx-MC260-Chimera" && chimera.Tag == "1.2.4" && chimera.Asset == "Aryx_MC260_Chimera_1.2.4.dll",
            "a release download link pins repository, tag and asset");
        var su30 = set.Links.Single(l => l.Id == "kyleisred.nuclearoption.solarsu30");
        check(su30.Tag == "v1.0.1" && su30.Asset == "" && notes.Count == 0, "a release page link pins only the tag");
        // The server-side parser must accept and split links exactly like the
        // client's install-link parser that will eventually consume them.
        foreach (var url in new[] { Chimera, Su30, "https://github.com/Owner/Repo", "https://github.com/Owner/Repo.git", "https://github.com/Owner/Repo/",
            "https://github.com/Owner/Repo/releases", "https://github.com/Owner/Repo/releases/latest", "https://GitHub.com/Owner/Repo/releases/tag/v1.0.0-rc.2+b",
            "https://github.com/Owner/Repo/releases/download/1.0/My%20Mod.zip", "https://github.com/Owner/Repo/releases/download/1.0/a%3Ab.dll",
            "https://github.com/Owner/Repo/releases/tag/bad%20tag", "https://github.com/Owner/Repo/releases/tag/", "https://github.com/Owner/Repo/tree/main",
            "https://github.com/Owner", "https://github.com/-bad/Repo", "https://github.com/Owner/..", "http://github.com/Owner/Repo",
            "https://github.com:444/Owner/Repo", "https://u@github.com/Owner/Repo", "https://github.com/Owner/Repo#readme", "https://github.com/Owner/Repo?x=1",
            "https://gitlab.com/Owner/Repo", "github.com/Owner/Repo", "", "  https://github.com/Owner/Repo  ",
            "https://github.com/Owner/Repo/releases/download/" + new string('1', 129) + "/a.dll" })
        {
            string client, server;
            try { var l = GitHubInstallLink.Parse(url); client = l.Repository + "|" + l.Tag + "|" + l.Asset; } catch (InvalidDataException ex) { client = "!" + ex.Message; }
            try { var l = HostModLinks.ParseGitHub(url); server = l.Repository + "|" + l.Tag + "|" + l.Asset; } catch (InvalidDataException ex) { server = "!" + ex.Message; }
            check(client == server, "host and client GitHub link parsers agree: " + url);
        }
        foreach (var repository in new[] { "Owner/Repo", "a/b", "-a/b", "a/.", "a/..", "a/b/c", new string('a', 40) + "/b", "a/" + new string('b', 101), "a_b/c", "", null })
            check(HostModLinks.ValidRepository(repository) == GitHubRepository.Valid(repository), "host and client repository rules agree: " + repository);
        check(set.Payload == "dml1\naryx_cargoplane1\tAryx3D/Aryx-MC260-Chimera\t1.2.4\tAryx_MC260_Chimera_1.2.4.dll\t\t\nkyleisred.nuclearoption.solarsu30\tOwner/SolarSu30\tv1.0.1\t\t\t\n",
            "canonical payload is sorted, tab-separated and versioned");

        // Digest depends only on the links: order, formatting, BOM and the
        // published-copy URL cannot change it.
        var reordered = HostModLinks.Parse(B("﻿{\n  \"mods\": [" + Mod("kyleisred.nuclearoption.solarsu30", Su30) + ",\n" + Mod("aryx_cargoplane1", Chimera) + "],\n \"schema\": 1, \"publishedCopy\": \"" + Repo + "\" }"), new List<string>())!;
        check(reordered.Digest == set.Digest && reordered.PublishedCopy == "Owner/Server-Links", "digest ignores order, formatting, BOM and the published-copy repository");
        check(HostModLinks.Parse(B(Json(Mod("aryx_cargoplane1", Chimera.Replace("1.2.4", "1.2.5")) + "," + Mod("kyleisred.nuclearoption.solarsu30", Su30))), new List<string>())!.Digest != set.Digest,
            "digest changes when a link changes");

        // Per-entry validation skips only the bad entry and says why.
        notes.Clear();
        var mixed = HostModLinks.Parse(B(Json(string.Join(",",
            Mod("good", Chimera),
            Mod("", Chimera),
            Mod("bad\\tid", Chimera),
            Mod("http", "http://github.com/Owner/Repo"),
            Mod("elsewhere", "https://gitlab.com/Owner/Repo"),
            Mod("query", "https://github.com/Owner/Repo?tab=readme"),
            Mod("issues", "https://github.com/Owner/Repo/issues/1"),
            Mod("dup", Su30), Mod("dup", Chimera),
            Mod("latest", "https://github.com/Owner/Repo/releases/latest"),
            "null"))), notes);
        check(mixed != null && mixed.Links.Select(l => l.Id).SequenceEqual(new[] { "good", "latest" }),
            "invalid, non-GitHub, query and duplicate links are skipped; valid ones survive");
        check(notes.Count(n => n.Contains("skipped")) == 8 && notes.Any(n => n.Contains("\"dup\" is listed more than once")) && notes.Any(n => n.Contains("(latest) names no release")),
            "every skipped or unpinned link is reported to the host");

        notes.Clear();
        check(HostModLinks.Parse(B("{\"mods\":[" + Mod("a", Chimera) + "]}"), notes) == null && notes.Single().Contains("schema"), "a missing schema is rejected");
        notes.Clear();
        check(HostModLinks.Parse(B("{\"schema\":1,\"mods\":[" + Mod("a", Chimera)), notes) == null && notes.Single().Contains("not valid JSON"), "malformed JSON is rejected with a reason");
        notes.Clear();
        check(HostModLinks.Parse(B("{\"schema\":1,\"mods\":{}}"), notes) == null && notes.Count == 1, "a wrongly typed mods field is rejected");
        notes.Clear();
        check(HostModLinks.Parse(B(Json("")), notes) == null && notes.Single().Contains("no usable mod links"), "an empty list advertises nothing");
        notes.Clear();
        check(HostModLinks.Parse(new byte[HostModLinks.MaxFileBytes + 1], notes) == null && notes.Count == 1, "oversized files are rejected");
        notes.Clear();
        var many = HostModLinks.Parse(B(Json(string.Join(",", Enumerable.Range(0, 130).Select(i => Mod("id" + i, Chimera))))), notes);
        check(many != null && many.Links.Length == HostModLinks.MaxLinks && notes.Any(n => n.Contains("first 128 of 130")), "link count is bounded and truncation is reported");

        // Published copy: a plain GitHub repository whose default branch holds
        // the file under its standard name; clients derive the raw address.
        check(HostModLinks.PublishedRepository(Repo) == "Owner/Server-Links" && HostModLinks.PublishedRepository(Repo + ".git") == "Owner/Server-Links"
            && HostModLinks.PublishedRepository("https://github.com/Owner/Server-Links/releases") == "Owner/Server-Links",
            "a GitHub repository link names the published copy");
        check(HostModLinks.PublishedCopyAddress("Owner/Server-Links") == "https://raw.githubusercontent.com/Owner/Server-Links/HEAD/DOORMAN-host-mod-links.json"
            && HostModLinks.PublishedCopyAddress("bad") == "", "clients fetch the default branch's standard file");
        string longest = "https://github.com/" + new string('o', 39) + "/" + new string('r', 29);
        check(HostModLinks.PublishedRepository(longest).Length == 69 && HostModLinks.PublishedRepository(longest + "r") == "",
            "a repository name must fit the 96-character pointer value");
        foreach (var bad in new[] { "https://raw.githubusercontent.com/O/R/main/DOORMAN-host-mod-links.json", "https://gist.githubusercontent.com/o/abc/raw/links.json",
            "https://github.com/O/R/blob/main/DOORMAN-host-mod-links.json", "https://github.com/O/R/releases/tag/v1", Chimera, "http://github.com/O/R",
            "https://github.com/O/R?x=1", "https://example.com/O/R", "O/R", "" })
            check(HostModLinks.PublishedRepository(bad) == "", "published copy rejected: " + bad);
        notes.Clear();
        var badPointer = HostModLinks.Parse(B(Json(Mod("a", Chimera), ",\"publishedCopy\":\"https://example.com/a.json\"")), notes);
        check(badPointer != null && badPointer.PublishedCopy == "" && notes.Single().Contains("publishedCopy"), "an invalid published copy is ignored, not fatal");

        // Inline frame round trip.
        var inline = HostModLinkProtocol.EncodeInline(set);
        check(inline[HostModLinkProtocol.Header].StartsWith("1:", StringComparison.Ordinal) && inline[HostModLinkProtocol.Header].EndsWith(":" + set.Digest, StringComparison.Ordinal),
            "inline header carries kind, count and payload digest");
        check(inline.Where(p => p.Key != HostModLinkProtocol.Header).All(p => p.Value.Length <= HostModLinkProtocol.ChunkSize && HostModLinkProtocol.IsKey(p.Key)),
            "inline chunks fit the client's 96-character rule cache");
        var decoded = HostModLinkProtocol.Decode(Reader(inline));
        check(decoded?.Inline != null && decoded.Inline.Digest == set.Digest && decoded.Inline.Payload == set.Payload && decoded.PublishedRepository == "",
            "inline host links decode to the identical canonical set");

        // Tampering, truncation and mixed generations are rejected.
        var tampered = new Dictionary<string, string>(inline);
        var chunk = tampered[HostModLinkProtocol.Key(0)].ToCharArray(); chunk[5] = chunk[5] == 'A' ? 'B' : 'A';
        tampered[HostModLinkProtocol.Key(0)] = new string(chunk);
        check(HostModLinkProtocol.Decode(Reader(tampered)) == null, "a modified inline chunk fails its digest");
        var missing = new Dictionary<string, string>(inline); missing.Remove(HostModLinkProtocol.Key(0));
        check(HostModLinkProtocol.Decode(Reader(missing)) == null, "a missing chunk is rejected");
        int reads = 0;
        string Flipping(string key) { if (key == HostModLinkProtocol.Header && reads++ > 0) return "1:1:" + new string('0', 64); return inline.TryGetValue(key, out var v) ? v : ""; }
        check(HostModLinkProtocol.Decode(Flipping) == null, "a header that changes during the read is rejected");
        foreach (var header in new[] { "", "2:1:" + set.Digest, "u:1:" + set.Digest, "1:0:" + set.Digest, "1:01:" + set.Digest, "1:33:" + set.Digest, "1:1:" + set.Digest.ToUpperInvariant(), "1:1" })
        {
            var frame = new Dictionary<string, string>(inline) { [HostModLinkProtocol.Header] = header };
            check(HostModLinkProtocol.Decode(Reader(frame)) == null, "malformed header rejected: " + header);
        }
        check(HostModLinkProtocol.Decode(Reader(new Dictionary<string, string>())) == null, "servers without host links advertise nothing");

        // Strict canonical payload reader.
        check(HostModLinks.FromPayload(set.Payload)?.Digest == set.Digest, "canonical payload re-reads exactly");
        check(HostModLinks.FromPayload("dml1\nb\tO/R\t1.0\t\t\t\na\tO/R\t1.0\t\t\t\n") == null, "unsorted payload is rejected");
        check(HostModLinks.FromPayload("dml1\na\tO/R\t1.0\t\t\t\na\tO/R\t1.0\t\t\t\n") == null, "duplicate payload IDs are rejected");
        check(HostModLinks.FromPayload("dml1\na\tO/R\t\tasset.dll\t\t\n") == null, "an asset without a tag is rejected");
        check(HostModLinks.FromPayload("dml2\na\tO/R\t1.0\t\t\t\n") == null && HostModLinks.FromPayload("dml1\n") == null && HostModLinks.FromPayload("dml1\na\tO/R\t1.0\t\t\t") == null
            && HostModLinks.FromPayload("dml1\na\tO/R\t1.0\t\t\n") == null,
            "unknown versions, empty lists and unterminated payloads are rejected");
        check(HostModLinks.FromPayload("dml1\na\tnot-a-repo\t1.0\t\t\t\n") == null && HostModLinks.FromPayload("dml1\na\tO/R\t1 0\t\t\t\n") == null,
            "invalid repositories and tags are rejected");

        // Archive passwords: bound to one pinned .7z/.zip download, carried in
        // the canonical payload (so covered by the digest) and round-tripped.
        notes.Clear();
        var locked = HostModLinks.Parse(B(Json(ModPw("local.f15ex.mtd", F15, "pass word!") + "," + Mod("aryx_cargoplane1", Chimera))), notes)!;
        var f15 = locked.Links.Single(l => l.Id == "local.f15ex.mtd");
        check(notes.Count == 0 && f15.Asset == "F15EX.MTD_v1.0.25.7z" && f15.Password == "pass word!" && locked.Links.Single(l => l.Id == "aryx_cargoplane1").Password == "",
            "a release archive link carries its password; other links have none");
        check(locked.Payload.Contains("\tF15EX.MTD_v1.0.25.7z\tpass word!\t\n") && locked.Digest != HostModLinks.Parse(B(Json(ModPw("local.f15ex.mtd", F15, "other") + "," + Mod("aryx_cargoplane1", Chimera))), new List<string>())!.Digest,
            "the password is part of the canonical payload and its digest");
        var lockedRead = HostModLinkProtocol.Decode(Reader(HostModLinkProtocol.EncodeInline(locked)));
        check(lockedRead?.Inline?.Links.Single(l => l.Id == "local.f15ex.mtd").Password == "pass word!", "the password survives the inline frame");
        check(HostModLinks.FromPublishedCopy(B(Json(ModPw("local.f15ex.mtd", F15, "pass word!") + "," + Mod("aryx_cargoplane1", Chimera))), locked.Digest.Substring(0, 24))?.Links.Single(l => l.Id == "local.f15ex.mtd").Password == "pass word!"
            && HostModLinks.FromPublishedCopy(B(Json(ModPw("local.f15ex.mtd", F15, "changed") + "," + Mod("aryx_cargoplane1", Chimera))), locked.Digest.Substring(0, 24)) == null,
            "a published copy with a different password is rejected");
        notes.Clear();
        var refused = HostModLinks.Parse(B(Json(string.Join(",",
            ModPw("dll", Chimera, "x"), ModPw("page", Su30, "x"), ModPw("repo", "https://github.com/Owner/Repo", "x"),
            ModPw("long", F15, new string('p', 129)), ModPw("ctrl", F15, "a\\tb"), ModPw("ok", F15, new string('p', 128))))), notes)!;
        check(refused.Links.Select(l => l.Id).SequenceEqual(new[] { "ok" }) && notes.Count(n => n.Contains("skipped")) == 5,
            "passwords need a pinned .7z/.zip download, at most 128 characters and no control characters");
        check(HostModLinks.FromPayload("dml1\na\tO/R\t1.0\ta.dll\tpw\t\n") == null && HostModLinks.FromPayload("dml1\na\tO/R\t1.0\ta.7z\tpw\t\n") != null
            && HostModLinks.FromPayload("dml1\na\tO/R\t1.0\ta.dll\t\t" + new string('a', 64) + "\n") != null && HostModLinks.FromPayload("dml1\na\tO/R\t1.0\ta.dll\t\t" + new string('A', 64) + "\n") == null,
            "the strict payload reader applies the same password rules");

        // Pointer frame and published copy verification.
        var pointed = HostModLinks.Parse(B(Json(Mod("aryx_cargoplane1", Chimera) + "," + Mod("kyleisred.nuclearoption.solarsu30", Su30), ",\"publishedCopy\":\"" + Repo + "\"")), new List<string>())!;
        var pointer = HostModLinkProtocol.EncodePointer(pointed)!;
        check(HostModLinkProtocol.EncodePointer(set) == null, "no pointer without a published copy");
        check(pointer.Count == 1 && pointer[HostModLinkProtocol.Header] == "g:Owner/Server-Links:" + set.Digest.Substring(0, 24),
            "the pointer is one value: repository and 96-bit digest prefix");
        var pointerRead = HostModLinkProtocol.Decode(Reader(pointer));
        check(pointerRead != null && pointerRead.Inline == null && pointerRead.PublishedRepository == "Owner/Server-Links" && pointerRead.Digest == set.Digest.Substring(0, 24)
            && pointerRead.PublishedCopyAddress == HostModLinks.PublishedCopyAddress("Owner/Server-Links"),
            "pointer frame decodes to the repository and digest prefix");
        foreach (var header in new[] { "g:Owner/Server-Links:" + set.Digest, "g:Owner/Server-Links:" + set.Digest.Substring(0, 23), "g:Owner/Server-Links:" + set.Digest.Substring(0, 24).ToUpperInvariant(),
            "g:-bad/Repo:" + set.Digest.Substring(0, 24), "g:Owner/Server-Links/x:" + set.Digest.Substring(0, 24), "g:Owner:" + set.Digest.Substring(0, 24),
            "g:" + new string('o', 39) + "/" + new string('r', 31) + ":" + set.Digest.Substring(0, 24), "g:Owner/Server-Links" })
            check(HostModLinkProtocol.Decode(Reader(new Dictionary<string, string> { [HostModLinkProtocol.Header] = header })) == null, "malformed pointer rejected: " + header);
        string uploaded = "{ \"schema\": 1, \"mods\": [" + Mod("kyleisred.nuclearoption.solarsu30", Su30) + ", " + Mod("aryx_cargoplane1", Chimera) + "], \"publishedCopy\": \"\" }";
        check(HostModLinks.FromPublishedCopy(B(uploaded), pointerRead!.Digest)?.Digest == set.Digest, "the host's file uploaded unchanged or reformatted verifies against the pointer");
        check(HostModLinks.FromPublishedCopy(B(uploaded), set.Digest)?.Digest == set.Digest, "a full digest also verifies a published copy");
        check(HostModLinks.FromPublishedCopy(B(uploaded.Replace("v1.0.1", "v1.0.2")), pointerRead.Digest) == null, "a stale or altered published copy is rejected");
        check(HostModLinks.FromPublishedCopy(B("not json"), pointerRead.Digest) == null && HostModLinks.FromPublishedCopy(B(uploaded), "x") == null
            && HostModLinks.FromPublishedCopy(B(uploaded), set.Digest.Substring(0, 12)) == null,
            "unreadable copies and malformed or too-short digests are rejected");

        // Rule-budget priority: fingerprints, then content sources, then links
        // (inline, else pointer), then legacy details.
        var inlineAd = new Advertisement(inline, HostModLinkProtocol.Header);
        var pointerAd = new Advertisement(pointer, HostModLinkProtocol.Header);
        var fingerprints = new Advertisement(new Dictionary<string, string> { ["gfp"] = "3:1:" + new string('a', 64), ["gfp00"] = new string('f', 96) }, GameplayFingerprintProtocol.Header);
        var legacy = new Advertisement(new Dictionary<string, string> { ["kjc"] = "1:3", ["kjc00"] = new string('k', 96), ["kjc01"] = new string('k', 96), ["kjc02"] = new string('k', 92) });
        var compactFp = new Advertisement(new Dictionary<string, string> { ["gfp"] = "3:1:" + new string('c', 64), ["gfp00"] = new string('c', 30) }, GameplayFingerprintProtocol.Header);
        var sourcesAd = new Advertisement(ContentSourceProtocol.Encode(Inventory(13))!, ContentSourceProtocol.Header);
        GameplayPublicationBudget Pick(Dictionary<string, string> g, Advertisement? details, int reserved, Advertisement? compactFrame = null) =>
            GameplayPublicationBudget.Select(g, details, fingerprints, null, 0, 0, compactFrame, reserved);
        Dictionary<string, string> Game(int bytes) => new Dictionary<string, string> { ["mi"] = new string('m', bytes - 2) };
        // Game rules sized so that fingerprints + legacy leave exactly `spare` bytes before any link keys.
        int baseline = Pick(Game(2), legacy, 0).Bytes - 2;
        Dictionary<string, string> Spare(int spare) => Game(GameplayPublicationBudget.Limit - baseline - spare);
        // Mirrors ServerPlugin.AdvertiseDedicated for first publication (no stale slots).
        GameplayPublicationBudget Plan(Dictionary<string, string> g, Advertisement? details, Advertisement? compactFrame, Advertisement? withSources, Advertisement? withInline, Advertisement? withPointer,
            out Advertisement? chosenSources, out Advertisement? chosenLinks, Advertisement? full = null)
        {
            var input = new LinkBudgetInput().Set(g, details, full ?? fingerprints, null, compactFrame);
            return HostModLinkBudget.Plan(input, withSources != null ? 3 : 0, 0, withSources, withInline != null || withPointer != null ? 3 : 0, 0, withInline, withPointer,
                out chosenSources, out chosenLinks, out _, out _);
        }
        var p1 = Plan(Spare(inlineAd.Bytes), legacy, compactFp, null, inlineAd, pointerAd, out _, out var l1);
        check(l1 == inlineAd && p1.Legacy == legacy && p1.Fingerprints == fingerprints && p1.Bytes <= GameplayPublicationBudget.Limit, "inline links use spare bytes first");
        var p2 = Plan(Spare(inlineAd.Bytes - 1), legacy, null, null, inlineAd, pointerAd, out _, out var l2);
        check(l2 == pointerAd && p2.Legacy == legacy, "without room for the inline list, the pointer uses spare bytes");
        var p3 = Plan(Spare(35), legacy, compactFp, null, inlineAd, pointerAd, out _, out var l3);
        check(l3 == inlineAd && p3.Legacy == null && p3.Fingerprints == fingerprints && p3.Bytes <= GameplayPublicationBudget.Limit,
            "with today's 35 spare bytes a short inline list displaces legacy details, never fingerprints");
        var p4 = Plan(Spare(35), legacy, compactFp, null, null, pointerAd, out _, out var l4);
        check(l4 == pointerAd && p4.Legacy == null, "the pointer can displace legacy details too");
        var p5 = Plan(Spare(35), legacy, compactFp, sourcesAd, inlineAd, pointerAd, out var s5, out var l5);
        check(s5 == sourcesAd && l5 == pointerAd && p5.Legacy == null && p5.Fingerprints == fingerprints && p5.Bytes <= GameplayPublicationBudget.Limit,
            "content sources keep priority; with 340 bytes freed the 241-byte list falls back to the pointer");
        var p6 = Plan(Spare(sourcesAd.Bytes), legacy, compactFp, sourcesAd, inlineAd, pointerAd, out var s6, out var l6);
        check(s6 == sourcesAd && l6 != null && p6.Legacy == null && p6.Bytes <= GameplayPublicationBudget.Limit, "content sources take spare bytes before links");
        var p7 = Plan(Spare(sourcesAd.Bytes + inlineAd.Bytes), legacy, compactFp, sourcesAd, inlineAd, pointerAd, out var s7, out var l7);
        check(s7 == sourcesAd && l7 == inlineAd && p7.Legacy == legacy, "nothing is displaced when both fit the spare bytes");
        // Incomplete inventory (no compact frame): legacy details are then the
        // only gameplay information and are never traded for mod sources.
        var incomplete = Spare(-159); // legacy details alone leave 10 spare bytes
        var p8 = Plan(incomplete, legacy, null, sourcesAd, inlineAd, pointerAd, out var s8, out var l8);
        check(p8.Legacy == legacy && p8.Fingerprints == null && s8 == null && l8 == null, "without usable fingerprints, legacy details outrank mod sources");
        // A legacy frame too small to make room: the full fingerprint frame
        // is never downgraded to compact for mod sources.
        var tinyLegacy = new Advertisement(new Dictionary<string, string> { ["kjc"] = "1:1", ["kjc00"] = "kk" });
        var tight = Game(GameplayPublicationBudget.Limit - (Pick(Game(2), tinyLegacy, 3, compactFp).Bytes - 2)); // full at the limit with the link header reserved
        var p9 = Plan(tight, tinyLegacy, compactFp, null, null, pointerAd, out _, out var l9);
        check(l9 == null && p9.Fingerprints == fingerprints && p9.Legacy == tinyLegacy, "mod sources never downgrade full fingerprints to compact");
        // Legacy details kept only beside a compact frame: yielding them may
        // restore the full frame, never lose the compact one.
        var squeezed = Spare(-40);
        var p10 = Plan(squeezed, legacy, compactFp, null, null, pointerAd, out _, out var l10);
        check(l10 == pointerAd && p10.Legacy == null && p10.Fingerprints == fingerprints, "yielding legacy details for mod sources keeps or improves verification");
        check(HostModLinkProtocol.EmptyBytes(4) == 3 + 4 * 5, "an emptied link frame is costed as its header plus stale chunk keys");
        var game = new Dictionary<string, string> { ["mi"] = new string('m', 1000) };
        int floor = HostModLinkProtocol.EmptyBytes(4);
        var free = GameplayPublicationBudget.Select(game, null, fingerprints, null, 0, 0);
        var reserved = GameplayPublicationBudget.Select(game, null, fingerprints, null, 0, 0, null, floor);
        check(free.Fingerprints == fingerprints && reserved.Fingerprints == fingerprints && reserved.Bytes == free.Bytes + floor,
            "fingerprint budget reserves the bytes held by existing link keys");
        var overfull = GameplayPublicationBudget.Select(game, null, fingerprints, null, 0, 0, null, GameplayPublicationBudget.Limit - free.Bytes + 1);
        check(overfull.Fingerprints != fingerprints, "fingerprints are never published over the limit because of link keys");

        // Host log help: linked IDs that the server does not load.
        var snapshot = new GameplayFingerprintSnapshot { Ready = true, Complete = true,
            Records = new[] { new GameplayFileRecord { Kind = "content", Id = "aryx_cargoplane1", Version = "1.2.4", Hash = new string('a', 64) } } };
        check(HostModLinks.Unmatched(set, snapshot, new string[0]).SequenceEqual(new[] { "kyleisred.nuclearoption.solarsu30" })
            && HostModLinks.Unmatched(set, snapshot, new[] { "kyleisred.nuclearoption.solarsu30" }).Length == 0,
            "links are checked against loaded content IDs and plugin GUIDs");

        check(HostModLinkProtocol.IsKey("dml") && HostModLinkProtocol.IsKey("dml00") && HostModLinkProtocol.IsKey("dml31")
            && !HostModLinkProtocol.IsKey("dml32") && !HostModLinkProtocol.IsKey("dml1") && !HostModLinkProtocol.IsKey("dmlu") && !HostModLinkProtocol.IsKey("gfp00"),
            "host-link keys are exactly dml and dml00-dml31");

        ContentSources(check);
        ModSources(check, set);
        PublishedFetch(check, set);

        // Transport sizes for the record (inline grows with entries; the pointer does not).
        foreach (int count in new[] { 1, 3, 6, 13, 128 })
        {
            var sample = HostModLinks.Parse(B(Json(string.Join(",", Enumerable.Range(0, count).Select(i =>
                Mod("aryx_content_" + i, "https://github.com/Aryx3D/Aryx-Mod-" + i + "/releases/download/1." + i + ".0/Aryx_Mod_" + i + "_1." + i + ".0.dll"))),
                ",\"publishedCopy\":\"" + Repo + "\"")), new List<string>())!;
            Dictionary<string, string>? inlineFrame = null;
            try { inlineFrame = HostModLinkProtocol.EncodeInline(sample); } catch (InvalidDataException) { }
            Console.WriteLine("Host mod links: " + count + " link(s) -> inline " + (inlineFrame == null ? "too large" : new Advertisement(inlineFrame, HostModLinkProtocol.Header).Bytes + " bytes")
                + ", pointer " + new Advertisement(HostModLinkProtocol.EncodePointer(sample)!, HostModLinkProtocol.Header).Bytes + " bytes.");
        }
        foreach (int count in new[] { 1, 13, 40 })
            Console.WriteLine("Content sources: " + count + " content file(s) -> " + new Advertisement(ContentSourceProtocol.Encode(Inventory(count))!, ContentSourceProtocol.Header).Bytes + " bytes.");
        var f15Only = HostModLinks.Parse(B(Json(ModPw("local.f15ex.mtd", F15, "0123456789abcdef"))), new List<string>())!;
        var f15Hashed = new HostModLinkSet(new[] { new HostModLink { Id = "local.f15ex.mtd", Repository = "Cola-Kerman/F-15EX-SMTD", Tag = "1.0.25", Asset = "F15EX.MTD_v1.0.25.7z", Password = "0123456789abcdef", Sha256 = new string('4', 64) } }, "");
        Console.WriteLine("Host mod links: F-15EX with password -> inline " + new Advertisement(HostModLinkProtocol.EncodeInline(f15Only), HostModLinkProtocol.Header).Bytes
            + " bytes; with its DLL hash " + new Advertisement(HostModLinkProtocol.EncodeInline(f15Hashed), HostModLinkProtocol.Header).Bytes + " bytes.");
    }

    private sealed class CopyHandler : System.Net.Http.HttpMessageHandler
    {
        internal byte[] Body = Array.Empty<byte>();
        internal System.Net.HttpStatusCode Status = System.Net.HttpStatusCode.OK;
        internal readonly List<string> Urls = new List<string>();
        protected override System.Threading.Tasks.Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, System.Threading.CancellationToken token)
        {
            Urls.Add(request.RequestUri!.AbsoluteUri);
            return System.Threading.Tasks.Task.FromResult(new System.Net.Http.HttpResponseMessage(Status) { Content = new System.Net.Http.ByteArrayContent(Body) });
        }
    }
    // The client fetches the pointer's published copy and keeps it only if its
    // links match the advertised digest.
    private static void PublishedFetch(Action<bool, string> check, HostModLinkSet set)
    {
        string root = Path.Combine(Path.GetTempPath(), "doorman-fetch-" + Guid.NewGuid().ToString("N"));
        try
        {
            var published = new HostModLinkSet(set.Links, "Owner/Server-Links");
            var pointer = HostModLinkProtocol.Decode(Reader(HostModLinkProtocol.EncodePointer(published)!))!;
            var handler = new CopyHandler { Body = B(HostModLinks.PublishedJson(published)) };
            var service = new ModUpdateService(Path.Combine(root, "plugins"), Path.Combine(root, "cache"), handler);
            var fetched = service.FetchHostLinksAsync(pointer, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
            check(fetched?.Payload == set.Payload && handler.Urls.Single() == "https://raw.githubusercontent.com/Owner/Server-Links/HEAD/DOORMAN-host-mod-links.json",
                "the client fetches the pointer's published copy from the repository's default branch");
            handler.Body = B(HostModLinks.PublishedJson(new HostModLinkSet(set.Links.Take(1).ToArray(), "Owner/Server-Links")));
            check(service.FetchHostLinksAsync(pointer, System.Threading.CancellationToken.None).GetAwaiter().GetResult() == null, "a published copy that differs from the server is ignored");
            handler.Body = new byte[HostModLinks.MaxFileBytes + 1];
            check(service.FetchHostLinksAsync(pointer, System.Threading.CancellationToken.None).GetAwaiter().GetResult() == null, "an oversized published copy is ignored");
            handler.Body = B(HostModLinks.PublishedJson(published)); handler.Status = System.Net.HttpStatusCode.NotFound;
            check(service.FetchHostLinksAsync(pointer, System.Threading.CancellationToken.None).GetAwaiter().GetResult() == null, "a missing published copy is ignored");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    // A complete server inventory with `count` content files and random hashes.
    private static GameplayFingerprintSnapshot Inventory(int count, int seed = 7)
    {
        var random = new Random(seed);
        string Hash() { var bytes = new byte[32]; random.NextBytes(bytes); return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant(); }
        return new GameplayFingerprintSnapshot { Ready = true, Complete = true, LoaderVersion = "2.1.2",
            Records = Enumerable.Range(0, count).Select(i => new GameplayFileRecord { Kind = "content", Id = "content_" + (char)('a' + i % 26) + i, Version = "1." + i, Hash = Hash() }).ToArray() };
    }

    private static void ContentSources(Action<bool, string> check)
    {
        var server = Inventory(13);
        var frame = ContentSourceProtocol.Encode(server)!;
        var content = server.Records.OrderBy(r => r.Id, StringComparer.Ordinal).ToArray();
        string binding = GameplayFingerprintPolicy.ContentHash(server.Records);
        check(frame.Count == 2 && frame["dmh"] == "1:1:" + binding.Substring(0, 24) && frame["dmh00"].Length == 72, "13 content hash prefixes fit one 72-character chunk bound to the content set");
        var compact = GameplayFingerprintPolicy.CompactContent(server);
        var fromCompact = ContentSourceProtocol.Decode(Reader(frame), compact);
        var fromFull = ContentSourceProtocol.Decode(Reader(frame), server);
        check(fromCompact != null && fromCompact.Count == 13 && content.All(r => fromCompact[r.Id] == r.Hash.Substring(0, 8)),
            "a client with the compact fingerprint frame recovers each content file's hash prefix");
        check(fromFull != null && fromFull.OrderBy(p => p.Key, StringComparer.Ordinal).SequenceEqual(fromCompact!.OrderBy(p => p.Key, StringComparer.Ordinal)), "the full fingerprint frame yields the same prefixes");
        var other = Inventory(13, 8);
        check(ContentSourceProtocol.Decode(Reader(frame), GameplayFingerprintPolicy.CompactContent(other)) == null, "prefixes for a different content set are rejected");
        var fewer = new GameplayFingerprintSnapshot { Ready = true, Complete = true, LoaderVersion = "2.1.2", Records = server.Records.Take(12).ToArray() };
        check(ContentSourceProtocol.Decode(Reader(frame), fewer) == null, "a prefix count that differs from the content list is rejected");
        var tampered = new Dictionary<string, string>(frame) { ["dmh00"] = frame["dmh00"].Substring(0, 70) + "=" };
        check(ContentSourceProtocol.Decode(Reader(tampered), compact) == null, "malformed prefix chunks are rejected");
        foreach (var header in new[] { "", "2:1:" + binding.Substring(0, 24), "1:0:" + binding.Substring(0, 24), "1:01:" + binding.Substring(0, 24), "1:17:" + binding.Substring(0, 24),
            "1:1:" + binding.Substring(0, 23), "1:1:" + binding.Substring(0, 24).ToUpperInvariant(), "1:1" })
            check(ContentSourceProtocol.Decode(Reader(new Dictionary<string, string>(frame) { ["dmh"] = header }), compact) == null, "malformed content source header rejected: " + header);
        int reads = 0;
        string Flipping(string key) { if (key == "dmh" && reads++ > 0) return "1:1:" + new string('0', 24); return frame.TryGetValue(key, out var v) ? v : ""; }
        check(ContentSourceProtocol.Decode(Flipping, compact) == null, "a content source header that changes during the read is rejected");
        check(ContentSourceProtocol.Encode(compact) == null && ContentSourceProtocol.Encode(new GameplayFingerprintSnapshot { Ready = true, Complete = true }) == null
            && ContentSourceProtocol.Encode(GameplayFingerprintSnapshot.Unavailable("x")) == null, "only a complete server inventory with content publishes prefixes");
        var many = ContentSourceProtocol.Encode(Inventory(GameplayFingerprintPolicy.MaxRecords));
        check(many == null || many.Count - 1 <= ContentSourceProtocol.MaxChunks, "the largest inventory stays within the content source chunk limit");
        check(ContentSourceProtocol.IsKey("dmh") && ContentSourceProtocol.IsKey("dmh15") && !ContentSourceProtocol.IsKey("dmh16") && !ContentSourceProtocol.IsKey("dml00"), "content source keys are exactly dmh and dmh00-dmh15");
    }

    private static void ModSources(Action<bool, string> check, HostModLinkSet sampleSet)
    {
        byte[] Doorman(string json) => B(json);
        // doorman.json: update.repository, else the first GitHub link.
        var update = HostModSources.ParseDoorman(Doorman("{\"bundle\":\"aryx_cargoplane1\",\"update\":{\"repository\":\"Aryx3D/Aryx-MC260-Chimera\"},\"links\":[{\"label\":\"x\",\"url\":\"https://github.com/Other/Repo\"}]}"), "", "a.doorman.json");
        check(update != null && update.Bundle == "aryx_cargoplane1" && update.Link.Repository == "Aryx3D/Aryx-MC260-Chimera" && update.Link.Tag == "", "doorman.json update.repository is the preferred source");
        var linked = HostModSources.ParseDoorman(Doorman("{\"plugin\":\"dani.ThunderboltE\",\"links\":[{\"label\":\"Discord\",\"url\":\"https://discord.gg/x\"},{\"label\":\"GitHub\",\"url\":\"https://github.com/kingwixly/dani-A10E/releases/tag/1.0.0\"}]}"), "", "b");
        check(linked != null && linked.Plugin == "dani.ThunderboltE" && linked.Link.Repository == "kingwixly/dani-A10E" && linked.Link.Tag == "1.0.0", "otherwise the first GitHub link is used");
        var implied = HostModSources.ParseDoorman(Doorman("{\"name\":\"Embedded\",\"links\":[{\"label\":\"GitHub\",\"url\":\"https://github.com/O/R\"}]}"), "owner.plugin", "embedded");
        check(implied != null && implied.Plugin == "owner.plugin", "an embedded doorman.json without ids belongs to its DLL's plugin");
        check(HostModSources.ParseDoorman(Doorman("{\"bundle\":\"x\",\"links\":[{\"label\":\"Site\",\"url\":\"https://example.com\"}]}"), "", "c") == null
            && HostModSources.ParseDoorman(Doorman("{\"links\":[{\"url\":\"https://github.com/O/R\"}]}"), "", "d") == null
            && HostModSources.ParseDoorman(Doorman("not json"), "p", "e") == null && HostModSources.ParseDoorman(new byte[HostModSources.MaxDoormanBytes + 1], "p", "f") == null,
            "doorman.json without a GitHub source or an identity is ignored");

        // Merge: the host's file wins; doorman.json covers content by bundle
        // ID or by its wrapper DLL's hash; plugin links get the DLL hash.
        string chimeraDll = new string('c', 64), a10eDll = new string('a', 64), f15Dll = new string('f', 64);
        var snapshot = new GameplayFingerprintSnapshot { Ready = true, Complete = true, LoaderVersion = "2.1.2", Records = new[] {
            new GameplayFileRecord { Kind = "content", Id = "a10e", Version = "1.0.0", Hash = a10eDll },
            new GameplayFileRecord { Kind = "content", Id = "aryx_cargoplane1", Version = "1.2.4", Hash = chimeraDll },
            new GameplayFileRecord { Kind = "content", Id = "pb22trident", Version = "1.2.2", Hash = new string('b', 64) } } };
        var notes = new List<string>();
        var host = HostModLinks.Parse(B(Json(ModPw("local.f15ex.mtd", F15, "pw") + "," + Mod("aryx_cargoplane1", Chimera), ",\"publishedCopy\":\"" + Repo + "\"")), notes)!;
        var doorman = new[] {
            HostModSources.ParseDoorman(Doorman("{\"bundle\":\"aryx_cargoplane1\",\"update\":{\"repository\":\"Someone/Else\"}}"), "", "1")!,
            HostModSources.ParseDoorman(Doorman("{\"plugin\":\"dani.ThunderboltE\",\"update\":{\"repository\":\"kingwixly/dani-A10E\"}}"), "", "2")!,
            HostModSources.ParseDoorman(Doorman("{\"plugin\":\"unloaded.plugin\",\"update\":{\"repository\":\"O/Unloaded\"}}"), "", "3")! };
        var hashes = new Dictionary<string, string> { ["dani.ThunderboltE"] = a10eDll, ["local.f15ex.mtd"] = f15Dll, ["aryx_cargoplane1"] = chimeraDll };
        var merged = HostModSources.Build(host, doorman, hashes, snapshot, notes, out int fromHost, out int fromDoorman)!;
        check(fromHost == 2 && fromDoorman == 1 && merged.Links.Select(l => l.Id).SequenceEqual(new[] { "a10e", "aryx_cargoplane1", "local.f15ex.mtd" }),
            "host links and a wrapper plugin's doorman.json are merged; unloaded plugins add nothing");
        check(merged.Links.Single(l => l.Id == "aryx_cargoplane1").Repository == "Aryx3D/Aryx-MC260-Chimera", "the host's link wins over a mod's doorman.json");
        check(merged.Links.Single(l => l.Id == "a10e").Repository == "kingwixly/dani-A10E" && merged.Links.Single(l => l.Id == "a10e").Sha256 == "",
            "content inside a wrapper DLL is matched by the DLL's fingerprint hash");
        check(merged.Links.Single(l => l.Id == "local.f15ex.mtd").Sha256 == f15Dll && merged.Links.Single(l => l.Id == "aryx_cargoplane1").Sha256 == ""
            && merged.Links.Single(l => l.Id == "local.f15ex.mtd").Password == "pw",
            "a host-linked plugin carries its loaded DLL hash; content relies on the fingerprints");
        check(merged.PublishedCopy == "Owner/Server-Links" && HostModSources.Uncovered(merged, snapshot).SequenceEqual(new[] { "pb22trident 1.2.2" }),
            "the published repository is kept and uncovered content is listed for the host");
        notes.Clear();
        var conflicting = HostModSources.Build(null, new[] {
            HostModSources.ParseDoorman(Doorman("{\"bundle\":\"pb22trident\",\"update\":{\"repository\":\"A/One\"}}"), "", "x")!,
            HostModSources.ParseDoorman(Doorman("{\"bundle\":\"pb22trident\",\"update\":{\"repository\":\"B/Two\"}}"), "", "y")! }, hashes, snapshot, notes, out _, out _);
        check(conflicting == null && notes.Single().Contains("conflicting"), "conflicting doorman.json sources are reported, not guessed");
        check(HostModSources.Build(null, Array.Empty<DoormanSource>(), hashes, snapshot, new List<string>(), out _, out _) == null, "nothing to advertise without links");

        // The generated published copy parses back to the identical payload.
        var awkward = new HostModLinkSet(new[] {
            new HostModLink { Id = "a", Repository = "O/R", Tag = "v1.0+b", Asset = "My Mod \"x\".7z", Password = "p\\w \"q\"", Sha256 = new string('e', 64) },
            new HostModLink { Id = "b", Repository = "O/S", Tag = "2.0" }, new HostModLink { Id = "c", Repository = "O/T" } }, "Owner/Server-Links");
        foreach (var candidate in new[] { merged, awkward, sampleSet })
        {
            var round = HostModLinks.Parse(B(HostModLinks.PublishedJson(candidate)), new List<string>());
            check(round != null && round.Payload == candidate.Payload && round.PublishedCopy == candidate.PublishedCopy && HostModLinks.FromPublishedCopy(B(HostModLinks.PublishedJson(candidate)), candidate.Digest.Substring(0, 24)) != null,
                "the generated published copy reproduces the advertised links exactly (" + candidate.Links.Length + " links)");
        }
        string folder = Path.Combine(Path.GetTempPath(), "doorman-published-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var first = HostModSourceScanner.WritePublished(folder, merged);
            var second = HostModSourceScanner.WritePublished(folder, awkward);
            check(first != null && second == first && HostModLinks.Parse(File.ReadAllBytes(second!), new List<string>())?.Digest == awkward.Digest && !File.Exists(second + ".tmp"),
                "the server rewrites its published copy atomically");
        }
        finally { Directory.Delete(folder, true); }
        notes.Clear();
        check(HostModLinks.Parse(B(Json("{\"id\":\"a\",\"github\":\"" + Chimera + "\",\"sha256\":\"XYZ\"}")), notes) == null && notes.Any(n => n.Contains("sha256")),
            "an invalid sha256 in a host or published file is rejected");
    }

    private static Func<string, string> Reader(Dictionary<string, string> values) => key => values.TryGetValue(key, out var value) ? value : "";
}
