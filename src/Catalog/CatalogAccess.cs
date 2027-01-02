using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using Entry = WeaponManager.WeaponEntry;
using TriggerEquip = Ravenfield.Trigger.TriggerEquipWeapon;

namespace RavenfieldMemory
{
    internal static class CatalogAccess
    {
        internal static void Install(Harmony harmony)
        {
            harmony.Patch(AccessTools.DeclaredMethod(typeof(GameManager), "StartLevel"),
                prefix: new HarmonyMethod(typeof(CatalogAccess), "StartLevel") {
                    priority = Priority.First, after = new[] { JumBridge.Id }
                });
            CatalogPreview.Install(harmony);
            Prefix(harmony, typeof(ModManager), "SpawnAllEnabledMutatorPrefabs", "Mutators");
            Prefix(harmony, typeof(ActorManager), "SetGlobalTeamSkin", "TeamSkin");
            Prefix(harmony, typeof(ActorManager), "ApplyOverrideActorSkin", "TeamSkin",
                new[] { typeof(Actor), typeof(ActorSkin), typeof(int) });
            Prefix(harmony, typeof(ActorSkin), "Clone", "CloneSkin");
            Prefix(harmony, typeof(Ravenfield.Trigger.TriggerChangeActorSkin), "ApplyRendererSkin", "RendererSkin");
            Prefix(harmony, typeof(Ravenfield.Trigger.TriggerSpawnImposterActors), "SpawnImposter", "ImposterSkin");
            foreach (string name in new[] { "get_characterSkin", "get_armSkin", "get_kickLegSkin" })
                Prefix(harmony, typeof(Lua.Proxy.ActorSkinProxy), name, "SkinProxy");
            Prefix(harmony, typeof(LoadoutUi), "UpdateLoadoutButton", "Loadout");
            Prefix(harmony, typeof(Actor), "SpawnWeapon", "Weapon");
            Prefix(harmony, typeof(ActorImposter), "EquipWeaponEntry", "Weapon");
            Prefix(harmony, typeof(WeaponPickup), "Start", "Pickup");
            foreach (string name in new[] { "GetPrefab", "GetPrefabWeapon", "InstantiateImposter" })
                Prefix(harmony, typeof(Lua.Wrapper.WWeaponEntry), name, "Weapon");
            Prefix(harmony, typeof(WeaponManager), "AssignAutomaticTag", "AssignTags");
            Prefix(harmony, typeof(Entry), "UpdateUiSpriteFromPrefab", "RefreshWeapon");
            Prefix(harmony, typeof(Entry), "GenerateMainWeaponRole", "RefreshWeapon");
            Prefix(harmony, typeof(ModManager), "PreprocessWeaponEntryPrefab", "Weapon");
            Prefix(harmony, typeof(ModManager), "WeaponEntryIsOk", "Weapon");

            Prefix(harmony, typeof(VehicleInfo), "GetHashCode", "VehicleHash");
            Prefix(harmony, typeof(VehicleInfo), "Equals", "VehicleEquals", new[] { typeof(VehicleInfo) });
            Prefix(harmony, typeof(ModManager), "GetVehiclePrefabByName", "FindVehicle");
            Prefix(harmony, typeof(ModManager), "GetTurretPrefabByName", "FindTurret");
            harmony.Patch(AccessTools.DeclaredMethod(typeof(VehicleInfo), "GetByName"),
                postfix: new HarmonyMethod(typeof(CatalogAccess), "FoundVehicle"));
            Prefix(harmony, typeof(VehicleEntryData), "LoadPrefabData", "VehicleData");
            Prefix(harmony, typeof(VehicleEntryObject), "LoadImageAndData", "VehicleImage");
            Prefix(harmony, typeof(RuntimePortraitGenerator), "InstantiateVehicleAndStripComponents", "Portrait");
            Prefix(harmony, typeof(VehicleSpawner), "SpawnVehicleAt", "Spawn",
                new[] { typeof(Vector3), typeof(Quaternion), typeof(int), typeof(VehicleInfo), typeof(bool) });
            Prefix(harmony, typeof(Lua.Proxy.VehicleInfoProxy), "get_prefab", "Proxy");

            // In these methods the concrete selection is only known inside the original loop or roll.
            var read = new HarmonyMethod(typeof(CatalogAccess), "ReadPrefab");
            foreach (var method in new[] {
                AccessTools.DeclaredMethod(typeof(ProjectilePoolManager), "AnalyzeWeaponEntries"),
                AccessTools.DeclaredMethod(typeof(ProjectilePoolManager), "AnalyzeTeamInfo"),
                AccessTools.DeclaredMethod(typeof(TriggerEquip), "SetModContentInfo"),
                AccessTools.DeclaredMethod(typeof(TriggerEquip), "RunSanityCheck"),
                AccessTools.DeclaredMethod(typeof(PreviewTeam), "UpdateVehicles"),
                AccessTools.DeclaredMethod(typeof(VehicleSpawner), "RollPrefab"),
                AccessTools.DeclaredMethod(typeof(TurretSpawner), "GetPrefab",
                    new[] { typeof(int), typeof(TurretSpawner.TurretSpawnType), typeof(RarityTier) }),
                AccessTools.DeclaredMethod(typeof(SpecOpsMode), "SpawnHelicopterPatrol"),
                AccessTools.DeclaredMethod(typeof(Ravenfield.SpecOps.ExfilHelicopter), "SpawnHelicopter") })
                harmony.Patch(method, transpiler: read);
            foreach (var type in new[] { typeof(WeaponContentMod), typeof(Ravenfield.Mods.Data.DataContainer), typeof(TriggerEquip) })
                harmony.Patch(AccessTools.EnumeratorMoveNext(AccessTools.DeclaredMethod(type, "GetPrefabs")), transpiler: read);

            harmony.Patch(AccessTools.DeclaredMethod(typeof(VehicleEntryObject), "Update"),
                transpiler: new HarmonyMethod(typeof(CatalogAccess), "PickerCache"));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(SerializedTeamInfo), "Deserialize"),
                transpiler: new HarmonyMethod(typeof(CatalogAccess), "RestoreTeam"));
            var metadata = new HarmonyMethod(typeof(CatalogAccess), "ReadMetadata");
            harmony.Patch(AccessTools.DeclaredMethod(typeof(ModInformation), "TryResolveVehicleByName"), transpiler: metadata);
            foreach (var type in new[] { typeof(SerializedTeamInfo), typeof(SerializedTeamInfo.SerializedVehicleSwitch),
                typeof(SerializedTeamInfo.SerializedTurretSwitch), typeof(Ravenfield.Serialization.SerializedVehicleReference) })
                foreach (var ctor in type.GetConstructors())
                    if (ctor.GetParameters().Length > 0) harmony.Patch(ctor, transpiler: metadata);
        }

        static void Prefix(Harmony harmony, Type owner, string name, string prefix, Type[] args = null)
        {
            harmony.Patch(AccessTools.DeclaredMethod(owner, name, args),
                prefix: new HarmonyMethod(typeof(CatalogAccess), prefix));
        }

        static bool StartLevel(MapEntryData __0, GameModeParameters __1, bool __runOriginal)
        {
            // Jello consumes the first call to show its picker. Wait for Continue.
            return __runOriginal && Catalog.StartLevel(__0, __1);
        }

        static bool Mutators()
        {
            if (ModManager.instance.loadedMutators == null) return true;
            foreach (var entry in ModManager.GetAllEnabledMutators())
                if (!entry.mutatorPrefab && !Catalog.EnsureHydrated(entry)) return false;
            return true;
        }

        // A scene change can turn a cold null field into an empty inline MeshSkin.
        // Only the catalog knows whether the owning bundle is loaded.
        internal static bool Skin(ActorSkin skin) { return skin == null || Catalog.EnsureHydrated(skin); }

        internal static bool HasBody(ActorSkin skin)
        {
            var body = skin == null ? null : skin.characterSkin;
            return body != null && body.mesh && body.materials != null;
        }

        static bool TeamSkin(ActorSkin __1) { return Skin(__1); }
        static bool CloneSkin(ActorSkin __instance) { return Skin(__instance); }
        static bool SkinProxy(Lua.Proxy.ActorSkinProxy __instance) { return Skin(__instance._value); }
        static bool RendererSkin(ActorSkin __0) { return Skin(__0); }
        static bool ImposterSkin(Ravenfield.Trigger.TriggerSpawnImposterActors.ActorImposterInfo __0)
        {
            return !__0.overrideSkin || Skin(__0.overrideSkin.actorSkin);
        }

        internal static bool Weapon(Entry __0) { return __0 == null || __0.prefab || Catalog.EnsureHydrated(__0); }
        static bool AssignTags(Entry __0) { return !Catalog.TryAssignTags(__0) && Weapon(__0); }
        static bool Loadout(Entry __1) { return Weapon(__1); }
        static bool Pickup(WeaponPickup __instance) { return Weapon(__instance.entry); }
        static bool RefreshWeapon(Entry __instance) { return __instance.prefab || !Catalog.IsCatalogWeapon(__instance); }
        static bool Vehicle(VehicleInfo info) { return info == null || info.prefab || Catalog.EnsureHydrated(info); }
        static bool Portrait(VehicleInfo __0) { return Vehicle(__0); }
        static bool Spawn(VehicleInfo __3) { return Vehicle(__3); }
        static bool Proxy(Lua.Proxy.VehicleInfoProxy __instance) { return Vehicle(__instance._value); }
        static void FoundVehicle(VehicleInfo __result) { Vehicle(__result); }
        static void FindVehicle(string __0, ModInformation __1) { FindPrefab(__0, __1, false); }
        static void FindTurret(string __0, ModInformation __1) { FindPrefab(__0, __1, true); }

        // Native lookups index the component's display name, not the prefab's serialized name.
        static void FindPrefab(string name, ModInformation source, bool turret)
        {
            VehicleInfo match = null;
            foreach (var row in ModManager.instance.loadedVehicleData)
            {
                if (row.isTurret != turret || !string.Equals(row.vehicle.name, name, StringComparison.OrdinalIgnoreCase))
                    continue;
                match = row.vehicle;
                if (match.sourceMod == source) break;
            }
            Vehicle(match);
        }

        // Native VehicleInfo hashes and compares prefab. The catalog owns one stable info per source prefab.
        static bool VehicleHash(VehicleInfo __instance, ref int __result)
        {
            if (!Catalog.IsCatalogVehicle(__instance)) return true;
            __result = RuntimeHelpers.GetHashCode(__instance);
            return false;
        }

        static bool VehicleEquals(VehicleInfo __instance, VehicleInfo __0, ref bool __result)
        {
            if (!Catalog.IsCatalogVehicle(__instance) && (__0 == null || !Catalog.IsCatalogVehicle(__0))) return true;
            __result = ReferenceEquals(__instance, __0);
            return false;
        }

        static bool VehicleData(VehicleEntryData __instance)
        {
            var source = Catalog.VehicleRow(__instance.vehicle);
            if (source == null) return true;
            // The picker creates additional rows for other slots. Only the VehicleInfo is shared.
            __instance.name = source.name;
            __instance.modifiedRarityTier = __instance.defaultRarityTier = source.defaultRarityTier;
            return false;
        }

        static bool VehicleImage(VehicleEntryObject __instance)
        {
            if (VehiclePreview.Active)
            {
                VehiclePreview.Offer(__instance, fromDequeue: true);
                return false;
            }
            var row = (VehicleEntryData)__instance.entryData;
            if (row.texture || row.vehicle.prefab) return true;
            if (!__instance.gameObject.activeInHierarchy) return false;
            if (Vehicle(row.vehicle)) return true;
            CatalogPreview.PreviewUnavailable(__instance);
            return false;
        }

        // Keep the original viewport check. A cold prefab is a cache miss, never a null dictionary key.
        static IEnumerable<CodeInstruction> PickerCache(IEnumerable<CodeInstruction> instructions)
        {
            var lookup = typeof(Dictionary<GameObject, Texture2D>).GetMethod("TryGetValue");
            int count = 0;
            foreach (var op in instructions)
            {
                if (op.Calls(lookup)) { Call(op, "TryPreview"); count++; }
                yield return op;
            }
            if (count != 1) throw new MissingMethodException("Vehicle preview cache");
        }

        static bool TryPreview(Dictionary<GameObject, Texture2D> cache, GameObject prefab, out Texture2D texture)
        {
            texture = null;
            return prefab && cache.TryGetValue(prefab, out texture);
        }

        static void Call(CodeInstruction op, string name)
        {
            op.opcode = OpCodes.Call;
            op.operand = AccessTools.DeclaredMethod(typeof(CatalogAccess), name);
        }

        static IEnumerable<CodeInstruction> ReadPrefab(IEnumerable<CodeInstruction> instructions)
        {
            var weapon = typeof(Entry).GetField("prefab");
            var vehicle = typeof(VehicleInfo).GetField("prefab");
            int count = 0;
            foreach (var op in instructions)
            {
                if (op.LoadsField(weapon)) { Call(op, "WeaponPrefab"); count++; }
                else if (op.LoadsField(vehicle)) { Call(op, "VehiclePrefab"); count++; }
                yield return op;
            }
            if (count == 0) throw new MissingFieldException("Expected catalog prefab access");
        }

        static GameObject WeaponPrefab(Entry entry) { return Weapon(entry) ? entry.prefab : null; }
        static GameObject VehiclePrefab(VehicleInfo info) { return Vehicle(info) ? info.prefab : null; }

        static int Next(List<CodeInstruction> code, int i, bool allowNullJoin = false)
        {
            while (++i < code.Count)
            {
                if (code[i].blocks.Count != 0) break;
                if (code[i].labels.Count != 0 && !(allowNullJoin && NullJoin(code, i))) break;
                if (code[i].opcode != OpCodes.Nop) return i;
            }
            throw new MissingMethodException("Unexpected catalog control flow");
        }

        // info?.prefab != null joins the null and non-null paths at ldnull.
        // Only the original null-producing branch can also feed HasVehicle.
        static bool NullJoin(List<CodeInstruction> code, int join)
        {
            if (code[join].opcode != OpCodes.Ldnull || code[join].labels.Count != 1) return false;
            Label label = code[join].labels[0];
            int branch = -1;
            for (int i = 0; i < code.Count; ++i)
            {
                var labels = code[i].operand as Label[];
                if (labels != null && Array.IndexOf(labels, label) >= 0) return false;
                if (!Equals(code[i].operand, label)) continue;
                if (branch >= 0 || i >= join || (code[i].opcode != OpCodes.Br && code[i].opcode != OpCodes.Br_S))
                    return false;
                branch = i;
            }
            if (branch < 1 || code[branch].labels.Count != 0 || code[branch].blocks.Count != 0) return false;
            int previous = branch - 1;
            while (previous > 0 && code[previous].opcode == OpCodes.Nop &&
                code[previous].labels.Count == 0 && code[previous].blocks.Count == 0) --previous;
            return code[previous].opcode == OpCodes.Ldnull;
        }

        // Keep config saves and name lookup cold, including the two null-conditional tests before serialization.
        static IEnumerable<CodeInstruction> ReadMetadata(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var field = typeof(VehicleInfo).GetField("prefab");
            var name = typeof(UnityEngine.Object).GetProperty("name").GetGetMethod();
            var exists = typeof(UnityEngine.Object).GetMethod("op_Inequality");
            for (int i = 0; i < code.Count; ++i)
            {
                if (!code[i].LoadsField(field)) continue;
                code[i].opcode = OpCodes.Nop;
                code[i].operand = null;
                int next = Next(code, i, true);
                if (code[next].Calls(name)) Call(code[next], "VehicleName");
                else if (code[next].opcode == OpCodes.Ldnull && code[Next(code, next)].Calls(exists))
                {
                    Call(code[Next(code, next)], "HasVehicle");
                    code[next].opcode = OpCodes.Nop;
                }
                else throw new MissingMethodException("Unexpected vehicle serialization");
            }
            return code;
        }

        static bool HasVehicle(VehicleInfo info) { return info != null && (info.prefab || Catalog.IsCatalogVehicle(info)); }
        static string VehicleName(VehicleInfo info) { return info.prefab ? info.prefab.name : Catalog.VehiclePrefabName(info); }

        // Deserialize searches only loaded GameObjects. Pass the current saved switch to the
        // final conversion so a matching cold entry joins the team without loading any RFC.
        static IEnumerable<CodeInstruction> RestoreTeam(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var code = new List<CodeInstruction>(instructions);
            var locals = __originalMethod.GetMethodBody().LocalVariables;
            var convert = typeof(VehicleInfo).GetMethod("GetFromPrefab");
            bool vehicle = false, turret = false;
            for (int i = 0; i < code.Count; ++i)
            {
                if (code[i].Calls(convert))
                {
                    int result = Next(code, i), team = Next(code, result), item = Next(code, team);
                    var field = code[Next(code, item)];
                    var local = locals[CacheRoutes.Local(code[item], false)];
                    if (code[i].labels.Count != 0 || code[i].blocks.Count != 0 ||
                        locals[CacheRoutes.Local(code[result], true)].LocalType != typeof(VehicleInfo) ||
                        !code[team].IsLdloc() || field.opcode != OpCodes.Ldfld ||
                        !Equals(field.operand, local.LocalType.GetField("type")))
                        throw new MissingFieldException("Vehicle switch type");
                    if (!vehicle && local.LocalType == typeof(SerializedTeamInfo.SerializedVehicleSwitch))
                    { vehicle = true; Call(code[i], "RestoreVehicle"); }
                    else if (!turret && local.LocalType == typeof(SerializedTeamInfo.SerializedTurretSwitch))
                    { turret = true; Call(code[i], "RestoreTurret"); }
                    else throw new MissingFieldException("Unexpected vehicle switch");
                    yield return new CodeInstruction(code[item].opcode, code[item].operand);
                }
                yield return code[i];
            }
            if (!vehicle || !turret) throw new MissingMethodException("Vehicle switch lookup");
        }

        static VehicleInfo RestoreVehicle(GameObject prefab, SerializedTeamInfo.SerializedVehicleSwitch item)
        {
            return Restore(prefab, item.name, item.sourceDirectory, item.sourceWorkshopId, null);
        }

        static VehicleInfo RestoreTurret(GameObject prefab, SerializedTeamInfo.SerializedTurretSwitch item)
        {
            return Restore(prefab, item.name, item.sourceDirectory, item.sourceWorkshopId, item.type);
        }

        static VehicleInfo Restore(GameObject prefab, string name, string directory, ulong workshop,
            TurretSpawner.TurretSpawnType? turret)
        {
            var found = VehicleInfo.GetFromPrefab(prefab);
            if (directory == "") return found;
            foreach (var row in ModManager.instance.loadedVehicleData)
            {
                if (row.isTurret != turret.HasValue || (row.isTurret && row.turretType != turret.Value)) continue;
                var info = row.vehicle;
                if (!Catalog.IsCatalogVehicle(info) || VehicleName(info) != name) continue;
                var mod = info.sourceMod;
                if (mod.directoryName == directory || (workshop != 0 && workshop == mod.workshopItemId.m_PublishedFileId))
                    return info;
                if (!prefab) found = info;
            }
            return found;
        }
    }
}
