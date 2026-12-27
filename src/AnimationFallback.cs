using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace RavenfieldMemory
{
    internal static class AnimationFallback
    {
        const string Owner = "org.ravenfield.memory.animatedcenter";
        static Harmony patches;

        internal static void Install(ManualLogSource logger)
        {
            if (patches != null) return;
            try
            {
                var target = AccessTools.DeclaredMethod(typeof(Actor), "CenterPosition", Type.EmptyTypes);
                if (target == null || target.IsStatic || target.ReturnType != typeof(Vector3))
                    throw new MissingMethodException();
                MethodInfo animated = BoneMethod("HumanBoneTransformAnimated");
                foreach (var method in new[] { target, animated,
                    typeof(Animator).GetMethod("GetBoneTransform", new[] { typeof(HumanBodyBones) }) })
                {
                    if (method == null) throw new MissingMethodException();
                    var existing = Harmony.GetPatchInfo(method);
                    if (existing != null && existing.Owners.Count != 0) throw new InvalidOperationException();
                }
                ILGenerator il;
                ValidateRig(PatchProcessor.GetOriginalInstructions(animated, out il));
                patches = new Harmony(Owner);
                patches.Patch(target, transpiler: new HarmonyMethod(typeof(AnimationFallback), "Rewrite"));
                logger.LogInfo("Animated center fallback enabled");
            }
            catch (Exception ex)
            {
                Shutdown();
                if (logger != null) logger.LogWarning("Animated center fallback unavailable: " + ex.GetType().Name);
                throw;
            }
        }

        static MethodInfo BoneMethod(string name)
        {
            var method = AccessTools.DeclaredMethod(typeof(ActiveRaggy), name, new[] { typeof(HumanBodyBones) });
            if (method == null || method.IsStatic || method.ReturnType != typeof(Transform))
                throw new MissingMethodException(name);
            return method;
        }

        internal static void ValidateRig(List<CodeInstruction> code)
        {
            var get = typeof(Animator).GetMethod("GetBoneTransform", new[] { typeof(HumanBodyBones) });
            var match = new ILMatch(code, OpCodes.Callvirt, get);
            match.Before(OpCodes.Ldarg_1);
            match.Before(OpCodes.Ldfld, AccessTools.DeclaredField(typeof(ActiveRaggy), "animator"));
            match.Before(OpCodes.Ldarg_0);
            match.After(OpCodes.Ret);
            match.Verify(true);
        }

        internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var rig = typeof(Actor).GetField("ragdoll");
            var animator = AccessTools.DeclaredField(typeof(ActiveRaggy), "animator");
            var position = typeof(Transform).GetProperty("position").GetGetMethod();
            var ragdoll = AccessTools.DeclaredMethod(typeof(ActiveRaggy), "IsRagdoll", Type.EmptyTypes);
            if (animator == null || animator.IsStatic || animator.FieldType != typeof(Animator) ||
                rig == null || rig.IsStatic || rig.FieldType != typeof(ActiveRaggy) ||
                ragdoll == null || ragdoll.IsStatic || ragdoll.ReturnType != typeof(bool))
                throw new MissingMethodException("Unexpected Actor.CenterPosition IL");
            var bone = BoneMethod("HumanBoneTransformAnimated");
            var sites = code.FindAll(c => c.Calls(bone));
            if (sites.Count == 2)
            {
                // HavenM computes a blend of Spine and Head, then applies stance/lean.
                // Leave the seated and ragdoll paths and the blend itself untouched.
                int first = code.IndexOf(sites[0]), second = code.IndexOf(sites[1]);
                if (second != first + 6 || first < 3 || second + 6 >= code.Count ||
                    code[second + 3].opcode != OpCodes.Ldloc_0 || code[second + 4].opcode != OpCodes.Ldloc_1 ||
                    code[second + 5].opcode != OpCodes.Ldc_R4 || !code[second + 6].Calls(typeof(Vector3).GetMethod("Lerp")))
                    throw new MissingMethodException("Unexpected two-bone center");
                for (int n = 1; n >= 0; --n)
                {
                    int i = n == 0 ? first : second;
                    var id = n == 0 ? HumanBodyBones.Spine : HumanBodyBones.Head;
                    if (code[i - 3].opcode != OpCodes.Ldarg_0 || !code[i - 2].LoadsField(rig) ||
                        !code[i - 1].LoadsConstant((int)id) || code[i].opcode != OpCodes.Callvirt ||
                        !code[i + 1].Calls(position) || code[i + 2].opcode != (n == 0 ? OpCodes.Stloc_0 : OpCodes.Stloc_1) ||
                        code[i - 1].labels.Count != 0 || code[i].labels.Count != 0 ||
                        code[i - 1].blocks.Count != 0 || code[i].blocks.Count != 0)
                        throw new MissingMethodException("Unexpected animated bone access");
                    code[i - 1] = new CodeInstruction(OpCodes.Dup);
                    code[i] = new CodeInstruction(OpCodes.Ldfld, animator);
                    code.Insert(i + 1, new CodeInstruction(OpCodes.Ldarg_0));
                    code.Insert(i + 2, new CodeInstruction(OpCodes.Call, typeof(AnimationFallback)
                        .GetMethod(n == 0 ? "AnimatedSpine" : "AnimatedHead")));
                }
                return code;
            }
            var match = new ILMatch(code, OpCodes.Callvirt, bone);
            int spine = match.BeforeConstant((int)HumanBodyBones.Spine);
            match.Before(OpCodes.Ldfld, rig);
            int animated = match.Before(OpCodes.Ldarg_0);
            match.Before(OpCodes.Ret);
            match.Before(OpCodes.Callvirt, position);
            match.Before(OpCodes.Callvirt, BoneMethod("HumanBoneTransformRagdoll"));
            match.BeforeConstant((int)HumanBodyBones.Spine);
            match.Before(OpCodes.Ldfld, rig);
            match.Before(OpCodes.Ldarg_0);
            match.BeforeFalseBranch(animated);
            match.Before(OpCodes.Callvirt, ragdoll);
            match.Before(OpCodes.Ldfld, rig);
            match.Before(OpCodes.Ldarg_0);
            match.After(OpCodes.Callvirt, position);
            match.After(OpCodes.Ret);
            match.Verify();

            // Only the animated branch. Read the same private field as the game,
            // even when the public Actor.animator points at a different rig.
            code[spine] = new CodeInstruction(code[spine]) { opcode = OpCodes.Dup, operand = null };
            code[match.Site] = new CodeInstruction(code[match.Site]) { opcode = OpCodes.Ldfld, operand = animator };
            code.Insert(match.Site + 1, new CodeInstruction(OpCodes.Ldarg_0));
            code.Insert(match.Site + 2, new CodeInstruction(OpCodes.Call, typeof(AnimationFallback).GetMethod("AnimatedSpine")));
            return code;
        }

        public static Transform AnimatedSpine(ActiveRaggy rig, Animator animator, Actor actor)
        {
            return AnimatedBone(rig, animator, actor, HumanBodyBones.Spine);
        }

        public static Transform AnimatedHead(ActiveRaggy rig, Animator animator, Actor actor)
        {
            return AnimatedBone(rig, animator, actor, HumanBodyBones.Head);
        }

        static Transform AnimatedBone(ActiveRaggy rig, Animator animator, Actor actor, HumanBodyBones bone)
        {
            if (!actor) return rig.HumanBoneTransformAnimated(bone);
            if (!rig || !animator) return actor.transform;
            var avatar = animator.avatar;
            if (!avatar || !avatar.isValid || !avatar.isHuman) return actor.transform;
            Transform result;
            try { result = rig.HumanBoneTransformAnimated(bone); }
            catch (NullReferenceException) { return actor.transform; }
            catch (MissingReferenceException) { return actor.transform; }
            return result ? result : actor.transform;
        }

        internal static void Shutdown()
        {
            if (patches == null) return;
            patches.UnpatchSelf();
            patches = null;
        }
    }
}
