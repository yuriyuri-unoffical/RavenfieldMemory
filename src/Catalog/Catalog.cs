using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;
using Entry = WeaponManager.WeaponEntry;

namespace RavenfieldMemory
{
    internal static partial class Catalog
    {
        sealed class Slot
        {
            internal Package Owner;
            internal int Index;
        }

        static readonly Dictionary<Entry, Slot> weapons = new Dictionary<Entry, Slot>();
        static readonly Dictionary<ActorSkin, Package> skins = new Dictionary<ActorSkin, Package>();
        static readonly Dictionary<MutatorEntryData, Package> mutators = new Dictionary<MutatorEntryData, Package>();
        // VehicleInfo's native Equals and GetHashCode read prefab, which is null while cold.
        static ConditionalWeakTable<VehicleInfo, Slot> vehicles = new ConditionalWeakTable<VehicleInfo, Slot>();
        static readonly List<Package> packages = new List<Package>();
        internal static bool HasDeferredPackages { get { return packages.Count != 0; } }
        static readonly HashSet<string> reservedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static Harmony harmony;
        static ManualLogSource log;
        static Package registering;
        static int harvested, hot, failed, loaded, conflicts;
        internal static bool Indexing { get; private set; }

        internal static void Install(Plugin owner, ManualLogSource logger, ReleasePolicy policy, bool meshes,
            int reserve, int warning, int free)
        {
            host = owner;
            log = logger;
            releasePolicy = policy;
            releaseMeshes = meshes;
            harmony = new Harmony(Plugin.Id + ".catalog");
            try
            {
                CatalogAccess.Install(harmony);
                CatalogRecord.Install(harmony);
                CatalogPreview.SetPressure(reserve, warning, free);
                if (StartupPolicy.VerifiedBuild(typeof(ModManager).Module.ModuleVersionId))
                {
                    SkinPreview.Install(harmony);
                    SkinThumbnails.Install(logger);
                    JumBridge.Install(logger);
                    ClassCreatorBridge.Install(logger);
                    PickerReload.Install(harmony);
                    VehiclePreview.Install(harmony, logger);
                    HangarBridge.Install(logger);
                }
                harmony.Patch(AccessTools.Method(typeof(ModManager), "GetTextAssetBundleId"),
                    prefix: new HarmonyMethod(typeof(Catalog), "ScriptBundle"));
                harmony.Patch(AccessTools.Method(typeof(ModManager), "TextAssetSourceIsRegistered"),
                    prefix: new HarmonyMethod(typeof(Catalog), "ScriptRegistered"));
                harmony.Patch(AccessTools.Method(typeof(LoadModWorker), "LoadContentFileAsync"),
                    prefix: new HarmonyMethod(typeof(Catalog), "StartAsync"));
                harmony.Patch(AccessTools.Method(typeof(LoadModWorker), "LoadContentFile"),
                    prefix: new HarmonyMethod(typeof(Catalog), "StartSync"));
                harmony.Patch(AccessTools.Method(typeof(ModManager), "LoadModContentFromObject"),
                    prefix: new HarmonyMethod(typeof(Catalog), "Register"),
                    postfix: new HarmonyMethod(typeof(Catalog), "Harvest"));
                harmony.Patch(AccessTools.Method(typeof(ModManager), "FinalizeLoadedModContent"),
                    postfix: new HarmonyMethod(typeof(Catalog), "Ready"));
                harmony.Patch(AccessTools.Method(typeof(ModManager), "ClearLoadedContentBundles"),
                    prefix: new HarmonyMethod(typeof(Catalog), "Clear"));
                CacheRoutes.SkipPrefetch = CatalogStore.Hit;
                SceneManager.sceneUnloaded += ClearColdSkinShells;
                log.LogInfo("Catalog enabled policy=" + policy + " releaseStaticMeshes=" + meshes);
            }
            catch (Exception ex)
            {
                log.LogWarning("Catalog initialization failed: " + ex);
                Remove();
                throw;
            }
        }

        static bool StartAsync(LoadModWorker __instance, FileInfo __0, ModInformation __1, ref IEnumerator __result)
        {
            if (!TryRegister(__instance, __0, __1)) return true;
            ModManager.OnAsyncWorkerJobDone(__0, __instance.state);
            __result = Finished();
            return false;
        }

