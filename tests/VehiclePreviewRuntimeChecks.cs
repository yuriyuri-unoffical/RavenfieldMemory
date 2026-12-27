// The scheduler and retention policy are production code. These doubles
// control Unity's layout, frame clock, coroutine completion and bundle requests.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using RavenfieldMemory;
using UnityEngine;
using UnityEngine.UI;

namespace BepInEx.Logging
{
    sealed class ManualLogSource
    {
        internal void LogInfo(string text) { }
        internal void LogWarning(string text) { Console.WriteLine(text); }
    }
}

namespace HarmonyLib
{
    sealed class Harmony
    {
        internal void Patch(MethodInfo method, HarmonyMethod prefix = null, HarmonyMethod postfix = null,
            HarmonyMethod transpiler = null, HarmonyMethod finalizer = null, HarmonyMethod ilmanipulator = null) { }
    }
    sealed class HarmonyMethod { internal HarmonyMethod(Type owner, string name) { } }
    static class AccessTools
    {
        const BindingFlags All = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        internal static FieldInfo DeclaredField(Type owner, string name) { return owner.GetField(name, All | BindingFlags.DeclaredOnly); }
        internal static MethodInfo DeclaredMethod(Type owner, string name, Type[] args = null)
        {
            return args == null ? owner.GetMethod(name, All) : owner.GetMethod(name, All, null, args, null);
        }
        internal static MethodInfo EnumeratorMoveNext(MethodInfo method) { return DeclaredMethod(typeof(GamePreview.Iterator), "MoveNext"); }
    }
    static class PatchProcessor { internal static List<CodeInstruction> GetOriginalInstructions(MethodInfo method) { throw new NotSupportedException(); } }
    sealed class CodeInstruction
    {
        internal OpCode opcode;
        internal object operand;
        internal List<Label> labels = new List<Label>();
        internal List<object> blocks = new List<object>();
        internal CodeInstruction(OpCode op, object argument = null) { opcode = op; operand = argument; }
        internal bool Calls(MethodInfo method) { return Equals(operand, method); }
        internal bool LoadsConstant(int value) { return Equals(operand, value); }
    }
}

namespace UnityEngine
{
    class Object
    {
        bool destroyed;
        public static implicit operator bool(Object value) { return value != null && !value.destroyed; }
        internal static void Destroy(Object value)
        {
            value.destroyed = true;
            var go = value as GameObject;
            if (go != null && go.transform.parent != null) go.transform.parent.children.Remove(go.transform);
        }
    }
    class GameObject : Object
    {
        internal bool activeSelf = true;
        internal bool activeInHierarchy { get { return activeSelf; } }
        internal readonly RectTransform transform;
        internal VehiclePicker owner = null;
        internal GameObject() { transform = new RectTransform(this); }
    }
    class Transform : Object
    {
        internal readonly GameObject gameObject;
        internal readonly List<Transform> children = new List<Transform>();
        internal Transform parent = null;
        internal Transform(GameObject go) { gameObject = go; }
        internal int childCount { get { return children.Count; } }
        internal Transform GetChild(int index) { return children[index]; }
        internal bool IsChildOf(Transform parent) { return this.parent == parent; }
        internal Matrix4x4 worldToLocalMatrix { get { return new Matrix4x4(); } }
    }
    sealed class RectTransform : Transform
    {
        internal Rect rect = new Rect(0, 0, 10, 10);
        internal float x, y;
        internal RectTransform(GameObject go) : base(go) { }
        internal void GetWorldCorners(Vector3[] result)
        {
            result[0] = new Vector3(x, y);
            result[1] = new Vector3(x, y + rect.height);
            result[2] = new Vector3(x + rect.width, y + rect.height);
            result[3] = new Vector3(x + rect.width, y);
        }
    }
    struct Vector3
    {
        internal float x, y;
        internal Vector3(float x, float y) { this.x = x; this.y = y; }
    }
    struct Matrix4x4 { internal Vector3 MultiplyPoint3x4(Vector3 point) { return point; } }
    struct Rect
    {
        internal float xMin, yMin, width, height;
        internal float xMax { get { return xMin + width; } }
        internal float yMax { get { return yMin + height; } }
        internal Rect(float x, float y, float w, float h) { xMin = x; yMin = y; width = w; height = h; }
    }
    static class Mathf
    {
        internal static float Min(float a, float b) { return Math.Min(a, b); }
        internal static float Max(float a, float b) { return Math.Max(a, b); }
    }
    class MonoBehaviour : Object
    {
        internal readonly GameObject gameObject = new GameObject();
        internal Transform transform { get { return gameObject.transform; } }
        internal T GetComponentInParent<T>() where T : class { return gameObject.owner as T; }
        internal Coroutine StartCoroutine(IEnumerator iterator) { iterator.MoveNext(); return new Coroutine(); }
        internal void StopCoroutine(IEnumerator iterator) { }
    }
    sealed class Coroutine { }
    sealed class Camera : Object { internal void Render() { } }
    class Texture : Object { }
    enum TextureFormat { ARGB32, RGBA32 }
    enum RenderTextureFormat { ARGB32 }
    sealed class Texture2D : Texture
    {
        readonly int width;
        internal Texture2D(int w, int h, TextureFormat format, bool mipmap) { width = w; }
        internal void ReadPixels(Rect rect, int x, int y, bool mipmap) { }
        internal void Apply(bool mipmap, bool noCpu) { if (width == 512) throw new Exception("GPU scratch overwritten"); }
    }
    sealed class RenderTexture : Texture
    {
        internal static RenderTexture active;
        internal static RenderTexture GetTemporary(int w, int h, int d, RenderTextureFormat f) { return new RenderTexture(); }
        internal static void ReleaseTemporary(RenderTexture target) { }
    }
    static class Graphics
    {
        internal static void Blit(Texture source, RenderTexture target) { }
        internal static void CopyTexture(Texture source, Texture target) { }
    }
    static class ImageConversion
    {
        internal static bool LoadImage(Texture2D destination, byte[] data, bool noCpu) { return noCpu; }
        internal static byte[] EncodeToPNG(Texture2D texture) { return null; }
    }
    static class Canvas
    {
        internal static event Action willRenderCanvases;
        internal static void Complete() { if (willRenderCanvases != null) willRenderCanvases(); }
    }
    static class Time { internal static int frameCount; }
}

