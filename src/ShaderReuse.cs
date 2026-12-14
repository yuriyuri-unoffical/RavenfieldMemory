using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
#if !SHADER_REUSE_CHECKS
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;
#endif

namespace RavenfieldMemory
{
    // Generated locally from trusted bundles. The checksum detects partial writes,
    // it does not authenticate a downloaded index.
    internal sealed class ShaderIndex
    {
        internal sealed class Binding
        {
            internal string Group;
            internal int Bytes;
        }

        internal const int MaxBundle = 96 * 1024 * 1024;
        const int MaxIndex = 16 * 1024 * 1024;
        internal readonly Dictionary<string, Dictionary<string, Binding>> Packets =
            new Dictionary<string, Dictionary<string, Binding>>();

        internal static string Digest(Stream stream)
        {
            return ContentDigest.Hex(stream);
        }

        internal static string Key(string material, string shader)
        {
            if (string.IsNullOrEmpty(material) || string.IsNullOrEmpty(shader) ||
                material.IndexOf('\0') >= 0 || shader.IndexOf('\0') >= 0) return "";
            using (var data = new MemoryStream(new UTF8Encoding(false, true).GetBytes(material + "\0" + shader)))
                return Digest(data);
        }

        static bool Hex(string s)
        {
            if (s.Length != 64) return false;
            foreach (var c in s)
                if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) return false;
            return true;
        }

        internal static ShaderIndex Read(string path)
        {
            var sum = path + ".sha256";
            if (new FileInfo(sum).Length != 64 || new FileInfo(path).Length > MaxIndex)
                throw new InvalidDataException();
            return Parse(File.ReadAllBytes(path), File.ReadAllText(sum, Encoding.ASCII));
        }

        internal static ShaderIndex Parse(byte[] data, string checksum)
        {
            if (data.Length == 0 || data.Length > MaxIndex || data[data.Length - 1] != 10 || !Hex(checksum))
                throw new InvalidDataException();
            using (var stream = new MemoryStream(data))
                if (Digest(stream) != checksum) throw new InvalidDataException();
            var result = new ShaderIndex();
            var sizes = new Dictionary<string, int>();
            var first = new Dictionary<string, string>();
            var shared = new HashSet<string>();
            using (var reader = new StringReader(Encoding.ASCII.GetString(data)))
            {
                if (reader.ReadLine() != "RFM-SHADER-1") throw new InvalidDataException();
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    var row = line.Split('\t');
                    int size, previous;
                    if (row.Length != 4 || !Hex(row[0]) || !Hex(row[1]) || !Hex(row[2]) ||
                        !int.TryParse(row[3], NumberStyles.None, CultureInfo.InvariantCulture, out size) ||
                        size < 1 || size > MaxBundle ||
                        (sizes.TryGetValue(row[2], out previous) && previous != size))
                        throw new InvalidDataException();
                    sizes[row[2]] = size;
                    if (!first.ContainsKey(row[2])) first.Add(row[2], row[0]);
                    else if (first[row[2]] != row[0]) shared.Add(row[2]);
                    Dictionary<string, Binding> packet;
                    if (!result.Packets.TryGetValue(row[0], out packet))
                        result.Packets.Add(row[0], packet = new Dictionary<string, Binding>());
                    if (packet.ContainsKey(row[1])) throw new InvalidDataException();
                    packet.Add(row[1], new Binding { Group = row[2], Bytes = size });
                }
            }
            if (shared.Count == 0 || first.Count != shared.Count) throw new InvalidDataException();
            return result;
        }
    }

