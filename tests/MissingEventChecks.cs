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
        int receiver = original.FindLastIndex(c => c.LoadsField(typeof(Destructible).GetField("onDeath")));
        Check(receiver >= 0, "Missing event receiver");
        foreach (var c in code.Skip(receiver + 1))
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

    static void Reject(List<CodeInstruction> code, ILGenerator generator)
    {
        try { MissingEvent.Rewrite(code, generator).ToList(); }
        catch (MissingMethodException) { return; }
        throw new InvalidOperationException("Unsupported IL accepted");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run()
    {
        var target = AccessTools.DeclaredMethod(typeof(Destructible), "Die", new[] { typeof(DamageInfo) });
        Check(StartupPolicy.VerifiedBuild(target.Module.ModuleVersionId), "Unknown game build");
        ILGenerator gen;
        var before = PatchProcessor.GetOriginalInstructions(target, out gen);
        var after = MissingEvent.Rewrite(before, gen).ToList();
        int start = before.FindLastIndex(c => c.LoadsField(typeof(Destructible).GetField("onDeath"))) - 1;
        int arg = start + 2;
        Check(start > 0 && before[start].labels.Count != 0 &&
            before[start - 1].blocks.Any(b => b.blockType == ExceptionBlockType.EndExceptionBlock) &&
            before.Where(c => c.opcode == OpCodes.Leave || c.opcode == OpCodes.Leave_S)
                .Count(c => before[start].labels.Contains((Label)c.operand)) == 2,
            "Original exception handler must end before the dispatch");
        Check(after.Count == before.Count + 4 && before.Take(arg).SequenceEqual(after.Take(arg)) &&
            before.Skip(arg + 1).SequenceEqual(after.Skip(arg + 5)) && after[arg + 4].opcode == OpCodes.Ldarg_1 &&
            after[arg + 5].Calls(typeof(Lua.ScriptEvent<DamageInfo>).GetMethod("Invoke")), "Changed original event dispatch");
        var shifted = new[] { new CodeInstruction(OpCodes.Nop) }.Concat(before).ToList();
        Check(MissingEvent.Rewrite(shifted, gen).Count() == shifted.Count + 4, "Shifted dispatch rejected");
        for (int i = start; i < before.Count; ++i)
        {
            var wrong = before.ToList();
            wrong[i] = new CodeInstruction(OpCodes.Nop);
            Reject(wrong, gen);
        }
        Reject(after, gen);
        Reject(before.Skip(arg).ToList(), gen);
        Reject(before.Concat(before).ToList(), gen);
        var jumped = before.Select(c => new CodeInstruction(c)).ToList();
        jumped[arg].labels.Add(gen.DefineLabel());
        Reject(jumped, gen);
        var protectedTail = before.Select(c => new CodeInstruction(c)).ToList();
        protectedTail[start].blocks.Add(new ExceptionBlock(ExceptionBlockType.BeginExceptionBlock));
        Reject(protectedTail, gen);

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
            harness.Patch(stub, transpiler: new HarmonyMethod(typeof(MissingEvent), "Rewrite"));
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
