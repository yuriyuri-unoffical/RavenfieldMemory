using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Logging;
using HarmonyLib;

namespace RavenfieldMemory
{
    internal static class ObjectCacheFix
    {
        const string Owner = "org.ravenfield.memory.objectcache";
        static Harmony patches;

        internal static void Install(ManualLogSource logger)
        {
            if (patches != null) return;
            try
            {
                var target = AccessTools.DeclaredMethod(typeof(Lua.ObjectCache), "Clean", Type.EmptyTypes);
                if (target == null || !target.IsStatic || target.ReturnType != typeof(void))
                    throw new MissingMethodException();
                foreach (var method in new[] { target, Predicate() })
                {
                    var existing = Harmony.GetPatchInfo(method);
                    if (existing != null && existing.Owners.Count != 0) throw new InvalidOperationException();
                }
                patches = new Harmony(Owner);
                patches.Patch(target, transpiler: new HarmonyMethod(typeof(ObjectCacheFix), "Rewrite"));
                logger.LogInfo("Lua object cache key fix enabled");
            }
            catch (Exception ex)
            {
                Shutdown();
                logger.LogWarning("Lua object cache key fix unavailable: " + ex.GetType().Name);
            }
        }

        static MethodInfo Predicate()
        {
            var method = AccessTools.DeclaredMethod(typeof(Lua.ObjectCache), "CanRemove", new[] { typeof(object) });
            if (method == null || !method.IsStatic || method.ReturnType != typeof(bool))
                throw new MissingMethodException();
            return method;
        }

        internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions)
        {
            var key = typeof(Lua.ObjectCache).GetNestedType("Key", BindingFlags.NonPublic);
            var obj = key == null ? null : AccessTools.DeclaredField(key, "obj");
            if (obj == null || !key.IsValueType || obj.IsStatic || !obj.IsInitOnly || obj.FieldType != typeof(object))
                throw new MissingFieldException();

            // Clean tests CanRemove(key) || CanRemove(cache[key].Target).
            // Read the wrapped object in place of boxing the struct. Keep the
            // original short circuit, weak-value test and deferred removals.
            var code = new List<CodeInstruction>(instructions);
            var canRemove = Predicate();
            var weakTarget = typeof(WeakReference).GetProperty("Target").GetGetMethod();
            int i = code.FindIndex(c => c.Calls(canRemove)) - 1;
            if (i < 1 || i + 8 >= code.Count || code.FindAll(c => c.Calls(canRemove)).Count != 2 ||
                code[i-1].opcode != OpCodes.Ldloc_2 || code[i].opcode != OpCodes.Box ||
                !Equals(code[i].operand, key) || code[i+1].opcode != OpCodes.Call ||
                (code[i+2].opcode != OpCodes.Brtrue_S && code[i+2].opcode != OpCodes.Brtrue) ||
                code[i+4].opcode != OpCodes.Ldloc_2 ||
                !code[i+6].Calls(weakTarget) || !code[i+7].Calls(canRemove) ||
                (code[i+8].opcode != OpCodes.Brfalse_S && code[i+8].opcode != OpCodes.Brfalse))
                throw new MissingMethodException("Unexpected Lua.ObjectCache.Clean IL");
            code[i] = new CodeInstruction(code[i]) { opcode = OpCodes.Ldfld, operand = obj };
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
