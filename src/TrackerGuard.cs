using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Logging;
using HarmonyLib;

// Restrict the change to one subscription in the supported game's startup
// method. No event is cleared, and mod-originated subscriptions are untouched.
namespace RavenfieldMemory
{
    internal static class TrackerGuard
    {
        const string Owner = "org.ravenfield.memory.tracker";
        static Harmony harmony;
        static ManualLogSource log;
        static FieldInfo handlers;
        static bool active;

        internal static void Install(ManualLogSource logger)
        {
            if (harmony != null) return;
            log = logger;
            try
            {
                var target = AccessTools.DeclaredMethod(typeof(ActorManager), "StartGame", Type.EmptyTypes);
                handlers = AccessTools.DeclaredField(typeof(ActorManager), "onVehicleDestroyed");
                if (target == null || target.IsStatic || target.ReturnType != typeof(void) ||
                    handlers == null || handlers.IsStatic || handlers.FieldType != typeof(ActorManager.DelOnVehicleDamageEvent))
                    throw new MissingMemberException();
                var existing = Harmony.GetPatchInfo(target);
                if (existing != null && existing.Owners.Count != 0) throw new InvalidOperationException();
                harmony = new Harmony(Owner);
                harmony.Patch(target, transpiler: new HarmonyMethod(typeof(TrackerGuard), "Rewrite"));
                active = true;
                logger.LogInfo("Tracker guard enabled");
            }
            catch (Exception ex)
            {
                Shutdown();
                logger.LogWarning("Tracker guard unavailable: " + ex.GetType().Name);
                throw;
            }
        }

        internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var eventInfo = typeof(ActorManager).GetEvent("onVehicleDestroyed");
            var add = eventInfo.GetAddMethod();
            var target = typeof(GameManager).GetField("gameResultsTracker");
            var instance = typeof(ActorManager).GetField("instance");
            var callback = typeof(GameResultsTracker).GetMethod("OnVehicleDestroyed");
            var ctor = typeof(ActorManager.DelOnVehicleDamageEvent).GetConstructor(new[]{typeof(object),typeof(IntPtr)});
            var wrapper = typeof(TrackerGuard).GetMethod("Subscribe");
            int found = -1;
            for (int i=0; i<code.Count; ++i)
            {
                if (!code[i].Calls(add)) continue;
                if (found >= 0 || i < 4 || code[i].opcode != OpCodes.Callvirt ||
                    !code[i-4].LoadsField(instance) || !code[i-3].LoadsField(target) ||
                    code[i-2].opcode != OpCodes.Ldftn || !Equals(code[i-2].operand, callback) ||
                    code[i-1].opcode != OpCodes.Newobj || !Equals(code[i-1].operand, ctor))
                    throw new InvalidOperationException();
                found = i;
            }
            if (found < 0) throw new MissingMethodException();
            code[found] = new CodeInstruction(code[found]) { opcode = OpCodes.Call, operand = wrapper };
            return code;
        }

        internal static bool AlreadyAttached(Delegate current, Delegate candidate, object tracker, MethodInfo method)
        {
            if (tracker == null || current == null || candidate == null || !ReferenceEquals(candidate.Target, tracker) ||
                candidate.Method != method || candidate.GetInvocationList().Length != 1) return false;
            foreach (var entry in current.GetInvocationList())
                if (entry.Equals(candidate)) return true;
            return false;
        }

        public static void Subscribe(ActorManager manager, ActorManager.DelOnVehicleDamageEvent callback)
        {
            bool duplicate = false;
            if (active && ReferenceEquals(manager, ActorManager.instance))
            {
                try
                {
                    duplicate = AlreadyAttached(handlers.GetValue(manager) as Delegate, callback,
                        GameManager.gameResultsTracker, typeof(GameResultsTracker).GetMethod("OnVehicleDestroyed"));
                }
                catch { active = false; }
            }
            if (!duplicate) manager.onVehicleDestroyed += callback;
            else if (log != null) log.LogInfo("Tracker guard skipped one duplicate registration");
        }

        internal static void Shutdown()
        {
            active = false;
            try { if (harmony != null) harmony.UnpatchSelf(); }
            finally { harmony = null; handlers = null; log = null; }
        }
    }
}
