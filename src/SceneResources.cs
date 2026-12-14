using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace RavenfieldMemory
{
    internal static class SceneResources
    {
        const string Id = "org.ravenfield.memory.scene";
        static Harmony patches;
        static ManualLogSource log;
        static FieldInfo mapBack, photo, variants;
        static WeakReference mapOwner, cameraOwner, back, clone, shot;
        static readonly List<PreviewSubscription> previews = new List<PreviewSubscription>();

        sealed class PreviewSubscription
        {
            internal WeakReference source, callback;
        }

        static MethodInfo Unmodified(Type type, string name, Type returns, params Type[] args)
        {
            var method = AccessTools.DeclaredMethod(type, name, args);
            if (method == null || method.IsStatic || method.ReturnType != returns) throw new MissingMethodException();
            var info = Harmony.GetPatchInfo(method);
            if (info != null && info.Owners.Count != 0) throw new InvalidOperationException();
            return method;
        }

        internal static void Install(ManualLogSource logger)
        {
            if (patches != null) return;
            try
            {
                log = logger;
                if (typeof(MinimapUi).Module.ModuleVersionId != new Guid("01e42e23-7b0e-4530-876b-1f40739138ce"))
                    throw new NotSupportedException();
                mapBack = AccessTools.DeclaredField(typeof(MinimapUi), "actorBlipsRTBack");
                photo = AccessTools.DeclaredField(typeof(KillCamera), "renderTexture");
                variants = AccessTools.DeclaredField(typeof(RuntimeMaterialReference), "runtimeVariant");
                if (mapBack == null || !mapBack.IsPrivate || mapBack.IsStatic || mapBack.FieldType != typeof(RenderTexture) ||
                    photo == null || !photo.IsPrivate || photo.IsStatic || photo.FieldType != typeof(RenderTexture) ||
                    variants == null || !variants.IsStatic || variants.FieldType != typeof(Dictionary<Material, Material>))
                    throw new MissingFieldException();
                var map = Unmodified(typeof(MinimapUi), "Awake", typeof(void));
                var camera = Unmodified(typeof(KillCamera), "Awake", typeof(void));
                var preview = Unmodified(typeof(PreviewCamera), "Start", typeof(void));
                Unmodified(typeof(PreviewCamera), "UpdateRenderTexture", typeof(void), typeof(int), typeof(int));
                Unmodified(typeof(MinimapUi), "IntializeBlipRTs", typeof(void));
                Unmodified(typeof(MinimapUi), "InitializeRenderTexture", typeof(RenderTexture), typeof(int));
                Unmodified(typeof(RuntimeMaterialReference), "GetRuntimeMaterial", typeof(Material));
                Unmodified(typeof(ChangeEmissionAtNight), "Start", typeof(void));
                patches = new Harmony(Id);
                patches.Patch(map, postfix: new HarmonyMethod(typeof(SceneResources), "MapReady"));
                patches.Patch(camera, postfix: new HarmonyMethod(typeof(SceneResources), "CameraReady"));
                patches.Patch(preview, transpiler: new HarmonyMethod(typeof(SceneResources), "PreviewStart"));
                log.LogInfo("Scene resource checks enabled");
            }
            catch { Shutdown(); throw; }
        }

        // Capture the exact event selected by Start, even if several options
        // menus exist. Do not patch UnityEvent globally or repeat its lookup.
        internal static IEnumerable<CodeInstruction> PreviewStart(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var update = AccessTools.DeclaredMethod(typeof(PreviewCamera), "UpdateRenderTexture", new[] { typeof(int), typeof(int) });
            var source = typeof(OptionResolution).GetField("resolutionUpdated");
            var add = typeof(UnityEvent<int, int>).GetMethod("AddListener", new[] { typeof(UnityAction<int, int>) });
            if (code.Count != 12 || update == null || source == null || source.FieldType != typeof(UnityEvent<int, int>) ||
                !code[3].Calls(update) || !code[6].LoadsField(source) || code[7].opcode != OpCodes.Ldarg_0 ||
                code[8].opcode != OpCodes.Ldftn || !Equals(code[8].operand, update) ||
                code[9].opcode != OpCodes.Newobj || !(code[9].operand is ConstructorInfo) ||
                ((ConstructorInfo)code[9].operand).DeclaringType != typeof(UnityAction<int, int>) ||
                code[10].opcode != OpCodes.Callvirt || !code[10].Calls(add) || code[11].opcode != OpCodes.Ret)
                throw new MissingMethodException("Unexpected PreviewCamera.Start IL");
            code[10] = new CodeInstruction(code[10]) { opcode = OpCodes.Call, operand = typeof(SceneResources).GetMethod("SubscribePreview") };
            return code;
        }

        public static void SubscribePreview(UnityEvent<int, int> source, UnityAction<int, int> callback)
        {
            source.AddListener(callback);
            if (patches == null) return;

            // Disabling a menu page is reversible. Only the next Start can
            // retire a destroyed camera. Its image may still be used elsewhere.
            for (int i = previews.Count - 1; i >= 0; i--)
            {
                var item = previews[i];
                var previous = item.callback.Target as UnityAction<int, int>;
                var events = item.source.Target as UnityEvent<int, int>;
                if (previous != null && events != null)
                {
                    if (!Dead(previous.Target as PreviewCamera)) continue;
                    events.RemoveListener(previous);
                }
                previews.RemoveAt(i);
            }
            previews.Add(new PreviewSubscription { source = new WeakReference(source), callback = new WeakReference(callback) });
        }

        // Capture identities only. A replacement installed later by another
        // component must never be retired as one of the game's own allocations.
        static void MapReady(MinimapUi __instance, bool __runOriginal)
        {
            if (!__runOriginal || patches == null) return;
            mapOwner = new WeakReference(__instance);
            back = new WeakReference(mapBack.GetValue(__instance));
            clone = new WeakReference(__instance.blitMaterial);
        }

        static void CameraReady(KillCamera __instance, bool __runOriginal)
        {
            if (!__runOriginal || patches == null) return;
            cameraOwner = new WeakReference(__instance);
            shot = new WeakReference(photo.GetValue(__instance));
        }

        static bool Dead(Object value) { return !ReferenceEquals(value, null) && !value; }
        static bool Same(WeakReference seen, Object value)
        {
            return seen != null && !ReferenceEquals(value, null) && ReferenceEquals(seen.Target, value);
        }

        internal static int Prune(Dictionary<Material, Material> table)
        {
            if (table == null || table.Count == 0) return 0;
            var dead = new List<KeyValuePair<Material, Material>>();
            foreach (var pair in table)
                if (Dead(pair.Key) || Dead(pair.Value)) dead.Add(pair);
            int removed = 0;
            foreach (var pair in dead)
            {
                Material current;
                if (table.TryGetValue(pair.Key, out current) && ReferenceEquals(current, pair.Value) &&
                    (Dead(pair.Key) || Dead(current)) && table.Remove(pair.Key)) removed++;
            }
            return removed;
        }

        static bool Bound(RenderTexture texture)
        {
            if (texture == RenderTexture.active) return true;
            foreach (var camera in Resources.FindObjectsOfTypeAll<Camera>())
                if (camera && camera.targetTexture == texture) return true;
            foreach (var image in Resources.FindObjectsOfTypeAll<RawImage>())
                if (image && image.texture == texture) return true;
            return false;
        }

        internal static void OnMenu()
        {
            if (patches == null || !GameManager.IsInMainMenu()) return;
            try
            {
                int released = 0, detached = 0;
                var map = MinimapUi.instance;
                if (Dead(map) && Same(mapOwner, map))
                {
                    // Only the private back buffer is scratch storage. Both
                    // foreground textures are directly exposed to Ravenscript.
                    var rt = mapBack.GetValue(map) as RenderTexture;
                    if (rt && Same(back, rt) && rt != map.actorBlipsRTFront && rt != map.playerBlipsRT && !Bound(rt))
                    {
                        if (rt.IsCreated()) rt.Release();
                        Object.Destroy(rt);
                        mapBack.SetValue(map, null);
                        released++;
                    }
                    // Public consumers can retain the clone or camera image.
                    // Remove only an obsolete owner's reference and let Unity
                    // decide when the last real consumer has disappeared.
                    if (Same(clone, map.blitMaterial)) { map.blitMaterial = null; detached++; }
                }
                var camera = KillCamera.instance;
                if (Dead(camera) && Same(cameraOwner, camera) && Dead(camera.killCamera) && Dead(camera.killcamImage) &&
                    Same(shot, photo.GetValue(camera) as RenderTexture))
                {
                    photo.SetValue(camera, null);
                    detached++;
                }
                int removed = Prune(ChangeEmissionAtNight.tweakedMaterials) +
                    Prune((Dictionary<Material, Material>)variants.GetValue(null));
                log.LogInfo("sceneResources released=" + released + " detached=" + detached + " removed=" + removed);
            }
            catch (Exception ex)
            {
                log.LogWarning("Scene resource checks stopped: " + ex.GetType().Name);
                Shutdown();
            }
            finally { Forget(); }
        }

        static void Forget() { mapOwner = cameraOwner = back = clone = shot = null; }

        internal static void Shutdown()
        {
            try { if (patches != null) patches.UnpatchSelf(); }
            finally { patches = null; log = null; mapBack = photo = variants = null; previews.Clear(); Forget(); }
        }
    }
}
