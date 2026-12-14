using System;

namespace RavenfieldMemory
{
    // First frame only, RGBA rows from top to bottom. No native image libraries.
    internal static class GifPreview
    {
        private static int Word(byte[] b, int i) { return b[i] | (b[i + 1] << 8); }

        internal static bool TryDecode(byte[] input, out int width, out int height, out byte[] rgba)
        {
            width = height = 0;
            rgba = null;
            byte[] b = input;
            if (b == null || b.Length < 14 || b.Length > 4194304 ||
                b[0] != 'G' || b[1] != 'I' || b[2] != 'F' || b[3] != '8' ||
                (b[4] != '7' && b[4] != '9') || b[5] != 'a') return false;
            int w = Word(b, 6), h = Word(b, 8);
            if (w < 1 || h < 1 || w > 2048 || h > 2048) return false;
            int colors = (b[10] & 128) == 0 ? 0 : 2 << (b[10] & 7);
            int palette = 13, p = 13 + 3 * colors, transparent = -1;
            int blocks = 65536;
            while (p < b.Length && b[p] == 0x21)
            {
                if (p + 2 >= b.Length) return false;
                int label = b[p + 1];
                p += 2;
                if (label == 0xf9)
                {
                    if (p + 5 >= b.Length || b[p] != 4 || b[p + 5] != 0) return false;
                    transparent = (b[p + 1] & 1) != 0 ? b[p + 4] : -1;
                }
                else if (label == 1) transparent = -1; // Plain text consumes the GCE.
                while (p < b.Length && b[p] != 0)
                {
                    if (--blocks < 0) return false;
                    p += 1 + b[p];
                }
                p++;
            }
            if (p + 10 >= b.Length || b[p] != 0x2c) return false;
            int left = Word(b, p + 1), top = Word(b, p + 3);
            int fw = Word(b, p + 5), fh = Word(b, p + 7), flags = b[p + 9];
            if (fw == 0 || fh == 0 || left + fw > w || top + fh > h) return false;
            p += 10;
            if ((flags & 128) != 0)
            {
                palette = p;
                colors = 2 << (flags & 7);
                p += 3 * colors;
            }
            if (colors == 0 || p >= b.Length || b[p] < 2 || b[p] > 8) return false;
            int min = b[p++], length = 0;
            byte[] data = new byte[b.Length - p + 2];
            while (p < b.Length && b[p] != 0)
            {
                int n = b[p++];
                if (--blocks < 0 || p + n > b.Length) return false;
                Buffer.BlockCopy(b, p, data, length, n);
                p += n;
                length += n;
            }
            if (p >= b.Length || length == 0) return false;

            int[] rows = new int[fh];
            int[] starts = { 0, 4, 2, 1 }, steps = { 8, 8, 4, 2 };
            int row = 0;
            if ((flags & 64) != 0)
            {
                for (int pass = 0; pass < 4; pass++)
                    for (int y = starts[pass]; y < fh; y += steps[pass]) rows[row++] = y;
            }
            else for (int y = 0; y < fh; y++) rows[y] = y;
            byte[] pixels = new byte[w * h * 4];
            if (transparent < 0 && (b[10] & 128) != 0 && b[11] < (2 << (b[10] & 7)) &&
                (w != fw || h != fh))
            {
                int bg = 13 + b[11] * 3;
                for (int j = 0; j < pixels.Length; j += 4)
                {
                    pixels[j] = b[bg]; pixels[j + 1] = b[bg + 1];
                    pixels[j + 2] = b[bg + 2]; pixels[j + 3] = 255;
                }
            }
            int[] prefix = new int[4096];
            byte[] suffix = new byte[4096], stack = new byte[4097];
            int clear = 1 << min, next = clear + 2, bits = min + 1, last = -1;
            int bit = 0, count = 0, budget = 2 * fw * fh + 65536;
            byte first = 0;
            while (bit + bits <= length * 8 && --budget >= 0)
            {
                int i = bit >> 3;
                int code = ((data[i] | data[i + 1] << 8 | data[i + 2] << 16) >> (bit & 7))
                           & ((1 << bits) - 1);
                bit += bits;
                if (code == clear) { next = clear + 2; bits = min + 1; last = -1; continue; }
                if (code == clear + 1)
                {
                    if (count != fw * fh) return false;
                    width = w; height = h; rgba = pixels;
                    return true;
                }
                if (code > next || (last < 0 && code >= clear)) return false;
                int current = code, depth = 0;
                if (code == next) { stack[depth++] = first; current = last; }
                while (current >= clear)
                {
                    if (current >= next || current < clear + 2 || depth >= 4096) return false;
                    stack[depth++] = suffix[current];
                    current = prefix[current];
                }
                first = (byte)current;
                stack[depth++] = first;
                if (depth > fw * fh - count) return false;
                while (depth > 0)
                {
                    int index = stack[--depth];
                    int dest = 4 * ((top + rows[count / fw]) * w + left + count % fw);
                    count++;
                    if (index == transparent) continue;
                    if (index >= colors) return false;
                    int src = palette + 3 * index;
                    pixels[dest] = b[src]; pixels[dest + 1] = b[src + 1];
                    pixels[dest + 2] = b[src + 2]; pixels[dest + 3] = 255;
                }
                if (last >= 0 && next < 4096)
                {
                    prefix[next] = last;
                    suffix[next++] = first;
                    if (next == 1 << bits && bits < 12) bits++;
                }
                last = code;
            }
            return false;
        }
    }
}
