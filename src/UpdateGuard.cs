using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using BepInEx.Logging;
using HarmonyLib;
using Lua;
using MoonSharp.Interpreter;
using UnityEngine;

namespace RavenfieldMemory
{
    // Only the Update call site is wrapped. Monitors, events, other built-ins
    // and the game's original exception reporter remain on their normal paths.
    internal static class UpdateGuard
    {
        delegate void Invoke(ScriptedBehaviour instance, LuaClass.Method method);
        static Invoke original;
        static Harmony harmony;
        static ManualLogSource log;
        static ConditionalWeakTable<ScriptedBehaviour, UpdateRetry> states;
        static bool active, tracking;
        static long skipped;
        [ThreadStatic] static ScriptedBehaviour current;
        [ThreadStatic] static ulong fault;

        internal static void Install(ManualLogSource logger)
        {
            log = logger;
            try
            {
                var update = ScriptHook.Target(typeof(ScriptedBehaviour), "Update", typeof(void));
                var invoke = ScriptHook.Target(typeof(ScriptedBehaviour), "CallBuiltInMethod", typeof(void), typeof(LuaClass.Method));
                var report = ScriptHook.Target(typeof(ScriptConsole), "LogException", typeof(void), typeof(InterpreterException));
                original = (Invoke)Delegate.CreateDelegate(typeof(Invoke), invoke);
                states = new ConditionalWeakTable<ScriptedBehaviour, UpdateRetry>();
                harmony = new Harmony("org.ravenfield.memory.retry");
                harmony.Patch(report, prefix: new HarmonyMethod(typeof(UpdateGuard), "Observe"));
                harmony.Patch(update, transpiler: new HarmonyMethod(typeof(UpdateGuard), "Rewrite"));
                active = true;
                log.LogInfo("Update retry enabled");
            }
            catch { Shutdown(); throw; }
        }

        internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var type = typeof(ScriptedBehaviour);
            var invoke = AccessTools.DeclaredMethod(type, "CallBuiltInMethod", new[] { typeof(LuaClass.Method) });
            var monitor = AccessTools.DeclaredMethod(type, "UpdateMonitors", Type.EmptyTypes);
            var update = AccessTools.DeclaredField(type, "update");
            if (invoke == null || invoke.IsStatic || invoke.ReturnType != typeof(void) ||
                monitor == null || monitor.IsStatic || monitor.ReturnType != typeof(void) ||
                update == null || update.IsStatic || update.FieldType != typeof(LuaClass.Method))
                throw new MissingMethodException("Unexpected Lua Update signature");
            var match = new ILMatch(code, OpCodes.Call, invoke);
            match.Before(OpCodes.Ldfld, update);
            match.Before(OpCodes.Ldarg_0);
            match.Before(OpCodes.Ldarg_0);
            match.Before(OpCodes.Call, monitor);
            match.Before(OpCodes.Ldarg_0);
            match.After(OpCodes.Ret);
            match.Verify();
            code[match.Site] = new CodeInstruction(code[match.Site]) {
                opcode = OpCodes.Call, operand = AccessTools.DeclaredMethod(typeof(UpdateGuard), "Run")
            };
            return code;
        }

        // Confirm a direct call, not a nested Lua event, ScriptedBehaviour.Call
        // or a manually logged warning. Inspect frames only on a matching fault.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool Direct()
        {
            int calls = 0;
            var trace = new StackTrace(false);
            for (int i = 1; i < trace.FrameCount; ++i)
            {
                var method = trace.GetFrame(i).GetMethod();
                if (method == null) continue;
                if (method.DeclaringType == typeof(UpdateGuard) && method.Name == "Run") return calls == 1;
                if (method.DeclaringType == typeof(ScriptEngine) && method.Name == "Call") calls++;
                if (method.DeclaringType == typeof(ScriptedBehaviour) && method.Name == "Call") return false;
            }
            return false;
        }

        static void Observe(InterpreterException __0)
        {
            if (!active || ReferenceEquals(current, null)) return;
            try
            {
                ScriptEvent ev;
                if (fault != 0 || !(__0 is ScriptRuntimeException) ||
                    !ReferenceEquals(current, ScriptedBehaviour.currentInvokingBuiltInMethodSource) ||
                    RavenscriptManager.events.TryGetCurrentEvent(out ev) || !current.source)
                { fault = ulong.MaxValue; return; }
                string name = current.source.name;
                string message = __0.DecoratedMessage;
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(message) || message.Length > 512 ||
                    !message.EndsWith("): attempt to index a nil value", StringComparison.Ordinal) ||
                    !message.StartsWith(name + ":(", StringComparison.Ordinal) || !Direct())
                { fault = ulong.MaxValue; return; }

                // Do not retain user text, names, exception objects or assets.
                ulong hash = 14695981039346656037UL;
                foreach (char c in message) hash = unchecked((hash ^ c) * 1099511628211UL);
                fault = hash;
            }
            catch { fault = ulong.MaxValue; }
        }

        static void StopTracking()
        {
            active = false;
            try { if (log != null) log.LogWarning("Update retry stopped. Running all updates."); }
            catch { }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Run(ScriptedBehaviour instance, LuaClass.Method method)
        {
            if (!active || !ReferenceEquals(current, null))
            {
                if (active) fault = ulong.MaxValue;
                original(instance, method);
                return;
            }

            UpdateRetry state = null;
            try
            {
                if (tracking && states.TryGetValue(instance, out state) &&
                    state.Skip(Time.realtimeSinceStartup, Source(instance)))
                {
                    skipped++;
                    return;
                }
            }
            catch { StopTracking(); }

            current = instance;
            fault = 0;
            ulong observed;
            try
            {
                original(instance, method);
                observed = fault;
            }
            finally
            {
                current = null;
                fault = 0;
            }
            if (!active) return;
            try
            {
                if (observed == 0 || observed == ulong.MaxValue)
                {
                    if (state != null) states.Remove(instance);
                    return;
                }
                if (state == null)
                {
                    state = new UpdateRetry();
                    states.Add(instance, state);
                    tracking = true;
                }
                state.Record(Time.realtimeSinceStartup, Source(instance), observed);
            }
            catch { StopTracking(); }
        }

        static int Source(ScriptedBehaviour instance)
        {
            return instance.source ? instance.source.GetInstanceID() : 0;
        }

        internal static void Shutdown()
        {
            active = tracking = false;
            ScriptHook.Detach(ref harmony, log);
            if (log != null) log.LogInfo("Update retry skipped=" + skipped);
            states = null;
            skipped = 0;
            log = null;
        }
    }
}