        static IEnumerator Finished() { yield break; }

        static bool StartSync(LoadModWorker __instance, FileInfo __0, ModInformation __1)
        {
            return !TryRegister(__instance, __0, __1);
        }

        static bool TryRegister(LoadModWorker worker, FileInfo file, ModInformation mod)
        {
            if (RavenMBridge.Native || ModManager.instance.strictModVersionFilter) return false;
            CatalogRecord record = null;
            try
            {
                string key = CatalogStore.Key(file);
                if (!CatalogStore.Exists(key))
                {
                    if (CatalogStore.NeedsIndex(key)) Indexing = true;
                    return false;
                }
                // Unity rejects two open bundles with a common internal CAB name.
                // Keep just one cold. The native worker loads and closes the other
                // copy now, preserving the distinct ModInformation and entry objects.
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool patched;
                long decoded = UnityFsSize.Measure(file, names, out patched);
                if (decoded == 0 || patched || names.Count == 0)
                    return false;
                if (reservedNames.Overlaps(names)) { ++conflicts; return false; }
                record = CatalogStore.Read(key, mod);
                var info = ModContentInformation.ContentAssetBundleOfMod(file.FullName, mod);
                info.contentObject = record.Root;
                registering = new Package { Record = record, Info = info, Path = file.FullName, Mod = mod,
                    Key = key, Size = file.Length, DecodedSize = decoded };
                // Preserve the game's completion notification and accounting. Only
                // the inner prefab registration is replaced for a verified hit.
                ModManager.OnWorkerContentObjectReady(info);
                if (!registering.Registered) throw new InvalidDataException("Cold registration failed");
                reservedNames.UnionWith(names);
                worker.currentFileName = file.Name;
                worker.state = LoadModWorker.State.Success;
                return true;
            }
            catch (Exception ex)
            {
                if (record != null) record.Dispose();
                log.LogWarning("Catalog read failed, loading original RFC: " + ex.Message);
                return false;
            }
            finally { registering = null; }
        }

        static bool Register(ModContentInformation __0)
        {
            if (registering == null || __0.contentObject != registering.Record.Root) return true;
            var record = registering.Record;
            record.Register();
            for (int i = 0; i < record.Weapons.Length; ++i)
                weapons.Add(record.Weapons[i], new Slot { Owner = registering, Index = i });
            for (int i = 0; i < record.Vehicles.Length; ++i)
            {
                var vehicle = record.Vehicles[i].vehicle;
                Slot slot;
                if (!vehicles.TryGetValue(vehicle, out slot))
                    vehicles.Add(vehicle, new Slot { Owner = registering, Index = i });
            }
            foreach (var skin in record.Skins) skins.Add(skin, registering);
            SkinThumbnails.Register(registering.Key, record.Skins);
            foreach (var entry in record.Mutators) mutators.Add(entry, registering);
            packages.Add(registering);
            registering.Registered = true;
            return false;
        }

        static void Harvest(ModContentInformation __0)
        {
            if (registering != null || RavenMBridge.Native || string.IsNullOrEmpty(__0.bundlePath)) return;
            try
            {
                if (CatalogStore.Harvest(__0)) ++harvested;
                else ++hot;
            }
            catch (Exception ex)
            {
                ++hot;
                if (ex is UnauthorizedAccessException) host.NotifyCatalogDenied();
                if (++failed <= 3) log.LogWarning("Catalog kept RFC hot: " + ex.Message);
            }
        }

        static void Ready()
        {
            Indexing = false;
            int rows = 0;
            foreach (var p in packages) rows += p.Record.Vehicles.Length;
            log.LogInfo("Catalog ready cold=" + packages.Count + " harvested=" + harvested + " hot=" + hot +
                " weapons=" + weapons.Count + " vehicles=" + rows + " skins=" + skins.Count + " mutators=" + mutators.Count +
                " hydrated=" + loaded + " conflicts=" + conflicts);
        }

        internal static bool IsCatalogWeapon(Entry e) { return e != null && weapons.ContainsKey(e); }
        internal static bool IsCatalogVehicle(VehicleInfo v) { return Find(v) != null; }

        static Slot Find(VehicleInfo v)
        {
            Slot slot;
            return v != null && vehicles.TryGetValue(v, out slot) ? slot : null;
        }

