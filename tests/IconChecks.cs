// Compile this standalone test with src/Icons/IconPath.cs and GifPreview.cs.
// No Unity, game files, images or installed Workshop content required.
using System;
using RavenfieldMemory;

internal static class IconChecks
{
    static void Check(bool value)
    {
        if (!value) throw new InvalidOperationException("Icon test failed");
    }

    // Synthetic container fixtures exercise the preflight, not an image decoder.
    static byte[] Png(int w, int h)
    {
        byte[] data = {
            137,80,78,71,13,10,26,10, 0,0,0,13,73,72,68,82,
            0,0,0,1, 0,0,0,1, 8,6,0,0,0, 0,0,0,0,
            0,0,0,3,73,68,65,84, 120,1,0, 0,0,0,0,
            0,0,0,0,73,69,78,68, 174,66,96,130
        };
        for (int i=0; i<4; ++i)
        {
            data[19-i] = (byte)(w >> (i*8));
            data[23-i] = (byte)(h >> (i*8));
        }
        return data;
    }

    static byte[] Jpeg(int w, int h, bool progressive)
    {
        return new byte[] {
            255,216, 255,225,0,6,255,192,0,0,
            255,(byte)(progressive ? 194 : 192),0,11,8,
            (byte)(h>>8),(byte)h,(byte)(w>>8),(byte)w, 1,1,17,0,
            255,218,0,8,1,1,0,0,63,0, 1,255,0,2,255,217
        };
    }

    static void AllTruncations(byte[] valid)
    {
        Check(IconPath.CanDecode(valid));
        for (int i=0; i<valid.Length; i++)
        {
            byte[] part = new byte[i];
            Array.Copy(valid, part, i);
            Check(!IconPath.CanDecode(part));
        }
    }

    static void CheckDrives(string path)
    {
        Func<string,uint> fixedDrive = delegate(string root) { return root == "C:\\" ? 3u : 4u; };
        Check(IconPath.IsLocal(path, fixedDrive));
        Check(IconPath.IsLocal("C:/sample # 50%/icon.png", fixedDrive));
        Check(!IconPath.IsLocal(@"Z:\Mapped\icon.png", fixedDrive));
        Check(!IconPath.IsLocal(path, delegate { throw new NotSupportedException(); }));
        foreach (string invalid in new[] { null, "", "relative/icon.png", @"C:icon.png",
            @"\\server\share\icon.png", @"\\?\C:\icon.png", @"\\.\C:\icon.png",
            @"C:\..\icon.png", @"C:\.\icon.png", @"C:\NUL.txt\icon.png",
            @"C:\COM1\icon.png", @"C:\bad.\icon.png", @"C:\a:stream\icon.png",
            @"C:\a\\icon.png", "C:/bad\nname/icon.png" })
            Check(!IconPath.IsLocal(invalid, delegate { return 3u; }));
        string systemRoot = System.IO.Path.GetPathRoot(Environment.SystemDirectory);
        Check(IconPath.IsLocal(systemRoot + path.Substring(3)));
    }

    static void CheckContainers()
    {
        Check(!IconPath.CanDecode(null));
        Check(!IconPath.CanDecode(new byte[80]));
        AllTruncations(Png(4096, 1024));
        AllTruncations(Jpeg(1024, 4096, false));
        AllTruncations(Jpeg(2048, 2048, true));
        Check(!IconPath.CanDecode(Png(0, 2)));
        Check(!IconPath.CanDecode(Png(4097, 1)));
        Check(!IconPath.CanDecode(Png(2048, 2049)));
        Check(!IconPath.CanDecode(Png(Int32.MaxValue, Int32.MaxValue)));
        Check(!IconPath.CanDecode(Png(-1, 1)));
        Check(!IconPath.CanDecode(Jpeg(4096, 1025, true)));
        Check(!IconPath.CanDecode(Jpeg(1, 4097, false)));
        Check(!IconPath.CanDecode(Jpeg(1, 0, false)));
        byte[] bad = Png(1, 1);
        bad[33] = 255;
        Check(!IconPath.CanDecode(bad));
        bad = Jpeg(1, 1, false);
        bad[5] = 0;
        Check(!IconPath.CanDecode(bad));
        bad = Jpeg(1, 1, false);
        bad[11] = 220; // Define-number-of-lines instead of a size-bearing SOF.
        Check(!IconPath.CanDecode(bad));
    }

    static void Main()
    {
        const string path = "C:\\Test Folder\\\u4e2d\u6587 #100%\\icon.png";
        CheckDrives(path);
        CheckContainers();
        var encoded = IconPath.LocalUrl("file://" + path);
        Check(encoded == "file:///C:/Test%20Folder/%E4%B8%AD%E6%96%87%20%23100%25/icon.png");
        Check(new Uri(encoded).LocalPath == path);
        Check(IconPath.LocalUrl(@"file:///C:/x%20y/Icon.PNG") == "file:///C:/x%2520y/Icon.PNG");
        Check(IconPath.LocalUrl("https://example.invalid/icon.png") == null);
        Check(IconPath.LocalUrl("file://server/path/icon.png") == null);
        Check(IconPath.LocalUrl("file://C:/test/icon.png.bak") == null);
        Check(IconPath.LocalUrl("file://C:/../icon.png") == null);
        Check(IconPath.IsMap(".RfL") && IconPath.IsMap(".RFLD") && IconPath.IsMap(".rfs"));
        Check(!IconPath.IsMap(".rfc"));

        // Synthetic 1x1 GIF. LZW stream is clear, palette index zero, stop.
        byte[] image = { 71,73,70,56,57,97, 1,0,1,0,128,0,0, 255,0,0, 0,0,0,
                         44,0,0,0,0,1,0,1,0,0, 2,2,68,1,0,59 };
        int width, height;
        byte[] rgba;
        AllTruncations(image);
        byte[] unusual = (byte[])image.Clone();
        unusual[7] = unusual[9] = 8;
        unusual[6] = unusual[8] = 0;
        Check(IconPath.CanDecode(unusual)); // 2048x2048 canvas.
        unusual[8] = 1;
        Check(!IconPath.CanDecode(unusual));
        unusual = (byte[])image.Clone();
        unusual[24] = 2;
        Check(!IconPath.CanDecode(unusual)); // frame spills outside canvas
        Check(GifPreview.TryDecode(image, out width, out height, out rgba));
        Check(width == 1 && height == 1 && rgba.Length == 4 && rgba[0] == 255 && rgba[3] == 255);
        for (int count=0; count < image.Length-2; ++count)
        {
            byte[] truncated = new byte[count];
            Array.Copy(image, truncated, count);
            Check(!GifPreview.TryDecode(truncated, out width, out height, out rgba));
        }
        image[7] = 8; // 2049 wide
        Check(!IconPath.CanDecode(image));
        Check(!GifPreview.TryDecode(image, out width, out height, out rgba));
        Console.WriteLine("Local path, URL, map, PNG, JPEG, GIF and truncation checks passed");
    }
}
