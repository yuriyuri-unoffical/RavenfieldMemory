using System;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace RavenfieldMemory
{
    // The root prefab is not the complete dependency graph. Keep the game's
    // source registration, including indirect TextAssets and the worker lock.
    internal static class TextAssetScan
    {
        const string Owner = "org.ravenfield.memory.textasset";
        static Harmony patches;
        static ManualLogSource log;

        internal static void Install(ManualLogSource logger)
        {
            if (patches != null) return;
            try
            {
                CheckField("beforeBundleLoadTextAssets", typeof(TextAsset[]));
                CheckField("workerIsLoadingBundle", typeof(bool));
                CheckField("contentHasFinishedLoading", typeof(bool));
                CheckMethod("RequestBundleLoad", true, typeof(bool));
                CheckMethod("ReleaseBundleLoad", true, typeof(void));
                CheckMethod("ReleaseBundleLoadAndAssignRSBundleID", true, typeof(void), typeof(int));
                var end = CheckMethod("FinalizeLoadedModContent", false, typeof(void));
                patches = new Harmony(Owner);
                patches.Patch(end, postfix: new HarmonyMethod(typeof(TextAssetScan), "Finish"));
                log = logger;
                logger.LogInfo("TextAsset snapshot cleanup enabled, original scans retained");
            }
            catch (Exception ex)
            {
                Shutdown();
                if (logger != null) logger.LogWarning("TextAsset cleanup unavailable: " + ex.GetType().Name);
                throw;
            }
        }

        static void CheckField(string name, Type expected)
        {
            var field = AccessTools.DeclaredField(typeof(ModManager), name);
            if (field == null || field.FieldType != expected || field.IsStatic || field.IsInitOnly)
                throw new MissingFieldException();
        }

        static MethodInfo CheckMethod(string name, bool isStatic, Type result, params Type[] parameters)
        {
            var method = AccessTools.DeclaredMethod(typeof(ModManager), name, parameters);
            if (method == null || method.IsStatic != isStatic || method.ReturnType != result)
                throw new MissingMethodException();
            var info = Harmony.GetPatchInfo(method);
            if (info != null && info.Owners.Count != 0) throw new InvalidOperationException();
            return method;
        }

        // ReleaseBundleLoad runs *before* the final Except() reads this field.
        // Both sync and async startup paths reach this later completion point.
        static void Finish(bool __runOriginal, bool ___contentHasFinishedLoading,
            bool ___workerIsLoadingBundle, ref TextAsset[] ___beforeBundleLoadTextAssets)
        {
            if (log == null) return;
            int count = Release(__runOriginal, ___contentHasFinishedLoading, ___workerIsLoadingBundle,
                                ref ___beforeBundleLoadTextAssets);
            if (count >= 0)
                try { log.LogInfo("TextAsset snapshotReleased=" + count); } catch (Exception) { }
        }

        internal static int Release(bool original, bool finished, bool busy, ref TextAsset[] snapshot)
        {
            if (!original || !finished || busy || snapshot == null) return -1;
            int length = snapshot.Length;
            snapshot = null;
            return length;
        }

        internal static void Shutdown()
        {
            log = null;
            try { if (patches != null) patches.UnpatchSelf(); }
            finally { patches = null; }
        }
    }
}
