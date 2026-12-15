using System;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace RavenfieldMemory
{
    internal static class ScriptHook
    {
        internal static MethodInfo Target(Type type, string name, Type returns, params Type[] parameters)
        {
            if (!StartupPolicy.PatchBuild(type.Module.ModuleVersionId))
                throw new NotSupportedException();
            var method = AccessTools.DeclaredMethod(type, name, parameters);
            if (method == null || method.IsStatic || method.ReturnType != returns)
                throw new MissingMethodException();
            var existing = Harmony.GetPatchInfo(method);
            if (existing != null && existing.Owners.Count != 0) throw new InvalidOperationException();
            return method;
        }

        internal static void Detach(ref Harmony harmony, ManualLogSource log)
        {
            if (harmony == null) return;
            try { harmony.UnpatchSelf(); }
            catch (Exception ex)
            {
                if (log != null) log.LogWarning("Guard detach failed: " + ex.GetType().Name);
            }
            finally { harmony = null; }
        }
    }

    internal static class RotationGuard
    {
        const string Owner = "org.ravenfield.memory.rotation";
        static Harmony harmony;
        static ManualLogSource log;
        static bool active;
        internal static long Skipped { get; private set; }

        internal static void Install(ManualLogSource logger)
        {
            if (harmony != null) return;
            log = logger;
            Skipped = 0;
            try
            {
                var method = ScriptHook.Target(typeof(CopyRotation), "LateUpdate", typeof(void));
                var field = AccessTools.DeclaredField(typeof(CopyRotation), "target");
                if (field == null || field.IsStatic || field.FieldType != typeof(Transform))
                    throw new MissingFieldException();
                // The entire method is transform.rotation = target.rotation.
                // Refuse the guard if another instruction could have side effects.
                System.Reflection.Emit.ILGenerator il;
                Validate(PatchProcessor.GetOriginalInstructions(method, out il));
                harmony = new Harmony(Owner);
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(RotationGuard), "Prefix"));
                active = true;
                logger.LogInfo("Rotation guard enabled");
            }
            catch (Exception ex)
            {
                Shutdown();
                if (logger != null) logger.LogWarning("Rotation guard unavailable: " + ex.GetType().Name);
                throw;
            }
        }

        internal static void Validate(System.Collections.Generic.List<CodeInstruction> code)
        {
            var rotation = typeof(Transform).GetProperty("rotation");
            var target = AccessTools.DeclaredField(typeof(CopyRotation), "target");
            if (target == null || target.IsStatic || target.FieldType != typeof(Transform))
                throw new MissingMethodException("Unexpected rotation callback");
            var match = new ILMatch(code, OpCodes.Callvirt, rotation.GetSetMethod());
            match.Before(OpCodes.Callvirt, rotation.GetGetMethod());
            match.Before(OpCodes.Ldfld, target);
            match.Before(OpCodes.Ldarg_0);
            match.Before(OpCodes.Call, typeof(Component).GetProperty("transform").GetGetMethod());
            match.Before(OpCodes.Ldarg_0);
            match.After(OpCodes.Ret);
            match.Verify(true);
        }

        static bool Prefix(CopyRotation __instance)
        {
            // Unity's boolean check handles both absent and destroyed targets.
            // Never disable the component. A later binding must work immediately.
            if (!active || __instance.target) return true;
            Skipped++;
            return false;
        }

        internal static void Shutdown()
        {
            active = false;
            ScriptHook.Detach(ref harmony, log);
            if (log != null && Skipped > 0) log.LogInfo("Rotation guard skipped=" + Skipped);
            log = null;
        }
    }
}
