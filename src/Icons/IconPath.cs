using System;
using System.IO;
using System.Runtime.InteropServices;

namespace RavenfieldMemory
{
    internal static class IconPath
    {
        internal const int Limit = 2 * 1024 * 1024;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern uint GetDriveTypeW(string root);

        internal static bool IsLocal(string path)
        {
            return IsLocal(path, GetDriveTypeW);
        }

        // DriveInfo is incomplete on some Unity Mono builds. Query only a
        // syntactically valid drive root, never a UNC or device namespace.
        internal static bool IsLocal(string path, Func<string, uint> driveType)
        {
            if (String.IsNullOrEmpty(path) || path.Length < 4 || path[1] != ':' ||
                (path[2] != '\\' && path[2] != '/') ||
                !((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z')))
                return false;
            foreach (string part in path.Substring(3).Split('\\', '/'))
            {
                if (part.Length == 0 || part[part.Length-1] == '.' || part[part.Length-1] == ' ') return false;
                foreach (char c in part)
                    if (c < 32 || ":*?\"<>|".IndexOf(c) >= 0) return false;
                int dot = part.IndexOf('.');
                string stem = (dot < 0 ? part : part.Substring(0, dot)).TrimEnd(' ').ToUpperInvariant();
                if (stem == "CON" || stem == "AUX" || stem == "NUL" || stem == "PRN" ||
                    stem == "CONIN$" || stem == "CONOUT$" ||
                    (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                    stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                    "0123456789\u00b9\u00b2\u00b3".IndexOf(stem[3]) >= 0)) return false;
            }
            try { return driveType(path.Substring(0, 2) + "\\") == 3; } // DRIVE_FIXED
            catch (Exception) { return false; }
        }

        // Preflight container boundaries and dimensions without allocating
        // pixels. The actual decoder must still validate the compressed data.
        internal static bool CanDecode(byte[] data)
        {
            if (data == null || data.Length < 14 || data.Length > Limit) return false;
            if (data[0] == 137) return Png(data);
            if (data[0] == 255 && data[1] == 216) return Jpeg(data);
            if (data[0] == 'G') return Gif(data);
            return false;
        }

        static bool Within(int w, int h)
        {
            return w > 0 && w <= 4096 && h > 0 && h <= 4096 && w * h <= 4194304;
        }

        static int Big16(byte[] b, int p) { return (b[p] << 8) | b[p+1]; }
        static int Big32(byte[] b, int p) { return (Big16(b,p) << 16) | Big16(b,p+2); }
        static int Little16(byte[] b, int p) { return b[p] | (b[p+1] << 8); }

        static bool Png(byte[] b)
        {
            if (b.Length < 57 || Big32(b, 0) != unchecked((int)0x89504e47) ||
                Big32(b, 4) != 0x0d0a1a0a || Big32(b, 8) != 13 || Big32(b, 12) != 0x49484452 ||
                !Within(Big32(b, 16), Big32(b, 20)) || b[26] != 0 || b[27] != 0 || b[28] > 1)
                return false;
            int depth = b[24], color = b[25];
            if (color != 0 && color != 2 && color != 3 && color != 4 && color != 6) return false;
            if (depth != 8 && !(depth == 16 && color != 3) &&
                !((color == 0 || color == 3) && (depth == 1 || depth == 2 || depth == 4))) return false;
            bool pixels = false;
            for (int p = 33; p <= b.Length-12; )
            {
                int n = Big32(b, p), tag = Big32(b, p+4);
                if (n < 0 || n > b.Length-p-12 || tag == 0x49484452) return false;
                if (tag == 0x49444154 && n > 0) pixels = true; // IDAT
                if (tag == 0x49454e44) return pixels && n == 0 && p+12 == b.Length; // IEND
                p += n+12;
            }
            return false;
        }

        static bool Jpeg(byte[] b)
        {
            int p = 2, components = 0;
            bool scan = false, payload = false;
            while (p < b.Length)
            {
                if (b[p++] != 255)
                {
                    if (!scan) return false;
                    payload = true;
                    continue;
                }
                while (p < b.Length && b[p] == 255) p++;
                if (p == b.Length) return false;
                int tag = b[p++];
                if (scan && (tag == 0 || (tag >= 0xd0 && tag <= 0xd7))) continue;
                if (tag == 0xd9) return scan && payload && p == b.Length;
                if (p > b.Length-2) return false;
                int n = Big16(b, p);
                if (n < 2 || n > b.Length-p) return false;
                scan = false;
                if (tag == 0xc0 || tag == 0xc1 || tag == 0xc2)
                {
                    if (components != 0 || n < 11 || b[p+2] != 8 ||
                        !Within(Big16(b, p+5), Big16(b, p+3))) return false;
                    components = b[p+7];
                    if ((components != 1 && components != 3) || n != 8+3*components) return false;
                }
                else if (tag == 0xda)
                {
                    if (n < 8 || b[p+2] < 1 || b[p+2] > components || n != 6+2*b[p+2]) return false;
                    scan = true;
                    payload = false;
                }
                else if (tag != 0xc4 && tag != 0xdb && tag != 0xdd && tag != 0xfe &&
                         !(tag >= 0xe0 && tag <= 0xef)) return false;
                p += n;
            }
            return false;
        }

        static bool Gif(byte[] b)
        {
            if (b[1] != 'I' || b[2] != 'F' || b[3] != '8' ||
                (b[4] != '7' && b[4] != '9') || b[5] != 'a') return false;
            int w = Little16(b, 6), h = Little16(b, 8);
            if (w == 0 || h == 0 || w > 2048 || h > 2048) return false;
            bool global = (b[10] & 128) != 0, image = false;
            int p = 13 + (global ? 3 * (2 << (b[10] & 7)) : 0), remaining = 65536;
            while (p < b.Length)
            {
                int marker = b[p++];
                if (marker == 0x3b) return image && p == b.Length;
                if (marker == 0x21)
                {
                    if (p >= b.Length) return false;
                    p++;
                }
                else if (marker == 0x2c)
                {
                    if (p > b.Length-9) return false;
                    int width = Little16(b, p+4), height = Little16(b, p+6), flags = b[p+8];
                    if (width == 0 || height == 0 || Little16(b, p)+width > w ||
                        Little16(b, p+2)+height > h) return false;
                    p += 9;
                    if ((flags & 128) != 0) p += 3 * (2 << (flags & 7));
                    else if (!global) return false;
                    if (p >= b.Length-1 || b[p] < 2 || b[p] > 8 || b[p+1] == 0) return false;
                    p++;
                    image = true;
                }
                else return false;
                while (p < b.Length && b[p] != 0)
                {
                    if (--remaining < 0) return false;
                    p += b[p]+1;
                }
                if (p >= b.Length) return false;
                p++;
            }
            return false;
        }

        // Ravenfield passes "file://" + FileInfo.FullName, without URL encoding.
        // Encode each raw DOS component once, including literal '%' and '#'.
        internal static string LocalUrl(string input)
        {
            if (input == null || !input.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) return null;
            string path = input.Substring(7).Replace('\\', '/');
            if (path.StartsWith("/", StringComparison.Ordinal)) path = path.Substring(1);
            if (path.Length < 4 || !Char.IsLetter(path[0]) || path[1] != ':' || path[2] != '/' ||
                !path.EndsWith("/icon.png", StringComparison.OrdinalIgnoreCase)) return null;
            string[] parts = path.Split('/');
            for (int i = 1; i < parts.Length; ++i)
            {
                if (parts[i].Length == 0 || parts[i] == "." || parts[i] == "..") return null;
                parts[i] = Uri.EscapeDataString(parts[i]);
            }
            return "file:///" + String.Join("/", parts);
        }

        internal static bool IsMap(string extension)
        {
            return String.Equals(extension, ".rfl", StringComparison.OrdinalIgnoreCase) ||
                   String.Equals(extension, ".rfld", StringComparison.OrdinalIgnoreCase) ||
                   String.Equals(extension, ".rfs", StringComparison.OrdinalIgnoreCase);
        }

        internal static byte[] Read(string name)
        {
            using (FileStream file = File.OpenRead(name))
            {
                long length = file.Length;
                if (length <= 0 || length > Limit) return null;
                byte[] data = new byte[(int)length];
                int position = 0;
                while (position < length)
                {
                    int read = file.Read(data, position, data.Length - position);
                    if (read <= 0) return null;
                    position += read;
                }
                return data;
            }
        }
    }
}
