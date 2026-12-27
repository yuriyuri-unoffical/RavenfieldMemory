// Verify the real managed call site in isolation. No Unity scene or native animation calls.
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

    static void Reject(IEnumerable<CodeInstruction> wrong)
    {
        try { AnimationFallback.Rewrite(wrong).ToList(); }
        catch (MissingMethodException) { return; }
        throw new InvalidOperationException("Unsupported animation IL accepted");
    }

    static List<CodeInstruction> Shift(List<CodeInstruction> source)
    {
        var result = new List<CodeInstruction> { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Pop) };
        foreach (var op in source)
        {
            var nop = new CodeInstruction(OpCodes.Nop);
            nop.labels.AddRange(op.labels);
            result.Add(nop);
            var copy = new CodeInstruction(op);
            copy.labels.Clear();
            result.Add(copy);
        }
        return result;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run()
    {
        var target = typeof(Actor).GetMethod("CenterPosition", Type.EmptyTypes);
        Check(StartupPolicy.VerifiedBuild(target.Module.ModuleVersionId), "Unknown game build");
        var original = typeof(ActiveRaggy).GetMethod("HumanBoneTransformAnimated");
        var animator = AccessTools.DeclaredField(typeof(ActiveRaggy), "animator");
        ILGenerator il;
        var callee = PatchProcessor.GetOriginalInstructions(original, out il);
        AnimationFallback.ValidateRig(callee);
        AnimationFallback.ValidateRig(Shift(callee));
        var before = PatchProcessor.GetOriginalInstructions(target, out il);
        var helper = typeof(AnimationFallback).GetMethod("AnimatedSpine");
        foreach (var input in new[] { before, Shift(before) })
        {
            int site = input.FindIndex(c => c.Calls(original));
            int spine = input.FindLastIndex(site, c => c.LoadsConstant((int)HumanBodyBones.Spine));
            var after = AnimationFallback.Rewrite(input).ToList();
            Check(after.Count == input.Count + 2 && after[spine].opcode == OpCodes.Dup &&
                after[site].LoadsField(animator) && after[site+1].opcode == OpCodes.Ldarg_0 &&
                after[site+2].Calls(helper) && input.Where((c,i) => i != spine && i != site)
                    .SequenceEqual(after.Where((c,i) => i != spine && (i < site || i > site + 2))),
                "Unexpected edited branch");
            Reject(after);
            Reject(input.Concat(input));
        }
        foreach (var op in before.Where(c => c.opcode != OpCodes.Nop))
            Reject(before.Select(c => c == op ? new CodeInstruction(OpCodes.Nop) : c));
        var wrong = Shift(before);
        var jump = wrong.Single(c => c.opcode == OpCodes.Brfalse || c.opcode == OpCodes.Brfalse_S);
        var badTarget = il.DefineLabel();
        jump.operand = badTarget;
        wrong.Last(c => c.opcode == OpCodes.Ret).labels.Add(badTarget);
        Reject(wrong);
        Reject(before.Select(c => c.Calls(original) ? new CodeInstruction(OpCodes.Callvirt, helper) : c));

        // Desktop CLR cannot run Unity's native transform/animation bindings.
        // Verify the actual helper and the stack contract without calling them.
        Check(helper.IsStatic && helper.ReturnType == typeof(Transform) &&
            helper.GetParameters().Select(p => p.ParameterType).SequenceEqual(
                new[] { typeof(ActiveRaggy), typeof(Animator), typeof(Actor) }), "Unexpected helper signature");
        var both = new List<CodeInstruction>();
        foreach (var id in new[] { HumanBodyBones.Spine, HumanBodyBones.Head })
        {
            both.Add(new CodeInstruction(OpCodes.Ldarg_0));
            both.Add(new CodeInstruction(OpCodes.Ldfld, typeof(Actor).GetField("ragdoll")));
            both.Add(new CodeInstruction(OpCodes.Ldc_I4_S, (sbyte)id));
            both.Add(new CodeInstruction(OpCodes.Callvirt, original));
            both.Add(new CodeInstruction(OpCodes.Callvirt, typeof(Transform).GetProperty("position").GetGetMethod()));
            both.Add(new CodeInstruction(id == HumanBodyBones.Head ? OpCodes.Stloc_1 : OpCodes.Stloc_0));
        }
        both.Add(new CodeInstruction(OpCodes.Ldloc_0));
        both.Add(new CodeInstruction(OpCodes.Ldloc_1));
        both.Add(new CodeInstruction(OpCodes.Ldc_R4, 0.65f));
        both.Add(new CodeInstruction(OpCodes.Call, typeof(Vector3).GetMethod("Lerp")));
        var blended = AnimationFallback.Rewrite(both).ToList();
        var head = typeof(AnimationFallback).GetMethod("AnimatedHead");
        Check(blended.Count == both.Count + 4 && blended[5].Calls(helper) && blended[13].Calls(head) &&
            blended.Skip(14).SequenceEqual(both.Skip(10)), "HavenM blend or bone order changed");
        Reject(both.Take(both.Count - 1));
        Reject(both.Select((op,i) => i == 8 ? both[2] : op));
        Reject(both.Select((op,i) => i == 13 ? both[12] : op));
        var common = AccessTools.DeclaredMethod(typeof(AnimationFallback), "AnimatedBone");
        foreach (var method in new[] { helper, head })
        {
            var route = PatchProcessor.GetOriginalInstructions(method, out il);
            Check(route.Any(c => c.Calls(common)) && route.Any(c => c.LoadsConstant(
                (int)(method == helper ? HumanBodyBones.Spine : HumanBodyBones.Head))), "Wrong bone fallback");
        }
        var body = PatchProcessor.GetOriginalInstructions(common, out il);
        foreach (var getter in new[] { typeof(Animator).GetProperty("avatar"), typeof(Avatar).GetProperty("isHuman"),
            typeof(Avatar).GetProperty("isValid"), typeof(Component).GetProperty("transform") })
            Check(body.Any(c => c.Calls(getter.GetGetMethod())), "Missing check or fallback");
        Check(body.Any(c => c.Calls(original)), "Original bone lookup lost");
        Console.WriteLine("PASS animated center IL and helper, unchanged ragdoll branch and invalid IL rejection");
    }
}
