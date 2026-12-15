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
            CatalogContract.Check(managed, module.Mvid);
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
        }
        Console.WriteLine("PASS catalog signatures, shifted IL, unknown reader and MVID mismatch");
    }
}
