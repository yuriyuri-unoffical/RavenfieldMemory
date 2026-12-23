using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;
using Entry = WeaponManager.WeaponEntry;
using VehicleSlot = VehicleSpawner.VehicleSpawnType;
using TurretSlot = TurretSpawner.TurretSpawnType;
using Variant = VehicleContentMod.Variant;

namespace RavenfieldMemory
{
    // The file only stores values. Unity references and the per-process name
    // hash are established again by registration and FinalizeLoadedModContent.
    internal sealed partial class CatalogRecord
    {
        internal GameObject Root;
        internal WeaponContentMod WeaponMod;
        internal VehicleContentMod VehicleMod;
        internal Entry[] Weapons = new Entry[0];
        internal string[][] AutomaticTags = new string[0][];
        internal VehicleEntryData[] Vehicles = new VehicleEntryData[0];
        internal VehicleEntryData[] VehicleMetadata = new VehicleEntryData[0];
        internal string[] VehiclePrefabNames = new string[0];
        internal int[] VehicleUniqueIds = new int[0];
        Texture2D[] indexedVehicleImages = new Texture2D[0];
        ModInformation mod;
        int requiredVersion;
        IVehicleContentProvider[] providers;
        int[] providerIndex;
        static readonly ConditionalWeakTable<IVehicleContentProvider, CatalogRecord> byProvider =
            new ConditionalWeakTable<IVehicleContentProvider, CatalogRecord>();
        static readonly FieldInfo providerMap = AccessTools.Field(typeof(ModManager), "vehiclePrefabContentProviders");

        internal static void Install(Harmony harmony)
        {
            if (providerMap == null || providerMap.IsStatic ||
                providerMap.FieldType != typeof(Dictionary<GameObject, List<IVehicleContentProvider>>) ||
                registerMutator == null || registerMutator.Method.IsStatic)
                throw new MissingMemberException("Content provider registry");
            var prefix = new HarmonyMethod(typeof(CatalogRecord), "BeforeProviderAccess");
            foreach (var owner in new[] { typeof(VehicleContentMod), typeof(Variant) })
                foreach (var slot in new[] { typeof(VehicleSlot), typeof(TurretSlot) })
                    harmony.Patch(AccessTools.DeclaredMethod(owner, "GetVehiclePrefab", new[] { slot }), prefix: prefix);
        }

        static void BeforeProviderAccess(IVehicleContentProvider __instance, object __0)
        {
            CatalogRecord record;
            if (!byProvider.TryGetValue(__instance, out record)) return;
            for (int i = 0; i < record.Vehicles.Length; i++)
            {
                var row = record.Vehicles[i];
                if (record.providers[record.providerIndex[i]] != __instance) continue;
                if (row.isTurret ? !row.turretType.Equals(__0) : !row.vehicleType.Equals(__0)) continue;
                if (!row.vehicle.prefab) Catalog.EnsureHydrated(row.vehicle);
                return;
            }
        }

