using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Pathfinding;

namespace RavenfieldMemory
{
    // Called on the main thread after returning to the menu. Count references
    // per slot, without allocating a set of nodes or retaining the snapshot.
    internal static class PathPools
    {
        static readonly Guid Audited = new Guid("8934ab06-3b88-465a-bfca-7e5c18b703f9");

        struct Counts
        {
            public long arrays, slots, nodes, dead, cleared;
        }

        internal static string Capture(bool trim)
        {
            Counts counts = new Counts();
            int status;
            try { status = Inspect(trim, ref counts); }
            catch (Exception) { status = 4; }
            return string.Format(CultureInfo.InvariantCulture,
                "pathStatus={0} pathTrim={1} pathArrays={2} pathSlots={3} pathNodeRefs={4} pathDeadRefs={5} pathClearedRefs={6}",
                status, trim ? 1 : 0, counts.arrays, counts.slots, counts.nodes, counts.dead, counts.cleared);
        }

        // Keep resolution of the optional game assembly inside Capture's try.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int Inspect(bool trim, ref Counts counts)
        {
            Type type = typeof(Pathfinding.Util.ArrayPool<Connection>);
            if (type.Module.ModuleVersionId != Audited) return 0;
            var pool = Buckets(type, "pool");
            var exact = Buckets(type, "exactPool");
            if (pool == null || pool.Length != 31 || exact == null || exact.Length != 257) return 0;

            // Both buckets use the same monitor. Audited Claim IL_003c,
            // ClaimWithExactLength IL_002a and Release IL_009f all lock pool.
            // Neither pop a bucket nor wait behind a pathfinding worker.
            if (Monitor.IsEntered(pool) || !Monitor.TryEnter(pool)) return 3;
            try
            {
                // Use managed null, even a destroyed Unity wrapper blocks edits.
                bool active = !ReferenceEquals(AstarPath.active, null);
                Visit(pool, trim && !active, ref counts);
                Visit(exact, trim && !active, ref counts);
                return active ? 2 : 1;
            }
            finally { Monitor.Exit(pool); }
        }

        static Stack<Connection[]>[] Buckets(Type type, string name)
        {
            FieldInfo field = type.GetField(name, BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly);
            if (field == null || !field.IsInitOnly || field.FieldType != typeof(Stack<Connection[]>[])) return null;
            return (Stack<Connection[]>[])field.GetValue(null);
        }

        static void Visit(Stack<Connection[]>[] buckets, bool trim, ref Counts counts)
        {
            foreach (var bucket in buckets)
            {
                if (bucket == null) continue;
                foreach (var array in bucket)
                {
                    counts.arrays++;
                    counts.slots += array.Length;
                    for (int i = 0; i < array.Length; i++)
                    {
                        GraphNode node = array[i].node;
                        if (node == null) continue;
                        counts.nodes++;
                        if (!node.Destroyed) continue;
                        counts.dead++;
                        if (!trim) continue;
                        array[i].node = null;
                        counts.cleared++;
                    }
                }
            }
        }
    }
}
