using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace RavenfieldMemory
{
    internal static class PreviewImages
    {
        static Harmony images, picker;
        static ManualLogSource log;
        static readonly MethodInfo Original = typeof(ImageConversion).GetMethod("LoadImage", new[] { typeof(Texture2D), typeof(byte[]) });

        internal static void Install(ManualLogSource logger, bool maps, bool vehicles)
        {
            log = logger;
            if (maps && images == null)
            {
                try
                {
                    var main = Check(typeof(MapEntryData), "GetOrLoadImage", typeof(Sprite));
                    var legacy = Check(typeof(CustomMapEntry), "LoadMetaData", typeof(void));
                    images = new Harmony("org.ravenfield.memory.preview.images");
                    var change = new HarmonyMethod(typeof(PreviewImages), "Rewrite");
                    images.Patch(main, transpiler: change);
                    images.Patch(legacy, transpiler: change);
                    logger.LogInfo("Map preview CPU copy release enabled");
                }
                catch (Exception ex)
                {
                    if (images != null) images.UnpatchSelf();
                    images = null;
                    logger.LogWarning("Map previews unchanged: " + ex.GetType().Name);
                    throw;
                }
            }
            if (vehicles && picker == null)
            {
                try
                {
                    var finish = AccessTools.DeclaredMethod(typeof(ModManager), "FinalizeLoadedModContent", Type.EmptyTypes);
                    if (finish == null || finish.IsStatic || finish.ReturnType != typeof(void)) throw new MissingMethodException();
                    picker = new Harmony("org.ravenfield.memory.preview.picker");
                    picker.Patch(finish, postfix: new HarmonyMethod(typeof(PreviewImages), "AfterLoad"));
                    logger.LogInfo("Vehicle preview cache retirement enabled");
                }
                catch (Exception ex)
                {
                    if (picker != null) picker.UnpatchSelf();
                    picker = null;
                    logger.LogWarning("Vehicle picker unchanged: " + ex.GetType().Name);
                    throw;
                }
            }
        }

        static MethodInfo Check(Type type, string name, Type result)
        {
            var method = AccessTools.DeclaredMethod(type, name, Type.EmptyTypes);
            if (method == null || method.IsStatic || method.ReturnType != result) throw new MissingMethodException();
            var info = Harmony.GetPatchInfo(method);
            if (info != null && info.Owners.Count > 0) throw new InvalidOperationException();
            return method;
        }

        // Only the two map PNG decoders. Preserve existing sprites, fallback icons,
        // UI dimensions and the original byte stream. Lua may expose this texture.
        internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> source)
        {
            var code = new List<CodeInstruction>(source);
            int index = code.FindIndex(i => i.Calls(Original));
            if (index < 1 || code.FindLastIndex(i => i.Calls(Original)) != index ||
                !code[index - 1].Calls(typeof(System.IO.File).GetMethod("ReadAllBytes", new[] { typeof(string) })))
                throw new InvalidOperationException("Unexpected map decoder");
            code[index] = new CodeInstruction(code[index]) { opcode = OpCodes.Call, operand = typeof(PreviewImages).GetMethod("Decode") };
            return code;
        }

        public static bool Decode(Texture2D target, byte[] data)
        {
            return ImageConversion.LoadImage(target, data, true);
        }

        static void AfterLoad(ModManager __instance, bool __runOriginal)
        {
            if (!__runOriginal || !__instance || !__instance.contentHasFinishedLoading) return;
            try
            {
                var pickers = Resources.FindObjectsOfTypeAll<VehiclePicker>();
                if (pickers.Length == 0) return;
                var keep = new HashSet<GameObject>();
                foreach (var row in __instance.loadedVehicleData)
                    if (row != null && row.vehicle != null && row.vehicle.prefab) keep.Add(row.vehicle.prefab);
                if (keep.Count == 0) return;
                int removed = 0;
                foreach (var view in pickers)
                {
                    if (!view || !view.gameObject.scene.IsValid() || view.cachedTextures == null || view.waitingEntries == null) continue;
                    if (view.waitingEntries.Count > 0) continue;
                    // Entries and RawImages may still display these. Only release
                    // stale dictionary references, never destroy textures in use.
                    removed += Retire(view.cachedTextures, keep);
                }
                if (removed > 0) log.LogInfo("Vehicle preview references removed=" + removed);
            }
            catch (Exception ex) { if (log != null) log.LogWarning("Picker cleanup skipped: " + ex.GetType().Name); }
        }

        internal static int Retire<K,V>(Dictionary<K,V> cached, HashSet<K> live)
        {
            if (live.Count == 0 || cached.Count == 0) return 0;
            var stale = new List<K>();
            foreach (var key in cached.Keys) if (!live.Contains(key)) stale.Add(key);
            foreach (var key in stale) cached.Remove(key);
            return stale.Count;
        }

        internal static void Shutdown()
        {
            try { if (images != null) images.UnpatchSelf(); }
            finally
            {
                if (picker != null) picker.UnpatchSelf();
                images = picker = null;
                log = null;
            }
        }
    }
}
