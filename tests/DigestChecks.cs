using System;
using System.IO;
using System.Security.Cryptography;
using RavenfieldMemory;

class DigestChecks
{
    static void Main()
    {
        string file = Path.GetTempFileName();
        try
        {
            foreach (int length in new int[]{0, 1, 262144, 525337})
            {
                var bytes = new byte[length];
                new Random(length).NextBytes(bytes);
                string target;
                using (var sha = SHA256.Create()) target = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
                using (var ms = new MemoryStream(bytes))
                    if (ContentDigest.Hex(ms) != target) throw new Exception("managed");
                File.WriteAllBytes(file, bytes);
                using (var input = File.OpenRead(file))
                {
                    if (ContentDigest.Hex(input) != target) throw new Exception("stream");
                    input.Position = 0;
                    if (Environment.OSVersion.Platform == PlatformID.Win32NT &&
                        BitConverter.ToString(ContentDigest.Native(input)).Replace("-", "").ToLowerInvariant() != target)
                        throw new Exception("CNG");
                }
            }
        }
        finally { File.Delete(file); }
        Console.WriteLine("SHA256 checks passed");
    }
}
