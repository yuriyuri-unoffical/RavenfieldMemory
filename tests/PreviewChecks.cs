// Compile with src/PreviewImages.cs using the same references as QueueTests.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RavenfieldMemory;
using UnityEngine;

static class PreviewChecks
{
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs ev) {
            foreach (string dir in args.Take(2))
            {
                string dll = Path.Combine(dir, new AssemblyName(ev.Name).Name + ".dll");
                if (File.Exists(dll)) return Assembly.LoadFrom(dll);
            }
            return null;
        };
        Check();
    }

    static void Require(bool condition)
    {
        if (!condition) throw new Exception("Preview regression");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Check()
    {
        var decode = typeof(PreviewImages).GetMethod("Decode");
        ILGenerator gen;
        var body = PatchProcessor.GetOriginalInstructions(decode, out gen);
        var load = typeof(ImageConversion).GetMethod("LoadImage",new[] {typeof(Texture2D),typeof(byte[]),typeof(bool)});
        int at = body.FindIndex(i => i.Calls(load));
        Require(at > 0 && body[at-1].LoadsConstant(1));
        foreach (var target in new [] { AccessTools.DeclaredMethod(typeof(MapEntryData),"GetOrLoadImage"), AccessTools.DeclaredMethod(typeof(CustomMapEntry),"LoadMetaData") })
        {
            var code = PatchProcessor.GetOriginalInstructions(target, out gen);
            var result = PreviewImages.Rewrite(code).ToList();
            Require(result.Count == code.Count && result.Count(i => i.Calls(decode)) == 1);
            int slot = result.FindIndex(i => i.Calls(decode));
            Require(slot > 1 && code[slot].Calls(typeof(ImageConversion).GetMethod("LoadImage",new[] {typeof(Texture2D),typeof(byte[])})));
            Require(code.Where((x,i) => !ReferenceEquals(result[i],x)).Count() == 1);
            foreach(var invalid in new[] {code.Concat(code),result,code.Skip(slot)})
            {
                bool refused = false;
                try { PreviewImages.Rewrite(invalid).ToList(); } catch(InvalidOperationException) { refused = true; }
                Require(refused);
            }
        }
        var cache = new System.Collections.Generic.Dictionary<int,object>();
        var live = new System.Collections.Generic.HashSet<int>();
        var shared = new object();
        cache[1] = cache[2] = shared;
        Require(PreviewImages.Retire(cache, live) == 0);
        live.Add(2);
        Require(PreviewImages.Retire(cache, live) == 1 && cache.Count == 1 && cache[2] == shared);
        Require(PreviewImages.Retire(cache, live) == 0);
        Console.WriteLine("PASS both map preview decoders, bad IL rejection and stale picker keys");
    }
}
