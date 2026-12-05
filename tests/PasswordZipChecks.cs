using System;
using System.IO;
using System.Text;
using System.Threading;
using KellysJOINCHECK;

internal static class PasswordZipChecks
{
    // A single AES-256 AE-2 Deflate member made by 7-Zip with a fixture password.
    private const string Archive = "UEsDBDMAAQBjAMmphV0AAAAASgAAAOACAAALAAsAZml4dHVyZS5kbGwBmQcAAgBBRQMIAF5veymL1AQ/F8iYQ5DQrj5ZOsm0zSIXwlQdrAufcwcDYl8VaQINFLq6JyefBjBsb3kGtLwUO1o8EtID1efgcYQGGPK895V8NkkbUEsBAj8AMwABAGMAyamFXQAAAABKAAAA4AIAAAsALwAAAAAAAAAgAAAAAAAAAGZpeHR1cmUuZGxsCgAgAAAAAAABABgA+2d9lv2E3QH7Z32W/YTdAftnfZb9hN0BAZkHAAIAQUUDCABQSwUGAAAAAAEAAQBoAAAAfgAAAAAA";

    internal static void Run(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string source = Path.Combine(root, "encrypted.zip"), target = Path.Combine(root, "payload.dll");
            byte[] bytes = Convert.FromBase64String(Archive);
            File.WriteAllBytes(source, bytes);
            PasswordZip.ExtractDll(source, target, "fixture-only", 1024, CancellationToken.None);
            string payload = string.Concat(System.Linq.Enumerable.Repeat("DOORMAN fixture payload", 32));
            check(File.ReadAllText(target, Encoding.ASCII) == payload, "WinZip AE-2 extracts the exact DLL");
            File.Delete(target);
            check(Rejected(source, target, "wrong"), "WinZip AE-2 rejects a wrong password before writing a DLL");
            bytes[80] ^= 0x40;
            File.WriteAllBytes(source, bytes);
            check(Rejected(source, target, "fixture-only"), "WinZip AE-2 rejects tampered ciphertext before writing a DLL");
        }
        finally { Directory.Delete(root, true); }
    }

    private static bool Rejected(string source, string target, string password)
    {
        try { PasswordZip.ExtractDll(source, target, password, 1024, CancellationToken.None); }
        catch (InvalidDataException) { return !File.Exists(target); }
        return false;
    }
}
