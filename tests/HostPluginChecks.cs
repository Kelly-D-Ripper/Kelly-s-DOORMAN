using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KellysJOINCHECK;
using Mono.Cecil;

// Code plugins the server runs (such as the F-15EX) and links with their DLL
// hash: planning, and the download/extract/verify path for a 7z release.
internal static class HostPluginChecks
{
    private static string Sha(byte[] data) { using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant(); }

    internal static void Run(Action<bool, string> check)
    {
        string plugin = new string('a', 64), other = new string('b', 64);
        var links = new HostModLinkSet(new[] {
            new HostModLink { Id = "local.f15ex.mtd", Repository = "Cola-Kerman/F-15EX-SMTD", Tag = "1.0.25", Asset = "F15EX.MTD_v1.0.25.7z", Password = "pw", Sha256 = plugin },
            new HostModLink { Id = "aryx_cargoplane1", Repository = "Aryx3D/Aryx-MC260-Chimera", Tag = "1.2.4", Asset = "Chimera.dll", Sha256 = other },
            new HostModLink { Id = "com.nikkorap.blueprinter", Repository = "O/Blueprinter", Tag = "2", Asset = "B.dll", Sha256 = other },
            new HostModLink { Id = "page.only", Repository = "O/Page", Tag = "v1", Sha256 = other },
            new HostModLink { Id = "no.hash", Repository = "O/NoHash", Tag = "1", Asset = "N.dll" } }, "");
        var remote = new GameplayFingerprintSnapshot { Ready = true, Complete = true, LoaderVersion = "2.1.2", ContentSetHash = new string('c', 64),
            ContentSelection = new[] { new GameplayContentVersion { Id = "aryx_cargoplane1", Version = "1.2.4" } } };
        var none = new Dictionary<string, string>(StringComparer.Ordinal);
        var empty = Array.Empty<KeyValuePair<string, string>>().ToLookup(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var plan = ServerDownloadResolver.HostPlugins(links, remote, none, none, empty);
        var f15 = plan.Candidates.SingleOrDefault();
        check(f15 != null && f15.PluginLink && f15.HostLink && f15.ContentId == "local.f15ex.mtd" && f15.OwnerPlugin == "local.f15ex.mtd" && f15.ExpectedHash == plugin && f15.Password == "pw"
            && f15.Target.Length == 0 && f15.MatchingArtifacts().Single().DownloadUrl == "https://github.com/Cola-Kerman/F-15EX-SMTD/releases/download/1.0.25/F15EX.MTD_v1.0.25.7z",
            "a missing linked plugin becomes a verified-hash download; content, protected and unhashed links are not plugins");
        check(plan.Manual.Single().Contains("page.only") && plan.Manual.Single().Contains("https://github.com/O/Page/releases/tag/v1"), "a plugin link without a release file is shown to the player");
        check(ServerDownloadResolver.HostPlugins(links, remote, new Dictionary<string, string> { ["local.f15ex.mtd"] = plugin.ToUpperInvariant() }, none, empty).Candidates.Count == 0,
            "an installed plugin with the server's exact DLL needs nothing");
        var update = ServerDownloadResolver.HostPlugins(links, remote, new Dictionary<string, string> { ["local.f15ex.mtd"] = other }, new Dictionary<string, string> { ["local.f15ex.mtd"] = @"C:\plugins\F15EX.MTD.dll" }, empty);
        check(update.Candidates.Single().Target == @"C:\plugins\F15EX.MTD.dll", "a different installed copy is replaced in place");
        var queued = new[] { new KeyValuePair<string, string>("local.f15ex.mtd", plugin) }.ToLookup(p => p.Key, p => p.Value, StringComparer.Ordinal);
        check(ServerDownloadResolver.HostPlugins(links, remote, none, none, queued).Candidates.Count == 0, "a plugin already staged for restart is not downloaded again");
        check(ServerDownloadResolver.HostPlugins(null, remote, none, none, empty).Candidates.Count == 0, "no links, no plugin downloads");

        Download(check);
    }

    private static void Download(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "doorman-hostplugin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string dllPath = Path.Combine(root, "plugin.dll");
            PluginDll(dllPath, "test.host.plugin");
            var dll = File.ReadAllBytes(dllPath);
            string hash = Sha(dll);
            var handler = new Handler { Body = SevenZipStore(("Plugin/Test.Host.dll", dll), ("readme.txt", Encoding.UTF8.GetBytes("hello"))) };
            var service = new ModUpdateService(Path.Combine(root, "plugins"), Path.Combine(root, "cache"), handler);
            ServerDownloadCandidate Candidate(string expected) => ServerDownloadResolver.HostPlugins(new HostModLinkSet(new[] {
                new HostModLink { Id = "test.host.plugin", Repository = "Owner/Repo", Tag = "1.0.0", Asset = "Test.7z", Sha256 = expected } }, ""),
                null, new Dictionary<string, string>(), new Dictionary<string, string>(), Array.Empty<KeyValuePair<string, string>>().ToLookup(p => p.Key, p => p.Value)).Candidates.Single();
            using (var payload = service.DownloadServerCandidateAsync(Candidate(hash), CancellationToken.None).GetAwaiter().GetResult())
                check(payload.Plugin == "test.host.plugin" && payload.PluginHash == hash && File.ReadAllBytes(payload.PayloadPath).SequenceEqual(dll)
                    && handler.Urls.Single() == "https://github.com/Owner/Repo/releases/download/1.0.0/Test.7z",
                    "a linked 7z release is downloaded, its one DLL extracted and matched to the server's hash");
            check(Throws(() => service.DownloadServerCandidateAsync(Candidate(new string('d', 64)), CancellationToken.None).GetAwaiter().GetResult().Dispose(), "differs"),
                "a plugin whose DLL differs from the server's is rejected");
            handler.Body = SevenZipStore(("a.dll", dll), ("b.dll", dll));
            check(Throws(() => service.DownloadServerCandidateAsync(Candidate(hash), CancellationToken.None).GetAwaiter().GetResult().Dispose(), "exactly one DLL"),
                "a 7z release with several DLLs needs manual installation");
            handler.Body = dll;
            var direct = Candidate(hash);
            direct.Record.Artifacts[0].FileName = "Test.dll"; direct.ArtifactName = "Test.dll";
            direct.Record.Artifacts[0].DownloadUrl = "https://github.com/Owner/Repo/releases/download/1.0.0/Test.dll";
            using (var payload = service.DownloadServerCandidateAsync(direct, CancellationToken.None).GetAwaiter().GetResult())
                check(payload.PluginHash == hash && payload.Plugin == "test.host.plugin", "a linked plain DLL release is matched to the server's hash too");
            check(Directory.GetFiles(Path.Combine(root, "cache"), "*.7z.tmp", SearchOption.AllDirectories).Length == 0, "7z extraction leaves no temporary files in the update cache");
        }
        finally { Directory.Delete(root, true); }
    }

