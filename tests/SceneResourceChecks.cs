// Standalone fixtures. Compile only with src/SceneResources.cs.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using RavenfieldMemory;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace UnityEngine
{
    public static class Screen
    {
        public static int height { get { return 600; } }
        public static int width { get { return 800; } }
    }
    public class Object
    {
        public bool dead;
        public static implicit operator bool(Object value) { return value != null && !value.dead; }
        public static void Destroy(Object value) { value.dead = true; }
    }
    public class RenderTexture : Object
    {
        public static RenderTexture active;
        public bool released;
        public bool IsCreated() { return !released; }
        public void Release() { released = true; }
    }
    public class Camera : Object { public RenderTexture targetTexture; }
    public class Material : Object { }
    public static class Resources
    {
        public static Object bound;
        public static T[] FindObjectsOfTypeAll<T>() { return bound is T ? new T[] { (T)(object)bound } : new T[0]; }
    }
}
namespace UnityEngine.UI { public class RawImage : UnityEngine.Object { public UnityEngine.Object texture; } }
namespace UnityEngine.Events
{
    public delegate void UnityAction<T, U>(T first, U second);
    public class UnityEvent<T, U>
    {
        UnityAction<T, U> listeners;
        public int Count { get { return listeners == null ? 0 : listeners.GetInvocationList().Length; } }
        public void AddListener(UnityAction<T, U> callback) { listeners += callback; }
        public void RemoveListener(UnityAction<T, U> callback) { listeners -= callback; }
        public void Invoke(T a, U b) { if (listeners != null) listeners(a, b); }
    }
}
namespace BepInEx.Logging
{
    public class ManualLogSource
    {
        public void LogInfo(string value) { }
        public void LogWarning(string value) { throw new InvalidOperationException(value); }
    }
}
namespace HarmonyLib
{
    public class Harmony
    {
        public List<string> Owners = new List<string>();
        public Harmony(string name) { }
        public static Harmony GetPatchInfo(MethodInfo method) { return null; }
        public void Patch(MethodInfo target, HarmonyMethod postfix = null, HarmonyMethod transpiler = null) { }
        public void UnpatchSelf() { }
    }
    public class HarmonyMethod { public HarmonyMethod(Type type, string name) { } }
    public class CodeInstruction
    {
        public OpCode opcode;
        public object operand;
        public List<Label> labels = new List<Label>();
        public List<object> blocks = new List<object>();
        public CodeInstruction(CodeInstruction other) { opcode = other.opcode; operand = other.operand; }
        public bool Calls(MethodInfo method) { return (opcode == OpCodes.Call || opcode == OpCodes.Callvirt) && Equals(operand, method); }
        public bool LoadsConstant(int value) { return value == 1 && opcode == OpCodes.Ldc_I4_1; }
        public bool LoadsField(FieldInfo field) { return Equals(operand, field); }
    }
    public static class AccessTools
    {
        public static MethodInfo DeclaredMethod(Type t, string name, Type[] args) { return t.GetMethod(name,args); }
        public static FieldInfo DeclaredField(Type t, string name) { return t.GetField(name); }
    }
}
static class GameManager { public static bool IsInMainMenu() { return true; } }
class PreviewCamera : UnityEngine.Object
{
    public int width;
    public void UpdateRenderTexture(int w, int h) { width = w; }
}
class OptionResolution
{
    public UnityEvent<int, int> resolutionUpdated = new UnityEvent<int, int>();
}
class KillCamera : UnityEngine.Object
{
    public static KillCamera instance;
    public Camera killCamera = new Camera();
    public RawImage killcamImage = new RawImage();
    public RenderTexture renderTexture = new RenderTexture();
}
class MinimapUi : UnityEngine.Object
{
    public static MinimapUi instance;
    public RenderTexture actorBlipsRTFront = new RenderTexture(), playerBlipsRT = new RenderTexture();
    public RenderTexture actorBlipsRTBack = new RenderTexture();
    public Material blitMaterial = new Material();
}
class RuntimeMaterialReference { public static Dictionary<Material,Material> runtimeVariant = null; }
class ChangeEmissionAtNight { public static Dictionary<Material,Material> tweakedMaterials = null; }

internal static class SceneResourceChecks
{
    const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Static;
    static void Check(bool ok) { if (!ok) throw new InvalidOperationException("Scene resource check failed"); }
    static void Set(string name, object value) { typeof(SceneResources).GetField(name,Hidden).SetValue(null,value); }

