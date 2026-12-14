// Compile with src/ScriptGuards.cs using the same references as QueueTests.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RavenfieldMemory;
using UnityEngine;

static class RotationChecks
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
        if (!condition) throw new Exception("Unexpected rotation callback");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Check()
    {
        var target = ScriptHook.Target(typeof(CopyRotation), "LateUpdate",typeof(void));
        ILGenerator il;
        var code = PatchProcessor.GetOriginalInstructions(target, out il);
        RotationGuard.Validate(code);
        for(int i=0;i<code.Count;i++)
        {
            var bad = code.ToList();
            bad[i] = new CodeInstruction(OpCodes.Nop);
            bool failed=false;
            try { RotationGuard.Validate(bad); }
            catch (MissingMethodException) { failed=true; }
            Require(failed);
        }
        Console.WriteLine("PASS rotation callback with seven negative controls");
    }
}
namespace RavenfieldMemory
{
    static class Plugin { public const string Verified="01e42e23-7b0e-4530-876b-1f40739138ce"; }
}
