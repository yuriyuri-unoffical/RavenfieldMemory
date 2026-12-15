// Validate the one modified game call without starting Unity.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RavenfieldMemory;
using UnityEngine.Events;

static class SceneResourcesILChecks
{
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs ev) {
            foreach (var dir in args.Take(2))
            {
                var path = Path.Combine(dir, new AssemblyName(ev.Name).Name + ".dll");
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

    static void Reject(IEnumerable<CodeInstruction> input)
    {
        try { SceneResources.PreviewStart(input).ToList(); }
        catch (MissingMethodException) { return; }
        throw new InvalidOperationException("Unsupported preview IL accepted");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run()
    {
        var target = AccessTools.DeclaredMethod(typeof(PreviewCamera), "Start", Type.EmptyTypes);
        if (!StartupPolicy.VerifiedBuild(target.Module.ModuleVersionId))
            throw new NotSupportedException("Unknown game build");
        ILGenerator il;
        var before = PatchProcessor.GetOriginalInstructions(target, out il);
        var add = typeof(UnityEvent<int,int>).GetMethod("AddListener");
        var helper = typeof(SceneResources).GetMethod("SubscribePreview");
        var shifted = new List<CodeInstruction> { new CodeInstruction(OpCodes.Ldc_I4_0), new CodeInstruction(OpCodes.Pop) };
        foreach (var c in before) { shifted.Add(new CodeInstruction(OpCodes.Nop)); shifted.Add(c); }
        foreach (var input in new[] { before, shifted })
        {
            var after = SceneResources.PreviewStart(input).ToList();
            int site = input.FindIndex(c => c.Calls(add));
            if (after.Count != input.Count || site < 0 ||
                !input.Where((c,i) => i != site).SequenceEqual(after.Where((c,i) => i != site)) ||
                !after[site].Calls(helper) || after[site].opcode != OpCodes.Call)
                throw new InvalidOperationException("Unexpected PreviewCamera.Start rewrite");
            Reject(after);
            Reject(input.Concat(input));
        }
        foreach (var op in before.Where(c => c.opcode != OpCodes.Nop))
            Reject(before.Select(c => c == op ? new CodeInstruction(OpCodes.Nop) : c));
        Reject(before.Select(c => c.opcode == OpCodes.Ldftn ? new CodeInstruction(OpCodes.Ldftn, target) : c));
        Reject(new[] { new CodeInstruction(OpCodes.Br_S, il.DefineLabel()) }.Concat(before));
        Console.WriteLine("PASS PreviewCamera.Start call site, untouched setup and incompatible IL rejection");
    }
}
