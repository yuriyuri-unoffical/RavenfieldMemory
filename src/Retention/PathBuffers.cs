using System;
using System.Reflection;
using System.Threading;
using Pathfinding;

namespace RavenfieldMemory
{
    // AstarPath 4.2.15 allocates an entire array of PathNode instances per worker.
    // Track the arrays themselves, without keeping the scene or handlers alive.
    internal sealed class PathBuffers
    {
        const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        internal static readonly Guid Audited = new Guid("8934ab06-3b88-465a-bfca-7e5c18b703f9");
        readonly WeakReference[][] generations = new WeakReference[6][];
        int next;
        WeakReference owner;
        bool confirmed;

        internal bool IsOwner(AstarPath scene)
        {
            return owner != null && !ReferenceEquals(scene, null) && ReferenceEquals(owner.Target, scene);
        }

        // The update thread is independent of the search workers. The game
        // clears its field even on a Join timeout, so check the prefix value.
        internal static Thread UpdateWorker(AstarPath scene)
        {
            return (Thread)Read(Read(scene, "graphUpdates"), "graphUpdateThread");
        }

        internal bool Confirm(AstarPath scene, Thread update)
        {
            if (!IsOwner(scene)) return false;
            confirmed = (update == null || (update.ThreadState & ThreadState.Stopped) != 0) &&
                ReferenceEquals(AstarPath.active, null) && ReferenceEquals(UpdateWorker(scene), null);
            return confirmed;
        }

        static object Read(object target, string name)
        {
            return target.GetType().GetField(name, Fields).GetValue(target);
        }

        internal string Capture(bool track, bool trim, AstarPath retiring = null)
        {
            if (typeof(AstarPath).Module.ModuleVersionId != Audited) return "bufferStatus=0";
            if (track)
            {
                owner = null;
                confirmed = false;
                generations[next] = null;
                var active = AstarPath.active;
                if (active)
                {
                    owner = new WeakReference(active);
                    var workers = (PathHandler[])Read(Read(active, "pathProcessor"), "pathHandlers");
                    var arrays = generations[next] = new WeakReference[workers.Length];
                    for (int i = 0; i < workers.Length; i++) arrays[i] = new WeakReference(workers[i].nodes);
                }
                next = (next + 1) % generations.Length;
            }
            long current = 0, older = 0;
            int count = 0;
            for (int i = 0; i < generations.Length; i++)
            {
                if (generations[i] == null) continue;
                foreach (var row in generations[i])
                {
                    var nodes = row.Target as PathNode[];
                    if (nodes == null) continue;
                    if ((i+1)%generations.Length == next) { current += nodes.Length; count++; }
                    else older += nodes.Length;
                }
            }
            var scene = owner == null ? null : owner.Target as AstarPath;
            int status = 0;
            long cleared = 0;
            if (!ReferenceEquals(scene, null))
            {
                status = 1;
                bool retired = ReferenceEquals(retiring, null) ? !scene : ReferenceEquals(retiring, scene);
                if (!track && retired && ReferenceEquals(AstarPath.active, null) && scene.data != null &&
                    scene.data.graphs == null)
                {
                    object processor = Read(scene, "pathProcessor");
                    var workers = (PathHandler[])Read(processor, "pathHandlers");
                    var arrays = generations[(next + generations.Length - 1) % generations.Length];
                    if (ReferenceEquals(Read(processor, "astar"), scene) && (bool)Read(Read(processor, "queue"), "terminate") &&
                        Stopped((Thread[])Read(processor, "threads")) && Matches(workers, arrays))
                    {
                        status = 2;
                        if (trim && confirmed) cleared = Release(workers);
                    }
                }
            }
            return "bufferStatus=" + status + " bufferWorkers=" + count + " bufferSlots=" + current +
                   " bufferOlder=" + older + " bufferCleared=" + cleared;
        }

        internal static bool Stopped(Thread[] threads)
        {
            if (threads == null || threads.Length == 0) return false;
            foreach (var t in threads) if (t == null || (t.ThreadState & ThreadState.Stopped) == 0) return false;
            return true;
        }

        internal static bool Matches(PathHandler[] handlers, WeakReference[] arrays)
        {
            if (handlers == null || arrays == null || handlers.Length != arrays.Length) return false;
            for (int i = 0; i < handlers.Length; i++)
                if (handlers[i] == null || handlers[i].nodes == null ||
                    !ReferenceEquals(handlers[i].nodes, arrays[i].Target)) return false;
            return true;
        }

        // OnDestroy has joined all threads, drained returns and destroyed the graphs.
        // Fail closed on any remaining node or search link, before changing any handler.
        internal static long Release(PathHandler[] workers)
        {
            long slots = 0;
            foreach (var worker in workers)
            {
                foreach (var node in worker.nodes)
                    if (node != null && (node.node != null || node.parent != null)) return -1;
                slots += worker.nodes.Length;
            }
            var empty = new PathNode[0];
            foreach (var worker in workers) worker.nodes = empty;
            return slots;
        }
    }
}
