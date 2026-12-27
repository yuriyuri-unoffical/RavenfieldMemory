using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace RavenfieldMemory
{
    internal static class VehicleThumbStore
    {
        internal const int Size = 256;
        const int MaxBytes = 512 * 1024;
        static readonly byte[] signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
        static readonly uint[] crc = CrcTable();
        static readonly Queue<KeyValuePair<string, byte[]>> writes = new Queue<KeyValuePair<string, byte[]>>();
        static int warning;

        internal static string PathFor(string folder, string catalogKey, int uniqueId)
        {
            return Path.Combine(folder, Path.GetFileName(catalogKey) + "_" +
                uniqueId.ToString(CultureInfo.InvariantCulture) + ".png");
        }

        // The native two-soldier preview and the two Jello team portraits have
        // different cameras and colors, even for the very same skin.
        internal static string SkinPath(string folder, string key, int index, int team)
        {
            if (index < 0 || team < -1 || team > 1 || string.IsNullOrEmpty(key)) return null;
            string view = team == -1 ? "native" : team == 0 ? "jum-eagle" : "jum-raven";
            return PathFor(Path.Combine(folder, "skins", view), key, index);
        }

        internal static bool TakeWarning() { return Interlocked.Exchange(ref warning, 0) == 1; }

        internal static Task<byte[]> BeginRead(string path)
        {
            return Task.Factory.StartNew(() => Read(path), CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default);
        }

        internal static byte[] Read(string path)
        {
            try
            {
                using (var input = File.OpenRead(path))
                {
                    if (input.Length > MaxBytes || input.Length < 45) return null;
                    var data = new byte[(int)input.Length];
                    for (int offset = 0; offset < data.Length;)
                    {
                        int count = input.Read(data, offset, data.Length - offset);
                        if (count == 0) return null;
                        offset += count;
                    }
                    return Valid(data) ? data : null;
                }
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            catch (IOException) { Interlocked.Exchange(ref warning, 1); return null; }
            catch (UnauthorizedAccessException) { Interlocked.Exchange(ref warning, 1); return null; }
        }

        internal static void EnqueueWrite(string path, byte[] bytes)
        {
            lock (writes)
            {
                if (writes.Count >= 16) return;
                writes.Enqueue(new KeyValuePair<string, byte[]>(path, bytes));
                if (writes.Count == 1)
                    Task.Factory.StartNew(Drain, CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default);
            }
        }

        static void Drain()
        {
            for (;;)
            {
                KeyValuePair<string, byte[]> item;
                lock (writes) item = writes.Peek();
                Write(item.Key, item.Value);
                lock (writes)
                {
                    writes.Dequeue();
                    if (writes.Count == 0) return;
                }
            }
        }

        internal static bool Write(string path, byte[] data)
        {
            if (!Valid(data)) return false;
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    file.Write(data, 0, data.Length);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                return true;
            }
            catch (IOException) { Interlocked.Exchange(ref warning, 1); return false; }
            catch (UnauthorizedAccessException) { Interlocked.Exchange(ref warning, 1); return false; }
            finally
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        static uint[] CrcTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < table.Length; ++i)
            {
                uint value = i;
                for (int bit = 0; bit < 8; ++bit)
                    value = (value >> 1) ^ ((value & 1) == 0 ? 0 : 0xedb88320u);
                table[i] = value;
            }
            return table;
        }

        static uint Word(byte[] data, int at)
        {
            return ((uint)data[at] << 24) | ((uint)data[at + 1] << 16) | ((uint)data[at + 2] << 8) | data[at + 3];
        }

        static bool Valid(byte[] data)
        {
            if (data == null || data.Length < 45 || data.Length > MaxBytes ||
                Word(data, 8) != 13 || Word(data, 12) != 0x49484452 ||
                Word(data, 16) != Size || Word(data, 20) != Size) return false;
            for (int i = 0; i < signature.Length; ++i)
                if (signature[i] != data[i]) return false;
            bool image = false;
            for (int pos = 8; pos <= data.Length - 12;)
            {
                uint length = Word(data, pos);
                if (length > data.Length - pos - 12) return false;
                int end = pos + 8 + (int)length;
                uint sum = uint.MaxValue;
                for (int i = pos + 4; i < end; ++i) sum = crc[(sum ^ data[i]) & 255] ^ (sum >> 8);
                if (~sum != Word(data, end)) return false;
                uint type = Word(data, pos + 4);
                if (type == 0x49444154 && length != 0) image = true;
                if (type == 0x49454e44) return image && length == 0 && end + 4 == data.Length;
                pos = end + 4;
            }
            return false;
        }
    }
}