namespace UnityEngine.UI
{
    sealed class ScrollRect : MonoBehaviour { internal RectTransform viewport = null; }
}

interface IPickerEntryData { string GetName(); }
sealed class VehicleInfo
{
    internal int Id;
    internal GameObject prefab;
    internal Catalog.Package Package;
    internal static VehicleInfo GetFromPrefab(GameObject prefab) { return null; }
}
sealed class VehicleEntryData : IPickerEntryData
{
    internal VehicleInfo vehicle;
    internal Texture2D texture;
    public string GetName() { return "Actual vehicle"; }
}
class PickerEntryObject : MonoBehaviour
{
    internal IPickerEntryData entryData;
    internal bool queuedLoadImageAndData = false;
    public bool hasLoadedImageAndData { get; protected set; }
    internal Texture2D image = null;
    internal string title;
    internal void SetTitleAndImage(string name) { title = name; }
}
sealed class VehicleEntryObject : PickerEntryObject
{
    internal VehicleEntryData CastedEntry { get { return (VehicleEntryData)entryData; } }
    internal void SetImage()
    {
        if (!CastedEntry.texture) throw new NullReferenceException("Mod icon requires an Image, not the vehicle RawImage");
        hasLoadedImageAndData = true;
    }
    void Update() { }
    void OnDisable() { }
}
sealed class SkinEntryObject : PickerEntryObject { internal readonly SkinEntryData CastedEntry = new SkinEntryData(); }
sealed class SkinEntryData { internal object skin = null; internal Texture2D texture = null; }
class UIPickerBase : MonoBehaviour
{
    internal static UIPickerBase instance;
    internal readonly List<IPickerEntryData> entrySpawnQueue = new List<IPickerEntryData>();
    internal Queue<PickerEntryObject> dataLoadQueue;
    internal readonly List<PickerEntryObject> entryPanels = new List<PickerEntryObject>();
    internal bool FiltersEnabled { get; private set; }
    internal static void QueueLoadData(PickerEntryObject row) { instance.dataLoadQueue.Enqueue(row); }
    void SetupEntries() { }
    void SetFiltersInteractable(bool on) { FiltersEnabled = on; }
    void ForceLayoutUpdate() { }
    void OnDisable() { }
}
class MultipleSlotPicker : UIPickerBase
{
    internal readonly ScrollRect scrollRect = new ScrollRect();
    internal void ClearAllEntries() { dataLoadQueue = new Queue<PickerEntryObject>(); }
    void ForceLayoutUpdate() { }
    void OnEnable() { }
    void Update() { }
}
sealed class VehiclePicker : MultipleSlotPicker
{
    internal readonly Dictionary<int, List<VehicleEntryObject>> scheduledForRender = new Dictionary<int, List<VehicleEntryObject>>();
    internal bool canStartSpawningCopies = false;
    internal VehicleEntryObject FaultyCopy;
    internal int CopyAttempts;
    void FinishedAddingEntries() { }
    void UpdateGrid(List<PickerEntryObject> entries) { }
    void Update() { }
    void AddCopiedEntries(int key, VehicleEntryObject item)
    {
        ++CopyAttempts;
        if (!item || item == FaultyCopy) throw new InvalidOperationException("bad native copy source");
    }
    internal void SortAllByName() { }
}
sealed class PickerEntryGroup : MonoBehaviour { void OnVisibilityToggle(bool on) { } }
sealed class GamePreview : MonoBehaviour
{
    internal static readonly GamePreview instance = new GamePreview();
    internal readonly Camera vehiclePreviewCamera = new Camera();
    internal readonly Transform vehiclePreviewParent = new GameObject().transform;
    internal static int Started;
    internal static Iterator Job;
    internal static void RenderVehiclePreview(GameObject prefab, int team, Texture2D destination)
    {
        var preview = new GameObject().transform;
        preview.parent = instance.vehiclePreviewParent;
        preview.parent.children.Add(preview);
        Job = new Iterator { camera = instance.vehiclePreviewCamera, destination = destination };
        ++Started;
        VehiclePreviewRuntimeChecks.Hook("StartRender", instance, Job, Job.camera, Job.destination);
    }
    void RenderFrame(Camera camera, Texture2D output) { }
    IEnumerator RenderCoroutine(Camera camera, Texture2D output) { return Job; }
    internal sealed class Iterator : IEnumerator
    {
        internal Camera camera;
        internal Texture2D destination;
        public bool MoveNext() { return true; }
        public object Current { get { return null; } }
        public void Reset() { }
    }
}
sealed class GameManager : UnityEngine.Object
{
    internal static readonly GameManager instance = new GameManager();
    internal static bool IsInMainMenu() { return true; }
}
sealed class ModManager : UnityEngine.Object
{
    internal static readonly ModManager instance = new ModManager();
    internal bool contentHasFinishedLoading = true;
}
sealed class Seat : MonoBehaviour { internal MountedWeapon[] weapons = null; }
sealed class MountedWeapon : UnityEngine.Object { }
sealed class PreviewTeam { internal readonly MonoBehaviour[] actorMeshRenderers = new MonoBehaviour[0]; }
sealed class TeamInfo { internal object skin = null; }
sealed class WeaponManager { internal sealed class WeaponEntry { } }

