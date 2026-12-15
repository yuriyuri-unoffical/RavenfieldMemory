// Isolated managed process. No player initialization, game content or native Unity calls.
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using BepInEx.Logging;
using HarmonyLib;
using RavenfieldMemory;

static class ObjectCacheChecks
{
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs ev) {
            foreach (string dir in args.Take(2))
            {
                string path = Path.Combine(dir, new AssemblyName(ev.Name).Name + ".dll");
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        try { Run(); }
        catch (Exception ex)
        {
            for (Exception e = ex; e != null; e = e.InnerException)
                Console.Error.WriteLine(e.GetType().Name + " " + e.Message);
            Environment.ExitCode = 1;
        }
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static void OtherPatch() { }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run()
    {
        var cache = typeof(Lua.ObjectCache);
        Check(StartupPolicy.VerifiedBuild(cache.Module.ModuleVersionId), "Unknown game build");
        var clean = AccessTools.DeclaredMethod(cache, "Clean", Type.EmptyTypes);
        ILGenerator generator;
        var original = PatchProcessor.GetOriginalInstructions(clean, out generator);
        var rewritten = ObjectCacheFix.Rewrite(original).ToList();
        int i = original.FindIndex(c => c.opcode == OpCodes.Box);
        Check(original.Count == rewritten.Count && i >= 0 && original[i].opcode == OpCodes.Box &&
            original.Zip(rewritten, (a,b) => ReferenceEquals(a,b) ? 0 : 1).Sum() == 1 &&
            rewritten[i].LoadsField(AccessTools.DeclaredField((Type)original[i].operand, "obj")), "Unexpected edit");
        var broken = original.ToList();
        broken[i+6] = new CodeInstruction(OpCodes.Nop);
        var alternate = clean.GetMethodBody().LocalVariables.Last(v => v.LocalType == (Type)original[i].operand);
        var shifted = original.ToList();
        shifted[i-1] = new CodeInstruction(OpCodes.Ldloc, alternate);
        shifted[i+4] = new CodeInstruction(OpCodes.Ldloc_S, alternate);
        shifted.Insert(0, new CodeInstruction(OpCodes.Nop));
        Check(ObjectCacheFix.Rewrite(shifted).ElementAt(i+1).LoadsField(AccessTools.DeclaredField(alternate.LocalType, "obj")),
            "Matching key reads in another local slot were rejected");
        var mismatch = original.ToList();
        mismatch[i+4] = new CodeInstruction(OpCodes.Ldloc, alternate);
        var wrongType = original.ToList();
        wrongType[i-1] = wrongType[i+4] = new CodeInstruction(OpCodes.Ldloc_0);
        var wrongField = original.ToList();
        wrongField[i+3] = new CodeInstruction(OpCodes.Nop);
        foreach (var invalid in new[] { rewritten, broken, mismatch, wrongType, wrongField, original.Concat(original).ToList() })
        {
            try { ObjectCacheFix.Rewrite(invalid).ToList(); }
            catch (MissingMethodException) { continue; }
            throw new InvalidOperationException("Unexpected or duplicate IL accepted");
        }

        // Unity's managed Object() in this build starts with a zero cached pointer.
        // Its wrapper remains a live CLR object while testing false in Unity.
        var dead = new UnityEngine.Object();
        var plain = new Lua.ScriptEvent();
        var proxy = new object();
        var type = typeof(ObjectCacheChecks);
        Check(!ReferenceEquals(dead, null) && !dead, "Missing Unity null semantics");
        Lua.ObjectCache.Add(type, dead, proxy);
        Lua.ObjectCache.Add(type, plain, proxy);
        Lua.ObjectCache.Clean();
        Check(ReferenceEquals(Lua.ObjectCache.Get(type, dead), proxy), "Original bug not reproduced");

        var logger = new ManualLogSource("ObjectCacheChecks");
        const string otherId = "org.ravenfield.memory.tests.existing";
        var other = new Harmony(otherId);
        try
        {
            other.Patch(clean, prefix: new HarmonyMethod(typeof(ObjectCacheChecks), "OtherPatch"));
            bool refused = false;
            try { ObjectCacheFix.Install(logger); }
            catch (InvalidOperationException) { refused = true; }
            Check(refused, "Conflicting patch failure was swallowed");
            var owners = Harmony.GetPatchInfo(clean).Owners;
            Check(owners.Count == 1 && owners.Contains(otherId), "Conflicting patch was modified");
        }
        finally { other.UnpatchSelf(); }

        try
        {
            ObjectCacheFix.Install(logger);
            ObjectCacheFix.Install(logger);
            Check(Harmony.GetPatchInfo(clean).Transpilers.Count == 1, "Expected one transpiler");
            var cleaner = AccessTools.DeclaredMethod(typeof(Lua.ScriptEngine), "CleanObjectCache", Type.EmptyTypes);
            var state = AccessTools.EnumeratorMoveNext(cleaner).DeclaringType;
            Check(state.DeclaringType == typeof(Lua.ScriptEngine), "Unexpected cache iterator");
            var routine = (IEnumerator)Activator.CreateInstance(state, 0);
            var delay = AccessTools.DeclaredField(typeof(UnityEngine.WaitForSeconds), "m_Seconds");
            var entries = (IDictionary)AccessTools.DeclaredField(cache, "cache").GetValue(null);
            for (int tick=0; tick<3; tick++)
            {
                Lua.ObjectCache.Add(type, dead, proxy);
                Lua.ObjectCache.Add(type, new object(), dead);
                // Model a collected proxy without depending on GC timing.
                var expired = new object();
                Lua.ObjectCache.Add(type, new object(), expired);
                entries.Values.Cast<WeakReference>().Single(w => ReferenceEquals(w.Target, expired)).Target = null;
                Check(entries.Count == 4, "Invalid fixture");
                Check(routine.MoveNext() && (float)delay.GetValue(routine.Current) == 10f, "Unexpected wait");
                Check(entries.Count == 1 && Lua.ObjectCache.Get(type, dead) == null &&
                    ReferenceEquals(Lua.ObjectCache.Get(type, plain), proxy), "Cache semantics");
            }
        }
        finally { ObjectCacheFix.Shutdown(); }
        Lua.ObjectCache.Add(type, dead, proxy);
        clean.Invoke(null, null);
        Check(ReferenceEquals(Lua.ObjectCache.Get(type, dead), proxy), "Original not restored");
        GC.KeepAlive(proxy);
        Console.WriteLine("PASS Lua cache IL, patch conflict, dead wrappers, live ScriptEvent key, repeated 10 s waits and restoration");
    }
}
