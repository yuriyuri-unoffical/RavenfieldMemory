using System;
using System.IO;
using System.Text;
using RavenfieldMemory;

internal static class ShaderReuseChecks
{
    static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException();
    }

    static ShaderIndex Parse(string input, string checksum)
    {
        var payload = Encoding.ASCII.GetBytes(input);
        using (var stream = new MemoryStream(payload))
            return ShaderIndex.Parse(payload, checksum ?? ShaderIndex.Digest(stream));
    }

    static void Reject(string text, string sum = null)
    {
        try { Parse(text, sum); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("accepted ambiguous or invalid manifest");
    }

    static void Main(string[] args)
    {
        var a = new string('a', 64);
        var b = new string('b', 64);
        var group = new string('c', 64);
        var binding = ShaderIndex.Key("MaterialA", "Unlit/Texture");
        Check(binding == "395cc07716c5c1249d357819911e3217ada381a8c6d48702b5343c88b1ad993e");
        Check(ShaderIndex.Key("MaterialA\0", "Unlit/Texture") == "");
        Check(ShaderIndex.Key("MaterialA", "") == "");
        Check(binding != ShaderIndex.Key("materiala", "Unlit/Texture"));
        Check(binding != ShaderIndex.Key("MaterialA", "Unlit/Color"));
        const string header = "RFM-SHADER-1\n";
        string row = "\t" + binding + "\t" + group + "\t3072\n";
        var good = header + a + row + b + row;
        var result = Parse(good, null);
        Check(result.Packets.Count == 2 && result.Packets[a][binding].Group == group &&
            result.Packets[b][binding].Bytes == 3072 && !result.Packets.ContainsKey(group));
        Reject(good, a);
        Reject(good, "invalid");
        Reject(good.TrimEnd());
        Reject(header);
        Reject(good.Replace("RFM-SHADER-1", "RFM-SHADER-2"));
        Reject(header + a + row);
        Reject(header + a + row + a + row.Replace(binding, b));
        Reject(header + a + row + b + row.Replace("3072", "4096"));
        Reject(header + a + row + b + row.Replace(group, b));
        Reject(good + a + row);
        Reject(good + a + row.Replace(group, b));
        Reject(good.Replace(a, a.ToUpperInvariant()));
        Reject(good.Replace(a, new string('x', 64)));
        Reject(good.Replace("3072", "0"));
        Reject(good.Replace("3072", "-1"));
        Reject(good.Replace("3072", "100663297"));
        Reject(good.Replace("3072", "9999999999999999"));
        foreach (string file in args)
            Console.WriteLine("Shader index packets=" + ShaderIndex.Read(file).Packets.Count);
        Console.WriteLine("Shader reuse index checks passed");
    }
}
