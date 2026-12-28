using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.EventSystems;

// Run the production GameManager prefix and iterator against a controllable
// Unity boundary. Disabling the only EventSystem unregisters it in Unity.
namespace UnityEngine.EventSystems
{
    sealed class EventSystem : UnityEngine.Object
    {
        internal static EventSystem current;
        bool active;
        internal bool enabled
        {
            get { return active; }
            set { active = value; if (current == this || !current) current = value ? this : null; }
        }
    }
}

namespace UnityEngine
{
    class Object { public static implicit operator bool(Object o) { return o != null; } }
    class Mesh : Object { }
    class TextAsset : Object { }
    class GameObject { public T[] GetComponentsInChildren<T>(bool all) { return new T[0]; } }
    enum ThreadPriority { Normal, High }
    static class Application { internal static ThreadPriority backgroundLoadingPriority; }
    static class QualitySettings { internal static int asyncUploadTimeSlice = 2, asyncUploadBufferSize = 8; }
    class AssetBundleCreateRequest
    {
        internal bool isDone = true, cached, missing;
        Action handler;
        internal event Action completed
        {
            add { if (isDone) value(); else handler += value; }
            remove { handler -= value; }
        }
        internal void Complete()
        {
            isDone = true;
            var done = handler;
            handler = null;
            if (done != null) done();
        }
    }
    class AssetBundleRequest
    {
        internal bool isDone;
        internal Action completed;
        internal GameObject asset = new GameObject();
        internal void Complete()
        {
            isDone = true;
            var done = completed;
            completed = null;
            if (done != null) done();
        }
    }
    class AssetBundle : Object
    {
        internal static uint memoryBudgetKB = 64;
        internal static int unloads;
        internal static AssetBundleRequest next;
        internal string[] GetAllAssetNames() { return new[] { "root" }; }
        internal AssetBundleRequest LoadAssetAsync<T>(string name) { return next; }
        internal T LoadAsset<T>(string name) where T : class { return new GameObject() as T; }
        internal void Unload(bool all) { ++unloads; }
    }
    class Rect { internal Rect(float x, float y, float w, float h) { } }
    class GUIContent { internal GUIContent(string s) { } }
    class GUIStyle
    {
        internal GUIStyle(object source) { }
        internal bool wordWrap, richText;
        internal int CalcHeight(GUIContent text, float width) { return 100; }
    }
    static class Screen { internal const int width = 800, height = 600; }
    class GUI
    {
        internal static GUI skin = new GUI();
        internal object label = new object();
        internal static string message;
        internal static int depth;
        internal static void Box(Rect rect, string title) { }
        internal static void Label(Rect rect, string text, GUIStyle style) { message = text; }
        internal static bool Button(Rect rect, string title) { return title == "Close"; }
    }
}

