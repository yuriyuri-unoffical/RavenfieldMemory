// Isolated process using the installed managed A* assembly, without a Unity player.
using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Threading;
using Pathfinding;
using RavenfieldMemory;
using Pool = Pathfinding.Util.ArrayPool<Pathfinding.Connection>;

static class PathBuffersChecks
{
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e) {
            foreach (var dir in args)
            {
                string path = System.IO.Path.Combine(dir, new AssemblyName(e.Name).Name + ".dll");
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        Run();
        Console.WriteLine("PASS retired search buffers");
    }

    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run()
    {
        var a = (PathHandler)FormatterServices.GetUninitializedObject(typeof(PathHandler));
        var b = (PathHandler)FormatterServices.GetUninitializedObject(typeof(PathHandler));
        var workers = new[] { a, b };
        a.nodes = new[] { new PathNode(), new PathNode() };
        b.nodes = new[] { new PathNode() };
        var first = a.nodes;
        var second = b.nodes;
        var expected = new[] { new WeakReference(first), new WeakReference(second) };
        Check(PathBuffers.Matches(workers, expected), "Expected worker identity");
        Check(!PathBuffers.Matches(workers, null), "Null tracking");
        b.nodes = new PathNode[1];
        Check(!PathBuffers.Matches(workers, expected), "Replaced array");
        b.nodes = second;
        b.nodes[0].parent = a.nodes[1];
        Check(PathBuffers.Release(workers) == -1 && a.nodes == first && b.nodes == second, "Dangling link");
        b.nodes[0].parent = null;
        b.nodes[0].node = (GraphNode)FormatterServices.GetUninitializedObject(typeof(TriangleMeshNode));
        Check(PathBuffers.Release(workers) == -1 && a.nodes == first && b.nodes == second, "Live node");
        b.nodes[0].node = null;
        var thread = new Thread(new ThreadStart(delegate { }));
        Check(!PathBuffers.Stopped(null) && !PathBuffers.Stopped(new Thread[0]), "Unknown workers");
        Check(!PathBuffers.Stopped(new[] { thread }) && !PathBuffers.Stopped(new[] { Thread.CurrentThread }), "Worker still active");
        thread.Start();
        thread.Join();
        Check(PathBuffers.Stopped(new[] { thread }), "Completed worker");
        var owner = (AstarPath)FormatterServices.GetUninitializedObject(typeof(AstarPath));
        var other = (AstarPath)FormatterServices.GetUninitializedObject(typeof(AstarPath));
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var updates = typeof(AstarPath).GetField("graphUpdates", flags);
        object updater = FormatterServices.GetUninitializedObject(updates.FieldType);
        updates.SetValue(owner, updater);
        var field = updates.FieldType.GetField("graphUpdateThread", flags);
        var tracked = new PathBuffers();
        typeof(PathBuffers).GetField("owner", flags).SetValue(tracked, new WeakReference(owner));
        Check(!tracked.Confirm(other, thread), "Different graph owner");
        Check(!tracked.Confirm(owner, Thread.CurrentThread), "Join timeout with missing thread field");
        field.SetValue(updater, Thread.CurrentThread);
        Check(!tracked.Confirm(owner, thread), "Graph thread replacement");
        field.SetValue(updater, null);
        AstarPath.active = other;
        Check(!tracked.Confirm(owner, thread), "New graph already active");
        AstarPath.active = null;
        Check(tracked.Confirm(owner, thread), "Verified graph shutdown");
        Check(tracked.Confirm(owner, null), "No graph worker");
        Check(PathBuffers.Release(workers) == 3 && a.nodes.Length == 0 && b.nodes.Length == 0, "Release");
        Check(!PathBuffers.Matches(workers, expected), "Stale identity");
        Check(first.Length == 2 && second.Length == 1 && PathBuffers.Release(workers) == 0, "Repeat release");
    }
}
