using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;

namespace RavenfieldMemory
{
    internal static partial class Catalog
    {
        const int Parallelism = 4;
        static Plugin host;
        static bool resuming;
        static int completed, total;
        internal static bool Loading { get; private set; }

        internal static void DrawProgress()
        {
            GUI.depth = -100;
            GUI.Box(new Rect((Screen.width - 240) / 2, Screen.height - 85, 240, 36),
                "Loading mods " + completed + "/" + total + "...");
        }

        internal static bool StartLevel(MapEntryData map, GameModeParameters options)
        {
            if (resuming || packages.Count == 0) return true;
            if (Loading) return false;
            var timer = Stopwatch.StartNew();
            meshesReleased = 0;
            var game = GameManager.instance.gameInfo;
            var selected = new HashSet<Package>();
            foreach (var team in game.team)
            {
                foreach (var entry in team.availableWeapons.All()) selected.Add(OwnerOf(entry));
                foreach (var v in team.AllVehicles()) selected.Add(OwnerOf(v));
                foreach (var v in team.AllTurrets()) selected.Add(OwnerOf(v));
                selected.Add(OwnerOf(team.skin));
            }
            foreach (var entry in game.activeMutators) selected.Add(OwnerOf(entry));
            selected.Remove(null);
            SelectPackages(selected);
            foreach (var entry in game.activeMutators)
            {
                var p = OwnerOf(entry);
                if (p != null && p.Resident) p.Record.BindMutator(entry, p.Info);
            }
            selected.RemoveWhere(p => p.Resident);
            if (selected.Count == 0)
            {
                log.LogInfo("Catalog start hydrated=0 resident=" + loaded + " ms=" + timer.ElapsedMilliseconds);
                return true;
            }
            host.StartCoroutine(LoadLevel(map, options, selected, timer));
            return false;
        }

        static IEnumerator LoadLevel(MapEntryData map, GameModeParameters options, HashSet<Package> selected, Stopwatch timer)
        {
            var priority = Application.backgroundLoadingPriority;
            int uploadTime = QualitySettings.asyncUploadTimeSlice;
            int uploadBuffer = QualitySettings.asyncUploadBufferSize;
            uint cache = AssetBundle.memoryBudgetKB;
            var input = EventSystem.current;
            bool pauseInput = input && input.enabled;
            bool success = true;
            long last = 0, maxFrame = 0, work = 0;
            int start = loaded;
            total = selected.Count;
            completed = 0;
            Loading = true;
            try
            {
                if (pauseInput) input.enabled = false;
                SetCache(Math.Max(cache, 128u * 1024));
                Application.backgroundLoadingPriority = UnityEngine.ThreadPriority.High;
                QualitySettings.asyncUploadTimeSlice = Math.Max(uploadTime, 16);
                QualitySettings.asyncUploadBufferSize = Math.Max(uploadBuffer, 64);
                CacheRoutes.ClearAhead(true);
                var queue = new Queue<Package>(selected.OrderByDescending(p => p.Size));
                var running = new List<Package>(Parallelism);
                while (running.Count > 0 || (success && queue.Count > 0))
                {
                    long begin = timer.ElapsedTicks;
                    while (success && running.Count < Parallelism && queue.Count > 0)
                    {
                        var p = queue.Dequeue();
                        if (p.Resident) { ++completed; continue; }
                        running.Add(p);
                    }
                    // Submit all ready requests before any expensive prefab setup.
                    bool opened = false;
                    foreach (var p in running) opened |= p.Request();
                    if (opened)
                    {
                        int next = 0;
                        foreach (var p in queue)
                        {
                            if (++next > Parallelism) break;
                            CacheRoutes.PrepareContent(p.Path);
                        }
                    }
                    for (int i = running.Count - 1; i >= 0; --i)
                    {
                        var p = running[i];
                        if (!p.Poll()) continue;
                        if (p.Resident) ++completed;
                        else success = false;
                        running.RemoveAt(i);
                        if ((timer.ElapsedTicks - begin) * 1000 > Stopwatch.Frequency * 12) break;
                    }
                    work += timer.ElapsedTicks - begin;
                    long now = timer.ElapsedMilliseconds;
                    maxFrame = Math.Max(maxFrame, now - last);
                    last = now;
                    yield return null;
                }
            }
            finally
            {
                Application.backgroundLoadingPriority = priority;
                CacheRoutes.ClearAhead(true);
                SetCache(cache);
                QualitySettings.asyncUploadTimeSlice = uploadTime;
                QualitySettings.asyncUploadBufferSize = uploadBuffer;
                if (pauseInput && input) input.enabled = true;
                Loading = false;
            }
            log.LogInfo("Catalog start hydrated=" + (loaded - start) + " resident=" + loaded +
                " selected=" + total + " ms=" + timer.ElapsedMilliseconds + " maxFrameMs=" + maxFrame +
                " mainMs=" + work * 1000 / Stopwatch.Frequency + " meshesReleased=" + meshesReleased);
            log.LogInfo(CacheRoutes.Summary());
            if (!success) { CancelSelection(); yield break; }
            resuming = true;
            try { GameManager.StartLevel(map, options); }
            finally { resuming = false; }
        }

