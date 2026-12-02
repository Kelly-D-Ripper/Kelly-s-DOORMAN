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
        check(set.Payload == "dml1\naryx_cargoplane1\tAryx3D/Aryx-MC260-Chimera\t1.2.4\tAryx_MC260_Chimera_1.2.4.dll\t\nkyleisred.nuclearoption.solarsu30\tOwner/SolarSu30\tv1.0.1\t\t\n",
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
        check(HostModLinks.FromPayload("dml1\nb\tO/R\t1.0\t\t\na\tO/R\t1.0\t\t\n") == null, "unsorted payload is rejected");
        check(HostModLinks.FromPayload("dml1\na\tO/R\t1.0\t\t\na\tO/R\t1.0\t\t\n") == null, "duplicate payload IDs are rejected");
        check(HostModLinks.FromPayload("dml1\na\tO/R\t\tasset.dll\t\n") == null, "an asset without a tag is rejected");
        check(HostModLinks.FromPayload("dml2\na\tO/R\t1.0\t\t\n") == null && HostModLinks.FromPayload("dml1\n") == null && HostModLinks.FromPayload("dml1\na\tO/R\t1.0\t\t") == null
            && HostModLinks.FromPayload("dml1\na\tO/R\t1.0\t\n") == null,
            "unknown versions, empty lists and unterminated payloads are rejected");
        check(HostModLinks.FromPayload("dml1\na\tnot-a-repo\t1.0\t\t\n") == null && HostModLinks.FromPayload("dml1\na\tO/R\t1 0\t\t\n") == null,
            "invalid repositories and tags are rejected");

        // Archive passwords: bound to one pinned .7z/.zip download, carried in
        // the canonical payload (so covered by the digest) and round-tripped.
        const string F15 = "https://github.com/Cola-Kerman/F-15EX-SMTD/releases/download/1.0.25/F15EX.MTD_v1.0.25.7z";
        string ModPw(string id, string github, string password) => "{\"id\":\"" + id + "\",\"github\":\"" + github + "\",\"password\":\"" + password + "\"}";
        notes.Clear();
        var locked = HostModLinks.Parse(B(Json(ModPw("local.f15ex.mtd", F15, "pass word!") + "," + Mod("aryx_cargoplane1", Chimera))), notes)!;
        var f15 = locked.Links.Single(l => l.Id == "local.f15ex.mtd");
        check(notes.Count == 0 && f15.Asset == "F15EX.MTD_v1.0.25.7z" && f15.Password == "pass word!" && locked.Links.Single(l => l.Id == "aryx_cargoplane1").Password == "",
            "a release archive link carries its password; other links have none");
        check(locked.Payload.Contains("\tF15EX.MTD_v1.0.25.7z\tpass word!\n") && locked.Digest != HostModLinks.Parse(B(Json(ModPw("local.f15ex.mtd", F15, "other") + "," + Mod("aryx_cargoplane1", Chimera))), new List<string>())!.Digest,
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
        check(HostModLinks.FromPayload("dml1\na\tO/R\t1.0\ta.dll\tpw\n") == null && HostModLinks.FromPayload("dml1\na\tO/R\t1.0\ta.7z\tpw\n") != null,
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

        // Rule-budget priority: fingerprints, then the pointer, then legacy
        // details, then the inline list.
        var inlineAd = new Advertisement(inline, HostModLinkProtocol.Header);
        var pointerAd = new Advertisement(pointer, HostModLinkProtocol.Header);
        var fingerprints = new Advertisement(new Dictionary<string, string> { ["gfp"] = "3:1:" + new string('a', 64), ["gfp00"] = new string('f', 96) }, GameplayFingerprintProtocol.Header);
        var legacy = new Advertisement(new Dictionary<string, string> { ["kjc"] = "1:3", ["kjc00"] = new string('k', 96), ["kjc01"] = new string('k', 96), ["kjc02"] = new string('k', 92) });
        var compactFp = new Advertisement(new Dictionary<string, string> { ["gfp"] = "3:1:" + new string('c', 64), ["gfp00"] = new string('c', 30) }, GameplayFingerprintProtocol.Header);
        GameplayPublicationBudget Pick(Dictionary<string, string> g, Advertisement? details, int reserved, Advertisement? compactFrame = null) =>
            GameplayPublicationBudget.Select(g, details, fingerprints, null, 0, 0, compactFrame, reserved);
        Dictionary<string, string> Game(int bytes) => new Dictionary<string, string> { ["mi"] = new string('m', bytes - 2) };
        // Game rules sized so that fingerprints + legacy leave exactly `spare` bytes (header floor 3).
        int baseline = Pick(Game(2), legacy, 3).Bytes - 2;
        Dictionary<string, string> Spare(int spare) => Game(GameplayPublicationBudget.Limit - baseline - spare);
        Advertisement? Choose(int spare, Advertisement? withInline, Advertisement? withPointer, out GameplayPublicationBudget chosen)
        {
            var g = Spare(spare);
            chosen = Pick(g, legacy, 3, compactFp);
            return Resolve(ref chosen, g, compactFp, withInline, withPointer);
        }
        // Mirrors ServerPlugin.AdvertiseDedicated.
        Advertisement? Resolve(ref GameplayPublicationBudget chosen, Dictionary<string, string> g, Advertisement? compactFrame, Advertisement? withInline, Advertisement? withPointer)
        {
            var selected = HostModLinkBudget.Choose(chosen, 3, 0, withInline, withPointer, compactFrame, out int displace);
            if (displace > 0)
            {
                var after = Pick(g, null, displace, compactFrame);
                if (HostModLinkBudget.Accepts(chosen, after, fingerprints, compactFrame)) chosen = after; else selected = null;
            }
            return selected;
        }
        check(Choose(inlineAd.Bytes - 3, inlineAd, pointerAd, out var b1) == inlineAd && b1.Legacy == legacy, "inline links are preferred when they fit the spare bytes");
        check(Choose(pointerAd.Bytes - 3, inlineAd, pointerAd, out var b2) == pointerAd && b2.Legacy == legacy, "the pointer uses spare bytes when the inline list does not fit");
        check(Choose(35, inlineAd, pointerAd, out var b3) == pointerAd && b3.Legacy == null && b3.Fingerprints == fingerprints && b3.Bytes <= GameplayPublicationBudget.Limit,
            "with today's 35 spare bytes the pointer displaces legacy details, never fingerprints");
        check(Choose(35, inlineAd, null, out var b4) == null && b4.Legacy == legacy, "the inline list never displaces legacy details");
        // Legacy details kept with only a compact frame: dropping them for the
        // pointer may restore the full frame, never lose the compact one.
        var squeezed = Spare(-40);
        var withCompact = Pick(squeezed, legacy, 3, compactFp);
        check(withCompact.Legacy == legacy && withCompact.Fingerprints == compactFp
            && Resolve(ref withCompact, squeezed, compactFp, inlineAd, pointerAd) == pointerAd
            && withCompact.Legacy == null && withCompact.Fingerprints == fingerprints, "the pointer replaces legacy details and verification gets no worse");
        // Incomplete inventory (no compact frame): legacy details are then the
        // only gameplay information and are never traded for the pointer.
        var incomplete = Spare(-159); // legacy details alone leave 10 spare bytes
        var legacyOnly = Pick(incomplete, legacy, 3);
        check(legacyOnly.Legacy == legacy && legacyOnly.Fingerprints == null
            && Resolve(ref legacyOnly, incomplete, null, inlineAd, pointerAd) == null && legacyOnly.Legacy == legacy,
            "without usable fingerprints, legacy details outrank the pointer");
        // A legacy frame too small to make room: the full fingerprint frame
        // is never downgraded to compact for the pointer.
        var tinyLegacy = new Advertisement(new Dictionary<string, string> { ["kjc"] = "1:1", ["kjc00"] = "kk" });
        var full = Game(GameplayPublicationBudget.Limit - (Pick(Game(2), tinyLegacy, 3, compactFp).Bytes - 2));
        var keepFull = Pick(full, tinyLegacy, 3, compactFp);
        check(keepFull.Legacy == tinyLegacy && keepFull.Fingerprints == fingerprints
            && Resolve(ref keepFull, full, compactFp, null, pointerAd) == null
            && keepFull.Fingerprints == fingerprints && keepFull.Legacy == tinyLegacy, "the pointer never downgrades full fingerprints to compact");
        check(HostModLinkProtocol.EmptyBytes(4) == 3 + 4 * 5, "an emptied link frame is costed as its header plus stale chunk keys");
        var game = new Dictionary<string, string> { ["mi"] = new string('m', 1000) };
        int floor = HostModLinkProtocol.EmptyBytes(4);
        var free = GameplayPublicationBudget.Select(game, null, fingerprints, null, 0, 0);
        var reserved = GameplayPublicationBudget.Select(game, null, fingerprints, null, 0, 0, null, floor);
        check(free.Fingerprints == fingerprints && reserved.Fingerprints == fingerprints && reserved.Bytes == free.Bytes + floor,
            "fingerprint budget reserves the bytes held by existing link keys");
        var tight = GameplayPublicationBudget.Select(game, null, fingerprints, null, 0, 0, null, GameplayPublicationBudget.Limit - free.Bytes + 1);
        check(tight.Fingerprints != fingerprints, "fingerprints are never published over the limit because of link keys");

        // Host log help: linked IDs that the server does not load.
        var snapshot = new GameplayFingerprintSnapshot { Ready = true, Complete = true,
            Records = new[] { new GameplayFileRecord { Kind = "content", Id = "aryx_cargoplane1", Version = "1.2.4", Hash = new string('a', 64) } } };
        check(HostModLinks.Unmatched(set, snapshot, new string[0]).SequenceEqual(new[] { "kyleisred.nuclearoption.solarsu30" })
            && HostModLinks.Unmatched(set, snapshot, new[] { "kyleisred.nuclearoption.solarsu30" }).Length == 0,
            "links are checked against loaded content IDs and plugin GUIDs");

        check(HostModLinkProtocol.IsKey("dml") && HostModLinkProtocol.IsKey("dml00") && HostModLinkProtocol.IsKey("dml31")
            && !HostModLinkProtocol.IsKey("dml32") && !HostModLinkProtocol.IsKey("dml1") && !HostModLinkProtocol.IsKey("dmlu") && !HostModLinkProtocol.IsKey("gfp00"),
            "host-link keys are exactly dml and dml00-dml31");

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
    }

    private static Func<string, string> Reader(Dictionary<string, string> values) => key => values.TryGetValue(key, out var value) ? value : "";
}
