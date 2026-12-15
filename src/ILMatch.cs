using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace RavenfieldMemory
{
    // Small, single-call transpilers only. Match in both directions from
    // the actual method token and keep every original instruction position.
    internal sealed class ILMatch
    {
        readonly List<CodeInstruction> code;
        internal readonly int Site;
        int left, right, branch = -1;

        internal ILMatch(List<CodeInstruction> instructions, OpCode opcode, MethodInfo method)
        {
            code = instructions;
            if (method == null) throw new MissingMethodException();
            Site = code.FindIndex(c => c.Calls(method));
            if (Site < 0 || code[Site].opcode != opcode || Site != code.FindLastIndex(c => c.Calls(method)))
                throw new MissingMethodException("Missing or ambiguous call to " + method.Name);
            left = right = Site;
        }

        int Step(ref int cursor, int direction)
        {
            do { cursor += direction; }
            while (cursor >= 0 && cursor < code.Count && code[cursor].opcode == OpCodes.Nop);
            if (cursor < 0 || cursor >= code.Count) throw new MissingMethodException("Incomplete call site");
            return cursor;
        }

        internal int Before(OpCode op, MemberInfo member = null)
        {
            int i = Step(ref left, -1);
            if (code[i].opcode != op || !Equals(code[i].operand, member))
                throw new MissingMethodException("Unexpected instruction before call");
            return i;
        }

        internal void After(OpCode op, MemberInfo member = null)
        {
            int i = Step(ref right, 1);
            if (code[i].opcode != op || !Equals(code[i].operand, member))
                throw new MissingMethodException("Unexpected instruction after call");
        }

        internal int BeforeConstant(int value)
        {
            int i = Step(ref left, -1);
            if (!code[i].LoadsConstant(value)) throw new MissingMethodException("Unexpected constant");
            return i;
        }

        internal MethodInfo BeforeCall()
        {
            var instruction = code[Step(ref left, -1)];
            var method = instruction.operand as MethodInfo;
            if (instruction.opcode != OpCodes.Call || method == null) throw new MissingMethodException();
            return method;
        }

        internal void BeforeFalseBranch(int expectedTarget)
        {
            branch = Step(ref left, -1);
            var jump = code[branch];
            if ((jump.opcode != OpCodes.Brfalse && jump.opcode != OpCodes.Brfalse_S) || !(jump.operand is Label))
                throw new MissingMethodException("Expected a false branch");
            var label = (Label)jump.operand;
            int target = code.FindIndex(c => c.labels.Contains(label));
            if (target < 0 || target != code.FindLastIndex(c => c.labels.Contains(label)))
                throw new MissingMethodException("Missing or ambiguous branch target");
            while (target < code.Count && code[target].opcode == OpCodes.Nop) ++target;
            if (target != expectedTarget) throw new MissingMethodException("Unexpected branch target");
        }

        // The matched sequence ends in ret. No bypass into the sequence,
        // exception region, extra exit, or branch except the one checked above.
        internal void Verify(bool skipsWholeMethod = false)
        {
            for (int i = 0; i < code.Count; ++i)
            {
                var op = code[i].opcode;
                if (code[i].blocks.Count != 0 || (i != branch &&
                    (op.FlowControl == FlowControl.Branch || op.FlowControl == FlowControl.Cond_Branch)) ||
                    (i < left && (op.FlowControl == FlowControl.Return || op.FlowControl == FlowControl.Throw)) ||
                    (i > right && op != OpCodes.Nop))
                    throw new MissingMethodException("Unexpected control flow");
            }
            // Prefixes that can skip the entire method must preserve all
            // observable work. Only allow trivial, discarded input before it.
            if (!skipsWholeMethod) return;
            while (left > 0)
            {
                if (code[left - 1].opcode == OpCodes.Nop) { --left; continue; }
                Before(OpCodes.Pop);
                var op = code[Step(ref left, -1)].opcode;
                if (op != OpCodes.Ldarg_0 && op != OpCodes.Ldnull && op != OpCodes.Ldc_I4 &&
                    op != OpCodes.Ldc_I4_S && (op.Value < OpCodes.Ldc_I4_M1.Value || op.Value > OpCodes.Ldc_I4_8.Value))
                    throw new MissingMethodException("Unexpected work before guarded method");
            }
        }
    }
}
