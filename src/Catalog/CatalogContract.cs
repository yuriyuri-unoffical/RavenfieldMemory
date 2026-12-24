using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace RavenfieldMemory
{
    // Structural contracts verify exact field layouts, access sites and critical
    // method IL independently of random per-build MVIDs, tokens and byte offsets.
    internal static class CatalogContract
    {
        const string Reviewed = "A9B97A17009591B3739918D93F13F56C55ADAF0CD02E6F63A9772DB9AA9F90AF";
        const string ReviewedRuntime = "E5DC390921636A9578AF577CAB2031EB7128CAD364729BD5E72B91A5143F51A2";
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
        static readonly HashSet<string> RuntimeFields = new HashSet<string>(StringComparer.Ordinal) {
            "Lua.ScriptEventManager::events", "Lua.ScriptEventManager::eventCallStack",
            "Lua.ScriptEngine::environments", "Lua.ScriptEngine::loadedSources", "Lua.ScriptEngine::sourcePaths",
            "Lua.ScriptEvent::invokingListener", "Lua.ScriptEvent::eventListeners",
            "Lua.ScriptEvent/EventListener::script", "Lua.ScriptEvent/EventListener::data",
            "Lua.RavenscriptManager::instance", "Lua.RavenscriptManager::events", "Lua.RavenscriptManager::engine",
            "UIPickerBase::contentVersion", "UIPickerBase::entrySpawnQueue", "UIPickerBase::dataLoadQueue",
            "UIPickerBase::nonSearchedFilteredEntries", "UIPickerBase::entryPanels", "UIPickerBase::modFilterValue",
            "MultipleSlotPicker::scrollRect", "MultipleSlotPicker::slots",
            "VehiclePicker::slots", "VehiclePicker::scheduledForRender",
            "VehiclePicker::canStartSpawningCopies", "VehiclePicker::waitingEntries",
            "PickerEntryObject::queuedLoadImageAndData", "PickerEntryObject::entryData",
            "VehicleEntryObject::rawImage",
            "GamePreview::vehiclePreviewCamera", "GamePreview::vehiclePreviewParent",
            "ModContextPrefabVisitor::contentInfo",
            "ModManager::contentHasFinishedLoading", "ModManager::contentVersion",
            "GameManager::instance", "GameManager::ingame", "GameManager::gameOver", "GameManager::gameResultsTracker",
            "VictoryUi::instance", "VictoryUi::gameEnded",
            "ActorManager::instance", "ActorManager::isInitialized", "ActorManager::onVehicleDestroyed"
        };
        static readonly HashSet<string> RuntimeMethods = new HashSet<string>(StringComparer.Ordinal) {
            "UIPickerBase::SetupEntries", "UIPickerBase::SetupPickerFilters",
            "UIPickerBase::SetFiltersInteractable", "UIPickerBase::OnDisable", "UIPickerBase::QueueLoadData",
            "MultipleSlotPicker::ClearAllEntries", "MultipleSlotPicker::ForceLayoutUpdate",
            "MultipleSlotPicker::OnEnable", "MultipleSlotPicker::Update",
            "VehiclePicker::FinishedAddingEntries", "VehiclePicker::UpdateGrid", "VehiclePicker::Update",
            "VehiclePicker::AddCopiedEntries", "VehiclePicker::SortAllByName",
            "PickerEntryObject::set_hasLoadedImageAndData", "PickerEntryGroup::OnVisibilityToggle",
            "VehicleEntryObject::Update", "VehicleEntryObject::OnDisable",
            "VehicleEntryObject::SetImage", "VehicleEntryObject::LoadImageAndData",
            "SkinEntryObject::LoadImageAndData", "SkinEntryObject::RenderTexture",
            "GamePreview::RenderFrame", "GamePreview::RenderCoroutine", "GamePreview::RenderVehiclePreview",
            "WeaponPicker::SetupWeaponTags",
            "MapPicker::GetCustomEntries", "CampaignMapPicker::GetCustomEntries", "CampaignPicker::GetCustomEntries",
            "ModContextPrefabVisitor::OnPrefabGameObjectVisited",
            "ModManager::PreprocessContentModPrefab", "ModManager::ClearLoadedContentBundles",
            "ModManager::FinalizeLoadedModContent", "GameManager::IsInMainMenu"
        };
        static readonly HashSet<string> RuntimeBodyMethods = new HashSet<string>(StringComparer.Ordinal) {
            "Lua.ScriptEvent::UnsafeInvoke"
        };

        internal static void Check(string managedPath, Guid loaded)
        {
            using (var module = ModuleDefinition.ReadModule(Path.Combine(managedPath, "Assembly-CSharp.dll")))
                if (module.Mvid != loaded || Digest(module) != Reviewed)
                    throw new NotSupportedException("Catalog access or loader signatures changed");
        }

        internal static bool TryVerifyFull(string managedPath, Guid loaded)
        {
            if (string.IsNullOrEmpty(managedPath) || loaded == Guid.Empty) return false;
            string path = Path.Combine(managedPath, "Assembly-CSharp.dll");
            if (!File.Exists(path)) return false;
            using (var module = ModuleDefinition.ReadModule(path))
                return module.Mvid == loaded && Digest(module) == Reviewed && RuntimeDigest(module) == ReviewedRuntime;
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
                        sites.Add(((int)field.Attributes).ToString("x", CultureInfo.InvariantCulture) + " " + field.FullName);
                foreach (var method in type.Methods)
                {
                    if (!method.HasBody) continue;
                    if (Methods.Contains(type.FullName + "::" + method.Name))
                        sites.Add(((int)method.Attributes).ToString("x", CultureInfo.InvariantCulture) + " " + method.FullName);
                    foreach (var op in method.Body.Instructions)
                    {
                        var field = op.Operand as FieldReference;
                        if (field == null || !Fields.Contains(field.DeclaringType.FullName + "::" + field.Name)) continue;
                        sites.Add(Regex.Replace(method.FullName, @">d__\d+::", ">d__::") + " " +
                            op.OpCode.Code + " " + field.FullName);
                    }
                }
            }
            return HashLines(sites);
        }

        internal static string RuntimeDigest(ModuleDefinition module)
        {
            var lines = new List<string>();
            foreach (var type in module.GetTypes())
            {
                foreach (var field in type.Fields)
                    if (RuntimeFields.Contains(type.FullName + "::" + field.Name))
                        lines.Add("F " + ((int)field.Attributes).ToString("x", CultureInfo.InvariantCulture) + " " + field.FullName);
                foreach (var method in type.Methods)
                {
                    if (!method.HasBody) continue;
                    string key = type.FullName + "::" + method.Name;
                    if (RuntimeMethods.Contains(key))
                        lines.Add("M " + ((int)method.Attributes).ToString("x", CultureInfo.InvariantCulture) + " " + method.FullName);
                    if (RuntimeBodyMethods.Contains(key))
                        lines.Add("B " + MethodBodyLine(method));
                }
            }
            return HashLines(lines);
        }

        static int TargetIndex(Instruction target, Dictionary<Instruction, int> index)
        {
            while (target != null && target.OpCode.Code == Code.Nop) target = target.Next;
            int at;
            return target != null && index.TryGetValue(target, out at) ? at : -1;
        }

        static string NormalizeOperand(object operand, Dictionary<Instruction, int> index)
        {
            if (operand == null) return "";
            if (operand is Instruction)
                return "br@" + TargetIndex((Instruction)operand, index).ToString(CultureInfo.InvariantCulture);
            var targets = operand as Instruction[];
            if (targets != null)
            {
                var sb = new StringBuilder("switch[");
                for (int i = 0; i < targets.Length; i++)
                {
                    if (i != 0) sb.Append(',');
                    sb.Append(TargetIndex(targets[i], index).ToString(CultureInfo.InvariantCulture));
                }
                return sb.Append(']').ToString();
            }
            if (operand is VariableDefinition)
                return "V_" + ((VariableDefinition)operand).Index.ToString(CultureInfo.InvariantCulture);
            if (operand is ParameterDefinition)
                return "P_" + ((ParameterDefinition)operand).Index.ToString(CultureInfo.InvariantCulture);
            if (operand is MemberReference)
                return Regex.Replace(((MemberReference)operand).FullName, @">d__\d+::", ">d__::");
            return Convert.ToString(operand, CultureInfo.InvariantCulture);
        }

        static string MethodBodyLine(MethodDefinition method)
        {
            var index = new Dictionary<Instruction, int>();
            int ordinal = 0;
            foreach (var op in method.Body.Instructions)
                if (op.OpCode.Code != Code.Nop) index[op] = ordinal++;
            var sb = new StringBuilder();
            sb.Append(((int)method.Attributes).ToString("x", CultureInfo.InvariantCulture)).Append(' ')
                .Append(method.FullName).Append(" {");
            foreach (var op in method.Body.Instructions)
            {
                if (op.OpCode.Code == Code.Nop) continue;
                sb.Append(' ').Append(op.OpCode.Code);
                string arg = NormalizeOperand(op.Operand, index);
                if (arg.Length != 0) sb.Append(':').Append(arg);
            }
            foreach (var h in method.Body.ExceptionHandlers)
                sb.Append(" EH:").Append(h.HandlerType).Append(':')
                    .Append(h.CatchType != null ? h.CatchType.FullName : "")
                    .Append('@').Append(TargetIndex(h.TryStart, index)).Append('-').Append(TargetIndex(h.TryEnd, index))
                    .Append('/').Append(TargetIndex(h.HandlerStart, index)).Append('-').Append(TargetIndex(h.HandlerEnd, index));
            sb.Append(" }");
            return sb.ToString();
        }

        static string HashLines(List<string> lines)
        {
            lines.Sort(StringComparer.Ordinal);
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", lines)))).Replace("-", "");
        }
    }
}