#if !SHADER_REUSE_CHECKS
    internal static class ShaderReuse
    {
        const string Id = "org.ravenfield.memory.shaderreuse";
        sealed class Packet
        {
            internal string Source;
            internal Dictionary<string, ShaderIndex.Binding> Bindings;
        }
        sealed class Canonical
        {
            internal string Source;
            internal WeakReference Value;
        }
        sealed class Change
        {
            internal WeakReference Material, Original, Shared;
        }

        static ShaderIndex index;
        static Harmony patches;
        static ManualLogSource log;
        static PropertyInfo rawQueue;
        static bool observe;
        static ConditionalWeakTable<ModContentInformation, Packet> packets;
        static readonly Dictionary<string, Canonical> groups = new Dictionary<string, Canonical>();
        static readonly HashSet<int> seen = new HashSet<int>(), candidates = new HashSet<int>(), linked = new HashSet<int>();
        static readonly List<Change> changes = new List<Change>();
        static int verified, eligible, mismatch, errors;
        static long candidateBytes;

        internal static string Summary()
        {
            return "observe=" + observe + " shaderPackets=" + verified + " shaderGroups=" + groups.Count +
                " candidateMaterials=" + eligible + " candidateShaderIds=" + candidates.Count +
                " linkedMaterials=" + changes.Count + " replacedShaderIds=" + linked.Count +
                " candidateBytes=" + candidateBytes + " shaderMismatch=" + mismatch + " errors=" + errors;
        }

        internal static void Install(ManualLogSource logger) { Install(logger, false); }

        static void RequireUnpatched(MethodInfo method)
        {
            var info = Harmony.GetPatchInfo(method);
            if (info != null && info.Owners.Count != 0) throw new InvalidOperationException();
        }

        internal static void Install(ManualLogSource logger, bool observeOnly)
        {
            if (patches != null) return;
            try
            {
                if (typeof(ModManager).Module.ModuleVersionId != new Guid("01e42e23-7b0e-4530-876b-1f40739138ce"))
                    throw new NotSupportedException();
                var type = typeof(ModContextPrefabVisitor);
                var method = AccessTools.DeclaredMethod(type, "OnPrefabGameObjectVisited", new[] { typeof(GameObject) });
                var field = AccessTools.DeclaredField(type, "contentInfo");
                rawQueue = AccessTools.DeclaredProperty(typeof(Material), "rawRenderQueue");
                if (method == null || method.IsStatic || method.ReturnType != typeof(void) ||
                    field == null || field.IsStatic || field.FieldType != typeof(ModContentInformation) ||
                    rawQueue == null || !rawQueue.CanRead || rawQueue.PropertyType != typeof(int))
                    throw new MissingMemberException();
                var legacy = AccessTools.DeclaredMethod(typeof(ModManager), "PreprocessContentModPrefab",
                    new[] { typeof(GameObject), typeof(ModContentInformation) });
                var clear = AccessTools.DeclaredMethod(typeof(ModManager), "ClearLoadedContentBundles", Type.EmptyTypes);
                if (legacy == null || !legacy.IsStatic || legacy.ReturnType != typeof(void) ||
                    clear == null || clear.IsStatic || clear.ReturnType != typeof(void))
                    throw new MissingMethodException();
                RequireUnpatched(method);
                RequireUnpatched(legacy);
                RequireUnpatched(clear);
                index = ShaderIndex.Read(Path.Combine(BepInEx.Paths.BepInExRootPath, "RavenfieldMemory", "shaders.tsv"));
                packets = new ConditionalWeakTable<ModContentInformation, Packet>();
                observe = observeOnly;
                log = logger;
                patches = new Harmony(Id);
                ShaderSource.Install(patches);
                patches.Patch(method, prefix: new HarmonyMethod(typeof(ShaderReuse), "Visit"));
                // Legacy packages enter the game's compatibility pass. Only inspect
                // supported originals before it runs, never its fallback materials.
                patches.Patch(legacy, prefix: new HarmonyMethod(typeof(ShaderReuse), "Legacy"));
                patches.Patch(clear, postfix: new HarmonyMethod(typeof(ShaderReuse), "BeginGeneration"));
                log.LogInfo("Shader reuse observe=" + observe + " indexedPackets=" + index.Packets.Count);
            }
            catch { Shutdown(); throw; }
        }

        static Packet Verify(ModContentInformation info)
        {
            var packet = new Packet();
            var path = info.bundlePath;
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".rfc", StringComparison.OrdinalIgnoreCase) ||
                File.Exists(path + ".patch") || File.Exists(Path.ChangeExtension(path, ".patch"))) return packet;
            var file = new FileInfo(path);
            if (!file.Exists || file.Length < 1 || file.Length > ShaderIndex.MaxBundle) return packet;
            var stamp = file.LastWriteTimeUtc;
            var size = file.Length;
            using (var stream = File.OpenRead(path))
                packet.Source = ShaderIndex.Digest(stream);
            file.Refresh();
            if (file.Length == size && file.LastWriteTimeUtc == stamp &&
                ShaderSource.Matches(info, file, packet.Source) &&
                index.Packets.TryGetValue(packet.Source, out packet.Bindings)) verified++;
            return packet;
        }

        static void Visit(GameObject __0, ModContentInformation ___contentInfo, bool __runOriginal)
        {
            if (__runOriginal && ___contentInfo != null && !___contentInfo.requiresShaderReload)
                Inspect(__0, ___contentInfo);
        }

        static void Legacy(GameObject __0, ModContentInformation __1, bool __runOriginal)
        {
            if (__runOriginal && __1 != null && __1.requiresShaderReload &&
                __1.versionInfo.majorVersion == 5 && __1.versionInfo.minorVersion == 6)
                Inspect(__0, __1);
        }

        static void Inspect(GameObject __0, ModContentInformation info)
        {
            try
            {
                if (packets == null || !__0 || __0.scene.IsValid() || info == null || info.isSceneContent ||
                    info.HasPatchData() || !info.contentObject || info.contentObject.scene.IsValid() ||
                    info.contentObject.GetComponent<CampaignContentMod>()) return;
                var packet = packets.GetValue(info, Verify);
                if (packet.Bindings == null) return;
                foreach (var renderer in __0.GetComponentsInChildren<Renderer>(true))
                    if (renderer && renderer.gameObject && !renderer.gameObject.scene.IsValid())
                        foreach (var material in renderer.sharedMaterials)
                            if (material) Consider(packet, material);
            }
            catch { errors++; }
        }

        static bool Compatible(Shader a, Shader b)
        {
            if (a.name != b.name || !a.isSupported || !b.isSupported || a.passCount != b.passCount ||
                a.renderQueue != b.renderQueue || a.GetPropertyCount() != b.GetPropertyCount()) return false;
            for (int i = 0; i < a.GetPropertyCount(); i++)
                if (a.GetPropertyName(i) != b.GetPropertyName(i) ||
                    a.GetPropertyNameId(i) != b.GetPropertyNameId(i) ||
                    a.GetPropertyType(i) != b.GetPropertyType(i) ||
                    a.GetPropertyFlags(i) != b.GetPropertyFlags(i) ||
                    (a.GetPropertyType(i) == ShaderPropertyType.Texture &&
                        a.GetPropertyTextureDimension(i) != b.GetPropertyTextureDimension(i))) return false;
            return true;
        }

        static void Consider(Packet packet, Material material)
        {
            var shader = material.shader;
            ShaderIndex.Binding binding;
            // Never retry an unsupported original after the game has assigned
            // its own fallback, even if the replacement has the same name.
            if (!seen.Add(material.GetInstanceID()) || !shader ||
                !packet.Bindings.TryGetValue(ShaderIndex.Key(material.name, shader.name), out binding) ||
                !shader.isSupported) return;
            Canonical entry;
            Shader shared = null;
            if (groups.TryGetValue(binding.Group, out entry)) shared = entry.Value.Target as Shader;
            if (!shared)
            {
                groups[binding.Group] = new Canonical { Source = packet.Source, Value = new WeakReference(shader) };
                return;
            }
            if (shared == shader || entry.Source == packet.Source) return;
            if (!Compatible(shader, shared)) { mismatch++; return; }
            eligible++;
            int original = shader.GetInstanceID();
            if (candidates.Add(original)) candidateBytes += binding.Bytes;
            if (observe) return;
            var change = new Change { Material = new WeakReference(material), Original = new WeakReference(shader),
                Shared = new WeakReference(shared) };
            if (!Swap(material, shader, shared)) { mismatch++; return; }
            changes.Add(change);
            linked.Add(original);
        }

        // A swap may reset saved properties even when both layouts match.
        // Do not retain the snapshot or textures beyond the current operation.
        struct PropertyValue
        {
            int id;
            ShaderPropertyType type;
            float scalar;
            Color color;
            Vector4 vector;
            Texture texture;
            Vector2 offset, scale;

            internal bool Capture(Material m, Shader shader, int index)
            {
                id = shader.GetPropertyNameId(index);
                type = shader.GetPropertyType(index);
                switch (type)
                {
                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range: scalar = m.GetFloat(id); break;
                    case ShaderPropertyType.Color: color = m.GetColor(id); break;
                    case ShaderPropertyType.Vector: vector = m.GetVector(id); break;
                    case ShaderPropertyType.Texture:
                        texture = m.GetTexture(id);
                        if (!ReferenceEquals(texture, null) && !texture) return false;
                        offset = m.GetTextureOffset(id);
                        scale = m.GetTextureScale(id);
                        break;
                    default: return false;
                }
                return true;
            }

            internal bool Matches(Material m)
            {
                switch (type)
                {
                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range: return scalar.Equals(m.GetFloat(id));
                    case ShaderPropertyType.Color: return color.Equals(m.GetColor(id));
                    case ShaderPropertyType.Vector: return vector.Equals(m.GetVector(id));
                    case ShaderPropertyType.Texture:
                        return ReferenceEquals(texture, m.GetTexture(id)) &&
                            offset.Equals(m.GetTextureOffset(id)) && scale.Equals(m.GetTextureScale(id));
                    default: return false;
                }
            }

            internal void Restore(Material m)
            {
                // Avoid creating overrides for unchanged default values. If a
                // getter failed, still try the setter with the captured value.
                try { if (Matches(m)) return; } catch { errors++; }
                switch (type)
                {
                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range: m.SetFloat(id, scalar); break;
                    case ShaderPropertyType.Color: m.SetColor(id, color); break;
                    case ShaderPropertyType.Vector: m.SetVector(id, vector); break;
                    case ShaderPropertyType.Texture:
                        try { m.SetTexture(id, texture); } catch { errors++; }
                        try { m.SetTextureOffset(id, offset); } catch { errors++; }
                        m.SetTextureScale(id, scale);
                        break;
                }
            }
        }

        static bool Swap(Material material, Shader source, Shader target)
        {
            if (!material || !source || !target || material.shader != source) return false;
            var values = new PropertyValue[source.GetPropertyCount()];
            for (int i = 0; i < values.Length; i++)
                if (!values[i].Capture(material, source, i)) return false;
            var queue = (int)rawQueue.GetValue(material, null);
            var keywords = material.shaderKeywords;
            var gi = material.globalIlluminationFlags;
            var instancing = material.enableInstancing;
            var sided = material.doubleSidedGI;
            var passes = new string[material.passCount];
            var enabled = new bool[passes.Length];
            for (var i = 0; i < passes.Length; i++)
            {
                passes[i] = material.GetPassName(i);
                if (!string.IsNullOrEmpty(passes[i])) enabled[i] = material.GetShaderPassEnabled(passes[i]);
            }
            bool commit = false;
            try
            {
                material.shader = target;
                if ((int)rawQueue.GetValue(material, null) != queue) material.renderQueue = queue;
                if (material.shader != target || (int)rawQueue.GetValue(material, null) != queue ||
                    material.globalIlluminationFlags != gi || material.enableInstancing != instancing ||
                    material.doubleSidedGI != sided || material.passCount != passes.Length ||
                    !new HashSet<string>(keywords).SetEquals(material.shaderKeywords)) return false;
                for (var i = 0; i < passes.Length; i++)
                    if (material.GetPassName(i) != passes[i] || (!string.IsNullOrEmpty(passes[i]) &&
                        material.GetShaderPassEnabled(passes[i]) != enabled[i])) return false;
                for (var i = 0; i < values.Length; i++)
                    if (!values[i].Matches(material)) return false;
                commit = true;
                return true;
            }
            finally
            {
                if (!commit)
                {
                    // A failing native setter must not prevent the remaining
                    // independent values from being restored.
                    try { material.shader = source; } catch { errors++; }
                    if (material && material.shader == source)
                    {
                        for (var i = 0; i < values.Length; i++)
                            try { values[i].Restore(material); } catch { errors++; }
                        try { material.renderQueue = queue; } catch { errors++; }
                        try { material.shaderKeywords = keywords; } catch { errors++; }
                        try { material.globalIlluminationFlags = gi; } catch { errors++; }
                        try { material.enableInstancing = instancing; } catch { errors++; }
                        try { material.doubleSidedGI = sided; } catch { errors++; }
                        for (var i = 0; i < passes.Length; i++)
                            if (!string.IsNullOrEmpty(passes[i]))
                                try { material.SetShaderPassEnabled(passes[i], enabled[i]); } catch { errors++; }
                    }
                    else errors++;
                }
            }
        }

        internal static void Shutdown()
        {
            packets = null;
            ShaderSource.Shutdown();
            if (patches != null) patches.UnpatchSelf();
            patches = null;
            // Never pin the replaced shaders. Fresh loads restore the original
            // bundle even if Unity has already reclaimed a shader at shutdown.
            int restored = 0;
            foreach (var change in changes)
            {
                try
                {
                    var material = change.Material.Target as Material;
                    var source = change.Original.Target as Shader;
                    var shared = change.Shared.Target as Shader;
                    if (material && source && shared && material.shader == shared && Swap(material, shared, source))
                        restored++;
                }
                catch { errors++; }
            }
            if (log != null) log.LogInfo("Shader reuse " + Summary() + " restored=" + restored);
            ClearGeneration();
            index = null;
            log = null;
        }

        // Unity may recycle instance IDs after the native catalog is cleared.
        // A new load must never select a shader from a previous set of mods.
        internal static void BeginGeneration(bool __runOriginal)
        {
            if (!__runOriginal) return;
            ClearGeneration();
            ShaderSource.Initialize();
            packets = new ConditionalWeakTable<ModContentInformation, Packet>();
        }

        static void ClearGeneration()
        {
            changes.Clear();
            seen.Clear();
            candidates.Clear();
            linked.Clear();
            groups.Clear();
            verified = eligible = mismatch = errors = 0;
            candidateBytes = 0;
        }
    }
#endif
}
