using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RavenfieldMemory;

static class CatalogILChecks
{
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, e) => {
            foreach (var dir in args)
            {
                string path = Path.Combine(dir, new AssemblyName(e.Name).Name + ".dll");
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        Run();
    }

    static void Run()
    {
        if (!StartupPolicy.VerifiedBuild(typeof(SerializedTeamInfo).Module.ModuleVersionId)) throw new Exception();
        var plugin = Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RavenfieldMemory.dll"));
        var access = plugin.GetType("RavenfieldMemory.CatalogAccess", true);
        CheckColdSkin(plugin, access);
        var ctor = typeof(SerializedTeamInfo).GetConstructor(new[] { typeof(TeamInfo) });
        ILGenerator generator;
        var body = PatchProcessor.GetOriginalInstructions(ctor, out generator);
        var test = AccessTools.DeclaredMethod(access, "ReadMetadata");
        var original = body.FindIndex(op => op.LoadsField(typeof(VehicleInfo).GetField("prefab")));
        if (original < 0) throw new Exception("No vehicle read");
        var branch = body.FindLastIndex(original, op => op.opcode == OpCodes.Br_S || op.opcode == OpCodes.Br);
        if (branch < 1 || body[branch - 1].opcode != OpCodes.Ldnull) throw new Exception("No null path");
        body[branch - 1].opcode = OpCodes.Ldc_I4_0;
        bool rejected = false;
        try { test.Invoke(null, new object[] { body }); }
        catch (TargetInvocationException e) { rejected = e.InnerException is MissingMethodException; }
        if (!rejected) throw new Exception("Unsafe incoming branch accepted");
        body = PatchProcessor.GetOriginalInstructions(ctor, out generator);
        body.Insert(original + 1, new CodeInstruction(OpCodes.Nop));
        var result = (IEnumerable<CodeInstruction>)test.Invoke(null, new object[] { body });
        if (result.Count(op => op.Calls(AccessTools.DeclaredMethod(access, "HasVehicle"))) != 2)
            throw new Exception("Null joins lost");
        var deserialize = AccessTools.DeclaredMethod(typeof(SerializedTeamInfo), "Deserialize");
        body = PatchProcessor.GetOriginalInstructions(deserialize, out generator);
        body.Insert(0, new CodeInstruction(OpCodes.Nop));
        var restore = AccessTools.DeclaredMethod(access, "RestoreTeam");
        var restored = ((IEnumerable<CodeInstruction>)restore.Invoke(null, new object[] { body, deserialize })).ToList();
        foreach (string name in new[] { "RestoreVehicle", "RestoreTurret" })
            if (restored.Count(op => op.Calls(AccessTools.DeclaredMethod(access, name))) != 1)
                throw new Exception("Switch mismatch");
        Console.WriteLine("PASS catalog serialization, null branch joins, altered input and both team switches");
    }

    static void CheckColdSkin(Assembly plugin, Type access)
    {
        var catalog = plugin.GetType("RavenfieldMemory.Catalog", true);
        var owners = (System.Collections.IDictionary)AccessTools.Field(catalog, "skins").GetValue(null);
        var check = (Func<ActorSkin, bool>)Delegate.CreateDelegate(typeof(Func<ActorSkin, bool>),
            AccessTools.DeclaredMethod(access, "Skin"));
        var skin = new ActorSkin();
        var shell = new ActorSkin.MeshSkin(null, null, 0);
        skin.characterSkin = shell;
        if (!check(null) || !check(skin) || skin.characterSkin != shell)
            throw new Exception("Non-catalog skin intercepted");

        // An unavailable package always refuses hydration. A shell must not
        // bypass that refusal, even if a scene change repopulated the fields.
        var package = Activator.CreateInstance(plugin.GetType("RavenfieldMemory.Catalog+Package", true), true);
        AccessTools.Field(package.GetType(), "invalid").SetValue(package, true);
        owners.Add(skin, package);
        try
        {
            skin.armSkin = new ActorSkin.MeshSkin(null, null, 0);
            skin.kickLegSkin = new ActorSkin.MeshSkin(null, new UnityEngine.Material[0], 0);
            if (check(skin) || skin.characterSkin != null || skin.armSkin != null || skin.kickLegSkin == null)
                throw new Exception("Cold shell accepted or a nonempty field cleared");
            if (check(skin)) throw new Exception("Failed skin accepted on retry");
            skin.characterSkin = new ActorSkin.MeshSkin(null, new UnityEngine.Material[0], 0);
            if (check(skin)) throw new Exception("Missing mesh bypassed the catalog");
        }
        finally { owners.Remove(skin); }
        Console.WriteLine("PASS catalog cold skin shells, failed hydration, retries and native passthrough");
    }
}
