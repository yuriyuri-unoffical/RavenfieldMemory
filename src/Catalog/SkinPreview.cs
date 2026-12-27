using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace RavenfieldMemory
{
    // Lifetime: only from a real dequeue through the native end-of-frame render
    // and title assignment. Never clear the queued bit of rows still in the FIFO.
    internal sealed class SkinPreview : MonoBehaviour
    {
        static readonly FieldInfo queued = AccessTools.Field(typeof(PickerEntryObject), "queuedLoadImageAndData");
        SkinEntryObject row;
        SkinEntryData entry;
        IEnumerator render;
        bool suspended;

        internal static void Install(Harmony harmony)
        {
            if (queued == null || queued.FieldType != typeof(bool))
                throw new NotSupportedException("Skin preview contract changed");
            harmony.Patch(AccessTools.DeclaredMethod(typeof(SkinEntryObject), "LoadImageAndData"),
                transpiler: new HarmonyMethod(typeof(SkinPreview), "WrapRender"));
        }

        // Match the actual coroutine launch. Mono can inline the tiny iterator
        // factory in LoadImageAndData, bypassing a patch on the factory itself.
        internal static IEnumerable<CodeInstruction> WrapRender(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var start = AccessTools.DeclaredMethod(typeof(MonoBehaviour), "StartCoroutine", new[] { typeof(IEnumerator) });
            var factory = AccessTools.DeclaredMethod(typeof(SkinEntryObject), "RenderTexture", Type.EmptyTypes);
            var site = new ILMatch(code, OpCodes.Call, start);
            if (factory == null || factory.ReturnType != typeof(IEnumerator)) throw new MissingMethodException();
            site.Before(OpCodes.Call, factory);
            site.Before(OpCodes.Ldarg_0);
            site.Before(OpCodes.Ldarg_0);
            site.After(OpCodes.Pop);
            code[site.Site].operand = AccessTools.DeclaredMethod(typeof(SkinPreview), "Watch");
            return code;
        }

        internal static bool Begin(SkinEntryObject item)
        {
            if (item.hasLoadedImageAndData) return false;
            if (!item.gameObject.activeInHierarchy)
            {
                // Filters can hide an entry after it was queued but before it was popped.
                if (queued != null && queued.FieldType == typeof(bool)) queued.SetValue(item, false);
                return false;
            }
            var pending = item.GetComponent<SkinPreview>();
            if (!pending || pending.render == null) return !SkinThumbnails.TryBind(item);
            if (pending.suspended && ReferenceEquals(pending.entry, item.entryData))
            {
                pending.suspended = false;
                item.StartCoroutine(pending.Run());
            }
            return false;
        }

        static Coroutine Watch(SkinEntryObject item, IEnumerator native)
        {
            var watcher = item.gameObject.AddComponent<SkinPreview>();
            watcher.row = item;
            watcher.entry = item.CastedEntry;
            watcher.render = native;
            VehiclePreview.ReserveSkin(item, native);
            try { return item.StartCoroutine(watcher.Run()); }
            catch { VehiclePreview.ReleaseSkin(native); throw; }
        }

        IEnumerator Run()
        {
            var native = render;
            try
            {
                while (render != null && render.MoveNext()) yield return render.Current;
            }
            finally { VehiclePreview.ReleaseSkin(native); }
            render = null;
            Destroy(this);
        }

        void OnDisable()
        {
            VehiclePreview.ReleaseSkin(render);
            if (render == null || suspended || !row || row.hasLoadedImageAndData ||
                !ReferenceEquals(row.entryData, entry)) return;

            queued.SetValue(row, false);
            if (render.Current is WaitForEndOfFrame)
            {
                // No pixels yet. The bundle can be released while hidden, so the
                // next dequeue must rebind the model and use a fresh texture.
                render = null;
                if (entry.texture) Destroy(entry.texture);
                entry.texture = null;
                Destroy(this);
            }
            else
            {
                // The camera already took ownership of actorsPrefab. Re-running
                // LoadImageAndData could reuse a destroyed object. Resume only
                // the remaining native iterator step when the row is visible.
                suspended = true;
            }
        }

        void OnDestroy()
        {
            if (suspended && entry != null && entry.texture)
            {
                Destroy(entry.texture);
                entry.texture = null;
            }
        }
    }
}
