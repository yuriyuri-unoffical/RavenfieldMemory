// Compile with src/ScriptGuards.cs using the same references as QueueTests.
using System;
using System.Collections.Generic;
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

    static void Reject(IEnumerable<CodeInstruction> invalid)
    {
        try { RotationGuard.Validate(invalid.ToList()); }
        catch (MissingMethodException) { return; }
        throw new Exception("Invalid rotation callback accepted");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Check()
    {
        var target = ScriptHook.Target(typeof(CopyRotation), "LateUpdate",typeof(void));
        if (!StartupPolicy.VerifiedBuild(target.Module.ModuleVersionId)) throw new NotSupportedException();
        ILGenerator il;
        var code = PatchProcessor.GetOriginalInstructions(target, out il);
        RotationGuard.Validate(code);
        var shifted = new List<CodeInstruction> { new CodeInstruction(OpCodes.Ldc_I4_0), new CodeInstruction(OpCodes.Pop) };
        foreach (var c in code) { shifted.Add(new CodeInstruction(OpCodes.Nop)); shifted.Add(c); }
        RotationGuard.Validate(shifted);
        foreach (var op in code.Where(c => c.opcode != OpCodes.Nop))
            Reject(code.Select(c => c == op ? new CodeInstruction(OpCodes.Nop) : c));
        Reject(code.Concat(code));
        Reject(new[] { new CodeInstruction(OpCodes.Br_S, il.DefineLabel()) }.Concat(code));
        Reject(new[] { new CodeInstruction(OpCodes.Call, typeof(GC).GetMethod("Collect",Type.EmptyTypes)) }.Concat(code));
        var set = typeof(Transform).GetProperty("rotation").GetSetMethod();
        var wrong = typeof(Transform).GetProperty("localRotation").GetSetMethod();
        Reject(code.Select(c => c.Calls(set) ? new CodeInstruction(OpCodes.Callvirt, wrong) : c));
        Console.WriteLine("PASS shifted rotation callback, no skipped side effects, duplicate and invalid IL rejection");
    }
}
