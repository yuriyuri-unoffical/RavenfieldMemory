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
            var match = new ILMatch(code, OpCodes.Callvirt, BoneMethod("HumanBoneTransformAnimated"));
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
            if (!actor) return rig.HumanBoneTransformAnimated(HumanBodyBones.Spine);
            if (!rig || !animator) return actor.transform;
            var avatar = animator.avatar;
            if (!avatar || !avatar.isValid || !avatar.isHuman) return actor.transform;
            Transform spine;
            try { spine = rig.HumanBoneTransformAnimated(HumanBodyBones.Spine); }
            catch (NullReferenceException) { return actor.transform; }
            catch (MissingReferenceException) { return actor.transform; }
            return spine ? spine : actor.transform;
        }

        internal static void Shutdown()
        {
            if (patches == null) return;
            patches.UnpatchSelf();
            patches = null;
        }
    }
}