namespace RavenfieldMemory
{
    static class CatalogAccess
    {
        internal static bool Weapon(WeaponManager.WeaponEntry entry) { return true; }
        internal static bool Skin(object entry) { return true; }
    }
    static class SkinPreview { internal static bool Begin(SkinEntryObject row) { return true; } }
    static class SkinThumbnails
    {
        internal static Texture2D saved;
        internal static string PathFor(object skin, int team) { return skin != null && team == -1 ? "native" : null; }
        internal static void Save(string path, Texture2D image) { if (path == "native") saved = image; }
    }
    static class CatalogStore { internal static string ThumbnailFolder; }
    static class HangarBridge
    {
        internal static Catalog.Package Displayed { get; set; }
        internal static HashSet<VehicleEntryObject> Attached = new HashSet<VehicleEntryObject>();
        internal static void Attach(VehicleEntryObject row) { Attached.Add(row); }
    }
    static class Catalog
    {
        internal static bool Loading = false;
        internal static bool TryVehicleIdentity(VehicleInfo vehicle, out string key, out int id)
        {
            key = vehicle.Package == null ? null : vehicle.Package.Key;
            id = vehicle.Id;
            return key != null;
        }
        internal static Package OwnerOf(object entry)
        {
            var vehicle = entry as VehicleInfo;
            return vehicle == null ? null : vehicle.Package;
        }
        internal static Texture2D VehicleThumbnail(VehicleInfo info) { return null; }
        internal sealed class Package
        {
            internal string Key;
            internal long DecodedSize = 300 * LoadPressure.MiB;
            internal bool Resident, Warm, InFlight, Unavailable = false, Retiring;
            internal int Opens, Releases;
            internal readonly List<VehicleInfo> Vehicles = new List<VehicleInfo>();
            internal void Request() { if (!Resident && !InFlight && !Unavailable) { ++Opens; InFlight = true; } }
            internal bool Poll() { return Resident || Unavailable; }
            internal void Complete()
            {
                InFlight = false;
                if (Retiring) { Retiring = false; return; }
                Resident = true;
                foreach (var vehicle in Vehicles) vehicle.prefab = new GameObject();
            }
            internal void AbandonPreview() { Retiring |= InFlight; }
            internal void AdoptForLoad() { }
            internal void CancelRequest() { AbandonPreview(); }
            internal void Release()
            {
                Resident = false;
                foreach (var vehicle in Vehicles) vehicle.prefab = null;
                ++Releases;
            }
        }
    }
    static class MemoryCounters
    {
        internal static ulong Commit = 8192 * (ulong)LoadPressure.MiB, Physical = Commit;
        internal static bool TryHeadroom(out ulong commit, out ulong physical)
        {
            commit = Commit; physical = Physical;
            return true;
        }
    }
}

