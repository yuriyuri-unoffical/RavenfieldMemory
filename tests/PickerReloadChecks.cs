using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using RavenfieldMemory;

static class PickerReloadChecks
{
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e) {
            foreach (var root in args)
            {
                var path = Path.Combine(root, new AssemblyName(e.Name).Name + ".dll");
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        Run();
    }

    static T Blank<T>()
    {
        return (T)FormatterServices.GetUninitializedObject(typeof(T));
    }

    static FieldInfo Field<T>(string name)
    {
        return typeof(T).GetField(name, BindingFlags.Instance | BindingFlags.Public |
            BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
    }

    static IList Seed<T>(T target, string name, object row)
    {
        var field = Field<T>(name);
        var list = (IList)Activator.CreateInstance(field.FieldType);
        list.Add(row);
        field.SetValue(target, list);
        return list;
    }

    static void Require(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run()
    {
        var state = new PickerReload.Session();
        var manager = Blank<ModManager>();
        var target = Blank<ModInformation>();
        var keep = Blank<ModInformation>();
        target.enabled = keep.enabled = true;
        manager.mods = new List<ModInformation> { target, keep };
        manager.contentVersion = 7;
        var a = Blank<MapEntryData>();
        var b = Blank<MapEntryData>();
        a.sourceMod = target;
        b.sourceMod = keep;
        var rows = new List<IPickerEntryData> { a, b };
        state.Apply(manager);
        target.enabled = false;
        state.Filter(rows);
        Require(rows.Count == 2, "Pending toggle affected the applied map list");

        // A player visited this page after toggling, then applied without
        // another version change. The page still owns queued and filtered rows.
        var page = Blank<MapPicker>();
        var version = Field<UIPickerBase>("contentVersion");
        version.SetValue(page, manager.contentVersion);
        var queue = Seed<UIPickerBase>(page, "entrySpawnQueue", a);
        var filtered = Seed<UIPickerBase>(page, "nonSearchedFilteredEntries", null);
        state.Prepare(page, null);
        Require(queue.Count == 1 && filtered.Count == 1, "Initial setup disturbed");
        state.Apply(manager);
        Require((uint)version.GetValue(page) != 7 && manager.contentVersion == 7, "Page did not invalidate locally");
        state.Filter(rows);
        Require(rows.Count == 1 && rows[0] == b && manager.mods.Count == 2, "Wrong map source filtered");
        state.Prepare(page, null);
        Require(queue.Count == 0 && filtered.Count == 0, "Old pending entries survived rebuild");
        target.enabled = true;
        rows.Add(a);
        state.Filter(rows);
        Require(rows.Count == 1, "Re-enabled map shown before apply");
        state.Apply(manager);
        rows.Add(a);
        state.Filter(rows);
        Require(rows.Count == 2, "Re-enabled map still hidden");

        var entry = Blank<MapEntryObject>();
        entry.entryData = b;
        keep.title = "Enabled";
        var current = new List<PickerEntryObject> { entry };
        Require(PickerReload.MissingFilter("Disabled", current), "Old project filter survived reload");
        Require(!PickerReload.MissingFilter("Enabled", current) &&
            !PickerReload.MissingFilter("OFFICIAL", current) &&
            !PickerReload.MissingFilter("", current), "Valid filter cleared");
        keep.title = " ";
        Require(!PickerReload.MissingFilter("UNKNOWN MOD", current), "Untitled project filter lost");

        var tags = Blank<WeaponPicker>();
        Seed<UIPickerBase>(tags, "entrySpawnQueue", null);
        Seed<UIPickerBase>(tags, "nonSearchedFilteredEntries", null);
        int refreshes = 0;
        Action<WeaponPicker> tagSetup = delegate { ++refreshes; };
        state.Prepare(tags, tagSetup);
        Require(refreshes == 0, "Tags initialized twice in Awake");
        state.Apply(manager);
        state.Prepare(tags, tagSetup);
        Require(refreshes == 1, "Automatic tags not recomputed on reload");

        var picker = Blank<VehiclePicker>();
        var parent = Field<MultipleSlotPicker>("slots");
        var hidden = Field<VehiclePicker>("slots");
        var groupType = hidden.FieldType.GetGenericArguments()[0];
        var group = FormatterServices.GetUninitializedObject(groupType);
        var actual = Seed(picker, "slots", group);
        parent.SetValue(picker, Activator.CreateInstance(parent.FieldType));
        IList borrowed;
        PickerReload.BeforeClear(picker, out borrowed);
        Require(borrowed.Count == 1 && borrowed[0] == group, "Native clearer misses vehicle groups");
        PickerReload.AfterClear(borrowed);
        Require(borrowed.Count == 0 && actual.Count == 1, "Vehicle groups not restored");
        PickerReload.BeforeClear(tags, out borrowed);
        Require(borrowed == null, "Unrelated groups touched");
        Seed<UIPickerBase>(picker, "entrySpawnQueue", null);
        Seed<UIPickerBase>(picker, "nonSearchedFilteredEntries", null);
        var scheduled = Field<VehiclePicker>("scheduledForRender");
        var tasks = (IDictionary)Activator.CreateInstance(scheduled.FieldType);
        tasks.Add(0, null);
        scheduled.SetValue(picker, tasks);
        var copying = Field<VehiclePicker>("canStartSpawningCopies");
        copying.SetValue(picker, true);
        picker.waitingEntries = new Dictionary<UnityEngine.GameObject, List<VehicleEntryObject>>();
        state.Prepare(picker, null);
        state.Prepare(picker, null);
        Require(tasks.Count == 0 && !(bool)copying.GetValue(picker), "Old category copies scheduled");
        Console.WriteLine("PASS applied picker versions, pending rows, enabled maps, vehicle categories and tag refresh");
    }
}
