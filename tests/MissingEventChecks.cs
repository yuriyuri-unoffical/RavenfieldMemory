// Exercise the original and edited terminal branches outside the game.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using HarmonyLib;
using RavenfieldMemory;

static class MissingEventChecks
{
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs ev) {
            foreach (string dir in args.Take(2))
            {
                string path = Path.Combine(dir, new AssemblyName(ev.Name).Name + ".dll");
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

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    sealed class Listener
    {
        internal int calls;
        internal Exception error;
        public void Invoke(DamageInfo arg) { calls++; if (error != null) throw error; }
    }

    // Start with the result of the field read. A managed test receiver stands
    // in for Lua so no Unity instance or script engine has to be initialized.
    static Action<Listener, DamageInfo> Terminal(List<CodeInstruction> original, bool guard)
    {
        var fn = new DynamicMethod("Notify", typeof(void), new[] { typeof(Listener), typeof(DamageInfo) },
            typeof(MissingEventChecks), true);
        var il = fn.GetILGenerator();
        var code = guard ? MissingEvent.Rewrite(original, il) : original;
        il.Emit(OpCodes.Ldarg_0);
        foreach (var c in code.Skip(73))
        {
            foreach (var label in c.labels) il.MarkLabel(label);
            if (c.opcode == OpCodes.Callvirt) il.Emit(c.opcode, typeof(Listener).GetMethod("Invoke"));
            else if (c.operand is Label) il.Emit(c.opcode, (Label)c.operand);
            else il.Emit(c.opcode);
        }
        return (Action<Listener, DamageInfo>)fn.CreateDelegate(typeof(Action<Listener, DamageInfo>));
    }

    // The desktop CLR cannot JIT Unity's native calls in the body of Die.
    // Patch its exact final five instructions in a managed stand-in instead.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Dispatch(Destructible owner, DamageInfo info) { owner.onDeath.Invoke(info); }

    static IEnumerable<CodeInstruction> PadAndGuard(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var pad = Enumerable.Range(0,71).Select(i => new CodeInstruction(OpCodes.Nop));
        return MissingEvent.Rewrite(pad.Concat(instructions), generator);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run()
    {
        var target = AccessTools.DeclaredMethod(typeof(Destructible), "Die", new[] { typeof(DamageInfo) });
        Check(target.Module.ModuleVersionId == new Guid("01e42e23-7b0e-4530-876b-1f40739138ce"), "Unknown game build");
        ILGenerator gen;
        var before = PatchProcessor.GetOriginalInstructions(target, out gen);
        var after = MissingEvent.Rewrite(before, gen).ToList();
        var handler = target.GetMethodBody().ExceptionHandlingClauses.Cast<ExceptionHandlingClause>().Single();
        Check(handler.HandlerOffset + handler.HandlerLength == 0x94 &&
            before.Count == 76 && after.Count == 80 && before.Take(73).SequenceEqual(after.Take(73)) &&
            before.Skip(74).SequenceEqual(after.Skip(78)) && after[77].opcode == OpCodes.Ldarg_1 &&
            after[78].Calls(typeof(Lua.ScriptEvent<DamageInfo>).GetMethod("Invoke")), "Changed original event dispatch");
        foreach (int i in new[] { 71, 72, 73, 74, 75, -1 })
        {
            var wrong = i < 0 ? after : before.ToList();
            if (i >= 0) wrong[i] = new CodeInstruction(OpCodes.Nop);
            try { MissingEvent.Rewrite(wrong, gen).ToList(); }
            catch (MissingMethodException) { continue; }
            throw new InvalidOperationException("Unsupported IL accepted");
        }

        bool reproduced = false;
        try { Terminal(before, false)(null, default(DamageInfo)); }
        catch (NullReferenceException) { reproduced = true; }
        Check(reproduced, "Original missing callback did not fail");
        var notify = Terminal(before, true);
        notify(null, default(DamageInfo));
        var listener = new Listener();
        notify(listener, default(DamageInfo));
        Check(listener.calls == 1, "Callback lost or doubled");
        listener.error = new NullReferenceException("inside listener");
        Exception caught = null;
        try { notify(listener, default(DamageInfo)); }
        catch (Exception ex) { caught = ex; }
        Check(listener.calls == 2 && ReferenceEquals(caught, listener.error), "Callback exception changed");

        var stub = AccessTools.DeclaredMethod(typeof(MissingEventChecks), "Dispatch");
        var owner = (Destructible)FormatterServices.GetUninitializedObject(typeof(Destructible));
        var harness = new Harmony("org.ravenfield.memory.tests.event");
        try
        {
            harness.Patch(stub, transpiler: new HarmonyMethod(typeof(MissingEventChecks), "PadAndGuard"));
            Dispatch(owner, default(DamageInfo));
        }
        finally { harness.UnpatchSelf(); }
        bool restored = false;
        try { Dispatch(owner, default(DamageInfo)); }
        catch (NullReferenceException) { restored = true; }
        Check(restored, "Fixture dispatch was not restored");
        Console.WriteLine("PASS missing event, original IL and handler, callback propagation and managed Harmony replay");
    }
}
