using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace RavenfieldMemory
{
    // Verify the A* Pathfinding internals relied upon by PathBuffers, PathPools
    // and NavigationShutdown across Unity player rebuilds with new random MVIDs.
    internal static class NavigationContract
    {
        const string Reviewed = "0F34E5B0FD52B0AEDB5D3F812E6BF8258173C4BF9BE1AF938D366C395E0B5DCA";
        static readonly HashSet<string> Fields = new HashSet<string>(StringComparer.Ordinal) {
            "AstarPath::active", "AstarPath::data", "AstarPath::graphUpdates", "AstarPath::pathProcessor",
            "Pathfinding.AstarData::graphs",
            "Pathfinding.GraphUpdateProcessor::graphUpdateThread",
            "Pathfinding.PathProcessor::pathHandlers", "Pathfinding.PathProcessor::astar",
            "Pathfinding.PathProcessor::queue", "Pathfinding.PathProcessor::threads",
            "Pathfinding.ThreadControlQueue::terminate",
            "Pathfinding.PathHandler::nodes",
            "Pathfinding.PathNode::node", "Pathfinding.PathNode::parent",
            "Pathfinding.GraphNode::nodeIndex",
            "Pathfinding.Util.ArrayPool`1::pool", "Pathfinding.Util.ArrayPool`1::exactPool"
        };
        static readonly HashSet<string> BodyMethods = new HashSet<string>(StringComparer.Ordinal) {
            "AstarPath::OnDestroy",
            "Pathfinding.GraphNode::get_Destroyed",
            "Pathfinding.Util.ArrayPool`1::Claim",
            "Pathfinding.Util.ArrayPool`1::ClaimWithExactLength",
            "Pathfinding.Util.ArrayPool`1::Release"
        };

        internal static bool TryVerify(string managedPath, Guid loaded)
        {
            if (string.IsNullOrEmpty(managedPath) || loaded == Guid.Empty) return false;
            string path = Path.Combine(managedPath, "AstarPathfindingProject.dll");
            if (!File.Exists(path)) return false;
            using (var module = ModuleDefinition.ReadModule(path))
                return module.Mvid == loaded && Digest(module) == Reviewed;
        }

        internal static string Digest(ModuleDefinition module)
        {
            var lines = new List<string>();
            foreach (var type in module.GetTypes())
            {
                foreach (var field in type.Fields)
                    if (Fields.Contains(type.FullName + "::" + field.Name))
                        lines.Add("F " + ((int)field.Attributes).ToString("x", CultureInfo.InvariantCulture) + " " + field.FullName);
                foreach (var method in type.Methods)
                {
                    if (!method.HasBody) continue;
                    if (BodyMethods.Contains(type.FullName + "::" + method.Name))
                        lines.Add("B " + MethodBodyLine(method));
                }
            }
            lines.Sort(StringComparer.Ordinal);
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(string.Join("\n", lines)))).Replace("-", "");
        }

        static int TargetIndex(Instruction target, Dictionary<Instruction, int> index)
        {
            while (target != null && target.OpCode.Code == Code.Nop) target = target.Next;
            int at;
            return target != null && index.TryGetValue(target, out at) ? at : -1;
        }

        static string NormalizeOperand(object operand, Dictionary<Instruction, int> index)
        {
            if (operand == null) return "";
            if (operand is Instruction)
                return "br@" + TargetIndex((Instruction)operand, index).ToString(CultureInfo.InvariantCulture);
            var targets = operand as Instruction[];
            if (targets != null)
            {
                var sb = new StringBuilder("switch[");
                for (int i = 0; i < targets.Length; i++)
                {
                    if (i != 0) sb.Append(',');
                    sb.Append(TargetIndex(targets[i], index).ToString(CultureInfo.InvariantCulture));
                }
                return sb.Append(']').ToString();
            }
            if (operand is VariableDefinition)
                return "V_" + ((VariableDefinition)operand).Index.ToString(CultureInfo.InvariantCulture);
            if (operand is ParameterDefinition)
                return "P_" + ((ParameterDefinition)operand).Index.ToString(CultureInfo.InvariantCulture);
            if (operand is MemberReference)
                return Regex.Replace(((MemberReference)operand).FullName, @">d__\d+::", ">d__::");
            return Convert.ToString(operand, CultureInfo.InvariantCulture);
        }

        static string MethodBodyLine(MethodDefinition method)
        {
            var index = new Dictionary<Instruction, int>();
            int ordinal = 0;
            foreach (var op in method.Body.Instructions)
                if (op.OpCode.Code != Code.Nop) index[op] = ordinal++;
            var sb = new StringBuilder();
            sb.Append(((int)method.Attributes).ToString("x", CultureInfo.InvariantCulture)).Append(' ')
                .Append(method.FullName).Append(" {");
            foreach (var op in method.Body.Instructions)
            {
                if (op.OpCode.Code == Code.Nop) continue;
                sb.Append(' ').Append(op.OpCode.Code);
                string arg = NormalizeOperand(op.Operand, index);
                if (arg.Length != 0) sb.Append(':').Append(arg);
            }
            foreach (var h in method.Body.ExceptionHandlers)
                sb.Append(" EH:").Append(h.HandlerType).Append(':')
                    .Append(h.CatchType != null ? h.CatchType.FullName : "")
                    .Append('@').Append(TargetIndex(h.TryStart, index)).Append('-').Append(TargetIndex(h.TryEnd, index))
                    .Append('/').Append(TargetIndex(h.HandlerStart, index)).Append('-').Append(TargetIndex(h.HandlerEnd, index));
            sb.Append(" }");
            return sb.ToString();
        }
    }
}
