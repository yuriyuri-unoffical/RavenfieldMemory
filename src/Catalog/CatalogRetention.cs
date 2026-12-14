using System.Collections.Generic;
using UnityEngine;

namespace RavenfieldMemory
{
    internal enum ReleasePolicy { Smart, Always }

    internal static partial class Catalog
    {
        static ReleasePolicy releasePolicy;
        static float keepUntil;
        static readonly List<Package> deferred = new List<Package>();

        static bool HasRoom()
        {
            ulong commit, physical;
            return MemoryCounters.TryHeadroom(out commit, out physical) &&
                physical >= 3072UL * 1024 * 1024 && commit >= 4096UL * 1024 * 1024;
        }

        internal static void OnStableMenu(float entered)
        {
            bool keep = releasePolicy == ReleasePolicy.Smart && HasRoom();
            keepUntil = keep ? entered + 300f : 0;
            TrimMenu(keep, keep ? "warm" : releasePolicy == ReleasePolicy.Always ? "always" : "pressure");
        }

        internal static void MenuTick(float now)
        {
            if (keepUntil > 0 && (now >= keepUntil || !HasRoom()))
            {
                TrimMenu(false, now >= keepUntil ? "idle" : "pressure");
                keepUntil = 0;
            }
            else CatalogPreview.Prune(false);
        }

        static void TrimMenu(bool keep, string reason)
        {
            int before = loaded, warm = 0;
            CatalogPreview.Prune(true);
            foreach (var p in packages)
            {
                if (!p.Resident) continue;
                if (keep && p.Warm) { ++warm; continue; }
                p.Warm = false;
                if (!CatalogPreview.Pinned(p)) p.Release();
                else foreach (var entry in p.Record.Mutators) entry.mutatorPrefab = null;
            }
            if (before > loaded) Resources.UnloadUnusedAssets();
            log.LogInfo("Catalog menu released=" + (before - loaded) + " resident=" + loaded +
                " warm=" + warm + " reason=" + reason);
        }

        // Compute the difference before submitting the first load. Menu clones
        // can still be rendering while the coroutine waits for new packages.
        static void SelectPackages(HashSet<Package> selected)
        {
            keepUntil = 0;
            deferred.Clear();
            CatalogPreview.Prune(true);
            int before = loaded;
            foreach (var p in packages)
            {
                p.Warm = selected.Contains(p);
                if (!p.Resident || p.Warm) continue;
                if (GameManager.instance.ingame || CatalogPreview.Pinned(p)) deferred.Add(p);
                else p.Release();
            }
            log.LogInfo("Catalog selection total=" + selected.Count + " reused=" + (loaded - deferred.Count) +
                " released=" + (before - loaded) + " deferred=" + deferred.Count);
        }

        internal static void ReleaseDeferred()
        {
            if (deferred.Count == 0) return;
            CatalogPreview.Prune(true);
            int before = loaded;
            for (int i = deferred.Count - 1; i >= 0; --i)
            {
                var p = deferred[i];
                if (CatalogPreview.Pinned(p)) continue;
                if (!p.Warm) p.Release();
                deferred.RemoveAt(i);
            }
            log.LogInfo("Catalog after scene released=" + (before - loaded) + " resident=" + loaded);
        }

        static void CancelSelection()
        {
            deferred.Clear();
            // Scripts can start a new map while the old scene is still live.
            if (!GameManager.instance.ingame) TrimMenu(false, "cancelled");
        }
    }
}
