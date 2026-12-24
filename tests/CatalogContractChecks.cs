using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Mono.Cecil;
using Mono.Cecil.Cil;
using RavenfieldMemory;

static class CatalogContractChecks
{
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, e) => {
            string path = Path.Combine(args[0], new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        Run(args[1]);
    }

    static void Run(string managed)
    {
        using (var module = ModuleDefinition.ReadModule(Path.Combine(managed, "Assembly-CSharp.dll")))
        {
            if (!StartupPolicy.VerifiedBuild(module.Mvid)) throw new Exception("Unreviewed test input");
            var digest = CatalogContract.Digest(module);
            var runtimeDigest = CatalogContract.RuntimeDigest(module);
            CatalogContract.Check(managed, module.Mvid);
            if (!CatalogContract.TryVerifyFull(managed, module.Mvid)) throw new Exception("Full contract rejected verified build");
            if (CatalogContract.TryVerifyFull(managed, Guid.NewGuid())) throw new Exception("Full contract accepted MVID mismatch");
            bool refused = false;
            try { CatalogContract.Check(managed, Guid.NewGuid()); }
            catch (NotSupportedException) { refused = true; }
            if (!refused) throw new Exception("Mismatched file accepted");
            module.Mvid = Guid.NewGuid();
            var start = module.GetType("GameManager").Methods.Single(x => x.Name == "StartLevel");
            var body = start.Body.Instructions;
            body.Insert(0, Instruction.Create(OpCodes.Nop));
            if (CatalogContract.Digest(module) != digest) throw new Exception("Offset or MVID dependency");
            var field = module.GetType("VehicleInfo").Fields.Single(x => x.Name == "prefab");
            body.Insert(0, Instruction.Create(OpCodes.Ldfld, field));
            if (CatalogContract.Digest(module) == digest) throw new Exception("Unknown cold field access accepted");
            body.RemoveAt(0);
            start.Parameters.RemoveAt(0);
            if (CatalogContract.Digest(module) == digest) throw new Exception("Changed signature accepted");

            var invoke = module.GetType("Lua.ScriptEvent").Methods.Single(x => x.Name == "UnsafeInvoke");
            invoke.Body.Instructions.Insert(0, Instruction.Create(OpCodes.Nop));
            if (CatalogContract.RuntimeDigest(module) != runtimeDigest) throw new Exception("Runtime Nop or MVID dependency");
            invoke.Body.Instructions.Insert(0, Instruction.Create(OpCodes.Ldnull));
            invoke.Body.Instructions.Insert(1, Instruction.Create(OpCodes.Pop));
            if (CatalogContract.RuntimeDigest(module) == runtimeDigest) throw new Exception("Changed ScriptEvent.UnsafeInvoke accepted");
            invoke.Body.Instructions.RemoveAt(0);
            invoke.Body.Instructions.RemoveAt(0);
            var pickerUpdate = module.GetType("VehiclePicker").Methods.Single(x => x.Name == "Update");
            pickerUpdate.Name = "UpdateRenamed";
            if (CatalogContract.RuntimeDigest(module) == runtimeDigest) throw new Exception("Renamed VehiclePicker.Update accepted");
        }
        using (var nav = ModuleDefinition.ReadModule(Path.Combine(managed, "AstarPathfindingProject.dll")))
        {
            if (!StartupPolicy.VerifiedNavigation(nav.Mvid)) throw new Exception("Unreviewed navigation input");
            var navDigest = NavigationContract.Digest(nav);
            if (!NavigationContract.TryVerify(managed, nav.Mvid)) throw new Exception("Navigation contract rejected verified A*");
            if (NavigationContract.TryVerify(managed, Guid.NewGuid())) throw new Exception("Navigation contract accepted MVID mismatch");
            nav.Mvid = Guid.NewGuid();
            var destroy = nav.GetType("AstarPath").Methods.Single(x => x.Name == "OnDestroy");
            destroy.Body.Instructions.Insert(0, Instruction.Create(OpCodes.Nop));
            if (NavigationContract.Digest(nav) != navDigest) throw new Exception("Navigation Nop or MVID dependency");
            destroy.Body.Instructions.Insert(0, Instruction.Create(OpCodes.Ldnull));
            destroy.Body.Instructions.Insert(1, Instruction.Create(OpCodes.Pop));
            if (NavigationContract.Digest(nav) == navDigest) throw new Exception("Changed AstarPath.OnDestroy accepted");
            destroy.Body.Instructions.RemoveAt(0);
            destroy.Body.Instructions.RemoveAt(0);
            var release = nav.GetType("Pathfinding.Util.ArrayPool`1").Methods.Single(x => x.Name == "Release");
            release.Body.Instructions.Insert(0, Instruction.Create(OpCodes.Ldnull));
            release.Body.Instructions.Insert(1, Instruction.Create(OpCodes.Pop));
            if (NavigationContract.Digest(nav) == navDigest) throw new Exception("Changed ArrayPool.Release accepted");
        }
        Console.WriteLine("PASS catalog, runtime and navigation contracts (shifted IL, unknown readers, body tamper and MVID mismatch)");
    }
}