static class VehiclePreviewRuntimeChecks
{
    const BindingFlags Hooks = BindingFlags.Static | BindingFlags.NonPublic;
    static VehiclePicker picker;

    internal static void Hook(string name, params object[] args)
    {
        typeof(VehiclePreview).GetMethod(name, Hooks).Invoke(null, args);
    }

    static void Check(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }

    static void Frame()
    {
        ++Time.frameCount;
        VehiclePreview.Tick();
    }

    static void FramesUntil(Func<bool> complete, string error)
    {
        Check(SpinWait.SpinUntil(delegate { Frame(); return complete(); }, 5000), error);
    }

    static VehicleEntryObject Row(Catalog.Package package, int id, int x = 2)
    {
        var vehicle = new VehicleInfo { Id = id, Package = package,
            prefab = package != null && package.Resident ? new GameObject() : null };
        if (package != null) package.Vehicles.Add(vehicle);
        var row = new VehicleEntryObject { entryData = new VehicleEntryData { vehicle = vehicle } };
        row.gameObject.owner = picker;
        row.gameObject.transform.x = x;
        picker.entryPanels.Add(row);
        return row;
    }

    static void CompleteRender(bool copied)
    {
        if (copied) Hook("PixelsCopied", GamePreview.Job);
        Hook("RenderDone", GamePreview.Job, false);
    }

    static void OpenPicker()
    {
        picker = new VehiclePicker();
        picker.scrollRect.viewport = picker.scrollRect.gameObject.transform;
        UIPickerBase.instance = picker;
        Check(picker.dataLoadQueue == null, "native data queue starts uninitialized");
        Hook("ResetView", picker); // SetupEntries prefix
        Hook("ResetView", picker); // ClearAllEntries prefix
        picker.ClearAllEntries();
        Hook("Enabled", picker);
    }

    static void CopySources()
    {
        var valid = Row(null, 0);
        var fault = Row(null, 1);
        var destroyed = Row(null, 2);
        UnityEngine.Object.Destroy(destroyed);
        picker.FaultyCopy = fault;
        picker.canStartSpawningCopies = true;
        picker.scheduledForRender.Add(0, new List<VehicleEntryObject> { valid, fault, destroyed, null });
        for (int i = 0; i < 4; ++i) Hook("CopyBatch", picker);
        Check(picker.CopyAttempts == 2 && picker.scheduledForRender.Count == 0 && picker.FiltersEnabled,
            "a bad or destroyed copy source prevented final layout or was retried");
    }