    private static bool Throws(Action action, string text)
    {
        try { action(); return false; }
        catch (InvalidDataException ex) { return ex.Message.Contains(text); }
    }

    private static void PluginDll(string path, string id)
    {
        using var a = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition("TestHostPlugin", new Version(1, 0, 0)), "TestHostPlugin", ModuleKind.Dll);
        var m = a.MainModule;
        var attribute = new TypeReference("BepInEx", "BepInPlugin", m, new AssemblyNameReference("BepInEx", new Version(5, 4, 23, 0)));
        var ctor = new MethodReference(".ctor", m.TypeSystem.Void, attribute) { HasThis = true };
        for (int i = 0; i < 3; i++) ctor.Parameters.Add(new ParameterDefinition(m.TypeSystem.String));
        var t = new TypeDefinition("Tests", "Plugin", TypeAttributes.Public, m.TypeSystem.Object); m.Types.Add(t);
        var ca = new CustomAttribute(ctor);
        foreach (string value in new[] { id, "Test host plugin", "1.0.0" }) ca.ConstructorArguments.Add(new CustomAttributeArgument(m.TypeSystem.String, value));
        t.CustomAttributes.Add(ca);
        a.Write(path);
    }

    // A store-only (Copy method) 7z archive: one folder per file.
    private static byte[] SevenZipStore(params (string Name, byte[] Data)[] files)
    {
        void Number(List<byte> o, ulong v)
        {
            byte first = 0, mask = 0x80; int i;
            for (i = 0; i < 8; i++) { if (v < (1UL << (7 * (i + 1)))) { first |= (byte)(v >> (8 * i)); break; } first |= mask; mask >>= 1; }
            o.Add(first); for (int j = 0; j < i; j++) o.Add((byte)(v >> (8 * j)));
        }
        var packed = files.SelectMany(f => f.Data).ToArray();
        var h = new List<byte> { 0x01, 0x04, 0x06 };
        Number(h, 0); Number(h, (ulong)files.Length); h.Add(0x09); foreach (var f in files) Number(h, (ulong)f.Data.Length); h.Add(0x00);
        h.Add(0x07); h.Add(0x0B); Number(h, (ulong)files.Length); h.Add(0x00);
        foreach (var _ in files) { Number(h, 1); h.Add(0x01); h.Add(0x00); }
        h.Add(0x0C); foreach (var f in files) Number(h, (ulong)f.Data.Length);
        h.Add(0x0A); h.Add(0x01); foreach (var f in files) h.AddRange(BitConverter.GetBytes(Crc32.Compute(f.Data, 0, f.Data.Length)));
        h.Add(0x00); h.Add(0x00);
        h.Add(0x05); Number(h, (ulong)files.Length);
        var names = files.SelectMany(f => Encoding.Unicode.GetBytes(f.Name + "\0")).ToArray();
        h.Add(0x11); Number(h, (ulong)names.Length + 1); h.Add(0x00); h.AddRange(names);
        h.Add(0x00); h.Add(0x00);
        var header = h.ToArray();
        var start = new byte[32];
        new byte[] { (byte)'7', (byte)'z', 0xBC, 0xAF, 0x27, 0x1C, 0, 4 }.CopyTo(start, 0);
        BitConverter.GetBytes((long)packed.Length).CopyTo(start, 12);
        BitConverter.GetBytes((long)header.Length).CopyTo(start, 20);
        BitConverter.GetBytes(Crc32.Compute(header, 0, header.Length)).CopyTo(start, 28);
        BitConverter.GetBytes(Crc32.Compute(start, 12, 20)).CopyTo(start, 8);
        return start.Concat(packed).Concat(header).ToArray();
    }

    private sealed class Handler : HttpMessageHandler
    {
        internal byte[] Body = Array.Empty<byte>();
        internal readonly List<string> Urls = new List<string>();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Urls.Add(request.RequestUri!.AbsoluteUri);
            var content = new ByteArrayContent(Body); content.Headers.ContentLength = Body.Length;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