        internal static VehicleEntryData VehicleRow(VehicleInfo v)
        {
            var slot = Find(v);
            return slot == null ? null : slot.Owner.Record.VehicleMetadata[slot.Index];
        }

        internal static string VehiclePrefabName(VehicleInfo v)
        {
            var slot = Find(v);
            return slot == null ? null : slot.Owner.Record.VehiclePrefabNames[slot.Index];
        }

        internal static bool TryVehicleIdentity(VehicleInfo vehicle, out string key, out int uniqueId)
        {
            var slot = Find(vehicle);
            key = slot == null ? null : slot.Owner.Key;
            uniqueId = slot == null ? -1 : slot.Owner.Record.VehicleUniqueIds[slot.Index];
            return slot != null;
        }

        internal static Texture2D VehicleThumbnail(VehicleInfo vehicle)
        {
            var slot = Find(vehicle);
            return slot == null ? null : slot.Owner.Record.Vehicles[slot.Index].texture;
        }

        internal static void PreviewTick()
        {
            JumBridge.Tick();
            ClassCreatorBridge.Tick();
            if (VehiclePreview.Active) VehiclePreview.Tick();
        }

        internal static string[] AutomaticTags(Entry e)
        {
            Slot slot;
            return weapons.TryGetValue(e, out slot) ? slot.Owner.Record.AutomaticTags[slot.Index] : null;
        }

        internal static bool TryAssignTags(Entry e)
        {
            var tags = AutomaticTags(e);
            if (tags == null) return false;
            e.tags = (string[])tags.Clone();
            return true;
        }

        internal static bool EnsureHydrated(Entry e)
        {
            Slot slot;
            return e == null || !weapons.TryGetValue(e, out slot) || slot.Owner.Hydrate();
        }

        internal static bool EnsureHydrated(VehicleInfo v)
        {
            var slot = Find(v);
            return slot == null || slot.Owner.Hydrate();
        }

        internal static Package OwnerOf(object entry)
        {
            Slot slot;
            Package owner;
            if (entry is Entry && weapons.TryGetValue((Entry)entry, out slot)) return slot.Owner;
            if (entry is VehicleInfo && vehicles.TryGetValue((VehicleInfo)entry, out slot)) return slot.Owner;
            if (entry is ActorSkin && skins.TryGetValue((ActorSkin)entry, out owner)) return owner;
            if (entry is MutatorEntryData && mutators.TryGetValue((MutatorEntryData)entry, out owner)) return owner;
            return null;
        }

        internal static bool EnsureHydrated(ActorSkin skin)
        {
            var owner = OwnerOf(skin);
            if (owner == null) return true;
            // Fail unbinds the entire package. A later scene can fill its fields again.
            if (owner.Unavailable)
            {
                ClearShells(skin);
                return false;
            }
            return owner.Hydrate() && CatalogAccess.HasBody(skin);
        }

        // Some consumers read the public fields directly. Restore only the empty
        // inline objects on cold entries, keeping the registered list and skins intact.
        static void ClearColdSkinShells(Scene scene)
        {
            foreach (var pair in skins)
                if (!pair.Value.Resident && !pair.Value.InFlight) ClearShells(pair.Key);
        }

        static void ClearShells(ActorSkin skin)
        {
            if (EmptyPart(skin.characterSkin)) skin.characterSkin = null;
            if (EmptyPart(skin.armSkin)) skin.armSkin = null;
            if (EmptyPart(skin.kickLegSkin)) skin.kickLegSkin = null;
        }

        static bool EmptyPart(ActorSkin.MeshSkin part)
        {
            return part != null && ReferenceEquals(part.mesh, null) && part.materials == null && part.teamMaterial == 0;
        }

        internal static bool EnsureHydrated(MutatorEntryData entry)
        {
            var owner = OwnerOf(entry);
            if (owner == null) return true;
            if (!owner.Hydrate()) return false;
            owner.Record.BindMutator(entry, owner.Info);
            return true;
        }

