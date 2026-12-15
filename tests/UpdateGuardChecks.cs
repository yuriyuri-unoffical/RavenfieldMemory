using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Lua;
using RavenfieldMemory;

static class UpdateGuardChecks
{
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs ev) {
            foreach (var dir in args.Take(2))
            {
                var file = Path.Combine(dir, new AssemblyName(ev.Name).Name + ".dll");
                if (File.Exists(file)) return Assembly.LoadFrom(file);
            }
            return null;
        };
        Run();
    }

    static void Reject(IEnumerable<CodeInstruction> input)
    {
        try { UpdateGuard.Rewrite(input).ToList(); }
        catch (MissingMethodException) { return; }
        throw new InvalidOperationException("Unsupported Lua Update IL accepted");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run()
    {
        var type = typeof(ScriptedBehaviour);
        if (!StartupPolicy.VerifiedBuild(type.Module.ModuleVersionId)) throw new NotSupportedException();
        var target = ScriptHook.Target(type, "Update", typeof(void));
        var invoke = ScriptHook.Target(type, "CallBuiltInMethod", typeof(void), typeof(LuaClass.Method));
        var helper = typeof(UpdateGuard).GetMethod("Run", new[] { type, typeof(LuaClass.Method) });
        ILGenerator il;
        var before = PatchProcessor.GetOriginalInstructions(target, out il);
        var shifted = new List<CodeInstruction> { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Pop) };
        foreach (var c in before) { shifted.Add(new CodeInstruction(OpCodes.Nop)); shifted.Add(c); }
        foreach (var input in new[] { before, shifted })
        {
            int site = input.FindIndex(c => c.Calls(invoke));
            var after = UpdateGuard.Rewrite(input).ToList();
            if (site < 0 || after[site].opcode != OpCodes.Call || !after[site].Calls(helper) ||
                !input.Where((c,i) => i != site).SequenceEqual(after.Where((c,i) => i != site)))
                throw new InvalidOperationException("Unexpected Lua Update rewrite");
            Reject(after);
            Reject(input.Concat(input));
        }
        foreach (var op in before.Where(c => c.opcode != OpCodes.Nop))
            Reject(before.Select(c => c == op ? new CodeInstruction(OpCodes.Nop) : c));
        Reject(before.Select(c => c.Calls(invoke) ? new CodeInstruction(OpCodes.Call, target) : c));
        Reject(new[] { new CodeInstruction(OpCodes.Br_S, il.DefineLabel()) }.Concat(before));
        Console.WriteLine("PASS shifted Lua Update, monitor preservation, wrong signatures, branches and ambiguous calls");
    }
}
