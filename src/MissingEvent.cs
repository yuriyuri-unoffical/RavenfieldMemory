using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using BepInEx.Logging;
using HarmonyLib;

namespace RavenfieldMemory
{
    internal static class MissingEvent
    {
        const string Owner = "org.ravenfield.memory.missingevent";
        static Harmony patches;

        internal static void Install(ManualLogSource logger)
        {
            if (patches != null) return;
            try
            {
                if (!StartupPolicy.PatchBuild(typeof(Destructible).Module.ModuleVersionId))
                    throw new NotSupportedException();
                var target = AccessTools.DeclaredMethod(typeof(Destructible), "Die", new[] { typeof(DamageInfo) });
                if (target == null || target.IsStatic || target.ReturnType != typeof(void))
                    throw new MissingMethodException();
                var existing = Harmony.GetPatchInfo(target);
                // RavenM reports a destroyed object in a void prefix. It neither
                // replaces the body nor consumes our terminal Lua event.
                if (existing != null && existing.Owners.Count != 0)
                {
                    if (existing.Prefixes.Count != 1 || existing.Postfixes.Count != 0 ||
                        existing.Transpilers.Count != 0 || existing.Finalizers.Count != 0)
                        throw new InvalidOperationException();
                    var prefix = existing.Prefixes[0].PatchMethod;
                    if (prefix.DeclaringType == null || prefix.DeclaringType.FullName != "RavenM.DestructibleDiePatch" ||
                        prefix.DeclaringType.Assembly.GetName().Name != "RavenM" ||
                        prefix.Name != "Prefix" || prefix.ReturnType != typeof(void))
                        throw new InvalidOperationException();
                }
                patches = new Harmony(Owner);
                patches.Patch(target, transpiler: new HarmonyMethod(typeof(MissingEvent), "Rewrite"));
                logger.LogInfo("Missing scene event guard enabled");
            }
            catch (Exception ex)
            {
                Shutdown();
                logger.LogWarning("Missing scene event guard unavailable: " + ex.GetType().Name);
                throw;
            }
        }

        internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = new List<CodeInstruction>(instructions);
            var field = typeof(Destructible).GetField("onDeath");
            var invoke = typeof(Lua.ScriptEvent<DamageInfo>).GetMethod("Invoke", new[] { typeof(DamageInfo) });
            if (field == null || field.IsStatic || field.FieldType != typeof(Lua.ScriptEvent<DamageInfo>) ||
                invoke == null || invoke.IsStatic || invoke.ReturnType != typeof(void))
                throw new MissingMethodException("Missing death event");
            // Keep the original leave targets on the receiver. A direct return
            // is only valid after the protected region, at the final dispatch.
            int call = code.FindIndex(c => c.Calls(invoke));
            if (call < 3 || call + 2 != code.Count || code.FindLastIndex(c => c.Calls(invoke)) != call ||
                code[call - 3].opcode != OpCodes.Ldarg_0 || !code[call - 2].LoadsField(field) ||
                code[call - 1].opcode != OpCodes.Ldarg_1 || code[call].opcode != OpCodes.Callvirt ||
                code[call + 1].opcode != OpCodes.Ret)
                throw new MissingMethodException("Unexpected Destructible.Die IL");
            for (int i = call - 3; i <= call + 1; ++i)
                if (code[i].blocks.Count != 0 || (i > call - 3 && code[i].labels.Count != 0))
                    throw new MissingMethodException("Unexpected control flow through death event");

            var present = generator.DefineLabel();
            int arg = call - 1;
            code[arg] = new CodeInstruction(code[arg]);
            code[arg].labels.Add(present);
            code.InsertRange(arg, new[] {
                new CodeInstruction(OpCodes.Dup), new CodeInstruction(OpCodes.Brtrue_S, present),
                new CodeInstruction(OpCodes.Pop), new CodeInstruction(OpCodes.Ret)
            });
            return code;
        }

        internal static void Shutdown()
        {
            if (patches == null) return;
            patches.UnpatchSelf();
            patches = null;
        }
    }
}