        static void Clear()
        {
            JumBridge.Close(null);
            ClassCreatorBridge.Close();
            SkinThumbnails.Clear();
            HangarBridge.Closed();
            CancelLoad();
            VehiclePreview.Clear();
            Indexing = false;
            keepUntil = 0;
            deferred.Clear();
            CatalogPreview.Clear();
            foreach (var p in packages)
            {
                p.Release();
                if (p.Record.WeaponMod) p.Mod.weaponContentMods.Remove(p.Record.WeaponMod);
                if (p.Record.VehicleMod) p.Mod.vehicleContentMods.Remove(p.Record.VehicleMod);
                if (p.Record.SkinMod) p.Mod.skinContentMods.Remove(p.Record.SkinMod);
                if (p.Record.MutatorMod) p.Mod.mutatorContentMods.Remove(p.Record.MutatorMod);
                p.Record.Dispose();
            }
            vehicles = new ConditionalWeakTable<VehicleInfo, Slot>();
            weapons.Clear();
            skins.Clear();
            mutators.Clear();
            packages.Clear();
            reservedNames.Clear();
            harvested = hot = failed = loaded = conflicts = 0;
        }

        internal static void Remove()
        {
            SceneManager.sceneUnloaded -= ClearColdSkinShells;
            JumBridge.Shutdown();
            ClassCreatorBridge.Shutdown();
            SkinThumbnails.Shutdown();
            HangarBridge.Shutdown();
            CancelLoad();
            VehiclePreview.Shutdown();
            Indexing = false;
            deferred.Clear();
            CacheRoutes.SkipPrefetch = null;
            CatalogPreview.Clear();
            if (harmony != null) harmony.UnpatchSelf();
            harmony = null;
        }

        internal sealed partial class Package
        {
            internal string Path, Key;
            internal CatalogRecord Record;
            internal ModInformation Mod;
            internal bool Registered, Warm;
            internal ModContentInformation Info;
            internal bool Resident { get { return bundle; } }
            AssetBundle bundle;
            bool busy, invalid;

            void Finish(AssetBundle opened, GameObject root)
            {
                var info = Info;
                info.AssignBundleID(opened);
                info.contentObject = root;
                var w = root.GetComponent<WeaponContentMod>();
                var v = root.GetComponent<VehicleContentMod>();
                var m = root.GetComponent<MutatorContentMod>();
                if ((bool)w != (bool)Record.WeaponMod || (bool)v != (bool)Record.VehicleMod ||
                    (w && w.weaponEntries.Count != Record.Weapons.Length))
                    throw new InvalidDataException("RFC layout mismatch");

                // Mirror the native context pass and sanitizer before setup. Feed
                // the stable entries to SetupLoadTime so nested objects point back
                // to the exact objects already stored in both teams.
                var visitor = new ScriptContext(info, sources);
                visitor.VisitPrefabContainer(w);
                visitor.VisitPrefabContainer(v);
                visitor.VisitPrefabContainer(m);
                var sanitizer = new Ravenfield.Sanitization.PrefabSanitizer();
                sanitizer.SanitizePrefabContainer(w);
                sanitizer.SanitizePrefabContainer(v);
                sanitizer.SanitizePrefabContainer(m);
                for (int i = 0; i < Record.Weapons.Length; i++)
                {
                    Entry target = Record.Weapons[i], source = w.weaponEntries[i];
                    if (target.name != source.name || source.slot != target.slot || !source.prefab)
                        throw new InvalidDataException("Weapon entry mismatch");
                    target.prefab = source.prefab;
                    w.weaponEntries[i] = target;
                    var image = target.uiSprite;
                    bool usable = target.usableByAi, available = target.isAvailableByDefault;
                    try { ModManager.PreprocessWeaponEntryPrefab(target, info); }
                    finally
                    {
                        target.uiSprite = image;
                        target.usableByAi = usable;
                        target.isAvailableByDefault = available;
                    }
                }
                if (v) Record.BindVehicles(v, info);
                Record.BindExtras(info);
                if (releaseMeshes) meshesReleased += visitor.ReleaseMeshes(Record);
                bundle = opened;
                if (GameManager.instance.ingame) Warm = true;
                ++loaded;
            }

            void Unbind()
            {
                foreach (var e in Record.Weapons) e.prefab = null;
                Record.ClearVehicles();
                Record.ClearExtras();
                foreach (var source in sources) scriptIds.Remove(source);
                sources.Clear();
                Info.contentObject = Record.Root;
                Info.bundleId = 0;
            }

            internal void Release()
            {
                Warm = false;
                if (!bundle) return;
                Unbind();
                bundle.Unload(true);
                bundle = null;
                --loaded;
            }
        }
    }
}
