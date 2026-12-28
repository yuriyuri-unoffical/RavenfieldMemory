using System;
using System.Collections.Generic;
using System.Diagnostics;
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
        static readonly Dictionary<Package, long> touched = new Dictionary<Package, long>();
        static readonly Dictionary<Package, int> rendering = new Dictionary<Package, int>();
        static LoadPressure pressure;
        static long nextPrune;
        static Transform vehicleParent;

        internal static void SetPressure(int reserve, int warning, int free)
        {
            pressure = new LoadPressure(reserve, warning, free);
        }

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
            if (!VehiclePreview.SkinMayRender(__instance)) return false;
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
            var package = entry == null ? null : Catalog.OwnerOf(entry);
            TouchPackage(package);
            return package;
        }

        internal static void TouchPackage(Package package)
        {
            if (package == null || !package.Resident) return;
            touched[package] = Stopwatch.GetTimestamp();
            if (recent.Count != 0 && recent[recent.Count - 1] == package) return;
            recent.Remove(package);
            recent.Add(package);
        }

        internal static void Hold(Package package)
        {
            if (package != null) rendering[package] = Time.frameCount + 2;
        }

        // Slot parents outlive their cloned meshes and can switch back to a vanilla entry.
        internal static void Show(Transform parent, object entry)
        {
            var package = Touch(entry);
            Package old;
            // Destroy(old clone) is deferred until end of frame.
            if (slots.TryGetValue(parent, out old) && old != package) Hold(old);
            if (package == null) slots.Remove(parent);
            else slots[parent] = package;
        }

        static void Thumbnail(object entry)
        {
            var package = Touch(entry);
            // Picker coroutines render at end of frame and consume the result next frame.
            Hold(package);
        }

        internal static bool Pinned(Package package)
        {
            int until;
            return package.InFlight || VehiclePreview.Pinned(package) || slots.ContainsValue(package) ||
                (rendering.TryGetValue(package, out until) && Time.frameCount <= until);
        }

        static long Estimate(Package package)
        {
            return package.DecodedSize > 0 ? package.DecodedSize : LoadPressure.Exclusive;
        }

        internal static long ResidentEstimate
        {
            get
            {
                long total = 0;
                foreach (var package in recent)
                    if (package.Resident && !package.Warm) total += Estimate(package);
                return total;
            }
        }

        static long ByteBudget(ulong commit, ulong physical)
        {
            return (long)Math.Min(768UL * LoadPressure.MiB, Math.Min(commit, physical) / 4);
        }

        internal static bool Admit(Package next)
        {
            long cost = Estimate(next);
            for (;;)
            {
                ulong commit, physical;
                bool known = MemoryCounters.TryHeadroom(out commit, out physical);
                bool room = pressure == null ||
                    pressure.Check(known, commit, physical, cost, 0) == LoadPressure.Decision.Proceed;
                // Allow a large package alone if the hard reserves can cover it.
                if (room && (!known || ResidentEstimate <= Math.Max(cost, ByteBudget(commit, physical)) - cost))
                    return true;
                int oldest = recent.FindIndex(package => package.Resident && !package.Warm && !Pinned(package));
                if (oldest < 0) return false;
                Evict(oldest);
            }
        }

        static Package ForgetRecent(int index)
        {
            var package = recent[index];
            recent.RemoveAt(index);
            touched.Remove(package);
            rendering.Remove(package);
            return package;
        }

        static void Evict(int index)
        {
            var package = ForgetRecent(index);
            if (!package.Warm && package.Resident) package.Release();
        }

        internal static bool Expired(long now, long last, long frequency)
        {
            return now - last >= 5 * frequency;
        }

        // Full menu/scene cleanup owns warm packages. The preview tick can
        // collect its own cold packages from the first menu frame.
        internal static void Prune(bool all)
        {
            long now = Stopwatch.GetTimestamp();
            if (!all && now < nextPrune) return;
            foreach (var parent in new List<Transform>(slots.Keys))
                if (!parent) slots.Remove(parent);
            if (all)
            {
                for (int i = recent.Count - 1; i >= 0; --i)
                    if (!recent[i].Resident || !Pinned(recent[i])) ForgetRecent(i);
                foreach (var package in new List<Package>(rendering.Keys))
                    if (!package.Resident || !Pinned(package)) rendering.Remove(package);
                return;
            }
            nextPrune = now + Stopwatch.Frequency / 4;
            ulong commit, physical;
            bool known = MemoryCounters.TryHeadroom(out commit, out physical);
            long limit = known ? ByteBudget(commit, physical) : long.MaxValue;
            if (pressure != null && pressure.Check(known, commit, physical, 0, 0, cold: true) == LoadPressure.Decision.Pause)
                limit = 0;
            long resident = ResidentEstimate;
            int count = recent.FindAll(package => package.Resident && !package.Warm).Count;
            for (int i = 0; i < recent.Count;)
            {
                var package = recent[i];
                if (!package.Resident) { Evict(i); continue; }
                if (package.Warm || Pinned(package) ||
                    (!Expired(now, touched[package], Stopwatch.Frequency) && count <= Budget && resident <= limit))
                {
                    ++i;
                    continue;
                }
                resident -= Estimate(package);
                --count;
                Evict(i);
            }
        }

        internal static void Clear()
        {
            slots.Clear();
            recent.Clear();
            touched.Clear();
            rendering.Clear();
            nextPrune = 0;
            vehicleParent = null;
        }
    }
}
