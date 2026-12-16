using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Entry = WeaponManager.WeaponEntry;
using Package = RavenfieldMemory.Catalog.Package;

namespace RavenfieldMemory
{
    internal static class CatalogPreview
    {
        const int Budget = 6;
        static readonly Dictionary<Transform, Package> slots = new Dictionary<Transform, Package>();
        static readonly List<Package> recent = new List<Package>();
        static readonly Dictionary<Package, int> rendering = new Dictionary<Package, int>();
        static float idleAt;
        static Transform vehicleParent;

        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.DeclaredMethod(typeof(PreviewTeam), "UpdateWeaponEntry"),
                prefix: new HarmonyMethod(typeof(CatalogPreview), "Weapon"));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(GamePreview), "UpdateVehiclePrefab"),
                prefix: new HarmonyMethod(typeof(CatalogPreview), "Vehicle"),
                postfix: new HarmonyMethod(typeof(CatalogPreview), "VehicleDone"));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(Seat), "Awake"),
                prefix: new HarmonyMethod(typeof(CatalogPreview), "PreviewSeat"));
            // UpdateCharacterSkins reads characterSkin before calling SetCharacterSkin.
            harmony.Patch(AccessTools.DeclaredMethod(typeof(PreviewTeam), "UpdateCharacterSkins"),
                prefix: new HarmonyMethod(typeof(CatalogPreview), "TeamSkin"));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(SkinEntryObject), "LoadImageAndData"),
                prefix: new HarmonyMethod(typeof(CatalogPreview), "SkinImage"));
        }

        static bool Weapon(Entry __0, Transform __1)
        {
            if (!CatalogAccess.Weapon(__0)) return false;
            Show(__1, __0);
            return true;
        }

        static void Vehicle(GameObject __0, Transform __1)
        {
            var entry = VehicleInfo.GetFromPrefab(__0);
            if (GamePreview.instance && __1 == GamePreview.instance.vehiclePreviewParent) Thumbnail(entry);
            else Show(__1, entry);
            vehicleParent = __1;
        }

        static void VehicleDone() { vehicleParent = null; }

        // Awake runs during Instantiate, before the preview strips gameplay
        // components. Only the preview clone may discard empty mount slots.
        static void PreviewSeat(Seat __instance)
        {
            if (!vehicleParent || !__instance.transform.IsChildOf(vehicleParent)) return;
            var mounts = __instance.weapons;
            if (mounts == null) __instance.weapons = new MountedWeapon[0];
            else if (System.Array.Exists(mounts, m => !m))
                __instance.weapons = System.Array.FindAll(mounts, m => m);
        }

        static bool TeamSkin(PreviewTeam __instance, TeamInfo __0)
        {
            if (!CatalogAccess.Skin(__0.skin)) return false;
            foreach (var renderer in __instance.actorMeshRenderers) Show(renderer.transform, __0.skin);
            return true;
        }

        static bool SkinImage(SkinEntryObject __instance)
        {
            if (!SkinPreview.Begin(__instance)) return false;
            var skin = __instance.CastedEntry.skin;
            if (!CatalogAccess.Skin(skin))
            {
                PreviewUnavailable(__instance);
                return false;
            }
            Thumbnail(skin);
            return true;
        }

        // Keep the game's no_item graphic and the real, searchable name.
        // Vehicle entries use a RawImage, not the base class's Image component.
        internal static void PreviewUnavailable(PickerEntryObject row)
        {
            if (!row.image && row.entryData != null && row.gameObject.activeInHierarchy)
                row.SetTitleAndImage(row.entryData.GetName());
        }

        static Package Touch(object entry)
        {
            idleAt = Time.unscaledTime + 5f;
            var package = entry == null ? null : Catalog.OwnerOf(entry);
            if (package != null)
            {
                recent.Remove(package);
                recent.Add(package);
            }
            return package;
        }

        // Slot parents outlive their cloned meshes and can switch back to a vanilla entry.
        static void Show(Transform parent, object entry)
        {
            var package = Touch(entry);
            Package old;
            // Destroy(old clone) is deferred until end of frame.
            if (slots.TryGetValue(parent, out old) && old != package) rendering[old] = Time.frameCount + 2;
            if (package == null) slots.Remove(parent);
            else slots[parent] = package;
        }

        static void Thumbnail(object entry)
        {
            var package = Touch(entry);
            // Picker coroutines render at end of frame and consume the result next frame.
            if (package != null) rendering[package] = Time.frameCount + 2;
        }

        internal static bool Pinned(Package package)
        {
            int until;
            return slots.ContainsValue(package) ||
                (rendering.TryGetValue(package, out until) && Time.frameCount <= until);
        }

        // Called only in a stable menu. Live team slots always win over the LRU limit.
        internal static void Prune(bool all)
        {
            if (all)
                foreach (var parent in new List<Transform>(slots.Keys))
                    if (!parent) slots.Remove(parent);
            int limit = all || Time.unscaledTime >= idleAt ? 0 : Budget;
            for (int i = 0; i < recent.Count && recent.Count > limit;)
            {
                var package = recent[i];
                if (Pinned(package)) { ++i; continue; }
                recent.RemoveAt(i);
                rendering.Remove(package);
                if (!all && !package.Warm) package.Release();
            }
        }

        internal static void Clear()
        {
            slots.Clear();
            recent.Clear();
            rendering.Clear();
            vehicleParent = null;
        }
    }
}