namespace RavenfieldMemory
{
    class MapEntryData { }
    class GameModeParameters { }
    class ModContentInformation { internal int bundleId = 1; }
    abstract class ModContextPrefabVisitor
    {
        protected ModContextPrefabVisitor(ModContentInformation info) { }
        public abstract void OnPrefabGameObjectVisited(GameObject prefab);
    }
    interface IModContext { void SetModContentInfo(ModContentInformation info); }
    namespace Lua
    {
        class ScriptedBehaviour : UnityEngine.Object
        {
            internal TextAsset source = null;
            internal ScriptedBehaviour[] targets = null;
            internal object value = null;
        }
    }
    class Plugin
    {
        internal bool denied;
        internal void NotifyCatalogDenied() { denied = true; }
        internal void StartCoroutine(IEnumerator iterator) { iterator.MoveNext(); }
    }
    class GameManager
    {
        internal static readonly GameManager instance = new GameManager();
        internal GameManager gameInfo { get { return this; } }
        internal GameManager[] team = new GameManager[0];
        internal GameManager availableWeapons { get { return this; } }
        internal object[] All() { return team; }
        internal object[] AllVehicles() { return team; }
        internal object[] AllTurrets() { return team; }
        internal object skin = null;
        internal List<Catalog.Package> activeMutators = new List<Catalog.Package>();
        internal static int starts;
        internal static void StartLevel(MapEntryData map, GameModeParameters options) { ++starts; }
    }
    static class ClassCreatorBridge
    {
        internal static Catalog.Package choice;
        internal static void IncludeSelection(HashSet<Catalog.Package> selected)
        {
            if (choice != null) selected.Add(choice);
        }
    }
    static class JumBridge
    {
        internal static Catalog.Package choice;
        internal static int calls;
        internal static bool IncludeSelection(HashSet<Catalog.Package> selected)
        {
            if (choice == null) return false;
            selected.Add(choice);
            return true;
        }
        internal static void Resume(Action action) { ++calls; action(); }
    }
    static class CacheRoutes
    {
        internal static int ahead, discarded, opens, retries, sync;
        internal static bool throwPrepare, defer, cacheFails, originalFails;
        internal static AssetBundleCreateRequest last;
        internal static void PrepareContent(string path)
        {
            ++ahead;
            if (throwPrepare) throw new OperationCanceledException();
        }
        internal static void ClearAhead(bool force) { if (force) ahead = 0; }
        internal static bool ContentReady(string path) { ++ahead; return true; }
        internal static AssetBundle OpenContent(string path) { ++sync; return new AssetBundle(); }
        internal static AssetBundleCreateRequest OpenContentAsync(string path)
        {
            ++opens;
            return last = new AssetBundleCreateRequest { isDone = !defer, cached = cacheFails };
        }
        internal static bool TryReadResultAsync(AssetBundleCreateRequest request, out AssetBundle bundle,
            out AssetBundleCreateRequest retry)
        {
            bundle = request.cached || request.missing ? null : new AssetBundle();
            retry = null;
            if (!request.cached) return true;
            ++retries;
            retry = last = new AssetBundleCreateRequest { isDone = !defer, missing = originalFails };
            return false;
        }
        internal static void DiscardContent(AssetBundleCreateRequest request, Action done)
        {
            ++discarded;
            request.completed += delegate { if (!request.missing && !request.cached) new AssetBundle().Unload(true); done(); };
        }
        internal static string Summary() { return ""; }
    }
    static class VehiclePreview
    {
        internal static void AdoptForLoad(HashSet<Catalog.Package> selected)
        {
            foreach (var package in selected) package.AdoptForLoad();
        }
        internal static void Opened(Catalog.Package package, bool sync, bool retry) { }
        internal static void Phase(Catalog.Package p, string phase, long started) { }
    }
    static class CatalogStore
    {
        internal static string marked;
        internal static bool denied;
        internal static string Key(FileInfo file) { return file.Name; }
        internal static void MarkHot(string key)
        {
            if (denied) throw new UnauthorizedAccessException();
            marked = key;
        }
    }
    internal static partial class Catalog
    {
        class Log
        {
            internal string error;
            internal void LogInfo(string msg) { }
            internal void LogError(string msg) { error = msg; }
            internal void LogWarning(string msg) { }
        }
        static readonly Log log = new Log();
        static readonly List<Package> packages = GameManager.instance.activeMutators;
        static int loaded, cancelled, meshesReleased;
        static bool releaseMeshes = false;
        static Package OwnerOf(object entry) { return (Package)entry; }
        static void SelectPackages(HashSet<Package> entries) { }
        static void CancelSelection() { ++cancelled; }
        sealed partial class ScriptContext
        {
            readonly List<GameObject> prefabs = new List<GameObject>();
            readonly List<Mesh> required = new List<Mesh>();
        }
        internal sealed partial class Package
        {
            internal string Path, Key;
            internal object Info = null;
            internal Package Record { get { return this; } }
            internal void BindMutator(Package p, object info) { }
            internal bool Resident { get { return bundle; } }
            internal bool busy, invalid;
            AssetBundle bundle;
            internal Package(string name)
            {
                Size = 1;
                DecodedSize = 4;
                Key = name;
                Path = System.IO.Path.Combine("workshop", name);
                packages.Add(this);
            }
            void Finish(AssetBundle opened, GameObject value)
            {
                if (Key == "layout.rfc") throw new InvalidDataException("RFC layout mismatch");
                bundle = opened;
                ++loaded;
            }
            void Unbind() { }
        }

        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
        static void Play() { Check(!StartLevel(null, null), "PLAY intercept"); }
        static void Restored(EventSystem original)
        {
            Check(!Loading && activeLoad == null && original.enabled && EventSystem.current.enabled, "input stranded");
            Check(CacheRoutes.ahead == 0 && packages.TrueForAll(p => !p.busy), "outstanding prefetch or package");
            Check(Application.backgroundLoadingPriority == ThreadPriority.Normal && AssetBundle.memoryBudgetKB == 64 &&
                QualitySettings.asyncUploadTimeSlice == 2 && QualitySettings.asyncUploadBufferSize == 8, "load settings leaked");
        }
        static void Main()
        {
            host = new Plugin();
            var input = new EventSystem { enabled = true };
            new Package("changed.rfc") { Key = "old" };
            Play();
            Restored(input);
            Check(CatalogStore.marked == "old" && cancelled == 1 && log.error.Contains("changed.rfc"), "native fallback");
            DrawProgress();
            Check(GUI.message == "Failed to load changed.rfc (RFC changed during session). It has been marked for native loading \u2014 please restart Ravenfield, or disable TwoStageLoading in config." &&
                loadFailure == null, "visible, dismissible error");
            Play();
            Check(loadFailure == GUI.message, "previously invalid entry lost its reason");

            packages.Clear();
            new Package("layout.rfc");
            AssetBundle.next = new AssetBundleRequest { isDone = true };
            CatalogStore.denied = true;
            Play();
            Check(Loading && !input.enabled && !EventSystem.current, "input not paused for async request");
            EventSystem.current = new EventSystem();
            Check(!activeLoad.MoveNext(), "failure did not stop");
            Restored(input);
            Check(host.denied && loadFailure.Contains("layout.rfc (RFC layout mismatch)") &&
                !loadFailure.Contains("has been marked") && AssetBundle.unloads == 1, "write denial or layout mismatch");
            input = EventSystem.current;

            packages.Clear();
            for (int i = 0; i < 5; ++i) new Package(i + ".rfc");
            CacheRoutes.throwPrepare = true;
            try { Play(); throw new Exception("missing injected exception"); }
            catch (OperationCanceledException) { }
            Restored(input);
            Check(CacheRoutes.discarded == 4, "unconsumed create requests");
            AssetBundle.unloads = 1;
            CacheRoutes.throwPrepare = false;

            packages.Clear();
            new Package("ok.rfc");
            AssetBundle.next = new AssetBundleRequest();
            Play();
            Check(activeLoad.MoveNext(), "missing in-flight prefab");
            CancelLoad();
            Restored(input);
            Check(AssetBundle.unloads == 1 && GameManager.starts == 0, "cancelled too late or unloaded too early");
            AssetBundle.next.completed();
            Check(AssetBundle.unloads == 2, "abandoned prefab leaked");

            AssetBundle.next = new AssetBundleRequest { isDone = true };
            Play();
            Check(activeLoad.MoveNext() && !activeLoad.MoveNext(), "retry failed");
            Restored(input);
            Check(GameManager.starts == 1 && !resuming && loadFailure == null, "native start or error lifetime");
            Check(JumBridge.calls == 0, "native start replayed via Jello");
            var skin = new Package("skin.rfc");
            packages.Remove(skin); // Chosen only in Jello, absent from the native team and mutators.
            JumBridge.choice = skin;
            Play();
            JumBridge.choice = null;
            Check(activeLoad.MoveNext() && !activeLoad.MoveNext() && skin.Resident &&
                GameManager.starts == 2 && JumBridge.calls == 1 && !resuming, "Jello selection or delayed continuation lost");
            Restored(input);
            var pilot = new Package("pilot.rfc");
            packages.Remove(pilot);
            ClassCreatorBridge.choice = pilot;
            Play();
            ClassCreatorBridge.choice = null;
            Check(activeLoad.MoveNext() && !activeLoad.MoveNext() && pilot.Resident &&
                GameManager.starts == 3 && JumBridge.calls == 1 && !resuming, "Class Creator selection lost or JUM replayed");
            Restored(input);
            PreviewRequests();
            Console.WriteLine("PASS catalog hydration, async cache fallback, preview handoff, cancellation and retirement");
        }

