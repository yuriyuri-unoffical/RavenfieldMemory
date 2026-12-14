// Standalone managed doubles. No engine or game assemblies are loaded here.
using System;
using System.Collections.Generic;
using System.Reflection;
using RavenfieldMemory;
using UnityEngine;
using UnityEngine.Rendering;

internal static class ShaderReuseRuntimeChecks
{
    static readonly Type Runtime = typeof(ShaderReuse);
    const BindingFlags Static = BindingFlags.NonPublic | BindingFlags.Static;

    static void Check(bool value)
    {
        if (!value) throw new InvalidOperationException("Shader reuse state check failed");
    }

    static object Packet(string source, string group)
    {
        var t = Runtime.GetNestedType("Packet", BindingFlags.NonPublic);
        var packet = Activator.CreateInstance(t, true);
        var bindings = new Dictionary<string, ShaderIndex.Binding>();
        bindings.Add(ShaderIndex.Key("material", "shader"), new ShaderIndex.Binding { Group = group, Bytes = 40 });
        t.GetField("Source", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(packet, source);
        t.GetField("Bindings", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(packet, bindings);
        return packet;
    }

    static void Consider(object packet, Material material)
    {
        Runtime.GetMethod("Consider", Static).Invoke(null, new[] { packet, material });
    }

    static void GeometryGates(bool legacy)
    {
        ShaderReuse.BeginGeneration(true);
        var method = Runtime.GetMethod(legacy ? "Legacy" : "Visit", Static);
        var info = new ModContentInformation { contentObject = new GameObject(), requiresShaderReload = legacy,
            majorVersion = legacy ? 5 : 2020, minorVersion = legacy ? 6 : 3 };
        var table = Runtime.GetField("packets", Static).GetValue(null);
        table.GetType().GetMethod("Add").Invoke(table, new object[] { info, Packet("b", "shared") });
        var first = new Shader();
        var second = new Shader();
        Consider(Packet("a", "shared"), new Material(first));
        var mat = new Material(second);
        var renderer = new Renderer { sharedMaterials = new[] { mat } };
        var root = new GameObject { children = new[] { renderer } };
        Action<bool> visit = delegate(bool run) { method.Invoke(null, new object[] { root, info, run }); };
        visit(false);
        Check(mat.shader == second);
        root.inScene = true;
        visit(true);
        Check(mat.shader == second);
        root.inScene = false;
        info.contentObject.inScene = true;
        visit(true);
        Check(mat.shader == second);
        info.contentObject.inScene = false;
        info.isSceneContent = true;
        visit(true);
        Check(mat.shader == second);
        info.isSceneContent = false;
        renderer.gameObject.inScene = true;
        visit(true);
        Check(mat.shader == second);
        renderer.gameObject.inScene = false;
        visit(true);
        Check(mat.shader == first);
        ShaderReuse.Shutdown();
        Check(mat.shader == second);
    }

    static void PropertyChecks()
    {
        var swap = Runtime.GetMethod("Swap", Static);
        var first = new Shader();
        var second = new Shader();
        foreach (string change in new[] { "Float", "Range", "Vector", "Color", "Texture", "Offset", "Scale",
                                         "GetterException", "SetterException", "Unknown" })
        {
            var mat = new Material(first) { inject = change };
            var texture = mat.image;
            if (change == "Unknown") first.unknown = true;
            bool threw = false;
            try { Check(!(bool)swap.Invoke(null, new object[] { mat, first, second })); }
            catch (TargetInvocationException e)
            {
                if (!(e.InnerException is ApplicationException)) throw;
                threw = true;
            }
            Check(threw == change.EndsWith("Exception", StringComparison.Ordinal));
            Check(mat.shader == first && mat.renderQueue == -1 && mat.image == texture &&
                mat.color.value == 1 && mat.vector.value == 2 && mat.scalar == 3 && mat.range == 4 &&
                mat.scale.value == 5 && mat.offset.value == 6);
            if (change == "Unknown") Check(mat.sets == 0);
            first.unknown = false;
        }
        var empty = new Material(first) { image = null };
        Check((bool)swap.Invoke(null, new object[] { empty, first, second }) && empty.image == null);
        var forbid = Runtime.GetMethod("RequireUnpatched", Static);
        forbid.Invoke(null, new object[] { swap });
        HarmonyLib.Harmony.conflict = true;
        bool refused = false;
        try { forbid.Invoke(null, new object[] { swap }); }
        catch (TargetInvocationException e) { refused = e.InnerException is InvalidOperationException; }
        finally { HarmonyLib.Harmony.conflict = false; }
        Check(refused);
    }

    static void Run(bool observe)
    {
        Runtime.GetField("observe", Static).SetValue(null, observe);
        Runtime.GetField("rawQueue", Static).SetValue(null, typeof(Material).GetProperty("rawRenderQueue"));
        var a = Packet("a", "first");
        var b = Packet("b", "first");
        var c = Packet("c", "other");
        var canonical = new Shader();
        var original = new Shader();
        Consider(a, new Material(canonical));
        foreach (var excluded in new[] { a, c })
        {
            var mat = new Material(original);
            Consider(excluded, mat);
            Check(mat.shader == original);
        }
        var missing = new Material(original) { name = "unknown" };
        Consider(b, missing);
        Check(missing.shader == original);
        var incompatible = new Shader { passCount = 2 };
        var bad = new Material(incompatible);
        Consider(b, bad);
        Check(bad.shader == incompatible);
        var changed = new Material(original) { changeKeywords = true };
        Consider(b, changed);
        Check(changed.shader == original && changed.shaderKeywords[0] == "ENABLE" && changed.renderQueue == -1);
        var valid = new Material(original);
        Consider(b, valid);
        Consider(b, valid);
        var external = new Material(original);
        Consider(b, external);
        Check(valid.shader == (observe ? original : canonical) && valid.renderQueue == -1);
        external.shader = incompatible;
        var text = ShaderReuse.Summary();
        Check(text.Contains("candidateMaterials=3 ") && text.Contains("candidateShaderIds=1 ") &&
            text.Contains("candidateBytes=40 ") && text.Contains("linkedMaterials=" + (observe ? "0 " : "2 ")) &&
            text.Contains("replacedShaderIds=" + (observe ? "0 " : "1 ")));
        ShaderReuse.Shutdown();
        Check(valid.shader == original && external.shader == incompatible);
    }

    static void Main()
    {
        Run(true);
        Run(false);
        Runtime.GetField("rawQueue", Static).SetValue(null, typeof(Material).GetProperty("rawRenderQueue"));
        PropertyChecks();
        GeometryGates(false);
        GeometryGates(true);
        var first = new Shader();
        var second = new Shader();
        var a = new Material(first);
        var b = new Material(second);
        var pa = Packet("a", "shared");
        var pb = Packet("b", "shared");
        Consider(pa,a);
        ShaderReuse.BeginGeneration(false);
        Consider(pb,b);
        Check(b.shader == first);
        ShaderReuse.BeginGeneration(true);
        Check(ShaderReuse.Summary().Contains("shaderGroups=0 ") && ShaderReuse.Summary().Contains("linkedMaterials=0 "));
        // Reverse the order and reuse the exact same object IDs.
        b.shader = second;
        Consider(pb,b);
        Consider(pa,a);
        Check(a.shader == second && b.shader == second);
        ShaderReuse.BeginGeneration(true);
        var c = new Material(new Shader());
        Consider(Packet("c", "other"),c);
        Consider(pa,a);
        Check(a.shader == second && ShaderReuse.Summary().Contains("linkedMaterials=0 "));
        ShaderReuse.Shutdown();
        Console.WriteLine("Shader reuse managed swap and restoration checks passed");
    }
}

namespace UnityEngine
{
    namespace Rendering { enum ShaderPropertyType { Color, Vector, Float, Range, Texture } }
    struct Color { public float value; }
    struct Vector4 { public float value; }
    struct Vector2 { public float value; }
    class Texture : Object {}
    class Object
    {
        static int counter;
        readonly int id = ++counter;
        public int GetInstanceID() { return id; }
        public static implicit operator bool(Object o) { return o != null; }
    }
    class Shader : Object
    {
        public string name = "shader";
        public int passCount = 1, renderQueue = 2000;
        public bool isSupported = true;
        public bool unknown;
        public int GetPropertyCount() { return 5; }
        public string GetPropertyName(int index) { return "property" + index; }
        public int GetPropertyNameId(int index) { return index; }
        public ShaderPropertyType GetPropertyType(int index) { return (ShaderPropertyType)(unknown ? 99 : index); }
        public int GetPropertyTextureDimension(int index) { return 2; }
        public int GetPropertyFlags(int index) { return 0; }
    }
    class Material : Object
    {
        Shader valueShader;
        public Material(Shader value) { valueShader = value; }
        public string inject = "";
        public int sets;
        public Color color = new Color { value = 1 };
        public Vector4 vector = new Vector4 { value = 2 };
        public float scalar = 3, range = 4;
        public Texture image = new Texture();
        public Vector2 scale = new Vector2 { value = 5 }, offset = new Vector2 { value = 6 };
        public Color GetColor(int id) { return color; }
        public void SetColor(int id, Color value) { color = value; }
        public Vector4 GetVector(int id) { return vector; }
        public void SetVector(int id, Vector4 value) { vector = value; }
        public float GetFloat(int id) { return id == 2 ? scalar : range; }
        public void SetFloat(int id, float value) { if (id == 2) scalar = value; else range = value; }
        public Texture GetTexture(int id) { return image; }
        public void SetTexture(int id, Texture value) { image = value; }
        public Vector2 GetTextureScale(int id)
        {
            if (sets == 1 && inject == "GetterException") throw new ApplicationException();
            return scale;
        }
        public void SetTextureScale(int id, Vector2 value) { scale = value; }
        public Vector2 GetTextureOffset(int id) { return offset; }
        public void SetTextureOffset(int id, Vector2 value) { offset = value; }
        public Shader shader
        {
            get { return valueShader; }
            set
            {
                valueShader = value;
                renderQueue = 2000;
                if (changeKeywords) shaderKeywords = new[] { "OTHER" };
                sets++;
                if (sets != 1) return;
                switch (inject)
                {
                    case "Color": color.value = 0; break;
                    case "Vector": vector.value = 0; break;
                    case "Float": scalar = 0; break;
                    case "Range": range = 0; break;
                    case "Texture": image = new Texture(); break;
                    case "Offset": offset.value = 0; break;
                    case "Scale":
                    case "GetterException": scale.value = 0; break;
                    case "SetterException":
                        image = null;
                        color.value = 0;
                        scalar = 0;
                        offset.value = 0;
                        throw new ApplicationException();
                }
            }
        }
        public string name = "material";
        public string[] shaderKeywords = new[] { "ENABLE" };
        public bool changeKeywords, enableInstancing, doubleSidedGI;
        public int globalIlluminationFlags, renderQueue = -1;
        public int passCount { get { return valueShader.passCount; } }
        public int rawRenderQueue { get { return renderQueue; } }
        public string GetPassName(int i) { return "pass"; }
        public bool GetShaderPassEnabled(string name) { return true; }
        public void SetShaderPassEnabled(string name, bool enabled) {}
    }
    class GameObject : Object
    {
        public Renderer[] children = new Renderer[0];
        public bool inScene;
        public GameObject scene { get { return this; } }
        public bool IsValid() { return inScene; }
        public T[] GetComponentsInChildren<T>(bool includeInactive) { return (T[])(object)children; }
        public T GetComponent<T>() { return default(T); }
    }
    class Renderer : Object
    {
        public GameObject gameObject = new GameObject();
        public Material[] sharedMaterials = new Material[0];
    }
}
namespace RavenfieldMemory
{
    static class ShaderSource
{
    public static void Initialize() {}
        internal static void Install(HarmonyLib.Harmony harmony) { throw new NotSupportedException(); }
        internal static void Shutdown() {}
        public static bool Matches(ModContentInformation info, System.IO.FileInfo file, string digest) { return false; }
    }
}
class ModContentInformation
{
    public ModContentInformation versionInfo { get { return this; } }
    public int majorVersion = 2020, minorVersion = 3;
    public string bundlePath = "";
    public bool isSceneContent = false, requiresShaderReload = false;
    public GameObject contentObject = null;
    public bool HasPatchData() { return false; }
}
class CampaignContentMod : UnityEngine.Object {}
class ModContextPrefabVisitor {}
class ModManager {}
namespace BepInEx
{
    static class Paths { public static string BepInExRootPath = ""; }
    namespace Logging { class ManualLogSource { public void LogInfo(string value) {} } }
}
namespace HarmonyLib
{
    class Harmony
    {
        public static bool conflict;
        public Harmony(string owner) { Owners.Add(owner); }
        public List<string> Owners = new List<string>();
        public static Harmony GetPatchInfo(MethodInfo m) { return conflict ? new Harmony("other") : null; }
        public void Patch(MethodInfo m, HarmonyMethod prefix = null, HarmonyMethod postfix = null) { throw new NotSupportedException(); }
        public void UnpatchSelf() {}
    }
    class HarmonyMethod { public HarmonyMethod(Type t, string m) {} }
    static class AccessTools
    {
        public static MethodInfo DeclaredMethod(Type t, string m, Type[] args) { throw new NotSupportedException(); }
        public static FieldInfo DeclaredField(Type t, string m) { throw new NotSupportedException(); }
        public static PropertyInfo DeclaredProperty(Type t, string m) { throw new NotSupportedException(); }
    }
}