    static void ScheduleUnderPressure()
    {
        OpenPicker();
        Hook("Finished", picker);
        Canvas.Complete();
        Frame();

        MemoryCounters.Commit = 1100 * (ulong)LoadPressure.MiB;
        MemoryCounters.Physical = 8192 * (ulong)LoadPressure.MiB;
        var oversized = new Catalog.Package { Key = "oversized", DecodedSize = 900 * LoadPressure.MiB };
        var small = new Catalog.Package { Key = "small", DecodedSize = 100 * LoadPressure.MiB };
        var largeRow = Row(oversized, 0);
        var smallRow = Row(small, 0);
        var official = Row(null, 0);
        official.CastedEntry.vehicle.prefab = new GameObject();
        var pressureCount = typeof(VehiclePreview).GetField("deferredPressure", Hooks);
        int before = (int)pressureCount.GetValue(null);
        VehiclePreview.Offer(largeRow);
        FramesUntil(() => (int)pressureCount.GetValue(null) > before, "oversized candidate was not deferred");

        var skin = new SkinEntryObject();
        var skinBeforeCamera = new GamePreview.Iterator();
        VehiclePreview.ReserveSkin(skin, skinBeforeCamera);
        int rendered = GamePreview.Started;
        VehiclePreview.Offer(smallRow);
        VehiclePreview.Offer(official);
        FramesUntil(() => small.Opens == 1, "oversized queue head or busy camera blocked a smaller RFC");
        Check(oversized.Opens == 0 && GamePreview.Started == rendered, "admission or shared camera was bypassed");
        VehiclePreview.ReleaseSkin(skinBeforeCamera);
        Frame();
        Check(GamePreview.Started == rendered + 1 && small.InFlight, "an in-flight RFC blocked a ready official render");
        CompleteRender(true);
        small.Complete();
        Frame();
        Check(official.hasLoadedImageAndData && GamePreview.Started == rendered + 2,
            "official or now-resident vehicle did not render");
        CompleteRender(true);
        Frame();
        Check(smallRow.hasLoadedImageAndData && !VehiclePreview.Pinned(small), "completed preferred vehicle held its slot");
        Check(HangarBridge.Attached.Contains(smallRow) && HangarBridge.Attached.Contains(official),
            "JVCO callback missing on a completed row");
        HangarBridge.Displayed = small;
        Check(VehiclePreview.Pinned(small) && !VehiclePreview.Pinned(oversized), "wrong hangar package pinned");
        HangarBridge.Displayed = null;
        Check(!VehiclePreview.Pinned(small), "closed hangar retained its package");

        var pendingDisk = Row(small, 1);
        VehiclePreview.Offer(pendingDisk);
        Check(VehiclePreview.Pinned(small), "preferred package was unpinned until the thumbnail check completed");
        pendingDisk.gameObject.activeSelf = false;
        Check(!VehiclePreview.Pinned(small), "an invisible disk waiter pinned the package");

        var broken = new Catalog.Package { Key = "broken", DecodedSize = 100 * LoadPressure.MiB };
        var failed = Row(broken, 0);
        VehiclePreview.Offer(failed);
        FramesUntil(() => broken.Opens == 1, "valid cold job did not proceed after rendering");
        broken.Unavailable = true;
        broken.InFlight = false;
        FramesUntil(() => failed.hasLoadedImageAndData, "failed package did not finish its placeholder");
        Check(!failed.CastedEntry.texture && failed.queuedLoadImageAndData &&
            typeof(VehiclePreview).GetField("preferred", Hooks).GetValue(null) == small,
            "failed RFC published a texture, lost its placeholder, or became preferred");
        Hook("Disabled", picker);
    }

    static void SkinCopies()
    {
        var host = GamePreview.instance;
        var row = new SkinEntryObject();
        row.CastedEntry.skin = new object();
        var target = row.CastedEntry.texture = new Texture2D(512, 512, TextureFormat.ARGB32, false);
        foreach (bool copied in new[] { false, true })
        {
            var job = new GamePreview.Iterator();
            VehiclePreview.ReserveSkin(row, job);
            Hook("StartRender", host, job, host.vehiclePreviewCamera, target);
            Frame();
            Check(!SkinThumbnails.saved, "skin thumbnail saved before camera copy");
            if (copied) Hook("PixelsCopied", job);
            Hook("RenderDone", job, false);
            Frame();
            Check(SkinThumbnails.saved == (copied ? target : null), "missing or failed camera copy was cached");
        }
    }