        static void PreviewRequests()
        {
            CatalogStore.denied = false;
            CatalogStore.marked = null;
            packages.Clear();
            var retry = new Package("cached.rfc");
            CacheRoutes.cacheFails = CacheRoutes.defer = true;
            Check(retry.Request(), "cached open not submitted");
            CacheRoutes.last.Complete();
            Check(retry.Request() && !retry.Poll() && CacheRoutes.retries == 1, "missing async fallback");
            CacheRoutes.last.Complete();
            AssetBundle.next = new AssetBundleRequest { isDone = true };
            Check(!retry.Request() && retry.Poll() && retry.Resident && CacheRoutes.sync == 0, "fallback did not hydrate");

            var broken = new Package("broken-cache.rfc");
            CacheRoutes.originalFails = true;
            broken.Request();
            CacheRoutes.last.Complete();
            broken.Request();
            CacheRoutes.last.Complete();
            Check(!broken.Request() && broken.Poll() && broken.Unavailable && CacheRoutes.retries == 2 &&
                CacheRoutes.sync == 0 && CatalogStore.marked == broken.Key, "fallback repeated or went synchronous");
            CacheRoutes.cacheFails = CacheRoutes.originalFails = false;
            CatalogStore.marked = null;

            packages.Clear();
            var selected = new Package("selected.rfc");
            int opened = CacheRoutes.opens;
            selected.Request();
            selected.AbandonPreview();
            Play();
            Check(!selected.Abandoned && CacheRoutes.opens == opened + 1, "selected preview was reopened");
            CacheRoutes.last.Complete();
            Check(activeLoad.MoveNext() && !activeLoad.MoveNext() && selected.Resident &&
                CacheRoutes.opens == opened + 1, "level did not adopt the existing Unity request");

            var team = new Package("team-preview.rfc");
            team.Request();
            team.AbandonPreview();
            Check(team.Hydrate() && CacheRoutes.sync == 0 && team.Resident && !team.Abandoned,
                "returning to TeamConfig did not reuse the existing open");
            CacheRoutes.last.Complete();
            var root = new Package("team-root.rfc");
            root.Request();
            CacheRoutes.last.Complete();
            AssetBundle.next = new AssetBundleRequest();
            root.Request();
            root.AbandonPreview();
            Check(root.Hydrate() && CacheRoutes.sync == 0 && root.Resident, "TeamConfig did not reuse the in-flight root");
            AssetBundle.next.completed();
            AssetBundle.next = new AssetBundleRequest { isDone = true };

            var cancelled = new Package("retiring.rfc");
            cancelled.Request();
            var retiring = CacheRoutes.last;
            cancelled.CancelRequest();
            var replacement = new Package("retiring.rfc");
            Check(!cancelled.busy && cancelled.InFlight && !cancelled.Request() && !cancelled.Hydrate() &&
                !replacement.Request() && CatalogStore.marked == null, "cancelled request opened during retirement");
            retiring.Complete();
            Check(!cancelled.InFlight && replacement.Request(), "retired RFC not available");
            replacement.AbandonPreview();
            Check(replacement.InFlight && !replacement.Request(), "abandoned open did not keep its reservation");
            CacheRoutes.last.Complete();
            Check(!replacement.InFlight && !replacement.Resident && CatalogStore.marked == null,
                "abandoned open bound its root or marked a package hot");

            Reabandon(false);
            Reabandon(true);
        }

        static void Reabandon(bool stageRoot)
        {
            var package = new Package(stageRoot ? "adopt-root-again.rfc" : "adopt-open-again.rfc");
            Check(package.Request(), "preview open not submitted");
            var open = CacheRoutes.last;
            Action complete = open.Complete;
            if (stageRoot)
            {
                open.Complete();
                AssetBundle.next = new AssetBundleRequest();
                package.Request();
                complete = AssetBundle.next.Complete;
            }
            int before = AssetBundle.unloads;
            package.AbandonPreview();
            package.AdoptForLoad();
            complete();
            Check(package.InFlight && !package.Abandoned && AssetBundle.unloads == before, "adoption prematurely unloaded package");
            package.AbandonPreview();
            Check(!package.InFlight && !package.Resident && AssetBundle.unloads == before + 1 &&
                CatalogStore.marked == null, "completed request leaked when abandoned after adoption");
            Check(package.Request(), "second abandon did not release the opening reservation");
            package.CancelRequest();
            CacheRoutes.last.Complete();
        }
    }
}
