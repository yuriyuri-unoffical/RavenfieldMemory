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
                foreach (var method in new[] { target, typeof(ActiveRaggy).GetMethod("HumanBoneTransformAnimated"),
                    typeof(Animator).GetMethod("GetBoneTransform", new[] { typeof(HumanBodyBones) }) })
                {
                    if (method == null) throw new MissingMethodException();
                    var existing = Harmony.GetPatchInfo(method);
                    if (existing != null && existing.Owners.Count != 0) throw new InvalidOperationException();
                }
                patches = new Harmony(Owner);
                patches.Patch(target, transpiler: new HarmonyMethod(typeof(AnimationFallback), "Rewrite"));
                logger.LogInfo("Animated center fallback enabled");
            }
            catch (Exception ex)
            {
                Shutdown();
                logger.LogWarning("Animated center fallback unavailable: " + ex.GetType().Name);
            }
        }

        internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var rig = typeof(Actor).GetField("ragdoll");
            var animator = AccessTools.DeclaredField(typeof(ActiveRaggy), "animator");
            var position = typeof(Transform).GetProperty("position").GetGetMethod();
            if (animator == null || animator.IsStatic || animator.FieldType != typeof(Animator) ||
                code.Count != 16 || code[0].opcode != OpCodes.Ldarg_0 || !code[1].LoadsField(rig) ||
                !code[2].Calls(typeof(ActiveRaggy).GetMethod("IsRagdoll")) ||
                (code[3].opcode != OpCodes.Brfalse && code[3].opcode != OpCodes.Brfalse_S) ||
                !code[10].labels.Contains((Label)code[3].operand) ||
                code[4].opcode != OpCodes.Ldarg_0 || !code[5].LoadsField(rig) ||
                !code[6].LoadsConstant((int)HumanBodyBones.Spine) ||
                !code[7].Calls(typeof(ActiveRaggy).GetMethod("HumanBoneTransformRagdoll")) ||
                !code[8].Calls(position) || code[9].opcode != OpCodes.Ret ||
                code[10].opcode != OpCodes.Ldarg_0 || !code[11].LoadsField(rig) ||
                !code[12].LoadsConstant((int)HumanBodyBones.Spine) ||
                !code[13].Calls(typeof(ActiveRaggy).GetMethod("HumanBoneTransformAnimated")) ||
                !code[14].Calls(position) || code[15].opcode != OpCodes.Ret)
                throw new MissingMethodException("Unexpected Actor.CenterPosition IL");

            // Only the animated branch. Read the same private field as the game,
            // even when the public Actor.animator points at a different rig.
            code[12] = new CodeInstruction(code[12]) { opcode = OpCodes.Dup, operand = null };
            code[13] = new CodeInstruction(code[13]) { opcode = OpCodes.Ldfld, operand = animator };
            code.Insert(14, new CodeInstruction(OpCodes.Ldarg_0));
            code.Insert(15, new CodeInstruction(OpCodes.Call, typeof(AnimationFallback).GetMethod("AnimatedSpine")));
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
