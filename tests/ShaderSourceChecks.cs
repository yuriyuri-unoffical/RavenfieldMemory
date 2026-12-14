// Compile with src/ShaderSource.cs and src/ShaderReuse.cs using the same references as QueueTests.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RavenfieldMemory;
using UnityEngine;

static class ShaderSourceChecks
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
        if (!condition) throw new Exception("Unexpected shader source match");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Check()
    {
        var type = typeof(ModContentInformation);
        var factory = AccessTools.DeclaredMethod(type, "ContentAssetBundleOfMod", new[] { typeof(string), typeof(ModInformation) });
        Require(factory != null && factory.IsStatic && factory.ReturnType == type);
        foreach (var method in new[] { AccessTools.DeclaredMethod(typeof(LoadModWorker), "LoadContentFile"),
            AccessTools.EnumeratorMoveNext(AccessTools.DeclaredMethod(typeof(LoadModWorker), "LoadContentFileAsync")) })
        {
            ILGenerator il;
            var code = PatchProcessor.GetOriginalInstructions(method, out il);
            int create = code.FindIndex(x => x.Calls(factory));
            int load = code.FindIndex(x => x.operand is MethodInfo && ((MethodInfo)x.operand).DeclaringType == typeof(AssetBundle)
                && ((MethodInfo)x.operand).Name.StartsWith("LoadFromFile", StringComparison.Ordinal));
            Require(create >= 0 && load > create);
        }
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".rfc");
        var fi = new FileInfo(path);
        var owner = (ModInformation)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(ModInformation));
        var obj = (ModContentInformation)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(type);
        var field = AccessTools.DeclaredField(type, "_sourceMod");
        field.SetValue(obj, owner);
        try
        {
            File.WriteAllText(path,"sample");
            string initial;
            using (var f = fi.OpenRead()) initial = ShaderIndex.Digest(f);
            var stamp = fi.LastWriteTimeUtc;
            ShaderSource.Initialize();
            ShaderSource.Remember(path, owner, obj, false);
            Require(!ShaderSource.Matches(obj, fi, initial));
            ShaderSource.Remember(path, owner, obj, true);
            Require(ShaderSource.Matches(obj, fi, initial));
            field.SetValue(obj,null);
            Require(!ShaderSource.Matches(obj, fi, initial));
            field.SetValue(obj,owner);
            File.WriteAllText(path,"change");
            File.SetLastWriteTimeUtc(path,stamp);
            using (var f = fi.OpenRead()) Require(!ShaderSource.Matches(obj, fi, ShaderIndex.Digest(f)));
            File.WriteAllText(path,"sample");
            File.SetLastWriteTimeUtc(path,stamp);
            Require(ShaderSource.Matches(obj, fi, initial));
            File.WriteAllText(path+".patch","patch");
            Require(!ShaderSource.Matches(obj, fi, initial));
            ShaderSource.Shutdown();
            File.Delete(path + ".patch");
            Require(!ShaderSource.Matches(obj, fi, initial));
        }
        finally
        {
            File.Delete(path+".patch");
            File.Delete(path);
            ShaderSource.Shutdown();
        }
        Console.WriteLine("PASS both loader contexts, owner, changed source, patch, same size and timestamp");
    }
}
