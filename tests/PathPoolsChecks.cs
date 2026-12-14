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

static class PathPoolsChecks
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
        Console.WriteLine("PASS A* idle connections, active pathfinder, pool lock, live and borrowed slots");
    }

    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    static void Expect(string actual, string expected)
    {
        Check(actual == expected, "Unexpected path counters: " + actual);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run()
    {
        var stale = (GraphNode)FormatterServices.GetUninitializedObject(typeof(TriangleMeshNode));
        var live = (GraphNode)FormatterServices.GetUninitializedObject(typeof(TriangleMeshNode));
        typeof(GraphNode).GetField("nodeIndex", BindingFlags.NonPublic | BindingFlags.Instance)
            .SetValue(stale, 268435454);
        Check(stale.Destroyed && !live.Destroyed, "Node sentinel changed");
        var borrowed = Pool.Claim(4);
        borrowed[0].node = stale;
        var regular = Pool.Claim(2);
        var exact = Pool.ClaimWithExactLength(3);
        regular[0].node = stale;
        regular[0].cost = 791;
        regular[0].shapeEdge = 7;
        regular[1].node = live;
        exact[2].node = stale;
        var first = regular;
        var second = exact;
        Pool.Release(ref regular, false);
        Pool.Release(ref exact, true);
        const string initial = " pathArrays=2 pathSlots=5 pathNodeRefs=3 pathDeadRefs=2 pathClearedRefs=";
        Expect(PathPools.Capture(false), "pathStatus=1 pathTrim=0" + initial + "0");
        AstarPath.active = (AstarPath)FormatterServices.GetUninitializedObject(typeof(AstarPath));
        try { Expect(PathPools.Capture(true), "pathStatus=2 pathTrim=1" + initial + "0"); }
        finally { AstarPath.active = null; }

        var gate = typeof(Pool).GetField("pool", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        const string busy = "pathStatus=3 pathTrim=1 pathArrays=0 pathSlots=0 pathNodeRefs=0 pathDeadRefs=0 pathClearedRefs=0";
        lock (gate)
        {
            Expect(PathPools.Capture(true), busy);
            string result = null;
            var other = new Thread(() => { result = PathPools.Capture(true); });
            other.Start();
            Check(other.Join(3000), "Capture blocked on pool monitor");
            Expect(result, busy);
        }
        Check(first[0].node == stale && second[2].node == stale, "Skipped capture mutated nodes");
        Expect(PathPools.Capture(true), "pathStatus=1 pathTrim=1" + initial + "2");
        Expect(PathPools.Capture(true),
            "pathStatus=1 pathTrim=1 pathArrays=2 pathSlots=5 pathNodeRefs=1 pathDeadRefs=0 pathClearedRefs=0");
        Check(ReferenceEquals(Pool.Claim(2), first) && ReferenceEquals(Pool.ClaimWithExactLength(3), second),
            "Pool contents changed");
        Check(first[0].node == null && second[2].node == null && first[1].node == live &&
            first[0].cost == 791 && first[0].shapeEdge == 7 && borrowed[0].node == stale,
            "Only idle, destroyed node slots may be nulled");
    }
}
