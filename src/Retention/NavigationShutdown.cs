using System;
using System.Diagnostics;
using BepInEx.Logging;
using HarmonyLib;

namespace RavenfieldMemory
{
    // At this point the original knows which graph was destroyed, and Unity
    // has not yet performed scene-unload collection. Without an unambiguous
    // pre/post pair we skip retirement, including any late menu attempt.
    internal static class NavigationShutdown
    {
        const string Owner = "org.ravenfield.memory.navshutdown";
        static Harmony patch;
        static PathBuffers target;
        static ManualLogSource logger;

        internal static void Install(ManualLogSource log, PathBuffers tracker)
        {
            var destroy = AccessTools.DeclaredMethod(typeof(AstarPath), "OnDestroy", Type.EmptyTypes);
            if (destroy == null || destroy.IsStatic || destroy.ReturnType != typeof(void) ||
                !StartupPolicy.VerifiedNavigation(destroy.Module.ModuleVersionId)) throw new NotSupportedException();
            var others = Harmony.GetPatchInfo(destroy);
            if (others != null && others.Owners.Count > 0) throw new InvalidOperationException();
            try
            {
                patch = new Harmony(Owner);
                patch.Patch(destroy, prefix: new HarmonyMethod(typeof(NavigationShutdown), "BeforeDestroy"),
                    postfix: new HarmonyMethod(typeof(NavigationShutdown), "AfterDestroy"));
                target = tracker;
                logger = log;
            }
            catch { Shutdown(); throw; }
        }

        struct ShutdownState
        {
            internal bool valid;
            internal System.Threading.Thread update;
        }

        static void BeforeDestroy(AstarPath __instance, out ShutdownState __state)
        {
            __state = new ShutdownState();
            if (target == null || !target.IsOwner(__instance) || !ReferenceEquals(__instance, AstarPath.active)) return;
            try
            {
                __state.update = PathBuffers.UpdateWorker(__instance);
                __state.valid = true;
            }
            catch (Exception ex) { logger.LogWarning("Navigation thread check skipped: " + ex.GetType().Name); }
        }

        static void AfterDestroy(AstarPath __instance, bool __runOriginal, ShutdownState __state)
        {
            if (!__runOriginal || !__state.valid || target == null || ReferenceEquals(__instance, null)) return;
            try
            {
                if (!target.Confirm(__instance, __state.update)) return;
                if (!ActorManager.instance || ActorManager.instance.isInitialized) return;
                var watch = Stopwatch.StartNew();
                string status = target.Capture(false, true, __instance);
                logger.LogInfo("Navigation shutdown " + status + " us=" +
                    (watch.ElapsedTicks * 1000000L / Stopwatch.Frequency));
            }
            catch (Exception ex)
            {
                logger.LogWarning("Navigation shutdown skipped: " + ex.GetType().Name);
            }
        }

        internal static void Shutdown()
        {
            target = null;
            logger = null;
            try { if (patch != null) patch.UnpatchSelf(); }
            finally { patch = null; }
        }
    }
}
