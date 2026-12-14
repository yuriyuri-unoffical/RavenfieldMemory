// Validate the one modified game call without starting Unity.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RavenfieldMemory;
using UnityEngine.Events;

static class SceneResourcesILChecks
{
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs ev) {
            foreach (var dir in args.Take(2))
            {
                var path = Path.Combine(dir, new AssemblyName(ev.Name).Name + ".dll");
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        try { Run(); }
        catch (Exception ex)
        {
            for (Exception e = ex; e != null; e = e.InnerException)
                Console.Error.WriteLine(e.GetType().Name + " " + e.Message);
            Environment.ExitCode = 1;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run()
    {
        var target = AccessTools.DeclaredMethod(typeof(PreviewCamera), "Start", Type.EmptyTypes);
        if (target.Module.ModuleVersionId != new Guid("01e42e23-7b0e-4530-876b-1f40739138ce"))
            throw new NotSupportedException("Unknown game build");
        ILGenerator il;
        var before = PatchProcessor.GetOriginalInstructions(target, out il);
        var after = SceneResources.PreviewStart(before).ToList();
        var add = typeof(UnityEvent<int,int>).GetMethod("AddListener");
        var helper = typeof(SceneResources).GetMethod("SubscribePreview");
        if (after.Count != before.Count || !before[10].Calls(add) ||
            !before.Where((c, i) => i != 10).SequenceEqual(after.Where((c, i) => i != 10)) ||
            !after[10].Calls(helper) || after[10].opcode != OpCodes.Call)
            throw new InvalidOperationException("Unexpected PreviewCamera.Start rewrite");
        foreach (int i in new[] { 3, 6, 7, 8, 9, 10, 11, -1 })
        {
            var bad = i < 0 ? after : before.ToList();
            if (i >= 0) bad[i] = new CodeInstruction(OpCodes.Nop);
            try { SceneResources.PreviewStart(bad).ToList(); }
            catch (MissingMethodException) { continue; }
            throw new InvalidOperationException("Unsupported preview IL accepted");
        }
        Console.WriteLine("PASS PreviewCamera.Start call site, untouched setup and incompatible IL rejection");
    }
}
