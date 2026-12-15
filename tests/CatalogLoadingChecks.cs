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
    class AssetBundleCreateRequest { internal bool isDone = true; }
    class AssetBundleRequest
    {
        internal bool isDone;
        internal Action completed;
        internal GameObject asset = new GameObject();
    }
    class AssetBundle : Object
    {
        internal static uint memoryBudgetKB = 64;
        internal static int unloads;
        internal static AssetBundleRequest next;
        internal string[] GetAllAssetNames() { return new[] { "root" }; }
        internal AssetBundleRequest LoadAssetAsync<T>(string name) { return next; }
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
    static class CacheRoutes
    {
        internal static int ahead, discarded;
        internal static bool throwPrepare;
        internal static void PrepareContent(string path)
        {
            ++ahead;
            if (throwPrepare) throw new OperationCanceledException();
        }
        internal static void ClearAhead(bool force) { if (force) ahead = 0; }
        internal static bool ContentReady(string path) { ++ahead; return true; }
        internal static AssetBundleCreateRequest OpenContentAsync(string path) { return new AssetBundleCreateRequest(); }
        internal static AssetBundle ReadResult(AssetBundleCreateRequest request) { return new AssetBundle(); }
        internal static void DiscardContent(AssetBundleCreateRequest request) { ++discarded; }
        internal static string Summary() { return ""; }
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
            Console.WriteLine("PASS catalog hydration failure, fallback, close, input/handle cleanup, cancellation and retry");
        }
    }
}
