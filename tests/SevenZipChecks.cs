using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using KellysJOINCHECK;

// The dependency-free 7z reader used for host-linked releases. Fixtures were
// made with 7-Zip 24 from deterministic data; hashes are of the original files.
internal static class SevenZipChecks
{
    private const string Code="54533d7ad133947c017c548b5c44db7e90fc7c4971d9404060419050a9cf7edb",
        Readme="e5261949d37d20dcc2437a51611e868b2cee2358540f0dab5a449feb0d3d1542",
        Random="7b5376db8f8e50a640dc156f2271314ab31e63d033654f3ff681303e89629970",
        Empty="e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";
    private static string Fixtures([CallerFilePath] string file = "") => Path.Combine(Path.GetDirectoryName(file)!, "fixtures", "7z");
    private static string Sha(byte[] data) { using var sha = SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant(); }

    internal static void Run(Action<bool, string> check)
    {
        string scratch = Path.Combine(Path.GetTempPath(), "doorman-7z-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            Expect(check, scratch, "lzma.7z", "", new Dictionary<string, string> { ["code.bin"] = Code, ["readme.txt"] = Readme });
            Expect(check, scratch, "lzma2.7z", "", new Dictionary<string, string> { ["code.bin"] = Code, ["readme.txt"] = Readme, ["sub/random.bin"] = Random, ["empty.txt"] = Empty });
            Expect(check, scratch, "copy.7z", "", new Dictionary<string, string> { ["readme.txt"] = Readme, ["sub/random.bin"] = Random });
            Expect(check, scratch, "bcj.7z", "", new Dictionary<string, string> { ["code.bin"] = Code });
            Expect(check, scratch, "bcj2.7z", "", new Dictionary<string, string> { ["code.bin"] = Code, ["readme.txt"] = Readme });
            Expect(check, scratch, "aes.7z", "fixture pw", new Dictionary<string, string> { ["code.bin"] = Code, ["readme.txt"] = Readme });
            Expect(check, scratch, "aeshe.7z", "fixture pw", new Dictionary<string, string> { ["code.bin"] = Code, ["readme.txt"] = Readme, ["sub/random.bin"] = Random });
            Expect(check, scratch, "multi.7z", "", new Dictionary<string, string> { ["code.bin"] = Code, ["readme.txt"] = Readme, ["sub/random.bin"] = Random });

            var lzma2 = new SevenZipArchive(Path.Combine(Fixtures(), "lzma2.7z"), "", scratch);
            check(lzma2.Entries.Any(e => e.Name == "sub" && e.Directory) && lzma2.Entries.Single(e => e.Name == "empty.txt") is var empty && !empty.Directory && !empty.HasStream,
                "7z directories and empty files are listed without data streams");
            check(Fails(() => Extract(Path.Combine(Fixtures(), "aes.7z"), "wrong", scratch, "code.bin")), "a wrong password is reported, never extracted");
            check(Fails(() => new SevenZipArchive(Path.Combine(Fixtures(), "aeshe.7z"), "wrong", scratch)), "a wrong password for an encrypted header fails");
            check(Fails(() => Extract(Path.Combine(Fixtures(), "aes.7z"), "", scratch, "code.bin")), "an encrypted archive without a password fails");
            var damaged = File.ReadAllBytes(Path.Combine(Fixtures(), "bcj2.7z"));
            damaged[100] ^= 0x55;
            string broken = Path.Combine(scratch, "broken.7z"); File.WriteAllBytes(broken, damaged);
            check(Fails(() => Extract(broken, "", scratch, "code.bin")), "damaged compressed data fails its CRC instead of producing a file");
            string notSeven = Path.Combine(scratch, "not.7z"); File.WriteAllBytes(notSeven, new byte[64]);
            check(Fails(() => new SevenZipArchive(notSeven, "", scratch)), "a file that is not 7z is rejected");
            var header = File.ReadAllBytes(Path.Combine(Fixtures(), "lzma.7z")); header[header.Length - 3] ^= 1;
            string badHeader = Path.Combine(scratch, "header.7z"); File.WriteAllBytes(badHeader, header);
            check(Fails(() => new SevenZipArchive(badHeader, "", scratch)), "a damaged 7z header is rejected");
            check(Directory.GetFiles(scratch, "*.7z.tmp").Length == 0, "7z decoding leaves no temporary files");

            // The real F-15EX SMTD 1.0.25 release (same method chain as aes.7z),
            // when it is staged on this machine.
            string f15 = Path.GetFullPath(Path.Combine(Fixtures(), "..", "..", "..", "..", "..", "..", "server-maintenance", "staged", "f15ex-1025-20261202", "download", "F15EX.MTD_v1.0.25.7z"));
            string? password = Environment.GetEnvironmentVariable("DOORMAN_F15EX_PASSWORD");
            if (File.Exists(f15) && !string.IsNullOrEmpty(password))
            {
                var started = DateTime.UtcNow;
                var data = Extract(f15, password, scratch, "F15EX.MTD.dll");
                check(Sha(data) == "474ccebb44539676bef1dcde5090862e363d1aee1419adeddf3a0cadb89e10e0", "the real F-15EX archive extracts to the audited DLL");
                Console.WriteLine("7z: F-15EX 1.0.25 extracted (" + data.Length + " bytes) in " + (DateTime.UtcNow - started).TotalSeconds.ToString("0.0") + " s.");
            }
            else Console.WriteLine("7z: real F-15EX archive check skipped (archive or DOORMAN_F15EX_PASSWORD not present).");
        }
        finally { Directory.Delete(scratch, true); }
    }

    private static byte[] Extract(string archivePath, string password, string scratch, string name)
    {
        var archive = new SevenZipArchive(archivePath, password, scratch);
        using var output = new MemoryStream();
        archive.Extract(archive.Entries.Single(e => e.Name == name), output);
        return output.ToArray();
    }
    private static void Expect(Action<bool, string> check, string scratch, string fixture, string password, Dictionary<string, string> files)
    {
        var archive = new SevenZipArchive(Path.Combine(Fixtures(), fixture), password, scratch);
        foreach (var pair in files)
        {
            var entry = archive.Entries.SingleOrDefault(e => e.Name == pair.Key);
            string actual;
            try { using var output = new MemoryStream(); archive.Extract(entry!, output); actual = Sha(output.ToArray()); }
            catch (Exception ex) { actual = ex.GetType().Name + ": " + ex.Message; }
            check(actual == pair.Value, "7z " + fixture + " extracts " + pair.Key + (actual == pair.Value ? "" : " (got " + actual + ")"));
        }
    }
    private static bool Fails(Action action)
    {
        try { action(); return false; }
        catch (InvalidDataException) { return true; }
        catch (EndOfStreamException) { return true; }
        catch (CryptographicException) { return true; }
    }
}