    static void Main()
    {
        string folder = Path.Combine(Path.GetDirectoryName(typeof(VehiclePreviewRuntimeChecks).Assembly.Location),
            "vehicle-preview-" + Guid.NewGuid().ToString("N"));
        CatalogStore.ThumbnailFolder = folder;
        VehiclePreview.Install(new HarmonyLib.Harmony(), new BepInEx.Logging.ManualLogSource());
        SkinCopies();
        CatalogPreview.SetPressure(512, 2048, 512);
        OpenPicker();
        try
        {
            CopySources();
            var same = new Catalog.Package { Key = "same" };
            var other = new Catalog.Package { Key = "other" };
            var disk = new Catalog.Package { Key = "disk" };
            var competing = new Catalog.Package { Key = "competing" };
            var first = Row(same, 0);
            var copy = Row(same, 0);
            var next = Row(other, 0);
            var hit = Row(disk, 73);
            var sibling = Row(same, 1);
            var different = Row(competing, 0);
            var unlaid = Row(other, 1, 100000);
            using (var bitmap = new System.Drawing.Bitmap(VehicleThumbStore.Size, VehicleThumbStore.Size))
            using (var png = new MemoryStream())
            {
                bitmap.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                Check(VehicleThumbStore.Write(VehicleThumbStore.PathFor(folder, disk.Key, 73), png.ToArray()), "disk fixture");
            }

            VehiclePreview.Offer(first);
            Check(!first.queuedLoadImageAndData, "layout not ready");
            Hook("Finished", picker);
            Canvas.Complete();
            VehiclePreview.Offer(first);
            Check(!first.queuedLoadImageAndData, "admitted on FinishedAddingEntries frame");
            Frame();
            VehiclePreview.Offer(first);
            VehiclePreview.Offer(copy);
            VehiclePreview.Offer(first);
            unlaid.queuedLoadImageAndData = true;
            VehiclePreview.Offer(unlaid, fromDequeue: true);
            Check(first.queuedLoadImageAndData && copy.queuedLoadImageAndData && !first.hasLoadedImageAndData &&
                first.title == "Actual vehicle" && !unlaid.queuedLoadImageAndData, "placeholder or X clipping");
            FramesUntil(() => same.Opens == 1, "first in-flight package");
            first.gameObject.transform.y = copy.gameObject.transform.y = -100;
            VehiclePreview.Offer(first, fromDequeue: true);
            Check(!first.queuedLoadImageAndData, "direct native dequeue left a now-offscreen row queued");
            VehiclePreview.Offer(next);
            Frame();
            Check(!first.queuedLoadImageAndData && !copy.queuedLoadImageAndData && same.Retiring && other.Opens == 0,
                "scrolling must retire the old open and reserve the slot until completion");
            same.Complete();
            FramesUntil(() => other.Opens == 1, "new slot did not open after retirement");
            other.Complete();
            var skin = new SkinEntryObject();
            var skinBeforeCamera = new GamePreview.Iterator();
            VehiclePreview.ReserveSkin(skin, skinBeforeCamera);
            Frame();
            Check(GamePreview.Started == 0, "vehicle took the camera during the skin's first yield");
            VehiclePreview.ReleaseSkin(skinBeforeCamera);
            Frame();
            Check(GamePreview.Started == 1, "render did not start");
            Check(!VehiclePreview.SkinMayRender(skin) && picker.dataLoadQueue.Dequeue() == skin, "skin used the occupied camera");
            // A filter can hide the requeued skin before its next dequeue.
            // SkinPreview.Begin must still run to clear the native queued flag.
            skin.gameObject.activeSelf = false;
            Check(VehiclePreview.SkinMayRender(skin) && picker.dataLoadQueue.Count == 0,
                "busy camera blocked hidden skin cleanup or requeued the hidden row");
            skin.gameObject.activeSelf = true;
            CompleteRender(true);
            Check(!next.hasLoadedImageAndData, "pixels consumed on completion frame");
            Frame();
            Check(next.hasLoadedImageAndData && VehiclePreview.SkinMayRender(skin), "completed camera did not make a thumbnail");

            first.gameObject.transform.y = copy.gameObject.transform.y = 0;
            VehiclePreview.Offer(first);
            VehiclePreview.Offer(copy);
            VehiclePreview.Offer(hit);
            VehiclePreview.Offer(sibling);
            VehiclePreview.Offer(different);
            FramesUntil(() => same.Opens == 2 && hit.hasLoadedImageAndData, "disk hit or same package did not proceed");
            Check(disk.Opens == 0, "disk hit opened its RFC");
            same.Complete();
            Frame();
            Check(GamePreview.Started == 2, "one render expected for the shared vehicle");
            CompleteRender(true);
            FramesUntil(() => GamePreview.Started == 3, "visible second vehicle in resident package not preferred");
            Check(first.hasLoadedImageAndData && copy.hasLoadedImageAndData &&
                first.CastedEntry.texture == copy.CastedEntry.texture && competing.Opens == 0,
                "slot copies did not share a single render, or another package preempted the resident one");
            CompleteRender(false);
            Frame();
            Check(sibling.hasLoadedImageAndData && !sibling.CastedEntry.texture, "a camera exit without pixel copy published a texture");
            var failedCopy = Row(same, 1);
            VehiclePreview.Offer(failedCopy);
            Check(failedCopy.hasLoadedImageAndData && failedCopy.queuedLoadImageAndData &&
                failedCopy.title == "Actual vehicle", "a second failed-preview row could not use the safe placeholder");

            var hidden = Row(other, 8);
            VehiclePreview.Offer(hidden);
            hidden.gameObject.activeSelf = false;
            Hook("Filtered", picker);
            Check(!hidden.queuedLoadImageAndData, "filter left its queued bit set");
            var off = Row(other, 9);
            Canvas.Complete();
            Frame();
            VehiclePreview.Offer(off);
            Check(off.queuedLoadImageAndData, "visible card not queued");
            Hook("Disabled", picker);
            Check(!off.queuedLoadImageAndData && picker.dataLoadQueue.Count == 0, "picker close left its queue");
            Frame();
            if (competing.InFlight) competing.Complete();
            Frame();

            CatalogPreview.Clear();
            var pinned = new Catalog.Package { Resident = true, DecodedSize = 100 * LoadPressure.MiB };
            var warm = new Catalog.Package { Resident = true, Warm = true };
            var spare = new Catalog.Package { Resident = true };
            CatalogPreview.TouchPackage(pinned);
            CatalogPreview.TouchPackage(warm);
            CatalogPreview.TouchPackage(spare);
            CatalogPreview.Hold(pinned);
            MemoryCounters.Commit = 1100 * (ulong)LoadPressure.MiB;
            var large = new Catalog.Package { DecodedSize = 900 * LoadPressure.MiB };
            Check(!CatalogPreview.Admit(large) && spare.Releases == 1 && pinned.Releases == 0 && warm.Releases == 0,
                "admission ignored DecodedSize or evicted a pinned/warm package");
            Check(CatalogPreview.Admit(new Catalog.Package { DecodedSize = 100 * LoadPressure.MiB }),
                "small RFC blocked under the same reserve");
            var early = new Catalog.Package { Resident = true, DecodedSize = 100 * LoadPressure.MiB };
            CatalogPreview.TouchPackage(early);
            MemoryCounters.Physical = 500 * (ulong)LoadPressure.MiB;
            CatalogPreview.Prune(false);
            Check(early.Releases == 1 && warm.Releases == 0 && pinned.Releases == 0,
                "early pressure pruning missed a cold package or evicted a protected one");
            var untracked = new Catalog.Package { Resident = true };
            CatalogPreview.TouchPackage(untracked);
            var nextPrune = typeof(CatalogPreview).GetField("nextPrune", Hooks);
            long deadline = (long)nextPrune.GetValue(null);
            CatalogPreview.Prune(true);
            Check(untracked.Resident && pinned.Resident && CatalogPreview.ResidentEstimate == pinned.DecodedSize &&
                (long)nextPrune.GetValue(null) == deadline, "full cleanup released a bundle, kept stale records, or deferred normal pruning");

            VehiclePreview.Clear();
            CatalogPreview.Clear();
            ScheduleUnderPressure();
            Console.WriteLine("PASS vehicle first open, failure placeholders, copy progress, independent slots, per-package pressure and retention");
        }
        finally
        {
            VehiclePreview.Shutdown();
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }
}