        static void SetCache(uint kb)
        {
            // Unity 2020.3 derives its per-file limit from the previous block
            // count. The second call applies the limit for the new capacity.
            AssetBundle.memoryBudgetKB = kb;
            AssetBundle.memoryBudgetKB = kb;
        }

        internal sealed partial class Package
        {
            internal long Size;
            readonly HashSet<TextAsset> sources = new HashSet<TextAsset>();
            AssetBundleCreateRequest open;
            AssetBundleRequest root;
            AssetBundle pending;

            // Poll Unity only on its main thread. Never access .assetBundle or
            // .asset before completion, as both getters can block the frame.
            internal bool Request()
            {
                if (invalid || bundle || root != null) return false;
                try
                {
                    busy = true;
                    if (open == null)
                    {
                        if (!CacheRoutes.ContentReady(Path)) return false;
                        if (CatalogStore.Key(new FileInfo(Path)) != Key) throw new IOException("RFC changed during session");
                        open = CacheRoutes.OpenContentAsync(Path);
                        if (open == null) throw new IOException("Cannot start RFC request");
                        return true;
                    }
                    if (!open.isDone) return false;
                    pending = CacheRoutes.ReadResult(open);
                    if (!pending) throw new IOException("Cannot open RFC");
                    root = pending.LoadAssetAsync<GameObject>(pending.GetAllAssetNames()[0]);
                    if (root == null) throw new IOException("Cannot start prefab request");
                }
                catch (Exception ex) { Fail(pending, ex); }
                return false;
            }

            internal bool Poll()
            {
                if (!invalid && !bundle && (root == null || !root.isDone)) return false;
                try
                {
                    if (invalid || bundle) return true;
                    Finish(pending, (GameObject)root.asset);
                }
                catch (Exception ex) { Fail(pending, ex); }
                finally
                {
                    busy = false;
                    pending = null;
                    open = null;
                    root = null;
                }
                return true;
            }
        }

        // The native worker diffs one global TextAsset snapshot. Overlapping
        // requests instead record the source while visiting each RFC's prefabs.
        static readonly Dictionary<TextAsset, int> scriptIds = new Dictionary<TextAsset, int>();

        // Avoid appending duplicate weak references to the game's hot list
        // every time the same package is reloaded for another round.
        static bool ScriptRegistered(TextAsset __0, ref bool __result)
        {
            if (!__0 || !scriptIds.ContainsKey(__0)) return true;
            __result = true;
            return false;
        }

        static bool ScriptBundle(TextAsset __0, ref int? __result)
        {
            int id;
            if (!__0 || !scriptIds.TryGetValue(__0, out id)) return true;
            __result = id;
            return false;
        }

        sealed partial class ScriptContext : ModContextPrefabVisitor
        {
            readonly ModContentInformation info;
            readonly HashSet<TextAsset> sources;
            internal ScriptContext(ModContentInformation info, HashSet<TextAsset> sources) : base(info)
            {
                this.info = info;
                this.sources = sources;
            }

            void Add(TextAsset asset)
            {
                if (asset && sources.Add(asset)) scriptIds[asset] = info.bundleId;
            }

            public override void OnPrefabGameObjectVisited(GameObject prefab)
            {
                if (releaseMeshes) prefabs.Add(prefab);
                foreach (var context in prefab.GetComponentsInChildren<IModContext>(true))
                {
                    context.SetModContentInfo(info);
                    var script = context as Lua.ScriptedBehaviour;
                    if (!script) continue;
                    Add(script.source);
                    if (script.targets != null)
                        foreach (var target in script.targets)
                        {
                            Add(target.value as TextAsset);
                            if (releaseMeshes && target.value is Mesh) required.Add((Mesh)target.value);
                        }
                }
            }
        }
    }
}
