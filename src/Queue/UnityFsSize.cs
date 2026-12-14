using System;
using System.IO;
using System.Collections.Generic;

namespace RavenfieldMemory
{
    // Only read a bounded UnityFS block table. Zero means "schedule alone".
    // No payload decompression, disk cache, dependency lookup or path logging.
    internal static class UnityFsSize
    {
        const int MaxTable = 64 * 1024;

        internal static long Measure(FileInfo file, HashSet<string> names, out bool patched)
        {
            patched = false;
            try
            {
                if (file == null || !file.Extension.Equals(".rfc", StringComparison.OrdinalIgnoreCase)) return 0;
                patched = File.Exists(Path.ChangeExtension(file.FullName, ".patch")) || File.Exists(file.FullName + ".patch");
                using (var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read,
                                                    FileShare.Read, 512, FileOptions.None))
                    return Inspect(stream, names);
            }
            catch (Exception) { return 0; }
        }

        static int Octet(Stream s)
        {
            int b = s.ReadByte();
            if (b < 0) throw new EndOfStreamException();
            return b;
        }

        static long U32(Stream s)
        {
            return ((long)Octet(s) << 24) | ((long)Octet(s) << 16) |
                   ((long)Octet(s) << 8) | (byte)Octet(s);
        }

        static long Length64(Stream s)
        {
            long high = U32(s);
            if (high > int.MaxValue) throw new InvalidDataException();
            return (high << 32) | U32(s);
        }

        static bool SkipName(Stream s, int limit)
        {
            for (int i = 0; i < limit; ++i)
                if (Octet(s) == 0) return i > 0;
            return false;
        }

        static long Align(long n) { return (n + 15) & ~15L; }

        internal static long Inspect(Stream s, HashSet<string> names = null)
        {
            try
            {
                // "UnityFS\0", then big-endian version, two strings and lengths.
                if (s == null || !s.CanSeek || s.Position != 0 ||
                    U32(s) != 0x556e6974 || U32(s) != 0x79465300) return 0;
                long version = U32(s);
                if (version < 6 || version > 8 || !SkipName(s,128) || !SkipName(s,128)) return 0;
                long length = Length64(s), packed = U32(s), decoded = U32(s), flags = U32(s);
                if (length != s.Length || packed < 1 || packed > MaxTable || decoded < 24 ||
                    decoded > MaxTable || (flags & ~0x2ffL) != 0 || (flags & 64) == 0) return 0;
                long mode = flags & 63;
                if ((mode == 0 && packed != decoded) || (mode != 0 && mode != 2 && mode != 3)) return 0;
                long start = version >= 7 ? Align(s.Position) : s.Position;
                bool tail = (flags & 128) != 0;
                if (start + packed >= length) return 0;
                s.Position = tail ? length - packed : start;
                long payload = tail ? start : start + packed;
                if ((flags & 512) != 0) payload = Align(payload);
                long available = length - payload - (tail ? packed : 0);
                if (available <= 0) return 0;
                byte[] data = new byte[(int)packed];
                for (int offset = 0; offset < data.Length; )
                {
                    int n = s.Read(data, offset, data.Length - offset);
                    if (n <= 0) return 0;
                    offset += n;
                }
                if (mode != 0) data = DecodeTable(data, (int)decoded);
                if (data == null) return 0;
                using (var table = new MemoryStream(data, false))
                    return SumBlocks(table, available, names);
            }
            catch (IOException) { return 0; }
            catch (InvalidDataException) { return 0; }
        }

        static long SumBlocks(Stream table, long available, HashSet<string> names)
        {
            table.Position = 16; // Uncompressed data hash, not a block length.
            long count = U32(table), total = 0;
            if (count < 1 || count > (table.Length - 24) / 10) return 0;
            for (long i = 0; i < count; ++i)
            {
                long raw = U32(table), stored = U32(table);
                int tag = (Octet(table) << 8) | Octet(table), codec = tag & 63;
                if (raw == 0 || stored == 0 || stored > available || (tag & ~67) != 0 ||
                    (codec == 0 && raw != stored) || (codec == 1 && stored <= 5)) return 0;
                total += raw; // At most MaxTable/10 positive uint32 lengths.
                available -= stored;
            }
            if (available != 0) return 0;
            long entries = U32(table), end = 0;
            if (entries < 1 || entries > (table.Length - table.Position) / 22) return 0;
            for (long i = 0; i < entries; ++i)
            {
                long pos = Length64(table), size = Length64(table), kind = U32(table);
                if (pos < end || size < 1 || pos > total - size || (kind != 0 && kind != 4) ||
                    !ReadNode(table, names)) return 0;
                end = pos + size;
            }
            return table.Position == table.Length ? total : 0;
        }

        // Unity indexes embedded files by name, even if two enclosing
        // bundles differ in their path, checksum and compressed size.
        static bool ReadNode(Stream table, HashSet<string> names)
        {
            if (names == null) return SkipName(table, 1024);
            var text = new System.Text.StringBuilder();
            for (int i=0; i<1024; ++i)
            {
                int ch = Octet(table);
                if (ch == 0) return text.Length > 0 && names.Add(text.ToString());
                if (ch < 32 || ch > 126) return false;
                if (ch == '/' || ch == '\\') text.Length = 0;
                else text.Append((char)ch);
            }
            return false;
        }

        static int Extent(byte[] input, ref int p, int length)
        {
            if (length != 15) return length;
            int extra;
            do
            {
                if (p >= input.Length) throw new InvalidDataException();
                extra = input[p++];
                length += extra;
            } while (extra == 255);
            return length;
        }

        // A raw LZ4/LZ4HC block. Matches may read the prefix they just emitted.
        internal static byte[] DecodeTable(byte[] input, int size)
        {
            var output = new byte[size];
            int p = 0, q = 0;
            while (p < input.Length)
            {
                int token = input[p++];
                int n = Extent(input, ref p, token >> 4);
                if (n > input.Length - p || n > size - q) return null;
                Buffer.BlockCopy(input, p, output, q, n);
                p += n;
                q += n;
                if (p == input.Length) return q == size && n > 0 ? output : null;
                if (input.Length - p < 2) return null;
                int distance = input[p] | (input[p+1] << 8);
                p += 2;
                if (distance == 0 || distance > q) return null;
                n = 4 + Extent(input, ref p, token & 15);
                if (n > size - q) return null;
                for (int i = 0; i < n; ++i, ++q) output[q] = output[q-distance];
            }
            return null;
        }
    }
}
