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
        static IEnumerator activeLoad;
        static string loadFailure;
        static bool resuming;
        static int completed, total;
        internal static bool Loading { get; private set; }

        internal static void DrawProgress()
        {
            if (!Loading && loadFailure == null) return;
            GUI.depth = -100;
            if (Loading)
            {
                GUI.Box(new Rect((Screen.width - 240) / 2, Screen.height - 85, 240, 36),
                    "Loading mods " + completed + "/" + total + "...");
                return;
            }
            var style = new GUIStyle(GUI.skin.label) { wordWrap = true, richText = false };
            float width = Math.Min(540, Screen.width - 24);
            if (width < 140) return;
            float height = style.CalcHeight(new GUIContent(loadFailure), width - 32) + 86;
            float x = (Screen.width - width) / 2, y = (Screen.height - height) / 2;
            GUI.Box(new Rect(x, y, width, height), "Ravenfield Memory");
            GUI.Label(new Rect(x + 16, y + 28, width - 32, height - 80), loadFailure, style);
            if (GUI.Button(new Rect((Screen.width - 100) / 2, y + height - 40, 100, 28), "Close"))
                loadFailure = null;
        }

        internal static void CancelLoad()
        {
            // Unity can stop coroutines without disposing the suspended iterator.
            if (activeLoad != null) ((IDisposable)activeLoad).Dispose();
            activeLoad = null;
            loadFailure = null;
        }

        static void Restore(Action action)
        {
            try { action(); }
            catch (Exception ex) { log.LogWarning("Catalog cleanup: " + ex.GetType().Name); }
        }

        internal static bool StartLevel(MapEntryData map, GameModeParameters options)
        {
            if (resuming || packages.Count == 0) return true;
            if (Loading) return false;
            loadFailure = null;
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
            bool fromJello = JumBridge.IncludeSelection(selected);
            ClassCreatorBridge.IncludeSelection(selected);
            selected.Remove(null);
            VehiclePreview.AdoptForLoad(selected);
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
            activeLoad = LoadLevel(map, options, selected, timer, fromJello);
            host.StartCoroutine(activeLoad);
            return false;
        }

        static IEnumerator LoadLevel(MapEntryData map, GameModeParameters options, HashSet<Package> selected,
            Stopwatch timer, bool fromJello)
        {
            var priority = Application.backgroundLoadingPriority;
            int uploadTime = QualitySettings.asyncUploadTimeSlice;
            int uploadBuffer = QualitySettings.asyncUploadBufferSize;
            uint cache = AssetBundle.memoryBudgetKB;
            var input = EventSystem.current;
            var running = new List<Package>(Parallelism);
            bool success = false;
            long last = 0, maxFrame = 0, work = 0;
            int start = loaded;
            total = selected.Count;
            completed = 0;
            Loading = true;
            try
            {
                if (input) input.enabled = false;
                SetCache(Math.Max(cache, 128u * 1024));
                Application.backgroundLoadingPriority = UnityEngine.ThreadPriority.High;
                QualitySettings.asyncUploadTimeSlice = Math.Max(uploadTime, 16);
                QualitySettings.asyncUploadBufferSize = Math.Max(uploadBuffer, 64);
                CacheRoutes.ClearAhead(true);
                var queue = new Queue<Package>(selected.OrderByDescending(p => p.Size));
                while (running.Count > 0 || queue.Count > 0)
                {
                    long begin = timer.ElapsedTicks;
                    while (running.Count < Parallelism && queue.Count > 0)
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
                        running.RemoveAt(i);
                        if (!p.Resident)
                        {
                            loadFailure = p.Failure;
                            yield break;
                        }
                        ++completed;
                        if ((timer.ElapsedTicks - begin) * 1000 > Stopwatch.Frequency * 12) break;
                    }
                    work += timer.ElapsedTicks - begin;
                    long now = timer.ElapsedMilliseconds;
                    maxFrame = Math.Max(maxFrame, now - last);
                    last = now;
                    yield return null;
                }
                success = true;
            }
            finally
            {
                activeLoad = null;
                Loading = false;
                // Disabling the original removes it from EventSystem.current. Restore
                // both if Unity replaced the scene while a request was outstanding.
                Restore(delegate { if (input) input.enabled = true; });
                Restore(delegate { if (EventSystem.current) EventSystem.current.enabled = true; });
                Restore(delegate { CacheRoutes.ClearAhead(true); });
                Restore(delegate { Application.backgroundLoadingPriority = priority; });
                Restore(delegate { SetCache(cache); });
                Restore(delegate { QualitySettings.asyncUploadTimeSlice = uploadTime; });
                Restore(delegate { QualitySettings.asyncUploadBufferSize = uploadBuffer; });
                if (!success)
                {
                    foreach (var p in running) Restore(p.CancelRequest);
                    Restore(CancelSelection);
                }
            }
            log.LogInfo("Catalog start hydrated=" + (loaded - start) + " resident=" + loaded +
                " selected=" + total + " ms=" + timer.ElapsedMilliseconds + " maxFrameMs=" + maxFrame +
                " mainMs=" + work * 1000 / Stopwatch.Frequency + " meshesReleased=" + meshesReleased);
            log.LogInfo(CacheRoutes.Summary());
            resuming = true;
            try
            {
                if (fromJello) JumBridge.Resume(delegate { GameManager.StartLevel(map, options); });
                else GameManager.StartLevel(map, options);
            }
            catch { CacheRoutes.ClearAhead(true); throw; }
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
            static readonly Dictionary<string, Package> opening =
                new Dictionary<string, Package>(StringComparer.OrdinalIgnoreCase);
            internal long Size, DecodedSize;
            readonly HashSet<TextAsset> sources = new HashSet<TextAsset>();
            AssetBundleCreateRequest open;
            AssetBundleRequest root;
            AssetBundleCreateRequest watchedOpen;
            AssetBundleRequest watchedRoot;
            AssetBundle pending;
            bool finishing, abandoned;
            int retiring;
            long openAt, assetAt;
            internal string Failure { get; private set; }
            internal bool InFlight { get { return busy || retiring != 0; } }
            internal bool Abandoned { get { return abandoned; } }
            internal bool Unavailable { get { return invalid; } }

            static string Reason(Exception ex)
            {
                if (ex is FileNotFoundException || ex is DirectoryNotFoundException) return "file not found";
                if (ex is UnauthorizedAccessException) return "access denied";
                if (ex is InvalidDataException || (ex is IOException &&
                    (ex.Message.StartsWith("RFC ") || ex.Message.StartsWith("Cannot ")))) return ex.Message;
                if (ex is IOException) return "file locked or unreadable";
                if (ex is IndexOutOfRangeException || ex is NullReferenceException) return "unexpected RFC layout";
                return ex.GetType().Name;
            }

            void Fail(AssetBundle opened, Exception ex)
            {
                invalid = true;
                string message = "Failed to load " + System.IO.Path.GetFileName(Path) + " (" + Reason(ex) + ").";
                log.LogError("Catalog hydrate failed: " + message + " " + ex);
                Restore(Unbind);
                if (opened) Restore(delegate { opened.Unload(true); });
                try
                {
                    CatalogStore.MarkHot(Key);
                    Failure = message + " It has been marked for native loading \u2014 please restart Ravenfield, or disable TwoStageLoading in config.";
                }
                catch (Exception mark)
                {
                    Failure = message + " Could not save the native loading flag. Please disable TwoStageLoading in config and restart Ravenfield.";
                    log.LogWarning("Catalog fallback unavailable: " + mark.GetType().Name);
                    if (mark is UnauthorizedAccessException) host.NotifyCatalogDenied();
                }
            }

            internal void CancelRequest()
            {
                // Unity requests cannot be cancelled. Release the result only once
                // Unity finishes, without blocking a frame or retrying a stale RFC.
                var read = open;
                var asset = root;
                var staged = pending;
                if (read != null || asset != null) ++retiring;
                ResetRequest();
                if (asset != null)
                {
                    Action dispose = delegate {
                        try { if (staged) staged.Unload(true); }
                        finally { Retired(); }
                    };
                    if (asset.isDone) dispose();
                    else asset.completed += delegate { dispose(); };
                }
                else if (read != null) CacheRoutes.DiscardContent(read, Retired);
                else if (staged) staged.Unload(true);
            }

            void Retired()
            {
                --retiring;
                DropOpening();
            }

            void DropOpening()
            {
                Package owner;
                if (retiring == 0 && opening.TryGetValue(Path, out owner) && ReferenceEquals(owner, this))
                    opening.Remove(Path);
            }

            bool MayOpen()
            {
                Package owner;
                return retiring == 0 && (!opening.TryGetValue(Path, out owner) || ReferenceEquals(owner, this));
            }

            internal void AbandonPreview()
            {
                if (abandoned || !busy) return;
                abandoned = true;
                if (open != null)
                {
                    var request = open;
                    if (request.isDone) { CancelRequest(); return; }
                    if (watchedOpen == request) return;
                    watchedOpen = request;
                    request.completed += delegate { if (abandoned && open == request) CancelRequest(); };
                }
                else if (root != null)
                {
                    var request = root;
                    if (request.isDone) { CancelRequest(); return; }
                    if (watchedRoot == request) return;
                    watchedRoot = request;
                    request.completed += delegate { if (abandoned && root == request) CancelRequest(); };
                }
                else ResetRequest();
            }

            internal void AdoptForLoad() { abandoned = false; }

            void ResetRequest()
            {
                busy = abandoned = false;
                pending = null;
                open = null;
                root = null;
                watchedOpen = null;
                watchedRoot = null;
                DropOpening();
            }

            void CheckSource()
            {
                if (CatalogStore.Key(new FileInfo(Path)) != Key) throw new IOException("RFC changed during session");
            }

            // Intentional synchronous consumers (e.g. TeamConfigPanel) can take
            // over a request on the same RFC. The picker never calls this method.
            internal bool Hydrate()
            {
                if (bundle) return true;
                if (invalid || finishing || !MayOpen()) return false;
                AdoptForLoad();
                finishing = true;
                AssetBundle opened = pending;
                try
                {
                    opening[Path] = this;
                    if (open != null)
                    {
                        AssetBundleCreateRequest retry;
                        if (!CacheRoutes.TryReadResultAsync(open, out opened, out retry))
                        {
                            if (retry == null) throw new IOException("Cannot retry RFC request");
                            VehiclePreview.Opened(this, false, true);
                            CacheRoutes.TryReadResultAsync(retry, out opened, out retry);
                        }
                    }
                    else if (!opened)
                    {
                        CheckSource();
                        VehiclePreview.Opened(this, true, false);
                        opened = CacheRoutes.OpenContent(Path);
                    }
                    if (!opened) throw new IOException("Cannot open RFC");
                    var asset = root != null ? (GameObject)root.asset : opened.LoadAsset<GameObject>(opened.GetAllAssetNames()[0]);
                    Finish(opened, asset);
                    return true;
                }
                catch (Exception ex)
                {
                    Fail(opened, ex);
                    return false;
                }
                finally
                {
                    finishing = false;
                    ResetRequest();
                }
            }

            // Poll Unity only on its main thread. Never access .assetBundle or
            // .asset before completion, as both getters can block the frame.
            internal bool Request()
            {
                if (invalid || bundle || root != null || finishing || abandoned || !MayOpen()) return false;
                try
                {
                    busy = true;
                    if (open == null)
                    {
                        if (!CacheRoutes.ContentReady(Path)) return false;
                        CheckSource();
                        openAt = Stopwatch.GetTimestamp();
                        open = CacheRoutes.OpenContentAsync(Path);
                        if (open == null) throw new IOException("Cannot start RFC request");
                        opening[Path] = this;
                        VehiclePreview.Opened(this, false, false);
                        return true;
                    }
                    if (!open.isDone) return false;
                    VehiclePreview.Phase(this, "open", openAt);
                    AssetBundleCreateRequest retry;
                    bool read = CacheRoutes.TryReadResultAsync(open, out pending, out retry);
                    open = retry;
                    if (!read)
                    {
                        if (retry == null) throw new IOException("Cannot retry RFC request");
                        openAt = Stopwatch.GetTimestamp();
                        VehiclePreview.Opened(this, false, true);
                        return true;
                    }
                    if (!pending) throw new IOException("Cannot open RFC");
                    assetAt = Stopwatch.GetTimestamp();
                    root = pending.LoadAssetAsync<GameObject>(pending.GetAllAssetNames()[0]);
                    if (root == null) throw new IOException("Cannot start prefab request");
                }
                catch (Exception ex) { Fail(pending, ex); ResetRequest(); }
                return false;
            }

            internal bool Poll()
            {
                if (abandoned || retiring != 0 || finishing) return false;
                if (!invalid && !bundle)
                {
                    if (root == null || !root.isDone) return false;
                    VehiclePreview.Phase(this, "asset", assetAt);
                    long start = Stopwatch.GetTimestamp();
                    try
                    {
                        finishing = true;
                        Finish(pending, (GameObject)root.asset);
                    }
                    catch (Exception ex) { Fail(pending, ex); }
                    finally
                    {
                        finishing = false;
                        VehiclePreview.Phase(this, "finish", start);
                    }
                }
                ResetRequest();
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
