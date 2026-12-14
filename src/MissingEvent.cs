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
                if (typeof(Destructible).Module.ModuleVersionId != new Guid("01e42e23-7b0e-4530-876b-1f40739138ce"))
                    throw new NotSupportedException();
                var target = AccessTools.DeclaredMethod(typeof(Destructible), "Die", new[] { typeof(DamageInfo) });
                if (target == null || target.IsStatic || target.ReturnType != typeof(void))
                    throw new MissingMethodException();
                var existing = Harmony.GetPatchInfo(target);
                if (existing != null && existing.Owners.Count != 0) throw new InvalidOperationException();
                patches = new Harmony(Owner);
                patches.Patch(target, transpiler: new HarmonyMethod(typeof(MissingEvent), "Rewrite"));
                logger.LogInfo("Missing scene event guard enabled");
            }
            catch (Exception ex)
            {
                Shutdown();
                logger.LogWarning("Missing scene event guard unavailable: " + ex.GetType().Name);
            }
        }

        internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = new List<CodeInstruction>(instructions);
            var field = typeof(Destructible).GetField("onDeath");
            var invoke = typeof(Lua.ScriptEvent<DamageInfo>).GetMethod("Invoke", new[] { typeof(DamageInfo) });
            int i = code.Count - 5;
            if (i != 71 || field == null || field.IsStatic || field.FieldType != typeof(Lua.ScriptEvent<DamageInfo>) ||
                invoke == null || code[i].opcode != OpCodes.Ldarg_0 || !code[i + 1].LoadsField(field) ||
                code[i + 2].opcode != OpCodes.Ldarg_1 || code[i + 2].labels.Count != 0 ||
                code[i + 3].opcode != OpCodes.Callvirt || !code[i + 3].Calls(invoke) || code[i + 4].opcode != OpCodes.Ret)
                throw new MissingMethodException("Unexpected Destructible.Die IL");

            // The original exception handler ends at IL_0094. Keep both leave
            // targets intact and check only the event loaded immediately after.
            var present = generator.DefineLabel();
            code[i + 2] = new CodeInstruction(code[i + 2]);
            code[i + 2].labels.Add(present);
            code.InsertRange(i + 2, new[] {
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
