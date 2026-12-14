using System;
using System.Collections.Generic;

namespace RavenfieldMemory
{
    // Two consecutive snapshots of integer instance IDs only. Missing IDs are
    // forgotten so a later appearance cannot be attributed to a long-dead object.
    internal sealed class GenerationIndex
    {
        Dictionary<int,int> last = new Dictionary<int,int>(), current = new Dictionary<int,int>();
        readonly int limit;
        internal GenerationIndex(int limit) { this.limit = limit; }

        internal bool Observe(int id, int generation)
        {
            int first;
            if (current.Count >= limit) throw new InvalidOperationException("Trace capacity");
            if (!last.TryGetValue(id, out first)) first = generation;
            current.Add(id, first);
            return first > 0 && first < generation;
        }

        internal bool IsPrior(int id, int generation)
        {
            int first;
            return current.TryGetValue(id, out first) && first > 0 && first < generation;
        }

        internal void End()
        {
            last.Clear();
            var old = last;
            last = current;
            current = old;
        }
    }

    // Consume the opportunity exactly once, even when denied. Never defer a
    // failed/unsafe request to the next scene or to a later point in the match.
    internal sealed class CollectionGate
    {
        int last;
        internal bool TryStart(int generation, bool retired, bool idleMenu, bool busy)
        {
            if (generation <= last) return false;
            last = generation;
            return generation > 1 && retired && idleMenu && !busy;
        }
    }
}
