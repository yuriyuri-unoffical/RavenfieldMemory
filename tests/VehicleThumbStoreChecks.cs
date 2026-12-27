using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using RavenfieldMemory;

static class VehicleThumbStoreChecks
{
    static void Check(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }

    static byte[] Png(int width, Color color)
    {
        using (var bitmap = new Bitmap(width, VehicleThumbStore.Size))
        using (var stream = new MemoryStream())
        {
            bitmap.SetPixel(0, 0, color);
            bitmap.Save(stream, ImageFormat.Png);
            return stream.ToArray();
        }
    }

    static void Main()
    {
        string temp = Path.Combine(Path.GetDirectoryName(typeof(VehicleThumbStoreChecks).Assembly.Location),
            "thumb-check-" + Guid.NewGuid().ToString("N"));
        string folder = Path.Combine(temp, "trial", "thumbs", "v1");
        string key = Path.Combine(temp, "trial", "v2", "abcdef-1234");
        string path = VehicleThumbStore.PathFor(folder, key, 14);
        var views = new[] {
            path, VehicleThumbStore.SkinPath(folder, key, 14, -1),
            VehicleThumbStore.SkinPath(folder, key, 14, 0), VehicleThumbStore.SkinPath(folder, key, 14, 1),
            VehicleThumbStore.SkinPath(folder, key, 15, 1), VehicleThumbStore.SkinPath(folder, key + "a", 14, 1)
        };
        Check(views.Distinct(StringComparer.OrdinalIgnoreCase).Count() == views.Length &&
            views.All(x => x != null && x.StartsWith(folder)) && VehicleThumbStore.SkinPath(folder, key, 0, 2) == null &&
            VehicleThumbStore.SkinPath(folder, null, 0, 0) == null && VehicleThumbStore.SkinPath(folder, key, -1, 0) == null,
            "skin cache collisions between renderers, teams, indices, RFC revisions or vehicles");
        Check(path == Path.Combine(folder, "abcdef-1234_14.png") &&
            path != VehicleThumbStore.PathFor(folder, key + "1", 14), "cache identity or RFC update");
        var original = Png(VehicleThumbStore.Size, Color.Red);
        var replacement = Png(VehicleThumbStore.Size, Color.Blue);
        try
        {
            Check(VehicleThumbStore.Read(path) == null, "empty cache is not a miss");
            Check(VehicleThumbStore.Write(path, original) && VehicleThumbStore.Read(path).SequenceEqual(original),
                "new atomic thumbnail or read-back");
            File.SetAttributes(path, FileAttributes.ReadOnly);
            try
            {
                Check(!VehicleThumbStore.Write(path, replacement) && VehicleThumbStore.Read(path).SequenceEqual(original),
                    "read-only destination lost its original image");
            }
            finally { File.SetAttributes(path, FileAttributes.Normal); }
            Check(VehicleThumbStore.Write(path, replacement) &&
                VehicleThumbStore.BeginRead(path).Result.SequenceEqual(replacement), "atomic replacement");
            Check(!VehicleThumbStore.Write(path, Png(512, Color.Red)) &&
                !VehicleThumbStore.Write(path, new byte[1024 * 1024]), "invalid thumbnail size accepted");
            original[original.Length - 1] ^= 0xFF;
            File.WriteAllBytes(path, original);
            Check(VehicleThumbStore.Read(path) == null && !VehicleThumbStore.Write(path, original), "corrupt PNG accepted");
            File.WriteAllBytes(path, new byte[1024 * 1024]);
            Check(VehicleThumbStore.Read(path) == null, "oversize PNG read");
            Check(Directory.GetFiles(temp, "*", SearchOption.AllDirectories).SequenceEqual(new[] { path }),
                "failed write left a temporary or hot file");
            Console.WriteLine("PASS vehicle and skin thumbnail keys, atomic replacement, read-only behavior, CRC and size validation");
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
    }
}