    static void CheckPreview()
    {
        var first = new OptionResolution().resolutionUpdated;
        var second = new OptionResolution().resolutionUpdated;
        int otherCalls = 0;
        first.AddListener(delegate { otherCalls++; });
        var camera = new PreviewCamera();
        SceneResources.SubscribePreview(first, camera.UpdateRenderTexture);
        var other = new PreviewCamera();
        SceneResources.SubscribePreview(second, other.UpdateRenderTexture);
        first.Invoke(800, 600);
        Check(first.Count == 2 && otherCalls == 1 && camera.width == 800);
        for (int i = 0; i < 5; i++)
        {
            camera.dead = true;
            SceneResources.OnMenu();
            GC.Collect();
            var next = new PreviewCamera();
            var source = (i % 2 == 0) ? second : first;
            SceneResources.SubscribePreview(source, next.UpdateRenderTexture);
            Check(first.Count == (source == first ? 2 : 1) && second.Count == (source == second ? 2 : 1));
            first.Invoke(900 + i, 600);
            second.Invoke(900 + i, 600);
            Check(camera.width != 900 + i && next.width == 900 + i && other.width == 900 + i && otherCalls == 2 + i);
            camera = next;
        }
        SceneResources.Shutdown();
        Check(first.Count == 1 && second.Count == 2);
        camera.dead = true;
        Set("patches",new HarmonyLib.Harmony("fixture"));
        SceneResources.SubscribePreview(first, new PreviewCamera().UpdateRenderTexture);
        Check(first.Count == 2 && second.Count == 2);
    }

    static void Main()
    {
        var logger = new BepInEx.Logging.ManualLogSource();
        bool rejected = false;
        try { SceneResources.Install(logger); } catch (NotSupportedException) { rejected = true; }
        Check(rejected);
        // Drive the two callbacks directly with test doubles. The real
        // installer must reject this assembly's unknown module ID.
        Set("patches",new HarmonyLib.Harmony("fixture"));
        Set("log",logger);
        Set("mapBack",typeof(MinimapUi).GetField("actorBlipsRTBack"));
        Set("photo",typeof(KillCamera).GetField("renderTexture"));
        Set("variants",typeof(RuntimeMaterialReference).GetField("runtimeVariant"));
        foreach (string test in new[] { "live", "other", "replaced", "front", "player", "bound-camera",
                                        "bound-image", "active", "skipped", "owned" })
        {
            var map = MinimapUi.instance = new MinimapUi();
            var camera = KillCamera.instance = new KillCamera();
            var back = map.actorBlipsRTBack;
            var clone = map.blitMaterial;
            var shot = camera.renderTexture;
            typeof(SceneResources).GetMethod("MapReady",Hidden).Invoke(null,new object[]{map,test != "skipped"});
            typeof(SceneResources).GetMethod("CameraReady",Hidden).Invoke(null,new object[]{camera,test != "skipped"});
            if (test != "live") camera.dead = map.dead = true;
            if (test == "other") MinimapUi.instance = new MinimapUi { dead = true, actorBlipsRTBack = back };
            if (test == "replaced") { map.actorBlipsRTBack = new RenderTexture(); map.blitMaterial = new Material(); }
            if (test == "front") map.actorBlipsRTFront = back;
            if (test == "player") map.playerBlipsRT = back;
            if (test == "bound-camera") Resources.bound = new Camera { targetTexture = back };
            if (test == "bound-image") Resources.bound = new RawImage { texture = back };
            if (test == "active") RenderTexture.active = back;
            if (test == "owned") camera.killCamera.dead = camera.killcamImage.dead = true;
            SceneResources.OnMenu();
            Check((test == "owned") == back.dead && back.dead == back.released);
            Check(!clone.dead && !shot.dead && map.actorBlipsRTFront && map.playerBlipsRT);
            Check((test == "owned") == (camera.renderTexture == null));
            if (test == "owned") Check(map.blitMaterial == null && map.actorBlipsRTBack == null);
            if (test == "replaced" || test == "skipped" || test == "live") Check(map.blitMaterial && map.actorBlipsRTBack);
            RenderTexture.active = null;
            Resources.bound = null;
            SceneResources.OnMenu();
            Check((test == "owned") == back.dead);
        }
        var table = new Dictionary<Material,Material>();
        var live = new Material();
        table.Add(live,live);
        table.Add(new Material { dead = true },live);
        table.Add(new Material(),new Material { dead = true });
        Check(SceneResources.Prune(table) == 2 && table.Count == 1 && table[live] == live && live);
        Check(SceneResources.Prune(table) == 0 && SceneResources.Prune(null) == 0);
        CheckPreview();
        SceneResources.Shutdown();
        Console.WriteLine("Scene resources passed. Owner identity, aliases, bindings, scratch buffer, stale entries and preview subscriptions.");
    }
}
