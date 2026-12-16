using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace RavenfieldMemory
{
    // Only installed on verified builds. Leave the game in charge of loading,
    // sorting and creating its UI, including legitimate per-category copies.
    internal static class PickerReload
    {
        static readonly ConditionalWeakTable<ModManager, Session> sessions =
            new ConditionalWeakTable<ModManager, Session>();
        static readonly FieldInfo version = Field(typeof(UIPickerBase), "contentVersion", typeof(uint));
        static readonly FieldInfo pending = Field(typeof(UIPickerBase), "entrySpawnQueue", typeof(List<IPickerEntryData>));
        static readonly FieldInfo filtered = Field(typeof(UIPickerBase), "nonSearchedFilteredEntries", typeof(List<PickerEntryObject>));
        static readonly FieldInfo panels = Field(typeof(UIPickerBase), "entryPanels", typeof(List<PickerEntryObject>));
        static readonly FieldInfo modFilter = Field(typeof(UIPickerBase), "modFilterValue", typeof(string));
        static readonly FieldInfo slots = Field(typeof(MultipleSlotPicker), "slots", typeof(IList));
        static readonly FieldInfo groups = Field(typeof(VehiclePicker), "slots", typeof(IList));
        static readonly FieldInfo scheduled = Field(typeof(VehiclePicker), "scheduledForRender", typeof(IDictionary));
        static readonly FieldInfo copying = Field(typeof(VehiclePicker), "canStartSpawningCopies", typeof(bool));
        static readonly Action<WeaponPicker> setupTags = (Action<WeaponPicker>)Delegate.CreateDelegate(
            typeof(Action<WeaponPicker>), Method(typeof(WeaponPicker), "SetupWeaponTags", typeof(void)));

        static FieldInfo Field(Type type, string name, Type expected)
        {
            var field = AccessTools.DeclaredField(type, name);
            if (field == null || field.IsStatic || !expected.IsAssignableFrom(field.FieldType))
                throw new MissingFieldException(type.FullName, name);
            return field;
        }

        static MethodInfo Method(Type type, string name, Type result)
        {
            var method = AccessTools.DeclaredMethod(type, name, Type.EmptyTypes);
            if (method == null || method.IsStatic || method.ReturnType != result)
                throw new MissingMethodException(type.FullName, name);
            return method;
        }

        internal static void Install(Harmony harmony)
        {
            harmony.Patch(Method(typeof(ModManager), "FinalizeLoadedModContent", typeof(void)),
                postfix: new HarmonyMethod(typeof(PickerReload), "Applied"));
            harmony.Patch(Method(typeof(UIPickerBase), "SetupEntries", typeof(void)),
                prefix: new HarmonyMethod(typeof(PickerReload), "BeforeSetup"));
            harmony.Patch(Method(typeof(UIPickerBase), "SetupPickerFilters", typeof(void)),
                postfix: new HarmonyMethod(typeof(PickerReload), "AfterFilters"));
            harmony.Patch(Method(typeof(MultipleSlotPicker), "ClearAllEntries", typeof(void)),
                prefix: new HarmonyMethod(typeof(PickerReload), "BeforeClear"),
                finalizer: new HarmonyMethod(typeof(PickerReload), "AfterClear"));
            foreach (var type in new[] { typeof(MapPicker), typeof(CampaignMapPicker), typeof(CampaignPicker) })
                harmony.Patch(Method(type, "GetCustomEntries", typeof(List<IPickerEntryData>)),
                    postfix: new HarmonyMethod(typeof(PickerReload), "Filter"));
        }

        // The native version changes on toggle, not on apply. A page opened
        // between the two would otherwise reuse its old rows after the reload.
        internal sealed class Session
        {
            readonly List<WeakReference> views = new List<WeakReference>();
            readonly HashSet<ModInformation> disabled = new HashSet<ModInformation>();

            internal void Apply(ModManager manager)
            {
                disabled.Clear();
                foreach (var mod in manager.mods)
                    if (!mod.enabled) disabled.Add(mod);
                for (int i = views.Count - 1; i >= 0; i--)
                {
                    var view = views[i].Target as UIPickerBase;
                    if (ReferenceEquals(view, null)) views.RemoveAt(i);
                    else version.SetValue(view, unchecked(manager.contentVersion - 1u));
                }
            }

            // Map and campaign lookups survive reload in ModInformation.
            // Filter just the picker result, using the last *applied* selection.
            internal void Filter(List<IPickerEntryData> rows)
            {
                if (disabled.Count != 0) rows.RemoveAll(row => row != null && disabled.Contains(row.GetMod()));
            }

            internal void Prepare(UIPickerBase view, Action<WeaponPicker> refreshTags)
            {
                if (!views.Exists(w => ReferenceEquals(w.Target, view)))
                {
                    views.Add(new WeakReference(view));
                    return; // First Awake already sets up the tags and empty queues.
                }
                var previous = (List<PickerEntryObject>)panels.GetValue(view);
                if (previous != null && previous.Count != 0) HideOldRows(previous);
                ((IList)pending.GetValue(view)).Clear();
                ((IList)filtered.GetValue(view)).Clear();
                if (view is WeaponPicker) refreshTags((WeaponPicker)view);
                if (!(view is VehiclePicker)) return;
                copying.SetValue(view, false);
                ((IDictionary)scheduled.GetValue(view)).Clear();
                ((VehiclePicker)view).waitingEntries.Clear();
            }
        }

        static void Applied(ModManager __instance, bool __runOriginal)
        {
            if (__runOriginal && __instance.contentHasFinishedLoading)
                sessions.GetOrCreateValue(__instance).Apply(__instance);
        }

        static void BeforeSetup(UIPickerBase __instance)
        {
            sessions.GetOrCreateValue(ModManager.instance).Prepare(__instance, setupTags);
        }

        // Native Destroy is deferred. The same frame's layout counts all
        // active children, even the old rows about to be destroyed.
        static void HideOldRows(List<PickerEntryObject> previous)
        {
            foreach (var row in previous)
                if (row && row.gameObject.activeSelf) row.gameObject.SetActive(false);
        }

        // Check the rebuilt rows before the game reapplies a saved mod filter.
        // A different enabled project can still have the same display title.
        internal static bool MissingFilter(string title, List<PickerEntryObject> rows)
        {
            if (string.IsNullOrEmpty(title) || title == "OFFICIAL") return false;
            foreach (var row in rows)
            {
                if (row.entryData.IsOfficial()) continue;
                var name = row.entryData.GetModTitle();
                if ((string.IsNullOrWhiteSpace(name) ? "UNKNOWN MOD" : name) == title) return false;
            }
            return true;
        }

        static void AfterFilters(UIPickerBase __instance)
        {
            if (MissingFilter((string)modFilter.GetValue(__instance),
                (List<PickerEntryObject>)panels.GetValue(__instance))) __instance.ClearFilters();
        }

        static void Filter(List<IPickerEntryData> __result)
        {
            Session session;
            if (__result != null && sessions.TryGetValue(ModManager.instance, out session)) session.Filter(__result);
        }

        // VehiclePicker hides the base 'slots' field. Lend the native clear
        // routine its groups so it also resets the per-category dedup sets.
        internal static void BeforeClear(MultipleSlotPicker __instance, out IList __state)
        {
            __state = null;
            if (!(__instance is VehiclePicker)) return;
            var list = (IList)slots.GetValue(__instance);
            if (list.Count != 0) return;
            __state = list;
            foreach (var group in (IList)groups.GetValue(__instance)) list.Add(group);
        }

        internal static void AfterClear(IList __state)
        {
            if (__state != null) __state.Clear();
        }
    }
}
