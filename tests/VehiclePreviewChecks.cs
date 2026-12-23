using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using RavenfieldMemory;
using UnityEngine;

static class VehiclePreviewChecks
{
    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e) {
            foreach (string dir in args)
            {
                string path = Path.Combine(dir, new AssemblyName(e.Name).Name + ".dll");
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        Run();
    }

    static void Check(bool result, string error)
    {
        if (!result) throw new InvalidOperationException(error);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run()
    {
        Check(StartupPolicy.VerifiedBuild(typeof(VehiclePicker).Module.ModuleVersionId), "unreviewed game");
        var plugin = Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "RavenfieldMemory.dll"));
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
        var type = plugin.GetType("RavenfieldMemory.VehiclePreview", true);
        type.GetMethod("Install", flags).Invoke(null, new object[] { null, null });
        var layout = (Func<bool, int, bool, int, int, bool>)Delegate.CreateDelegate(
            typeof(Func<bool, int, bool, int, int, bool>), type.GetMethod("LayoutReady", flags));
        foreach (int count in new[] { 49, 50, 51 })
        {
            int pending = Math.Max(0, count - 50);
            Check(!layout(pending == 0, pending, false, 1, 1), "enqueued before canvas layout at " + count);
            Check(!layout(true, 0, true, 2, 2), "enqueued during FinishedAddingEntries at " + count);
            Check(!layout(false, pending, true, 3, 1) && !layout(true, 1, true, 3, 1), "spawn queue ignored");
            Check(layout(true, 0, true, 3, 2), "settled page cannot render");
        }
        var overlap = (Func<Rect, float, float, float, float, bool>)Delegate.CreateDelegate(
            typeof(Func<Rect, float, float, float, float, bool>), type.GetMethod("Overlaps", flags));
        var viewport = new Rect(-50, -50, 100, 100);
        Check(overlap(viewport, -20, 30, -5, 15) && overlap(viewport, -60, -10, 20, 60), "visible or clipped card");
        Check(!overlap(viewport, -20, 30, 60, 90) && !overlap(viewport, -20, 30, -90, -60), "Y offscreen");
        Check(!overlap(viewport, 100000, 100010, -20, 20), "unlaid X offset");
        Check(!overlap(viewport, 10, 10, -20, 20) && !overlap(viewport, 0, 1, 20, 20) &&
            !overlap(new Rect(), -10, 10, -10, 10), "zero-sized card or viewport");
        var preview = plugin.GetType("RavenfieldMemory.CatalogPreview", true);
        var expired = (Func<long, long, long, bool>)Delegate.CreateDelegate(
            typeof(Func<long, long, long, bool>), preview.GetMethod("Expired", flags));
        long afterHydration = Stopwatch.Frequency * 8;
        Check(!expired(afterHydration + 1, afterHydration, Stopwatch.Frequency) &&
            expired(afterHydration + 5 * Stopwatch.Frequency, afterHydration, Stopwatch.Frequency),
            "LRU time must start at completion rather than the beginning of a long frame");
        Console.WriteLine("PASS vehicle Harmony targets, iterator and IL contracts, 49/50/51 layout, viewport and monotonic LRU");
    }
}
