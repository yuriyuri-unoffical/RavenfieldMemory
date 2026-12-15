using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Mono.Cecil;

namespace RavenfieldMemory
{
    // Explicit opt-in only. A new direct reader of a cold field can dereference
    // a missing asset even if every existing Harmony target is still present.
    internal static class CatalogContract
    {
        const string Reviewed = "A9B97A17009591B3739918D93F13F56C55ADAF0CD02E6F63A9772DB9AA9F90AF";
        static readonly HashSet<string> Fields = new HashSet<string>(StringComparer.Ordinal) {
            "WeaponManager/WeaponEntry::prefab", "WeaponManager/WeaponEntry::uiSprite",
            "WeaponManager::allWeapons", "WeaponContentMod::weaponEntries", "ModInformation::weaponContentMods",
            "VehicleInfo::prefab", "ActorSkin::characterSkin", "ActorSkin::armSkin", "ActorSkin::kickLegSkin",
            "MutatorEntryData::mutatorPrefab", "ModManager::vehiclePrefabContentProviders"
        };
        static readonly HashSet<string> Methods = new HashSet<string>(StringComparer.Ordinal) {
            "GameManager::StartLevel", "ModManager::RegisterMutator", "ModManager::OnAsyncWorkerJobDone",
            "ModManager::LoadModContentFromObject", "ModManager::ClearLoadedContentBundles",
            "ModManager::FinalizeLoadedModContent", "ModManager::GetTextAssetBundleId",
            "ModManager::TextAssetSourceIsRegistered", "LoadModWorker::LoadContentFile",
            "LoadModWorker::LoadContentFileAsync", "VehicleInfo::GetFromPrefab"
        };

        internal static void Check(string managedPath, Guid loaded)
        {
            using (var module = ModuleDefinition.ReadModule(Path.Combine(managedPath, "Assembly-CSharp.dll")))
                if (module.Mvid != loaded || Digest(module) != Reviewed)
                    throw new NotSupportedException("Catalog access or loader signatures changed");
        }

        // Retain multiplicity and exact declaring/return/parameter types. Ignore
        // method order, compiler iterator numbers, tokens and byte offsets.
        internal static string Digest(ModuleDefinition module)
        {
            var sites = new List<string>();
            foreach (var type in module.GetTypes())
            {
                foreach (var field in type.Fields)
                    if (Fields.Contains(type.FullName + "::" + field.Name))
                        sites.Add(((int)field.Attributes).ToString("x") + " " + field.FullName);
                foreach (var method in type.Methods)
                {
                    if (!method.HasBody) continue;
                    if (Methods.Contains(type.FullName + "::" + method.Name))
                        sites.Add(((int)method.Attributes).ToString("x") + " " + method.FullName);
                    foreach (var op in method.Body.Instructions)
                    {
                        var field = op.Operand as FieldReference;
                        if (field == null || !Fields.Contains(field.DeclaringType.FullName + "::" + field.Name)) continue;
                        sites.Add(Regex.Replace(method.FullName, @">d__\d+::", ">d__::") + " " +
                            op.OpCode.Code + " " + field.FullName);
                    }
                }
            }
            sites.Sort(StringComparer.Ordinal);
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", sites)))).Replace("-", "");
        }
    }
}
