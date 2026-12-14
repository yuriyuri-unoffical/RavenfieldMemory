using System;
using System.Collections.Generic;
using UnityEngine;

namespace UnityEngine
{
    static class Resources
    {
        internal static int Collections;
        internal static void UnloadUnusedAssets() { ++Collections; }
    }
}

namespace RavenfieldMemory
{
    sealed class GameManager
    {
        internal static readonly GameManager instance = new GameManager();
        internal bool ingame;
    }

    static class MemoryCounters
    {
        internal static ulong Commit, Physical;
        internal static bool Available;
        internal static bool TryHeadroom(out ulong commit, out ulong physical)
        {
            commit = Commit;
            physical = Physical;
            return Available;
        }
    }

    static class CatalogPreview
    {
        internal static void Prune(bool all) { }
        internal static bool Pinned(Catalog.Package p) { return p.Visible; }
    }

    internal static partial class Catalog
    {
        sealed class Log { internal void LogInfo(string text) { } }
        static readonly Log log = new Log();
        static readonly List<Package> packages = new List<Package>();
        static int loaded;

        internal sealed class Mutator { internal object mutatorPrefab = new object(); }
        internal sealed class Record { internal Mutator[] Mutators = { new Mutator() }; }
        internal sealed class Package
        {
            internal readonly Record Record = new Record();
            internal bool Resident, Warm, Visible;
            internal Package(bool resident = true, bool warm = true, bool visible = false)
            {
                packages.Add(this);
                Visible = visible;
                Warm = warm;
                Resident = resident;
                if (resident) ++loaded;
            }
            internal void Release()
            {
                Check(Resident && !Visible, "double release or active preview");
                Resident = false;
                --loaded;
            }
        }

        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        static void Reset()
        {
            packages.Clear();
            deferred.Clear();
            keepUntil = loaded = Resources.Collections = 0;
            GameManager.instance.ingame = false;
            releasePolicy = ReleasePolicy.Smart;
            MemoryCounters.Available = true;
            MemoryCounters.Commit = 4096UL * 1024 * 1024;
            MemoryCounters.Physical = 3072UL * 1024 * 1024;
        }

        static void ExpectCold(string reason)
        {
            var old = new Package();
            var preview = new Package(visible: true);
            OnStableMenu(20);
            Check(!old.Resident && !old.Warm && loaded == 1, reason);
            Check(preview.Resident && !preview.Warm && preview.Record.Mutators[0].mutatorPrefab == null,
                "preview must keep its geometry and detach its mutator");
        }

        static void Main()
        {
            Reset();
            var warm = new Package();
            var unused = new Package(warm: false);
            OnStableMenu(20);
            MenuTick(319.99f);
            Check(warm.Warm && warm.Resident && !unused.Resident, "inclusive memory thresholds and warm set");
            MenuTick(320);
            MenuTick(321);
            Check(!warm.Resident && !warm.Warm && Resources.Collections == 2, "300 second expiry exactly once");

            Reset(); --MemoryCounters.Physical; ExpectCold("physical one byte short");
            Reset(); --MemoryCounters.Commit; ExpectCold("commit one byte short");
            Reset(); MemoryCounters.Available = false; ExpectCold("missing headroom");
            Reset(); releasePolicy = ReleasePolicy.Always; ExpectCold("always release");
            Reset();
            warm = new Package();
            OnStableMenu(20);
            --MemoryCounters.Commit;
            MenuTick(21);
            Check(!warm.Resident, "pressure during warm interval");

            Reset();
            var old = new Package();
            var shared = new Package();
            var preview = new Package(visible: true);
            var next = new Package(false, false);
            OnStableMenu(20);
            var selection = new HashSet<Package> { shared, next };
            SelectPackages(selection);
            Check(!old.Resident && !old.Warm && !next.Resident && next.Warm, "release difference before loading");
            Check(shared.Resident && shared.Warm && loaded == 2, "reuse only the intersection");
            Check(preview.Resident && !preview.Warm, "defer displayed package");
            ReleaseDeferred();
            Check(preview.Resident, "still displayed after scene change");
            preview.Visible = false;
            ReleaseDeferred();
            MenuTick(321);
            Check(!preview.Resident && shared.Resident && loaded == 1, "release once and cancel old expiry");

            Reset();
            GameManager.instance.ingame = true;
            old = new Package();
            SelectPackages(new HashSet<Package>());
            Check(old.Resident && !old.Warm, "do not unload the active scene");
            CancelSelection();
            ReleaseDeferred();
            Check(old.Resident && deferred.Count == 0, "failed transition must preserve the active scene");
            SelectPackages(new HashSet<Package>());
            GameManager.instance.ingame = false;
            ReleaseDeferred();
            ReleaseDeferred();
            Check(!old.Resident && loaded == 0, "scene release");
            Console.WriteLine("PASS catalog retention thresholds, pressure, expiry, preview, reuse and deferred release");
        }
    }
}
