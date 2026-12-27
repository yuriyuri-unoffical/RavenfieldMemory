using System;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace RavenfieldMemory
{
    internal static class HavenWeaponGuard
    {
        static Harmony patches;

        internal static void Install(ManualLogSource logger)
        {
            // Stock Ravenfield does not define this optional method. Probe it
            // without emitting a Harmony warning on every vanilla launch.
            var method = typeof(AiActorController).GetMethod("IsGrenadeWeapon",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                null, new[] { typeof(Weapon) }, null);
            if (method == null || method.IsStatic || method.ReturnType != typeof(bool) || patches != null) return;
            var existing = Harmony.GetPatchInfo(method);
            if (existing != null && existing.Owners.Count != 0) return;
            // Only the HavenM implementation with a direct, unchecked projectile lookup.
            ILGenerator il;
            var body = PatchProcessor.GetOriginalInstructions(method, out il);
            if (body.Count != 17 || body[4].opcode != OpCodes.Ldarg_1 ||
                !body[5].LoadsField(typeof(Weapon).GetField("configuration")) ||
                !body[6].LoadsField(typeof(Weapon.Configuration).GetField("projectilePrefab")) ||
                body[7].opcode != OpCodes.Callvirt || body[8].opcode != OpCodes.Isinst ||
                !Equals(body[8].operand, typeof(GrenadeProjectile))) return;
            var lookup = body[7].operand as MethodInfo;
            if (lookup == null || lookup.DeclaringType != typeof(GameObject) ||
                lookup.Name != "GetComponent" || lookup.ReturnType != typeof(Projectile)) return;
            patches = new Harmony(Plugin.Id + ".havenweapon");
            patches.Patch(method, prefix: new HarmonyMethod(typeof(HavenWeaponGuard), "Check"));
            logger.LogInfo("HavenM projectile guard enabled");
        }

        static bool Check(Weapon __0, ref bool __result)
        {
            if (!__0 || (__0.configuration != null && __0.configuration.projectilePrefab)) return true;
            __result = false;
            return false;
        }

        internal static void Shutdown()
        {
            if (patches != null) patches.UnpatchSelf();
            patches = null;
        }
    }
}
