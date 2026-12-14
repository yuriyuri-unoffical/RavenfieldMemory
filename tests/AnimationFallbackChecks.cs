// Verify the real managed call site in isolation. No Unity scene or native animation calls.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RavenfieldMemory;
using UnityEngine;

static class AnimationFallbackChecks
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

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run()
    {
        var target = typeof(Actor).GetMethod("CenterPosition", Type.EmptyTypes);
        Check(target.Module.ModuleVersionId == new Guid("01e42e23-7b0e-4530-876b-1f40739138ce"), "Unknown game build");
        var original = typeof(ActiveRaggy).GetMethod("HumanBoneTransformAnimated");
        var animator = AccessTools.DeclaredField(typeof(ActiveRaggy), "animator");
        ILGenerator il;
        var callee = PatchProcessor.GetOriginalInstructions(original, out il);
        Check(callee.Count == 5 && callee[1].LoadsField(animator) &&
            callee[3].Calls(typeof(Animator).GetMethod("GetBoneTransform")), "Unexpected rig implementation");
        var before = PatchProcessor.GetOriginalInstructions(target, out il);
        var after = AnimationFallback.Rewrite(before).ToList();
        Check(before.Count == 16 && after.Count == 18 && before[13].Calls(original) &&
            before.Take(12).SequenceEqual(after.Take(12)) && before.Skip(14).SequenceEqual(after.Skip(16)) &&
            after[12].opcode == OpCodes.Dup && after[13].LoadsField(animator) &&
            after[14].opcode == OpCodes.Ldarg_0 &&
            after[15].Calls(typeof(AnimationFallback).GetMethod("AnimatedSpine")), "Unexpected edited branch");
        foreach (int index in new[] { 2, 3, 7, 8, 12, 13, 14, -1 })
        {
            var wrong = index < 0 ? after : before.ToList();
            if (index >= 0) wrong[index] = new CodeInstruction(OpCodes.Nop);
            try { AnimationFallback.Rewrite(wrong).ToList(); }
            catch (MissingMethodException) { continue; }
            throw new InvalidOperationException("Unsupported IL accepted");
        }

        // Desktop CLR cannot run Unity's native transform/animation bindings.
        // Verify the actual helper and the stack contract without calling them.
        var helper = (MethodInfo)after[15].operand;
        Check(helper.IsStatic && helper.ReturnType == typeof(Transform) &&
            helper.GetParameters().Select(p => p.ParameterType).SequenceEqual(
                new[] { typeof(ActiveRaggy), typeof(Animator), typeof(Actor) }), "Unexpected helper signature");
        var body = PatchProcessor.GetOriginalInstructions(helper, out il);
        foreach (var getter in new[] { typeof(Animator).GetProperty("avatar"), typeof(Avatar).GetProperty("isHuman"),
            typeof(Avatar).GetProperty("isValid"), typeof(Component).GetProperty("transform") })
            Check(body.Any(c => c.Calls(getter.GetGetMethod())), "Missing check or fallback");
        Check(body.Any(c => c.Calls(original)), "Original bone lookup lost");
        Console.WriteLine("PASS animated center IL and helper, unchanged ragdoll branch and invalid IL rejection");
    }
}