        internal static void Write(BinaryWriter writer, ModInformation mod, GameObject root)
        {
            var weapons = root.GetComponent<WeaponContentMod>();
            var vehicles = root.GetComponent<VehicleContentMod>();
            var requirement = root.GetComponent<RequireGameVersion>();
            writer.Write(root.name);
            writer.Write(requirement ? requirement.version : 0);
            writer.Write(weapons != null);
            if (weapons)
            {
                writer.Write(weapons.weaponEntries.Count);
                foreach (var e in weapons.weaponEntries)
                {
                    if (e == null || e.sourceMod != mod || !e.prefab || !WeaponManager.instance.allWeapons.Contains(e))
                        throw new InvalidDataException("Incomplete weapon registration");
                    writer.Write(e.name);
                    writer.Write((int)e.slot);
                    writer.Write(e.hidden);
                    writer.Write(e.usableByAi);
                    writer.Write(e.usableByAiAllowOverride);
                    writer.Write(e.isTaleWeapon);
                    writer.Write(e.isAvailableByDefault);
                    writer.Write((int)e.type);
                    writer.Write((int)e.defaultTier);
                    writer.Write((int)e.modifiedTier);
                    writer.Write((int)e.distance);
                    writer.Write(e.sortPriority);
                    writer.Write((int)e.mainRole);
                    // Tag calculation normally happens when the picker opens.
                    // Keep registration state untouched on both starts.
                    string[] tags = e.tags;
                    writer.Write((byte)(tags == null ? 0 : tags.Length == 0 ? 1 : 2));
                    if (tags == null || tags.Length == 0)
                    {
                        var copy = new Entry { prefab = e.prefab, slot = e.slot };
                        WeaponManager.AssignAutomaticTag(copy);
                        tags = copy.tags;
                    }
                    writer.Write(tags.Length);
                    foreach (string tag in tags) WriteString(writer, tag);
                    if (e.uiSprite) WriteImage(writer, e.uiSprite.texture, e.uiSprite.textureRect);
                    else writer.Write(0);
                }
            }
            writer.Write(vehicles != null);
            if (vehicles) WriteVehicles(writer, vehicles);
            WriteExtras(writer, mod, root);
        }

        static void WriteVehicles(BinaryWriter w, VehicleContentMod content)
        {
            WriteString(w, content.name);
            w.Write(content.IsLegacyVersion() ? 0 : content.variants.Length);
            if (!content.IsLegacyVersion())
                foreach (var variant in content.variants) WriteString(w, variant.name);

            // allVehicles contains unique prefabs. loadedVehicleData contains a
            // row for every slot of each variant, including repeated prefabs.
            var unique = new Dictionary<GameObject, int>();
            w.Write(content.allVehicles.Length);
            foreach (var v in content.allVehicles)
            {
                unique.Add(v.prefab, unique.Count);
                w.Write(v.name);
                w.Write(v.prefab.name);
            }
            var rows = ModManager.instance.loadedVehicleData.FindAll(e => e.contentMod == content);
            w.Write(rows.Count);
            int index = 0, provider = 0;
            foreach (var p in content.AllContentProviders())
            {
                foreach (VehicleSlot slot in Enum.GetValues(typeof(VehicleSlot)))
                {
                    var prefab = p.GetVehiclePrefab(slot);
                    if (prefab) WriteVehicle(w, rows[index++], provider, prefab, unique[prefab], false, (int)slot);
                }
                foreach (TurretSlot slot in Enum.GetValues(typeof(TurretSlot)))
                {
                    var prefab = p.GetVehiclePrefab(slot);
                    if (prefab) WriteVehicle(w, rows[index++], provider, prefab, unique[prefab], true, (int)slot);
                }
                provider++;
            }
            if (index == 0 || index != rows.Count) throw new InvalidDataException("Incomplete vehicle registration");
        }

        static void WriteVehicle(BinaryWriter w, VehicleEntryData e, int provider, GameObject prefab, int id, bool turret, int slot)
        {
            if (e.vehicle.prefab != prefab || e.isTurret != turret || (turret ? (int)e.turretType : (int)e.vehicleType) != slot)
                throw new InvalidDataException("Vehicle slot mismatch");
            var metadata = NewVehicle(e.contentMod, e.vehicle, turret, slot);
            metadata.LoadPrefabData();
            w.Write(provider);
            w.Write(id);
            w.Write(turret);
            w.Write(slot);
            w.Write(metadata.name);
            w.Write((int)metadata.defaultRarityTier);
            w.Write((int)metadata.modifiedRarityTier);
            if (e.texture) WriteImage(w, e.texture, new Rect(0, 0, e.texture.width, e.texture.height));
            else w.Write(0);
        }

        static VehicleEntryData NewVehicle(VehicleContentMod owner, VehicleInfo vehicle, bool turret, int slot)
        {
            return turret ? new VehicleEntryData((TurretSlot)slot, owner, vehicle, false)
                          : new VehicleEntryData((VehicleSlot)slot, owner, vehicle, false);
        }

