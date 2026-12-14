using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace RavenfieldMemory
{
    // CacheRoutes keeps successful full-file checks for the current session.
    internal static class ContentDigest
    {
        [DllImport("bcrypt.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
        static extern int BCryptOpenAlgorithmProvider(out IntPtr algorithm, string id, string implementation, int flags);
        [DllImport("bcrypt.dll", ExactSpelling=true)]
        static extern int BCryptCreateHash(IntPtr algorithm, out IntPtr hash, IntPtr work, int length, IntPtr key, int keyLength, int flags);
        [DllImport("bcrypt.dll", ExactSpelling=true)]
        static extern int BCryptHashData(IntPtr hash, [In] byte[] data, int length, int flags);
        [DllImport("bcrypt.dll", ExactSpelling=true)]
        static extern int BCryptFinishHash(IntPtr hash, [Out] byte[] output, int length, int flags);
        [DllImport("bcrypt.dll", ExactSpelling=true)]
        static extern int BCryptDestroyHash(IntPtr hash);
        [DllImport("bcrypt.dll", ExactSpelling=true)]
        static extern int BCryptCloseAlgorithmProvider(IntPtr algorithm, int flags);
        [ThreadStatic] static byte[] buffer;

        static void Check(int status) { if (status != 0) throw new CryptographicException(status); }

        internal static byte[] Native(Stream file)
        {
            IntPtr provider;
            Check(BCryptOpenAlgorithmProvider(out provider, "SHA256", null, 0));
            try
            {
                IntPtr hash;
                Check(BCryptCreateHash(provider, out hash, IntPtr.Zero, 0, IntPtr.Zero, 0, 0));
                try
                {
                    if (buffer == null) buffer = new byte[256 * 1024];
                    int n;
                    while ((n = file.Read(buffer, 0, buffer.Length)) != 0) Check(BCryptHashData(hash, buffer, n, 0));
                    var output = new byte[32];
                    Check(BCryptFinishHash(hash, output, output.Length, 0));
                    return output;
                }
                finally { BCryptDestroyHash(hash); }
            }
            finally { BCryptCloseAlgorithmProvider(provider, 0); }
        }

        internal static string Hex(Stream file)
        {
            byte[] result = null;
            if (file is FileStream && Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                var start = file.Position;
                try { result = Native(file); }
                catch (CryptographicException) { file.Position = start; }
                catch (DllNotFoundException) { file.Position = start; }
                catch (EntryPointNotFoundException) { file.Position = start; }
            }
            if (result == null)
                using (var sha = SHA256.Create()) result = sha.ComputeHash(file);
            return BitConverter.ToString(result).Replace("-", "").ToLowerInvariant();
        }
    }
}