        internal static CatalogRecord Read(BinaryReader reader, ModInformation mod)
        {
            var item = new CatalogRecord { mod = mod, Root = new GameObject(reader.ReadString()) };
            try
            {
                item.Root.SetActive(false);
                item.Root.hideFlags = HideFlags.HideAndDontSave;
                Object.DontDestroyOnLoad(item.Root);
                item.requiredVersion = reader.ReadInt32();
                if (reader.ReadBoolean())
                {
                    item.WeaponMod = item.Root.AddComponent<WeaponContentMod>();
                    item.Weapons = new Entry[Count(reader)];
                    item.AutomaticTags = new string[item.Weapons.Length][];
                    for (int i = 0; i < item.Weapons.Length; i++)
                    {
                        var e = item.Weapons[i] = new Entry {
                            sourceMod = mod, name = reader.ReadString(), slot = (WeaponManager.WeaponSlot)reader.ReadInt32(),
                            hidden = reader.ReadBoolean(), usableByAi = reader.ReadBoolean(),
                            usableByAiAllowOverride = reader.ReadBoolean(), isTaleWeapon = reader.ReadBoolean(),
                            isAvailableByDefault = reader.ReadBoolean(), type = (Entry.LoadoutType)reader.ReadInt32(),
                            defaultTier = (RarityTier)reader.ReadInt32(), modifiedTier = (RarityTier)reader.ReadInt32(),
                            distance = (Entry.Distance)reader.ReadInt32(), sortPriority = reader.ReadInt32(),
                            mainRole = (Weapon.WeaponRole)reader.ReadInt32()
                        };
                        byte state = reader.ReadByte();
                        string[] tags = new string[Count(reader)];
                        for (int j = 0; j < tags.Length; j++) tags[j] = ReadString(reader);
                        e.tags = state == 0 ? null : state == 1 ? new string[0] : tags;
                        if (state < 2) item.AutomaticTags[i] = tags;
                        var image = ReadImage(reader);
                        if (image) e.uiSprite = Sprite.Create(image, new Rect(0, 0, image.width, image.height),
                            new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
                    }
                    item.WeaponMod.weaponEntries = new List<Entry>(item.Weapons);
                }
                if (reader.ReadBoolean()) item.ReadVehicles(reader);
                // A v1 record ends here and could only describe weapons and vehicles.
                if (reader.BaseStream.Position < reader.BaseStream.Length) item.ReadExtras(reader);
                if (item.Weapons.Length + item.Vehicles.Length + item.Skins.Length + item.Mutators.Length == 0)
                    throw new InvalidDataException("Empty catalog");
                return item;
            }
            catch { item.Dispose(); throw; }
        }

        void ReadVehicles(BinaryReader r)
        {
            VehicleMod = Root.AddComponent<VehicleContentMod>();
            VehicleMod.sourceMod = mod;
            VehicleMod.name = ReadString(r);
            VehicleMod.variants = new Variant[Count(r)];
            for (int i = 0; i < VehicleMod.variants.Length; i++)
                VehicleMod.variants[i] = new Variant { sourceContentMod = VehicleMod, name = ReadString(r) };
            providers = new List<IVehicleContentProvider>(VehicleMod.AllContentProviders()).ToArray();
            VehicleMod.allVehicles = new VehicleInfo[Count(r)];
            var names = new string[VehicleMod.allVehicles.Length];
            for (int i = 0; i < names.Length; i++)
            {
                // The sole constructor dereferences the prefab. Populate all
                // three fields explicitly so a cold slot needs no dummy prefab.
                var v = (VehicleInfo)FormatterServices.GetUninitializedObject(typeof(VehicleInfo));
                v.sourceMod = mod;
                v.name = r.ReadString();
                names[i] = r.ReadString();
                VehicleMod.allVehicles[i] = v;
            }
            Vehicles = new VehicleEntryData[Count(r)];
            VehicleMetadata = new VehicleEntryData[Vehicles.Length];
            VehiclePrefabNames = new string[Vehicles.Length];
            VehicleUniqueIds = new int[Vehicles.Length];
            indexedVehicleImages = new Texture2D[Vehicles.Length];
            providerIndex = new int[Vehicles.Length];
            for (int i = 0; i < Vehicles.Length; i++)
            {
                providerIndex[i] = r.ReadInt32();
                if ((uint)providerIndex[i] >= providers.Length) throw new InvalidDataException("Invalid provider");
                int id = r.ReadInt32();
                var v = VehicleMod.allVehicles[id];
                VehicleUniqueIds[i] = id;
                VehiclePrefabNames[i] = names[id];
                bool turret = r.ReadBoolean();
                int slot = r.ReadInt32();
                Vehicles[i] = NewVehicle(VehicleMod, v, turret, slot);
                var e = VehicleMetadata[i] = NewVehicle(VehicleMod, v, turret, slot);
                e.sourceMod = mod;
                e.name = r.ReadString();
                e.defaultRarityTier = (RarityTier)r.ReadInt32();
                e.modifiedRarityTier = (RarityTier)r.ReadInt32();
                Vehicles[i].texture = indexedVehicleImages[i] = ReadImage(r);
            }
        }

        internal void Register()
        {
            var manager = ModManager.instance;
            manager.onlyOfficialContent = false;
            mod.requiredGameVersion = Math.Max(mod.requiredGameVersion, requiredVersion);
            if (WeaponMod)
            {
                mod.weaponContentMods.Add(WeaponMod);
                WeaponManager.instance.allWeapons.AddRange(Weapons);
            }
            if (VehicleMod)
            {
                foreach (var p in providers) byProvider.Add(p, this);
                mod.vehicleContentMods.Add(VehicleMod);
                manager.vehicleContentProviders.AddRange(providers);
                manager.loadedVehicleData.AddRange(Vehicles);
            }
            RegisterExtras(manager);
        }

        // Keep the cold provider instances, since UI presets may hold them too.
        static void CopyPrefabs(IVehicleContentProvider destination, IVehicleContentProvider source)
        {
            foreach (var field in destination.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
                if (field.FieldType == typeof(GameObject))
                    field.SetValue(destination, source == null ? null : field.GetValue(source));
        }

        internal void BindVehicles(VehicleContentMod real, ModContentInformation info)
        {
            if (!VehicleMod) return;
            real.sourceMod = mod;
            real.allVehicles = VehicleMod.allVehicles;
            var active = new List<IVehicleContentProvider>(real.AllContentProviders());
            if (active.Count != providers.Length) throw new InvalidDataException("Vehicle providers changed");
            for (int i = 0; i < providers.Length; i++)
            {
                if (active[i] is Variant) ((Variant)active[i]).sourceContentMod = real;
                CopyPrefabs(providers[i], active[i]);
            }
            var manager = ModManager.instance;
            var owners = (Dictionary<GameObject, List<IVehicleContentProvider>>)providerMap.GetValue(manager);
            for (int i = 0; i < Vehicles.Length; i++)
            {
                var row = Vehicles[i];
                var p = active[providerIndex[i]];
                var prefab = row.isTurret ? p.GetVehiclePrefab(row.turretType) : p.GetVehiclePrefab(row.vehicleType);
                if (!prefab || prefab.name != VehiclePrefabNames[i] || (row.vehicle.prefab && row.vehicle.prefab != prefab))
                    throw new InvalidDataException("Vehicle prefab changed");
                bool first = !row.vehicle.prefab;
                row.vehicle.prefab = prefab;
                prefab.GetComponent<Vehicle>().vehicleInfo = row.vehicle;
                var slots = row.isTurret ? manager.turretPrefabs[row.turretType] : manager.vehiclePrefabs[row.vehicleType];
                if (!slots.Contains(prefab)) slots.Add(prefab);
                if (!owners.ContainsKey(prefab)) owners.Add(prefab, new List<IVehicleContentProvider>());
                owners[prefab].Add(providers[providerIndex[i]]);
                var names = row.isTurret ? manager.turretPrefabName : manager.vehiclePrefabName;
                string name = row.vehicle.name.ToLowerInvariant();
                if (!names.ContainsKey(name)) names.Add(name, new List<GameObject>());
                names[name].Add(prefab);
                if (first)
                {
                    GameManager.SetupVehiclePrefab(prefab, info);
                    prefab.GetComponent<Vehicle>().vehicleInfo = row.vehicle;
                }
            }
        }

        internal void ClearVehicles()
        {
            if (!VehicleMod) return;
            var manager = ModManager.instance;
            var owners = (Dictionary<GameObject, List<IVehicleContentProvider>>)providerMap.GetValue(manager);
            foreach (var row in Vehicles)
            {
                var prefab = row.vehicle.prefab;
                if (!prefab) continue;
                var slots = row.isTurret ? manager.turretPrefabs[row.turretType] : manager.vehiclePrefabs[row.vehicleType];
                slots.Remove(prefab);
                owners.Remove(prefab);
                var names = row.isTurret ? manager.turretPrefabName : manager.vehiclePrefabName;
                string name = row.vehicle.name.ToLowerInvariant();
                List<GameObject> matches;
                if (names.TryGetValue(name, out matches) && matches.Remove(prefab) && matches.Count == 0)
                    names.Remove(name);
            }
            foreach (var p in providers) CopyPrefabs(p, null);
            foreach (var v in VehicleMod.allVehicles) v.prefab = null;
        }

        internal void Dispose()
        {
            if (providers != null)
                foreach (var p in providers) byProvider.Remove(p);
            foreach (var e in Weapons)
            {
                if (e == null || !e.uiSprite) continue;
                Object.Destroy(e.uiSprite.texture);
                Object.Destroy(e.uiSprite);
            }
            foreach (var texture in indexedVehicleImages)
                if (texture) Object.Destroy(texture);
            DisposeExtras();
            if (Root) Object.Destroy(Root);
        }

        static int Count(BinaryReader r)
        {
            int n = r.ReadInt32();
            if ((uint)n > 16384) throw new InvalidDataException("Invalid catalog count");
            return n;
        }

        static void WriteString(BinaryWriter w, string value)
        {
            w.Write(value != null);
            if (value != null) w.Write(value);
        }

        static string ReadString(BinaryReader r) { return r.ReadBoolean() ? r.ReadString() : null; }

        static void WriteImage(BinaryWriter w, Texture2D texture, Rect rect)
        {
            float scale = Mathf.Min(1f, 160f / Mathf.Max(rect.width, rect.height));
            int width = Math.Max(1, Mathf.RoundToInt(rect.width * scale));
            int height = Math.Max(1, Mathf.RoundToInt(rect.height * scale));
            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
            var copy = new Texture2D(width, height, TextureFormat.RGBA32, false);
            try
            {
                Graphics.Blit(texture, target, new Vector2(rect.width / texture.width, rect.height / texture.height),
                    new Vector2(rect.x / texture.width, rect.y / texture.height));
                RenderTexture.active = target;
                copy.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                byte[] png = ImageConversion.EncodeToPNG(copy);
                w.Write(png.Length);
                w.Write(png);
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                Object.Destroy(copy);
            }
        }

        static Texture2D ReadImage(BinaryReader r)
        {
            int length = r.ReadInt32();
            if (length == 0) return null;
            if ((uint)length > 256 * 1024) throw new InvalidDataException("Invalid thumbnail size");
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (ImageConversion.LoadImage(texture, r.ReadBytes(length), true)) return texture;
            Object.Destroy(texture);
            throw new InvalidDataException("Invalid thumbnail");
        }
    }
}
