using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace RavenfieldMemory
{
    internal static class CacheRoutes
    {
        const string Owner = "org.ravenfield.memory.cacheroutes";
        static Harmony patches;
        static string directory, indexRoot;
        internal static bool StrictFullHash = false;
        internal static Func<FileInfo, bool> SkipPrefetch = null;
        static ManualLogSource log;
        static ConditionalWeakTable<object, string> pending = new ConditionalWeakTable<object, string>();
        static int content, maps, missing, rejected, retried, reused, fast, full, audio;
        static long elapsed;

        static MethodInfo MoveNext(Type parent, string iterator)
        {
            var type = parent.GetNestedType(iterator, BindingFlags.NonPublic);
            if (type == null) throw new MissingMemberException();
            return AccessTools.DeclaredMethod(type, "MoveNext", Type.EmptyTypes);
        }

        static bool HasIndex(string folder)
        {
            return Directory.Exists(folder) && Directory.GetFiles(folder, "*.sha256").Length > 0;
        }

        internal static void Install(ManualLogSource logger, string absoluteRoot, bool verifyAhead = false)
        {
            if (patches != null) return;
            content = maps = missing = rejected = retried = reused = fast = full = audio = 0;
            elapsed = prepared = 0;
            mapPrepared = mapWaitFrames = mapBypass = 0;
            if (string.IsNullOrEmpty(absoluteRoot) || !Path.IsPathRooted(absoluteRoot) ||
                Path.GetPathRoot(absoluteRoot).Length < 3) throw new ArgumentException("Absolute cache path required");
            string root = Path.GetFullPath(absoluteRoot);
            string version = Path.Combine(root, "v1");
            if (!HasIndex(version) && !HasIndex(Path.Combine(root, "v2")))
            {
                logger.LogInfo("No cache index found, using original bundles");
                return;
            }
            if (typeof(LoadModWorker).Module.ModuleVersionId != new Guid("01e42e23-7b0e-4530-876b-1f40739138ce"))
                throw new NotSupportedException();
            var targets = new[] {
                AccessTools.DeclaredMethod(typeof(LoadModWorker), "LoadContentFile", new[] { typeof(FileInfo), typeof(ModInformation) }),
                MoveNext(typeof(LoadModWorker), "<LoadContentFileAsync>d__10"),
                MoveNext(typeof(LoadingScreen), "<LoadAssetBundleLevelCoroutine>d__20")
            };
            for (int i = 0; i < targets.Length; i++)
            {
                var method = targets[i];
                if (method == null || method.IsStatic || method.ReturnType != (i == 0 ? typeof(void) : typeof(bool)))
                    throw new MissingMethodException();
                var info = Harmony.GetPatchInfo(method);
                if (info != null && info.Transpilers.Count != 0) throw new InvalidOperationException();
            }
            try
            {
                MethodInfo start = null;
                if (verifyAhead)
                {
                    start = AccessTools.DeclaredMethod(typeof(GameManager), "StartLevel",
                        new[] { typeof(MapEntryData), typeof(GameModeParameters) });
                    var info = start == null ? null : Harmony.GetPatchInfo(start);
                    var mapInfo = Harmony.GetPatchInfo(targets[2]);
                    if (start == null || !start.IsStatic || start.ReturnType != typeof(void) ||
                        (info != null && info.Owners.Count != 0) || (mapInfo != null && mapInfo.Owners.Count != 0) ||
                        !BindMap(targets[2].DeclaringType))
                    {
                        logger.LogWarning("Map prefetch unavailable, preserving normal cache route");
                        start = null;
                    }
                }
                patches = new Harmony(Owner);
                foreach (var method in targets)
                    patches.Patch(method, prefix: start != null && method == targets[2] ?
                        new HarmonyMethod(typeof(CacheRoutes), "WaitForMap") : null,
                        transpiler: new HarmonyMethod(typeof(CacheRoutes), "Rewrite"));
                if (start != null) patches.Patch(start, prefix: new HarmonyMethod(typeof(CacheRoutes), "BeginMap"));
                mapAhead = start != null;
                indexRoot = Path.Combine(BepInEx.Paths.BepInExRootPath, "RavenfieldMemory", "CacheIndex");
                directory = version;
                log = logger;
                logger.LogInfo("Verified bundle cache routes enabled");
            }
            catch { Shutdown(); throw; }
        }

        // Replace the Unity calls only. All original paths, waits, queue
        // accounting, bundle IDs and source registration remain in the game.
        internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var code = new List<CodeInstruction>(instructions);
            bool sync = original.DeclaringType == typeof(LoadModWorker) && original.Name == "LoadContentFile";
            bool map = original.Equals(MoveNext(typeof(LoadingScreen), "<LoadAssetBundleLevelCoroutine>d__20"));
            if (!sync && !map && !original.Equals(MoveNext(typeof(LoadModWorker), "<LoadContentFileAsync>d__10")))
                throw new MissingMethodException();
            int open = sync ? 29 : map ? 40 : 113;
            int result = map ? 78 : 134;
            var loader = typeof(AssetBundle).GetMethod(sync ? "LoadFromFile" : "LoadFromFileAsync", new[] { typeof(string) });
            var getter = typeof(AssetBundleCreateRequest).GetProperty("assetBundle").GetGetMethod();
            if (code.Count != (sync ? 59 : map ? 122 : 268) ||
                code[open].opcode != OpCodes.Call || !code[open].Calls(loader) ||
                (!sync && (code[result].opcode != OpCodes.Callvirt || !code[result].Calls(getter))))
                throw new MissingMethodException("Unexpected bundle load IL");
            code[open] = new CodeInstruction(code[open]) {
                operand = typeof(CacheRoutes).GetMethod(sync ? "OpenContent" : map ? "OpenMap" : "OpenContentAsync")
            };
            if (!sync)
                code[result] = new CodeInstruction(code[result]) {
                    opcode = OpCodes.Call, operand = typeof(CacheRoutes).GetMethod("ReadResult")
                };
            return code;
        }

        static bool Plain(FileInfo file)
        {
            if (!file.Exists || file.Length == 0 || (file.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            for (var parent = file.Directory; parent != null; parent = parent.Parent)
                if ((parent.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            return true;
        }

        static bool Patched(string source)
        {
            return File.Exists(source + ".patch") || File.Exists(Path.ChangeExtension(source, ".patch"));
        }

        static string Digest(Stream file)
        {
            file.Position = 0;
            return ContentDigest.Hex(file);
        }

        static string ReadDigest(Stream stream)
        {
            var text = new char[64];
            for (int i = 0; i < text.Length; ++i)
            {
                int c = stream.ReadByte();
                if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) return null;
                text[i] = (char)c;
            }
            return new string(text);
        }

        static long Number(Stream s, int width)
        {
            long value = 0;
            while (width-- > 0)
            {
                int b = s.ReadByte();
                if (b < 0 || value > (long.MaxValue >> 8)) throw new InvalidDataException();
                value = (value << 8) | (byte)b;
            }
            return value;
        }

        static bool SameString(Stream a, Stream b)
        {
            for (int i = 0; i < 128; i++)
            {
                int c = a.ReadByte();
                if (c < 0 || c != b.ReadByte()) return false;
                if (c == 0) return i > 0;
            }
            return false;
        }

        static long Align(long value) { return (value + 15) & ~15L; }

        // v2 patches fixed-width audio fields. Its UnityFS directory, checksum
        // field and block layout obey the same constraints as the v1 repack.
        static bool ValidLayout(Stream input, Stream cache)
        {
            const int chunk = 128 * 1024, maxTable = 4 * 1024 * 1024;
            const long signature = 0x556e697479465300L;
            if (Number(input,8) != signature || Number(cache,8) != signature) return false;
            long version = Number(input,4);
            if (version < 6 || version > 8 || version != Number(cache,4) ||
                !SameString(input,cache) || !SameString(input,cache) ||
                Number(input,8) != input.Length || Number(cache,8) != cache.Length) return false;
            long packed = Number(input,4), plain = Number(input,4), flags = Number(input,4);
            long length = Number(cache,4);
            if (packed < 1 || packed > maxTable || plain < 56 || plain > maxTable ||
                (flags != 0x43 && flags != 0x243) || length < 56 || length > maxTable ||
                Number(cache,4) != length || Number(cache,4) != (flags & ~63L)) return false;
            if (version >= 7) input.Position = cache.Position = Align(input.Position);
            long end = cache.Position + length;
            if (end >= cache.Length) return false;
            byte[] data = new BinaryReader(input).ReadBytes((int)packed);
            if (data.Length != packed) return false;
            var decoded = UnityFsSize.DecodeTable(data, (int)plain);
            if (decoded == null) return false;
            using (var table = new MemoryStream(decoded, false))
            {
                for (int i = 0; i < 16; i++) if (table.ReadByte() != cache.ReadByte()) return false;
                if (Number(table,4) != 1) return false;
                long raw = Number(table,4), stored = Number(table,4);
                if (raw < 1 || stored <= 5 || Number(table,2) != 65 ||
                    stored != input.Length - ((flags & 512) != 0 ? Align(input.Position) : input.Position)) return false;
                long count = Number(cache,4);
                if (count != (raw + chunk - 1) / chunk || length != plain + (count - 1) * 10) return false;
                long bytes = cache.Length - ((flags & 512) != 0 ? Align(end) : end);
                for (int i = 0; i < count; i++)
                {
                    long size = Number(cache,4), compressed = Number(cache,4), codec = Number(cache,2);
                    if (size != Math.Min(raw,chunk) || compressed < 1 ||
                        !(codec == 0 && compressed == size || codec == 2 && compressed < size)) return false;
                    raw -= size;
                    bytes -= compressed;
                }
                if (bytes != 0 || raw != 0) return false;
                long nodes = Number(table,4);
                if (nodes < 1 || nodes > 10000 || nodes != Number(cache,4)) return false;
                while (table.Position < table.Length)
                    if (table.ReadByte() != cache.ReadByte()) return false;
                if (cache.Position != end) return false;
                if ((flags & 512) != 0)
                {
                    input.Position = Align(input.Position);
                    cache.Position = Align(cache.Position);
                }
                return true;
            }
        }

        struct Stamp : IEquatable<Stamp>
        {
            readonly long size, time;
            internal Stamp(FileStream stream)
            {
                size = stream.Length;
                time = File.GetLastWriteTimeUtc(stream.Name).Ticks;
            }
            public bool Equals(Stamp other) { return size == other.size && time == other.time; }
            internal string Hex(string join) { return size.ToString("x") + join + time.ToString("x"); }
        }

        sealed class Verified
        {
            internal Stamp Index;
            internal string Key, Record, Folder;
            internal bool Full;
        }

        static string PrefixHash(Stream stream, int length)
        {
            stream.Position = 0;
            var data = new BinaryReader(stream).ReadBytes(length);
            if (data.Length != length) throw new EndOfStreamException();
            using (var buffer = new MemoryStream(data, false)) return ContentDigest.Hex(buffer);
        }

        static string Seal(string key, string body)
        {
            using (var stream = new MemoryStream(Encoding.ASCII.GetBytes(key + " " + body)))
                return body + " " + ContentDigest.Hex(stream);
        }

        // The builder and the local v1 migration use the same bounded ASCII
        // record. Only a validated SHA-256 can contribute to a cache pathname.
        static string ReadRecord(string path, string key)
        {
            var file = new FileInfo(path);
            if (!Plain(file)) return null;
            using (var stream = file.OpenRead())
            {
                // Five SHA-256 values, two hex stamps and six spaces.
                if (stream.Length < 328 || stream.Length > 358) return null;
                string digest = ReadDigest(stream);
                if (digest == null) return null;
                var text = digest + Encoding.ASCII.GetString(new BinaryReader(stream).ReadBytes((int)stream.Length - 64));
                if (text[64] != ' ' || text[text.Length - 65] != ' ') return null;
                return text == Seal(key, text.Substring(0, text.Length - 65)) ? text : null;
            }
        }

        static string Lookup(string folder, string key)
        {
            if (!Directory.Exists(folder)) return null;
            string file = key + ".source";
            string local = indexRoot == null ? null : ReadRecord(Path.Combine(indexRoot, Path.GetFileName(folder), file), key);
            return local ?? ReadRecord(Path.Combine(folder, file), key);
        }

        static void Remember(string folder, string key, string record)
        {
            if (indexRoot == null) return;
            try
            {
                string dir = Path.Combine(indexRoot, Path.GetFileName(folder));
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, key + ".source");
                string temp = Path.Combine(dir, Path.GetRandomFileName());
                try
                {
                    File.WriteAllText(temp, record, Encoding.ASCII);
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static ConcurrentDictionary<string, Verified> verified =
            new ConcurrentDictionary<string, Verified>(StringComparer.OrdinalIgnoreCase);

        // Hold read-only handles through the call that opens the bundle.
        // Prefetch never calls the game, BepInEx, or Unity on a worker.
        sealed class CheckedFile : IDisposable
        {
            FileStream input, index, cache;
            internal string Pathname;
            internal bool Missing, Invalid, Reused, Fast, Audio;

            internal CheckedFile(string folder, string path, bool map, ConcurrentDictionary<string, Verified> session)
            {
                try
                {
                    if (map && !Directory.Exists(folder)) return;
                    var source = new FileInfo(path);
                    if (!source.Extension.Equals(map ? ".rfl" : ".rfc", StringComparison.OrdinalIgnoreCase) ||
                        !Plain(source) || Patched(source.FullName)) return;
                    input = source.OpenRead();
                    string id = folder + "\n" + source.FullName;
                    string key = new Stamp(input).Hex("-") + "-" +
                        PrefixHash(input, (int)Math.Min(input.Length, 16384)).Substring(0, 32);
                    string tiers = !map && Path.GetFileName(folder) == "v1"
                        ? Path.Combine(Path.GetDirectoryName(folder), "v2") : null;
                    Verified prior;
                    if (!session.TryGetValue(id, out prior) || prior.Key != key ||
                        (StrictFullHash && !prior.Full)) prior = null;
                    string proof = prior != null ? prior.Record : StrictFullHash ? null :
                        (Lookup(tiers, key) ?? Lookup(folder, key));
                    string digest = proof == null ? Digest(input) : proof.Substring(0, 64);
                    Audio = tiers != null && File.Exists(Path.Combine(tiers, digest + ".sha256"));
                    string selected = Audio ? tiers : folder;
                    string stem = Path.Combine(selected, digest);
                    var sidecar = new FileInfo(stem + ".sha256");
                    if (!sidecar.Exists) { Missing = true; return; }
                    var candidate = new FileInfo(stem + ".bundle");
                    if (!Plain(sidecar) || !Plain(candidate)) throw new InvalidDataException();
                    index = sidecar.OpenRead();
                    string expected = index.Length == 64 ? ReadDigest(index) : null;
                    cache = candidate.OpenRead();
                    var manifest = new Stamp(index);
                    input.Position = 0;
                    if (expected == null || !ValidLayout(input, cache)) throw new InvalidDataException();
                    // ValidLayout leaves both streams at the first data block.
                    string record = Seal(key, digest + " " + expected + " " + new Stamp(cache).Hex(" ") +
                        " " + PrefixHash(input, (int)input.Position) + " " + PrefixHash(cache, (int)cache.Position));
                    Reused = prior != null && prior.Folder == selected && prior.Index.Equals(manifest) && record == proof;
                    Fast = prior == null && record == proof;
                    if (!Reused && !Fast)
                    {
                        if ((proof != null && Digest(input) != digest) || Digest(cache) != expected)
                            throw new InvalidDataException();
                        if (!StrictFullHash) Remember(selected, key, record);
                    }
                    if (!Reused) session[id] = new Verified { Key = key, Index = manifest, Record = record,
                        Folder = selected, Full = !Fast };
                    Pathname = candidate.FullName;
                }
                catch (Exception) { Invalid = true; }
                finally { if (Pathname == null) Dispose(); }
            }

            public void Dispose()
            {
                if (cache != null) cache.Dispose();
                if (index != null) index.Dispose();
                if (input != null) input.Dispose();
                cache = index = input = null;
            }
        }

        // Only the main thread touches this collection. Limit the number of
        // outstanding readers even when a reload is cancelled or stalls.
        static readonly Dictionary<string,Task<CheckedFile>> ahead =
            new Dictionary<string,Task<CheckedFile>>(StringComparer.OrdinalIgnoreCase);
        static long expire;
        static int prepared;

        static Task<CheckedFile> VerifyAsync(string folder, string path, bool map)
        {
            var session = verified;
            return Task.Factory.StartNew(() => new CheckedFile(folder, path, map, session),
                System.Threading.CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default);
        }

        static Task<CheckedFile> Schedule(string folder, string path)
        {
            string key = folder + "\n" + path;
            Task<CheckedFile> job;
            if (ahead.TryGetValue(key, out job)) return job;
            if (ahead.Count >= 4) return null;
            job = VerifyAsync(folder, path, false);
            ahead.Add(key, job);
            expire = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 5;
            return job;
        }

        // Explicit hydration is the consumer of a cold entry, so bypass SkipPrefetch.
        internal static void PrepareContent(string path)
        {
            if (directory != null) Schedule(directory, path);
        }

        internal static bool ContentReady(string path)
        {
            if (directory == null) return true;
            var job = Schedule(directory, path);
            return job != null && job.IsCompleted;
        }

        internal static void Prepare(Queue<FileInfo> files) { Prepare(directory, files); }
        internal static void Prepare(string folder, Queue<FileInfo> files)
        {
            if (folder == null || ahead.Count >= 4) return;
            try
            {
                int n = 0;
                foreach (FileInfo file in files)
                {
                    if (++n > 5 || ahead.Count >= 4) break;
                    if (SkipPrefetch != null && SkipPrefetch(file)) continue;
                    Schedule(folder, file.FullName);
                }
            }
            catch (Exception) { ClearAhead(true); }
        }

        internal static void ClearAhead(bool force)
        {
            if (mapJob != null && (force || Stopwatch.GetTimestamp() >= mapExpire)) DropMap();
            if (ahead.Count == 0 || (!force && Stopwatch.GetTimestamp() < expire)) return;
            foreach (var job in ahead.Values) Release(job);
            ahead.Clear();
        }

        static void Release(Task<CheckedFile> job)
        {
            job.ContinueWith(done => {
                if (done.Status == TaskStatus.RanToCompletion) done.Result.Dispose();
                else if (done.IsFaulted) GC.KeepAlive(done.Exception);
            }, System.Threading.CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        static FieldInfo mapState, mapScreen, mapEntry;
        static bool mapAhead;
        static string mapPath;
        static Task<CheckedFile> mapJob;
        static Task retiringMap;
        static long mapExpire;
        static int mapPrepared, mapWaitFrames, mapBypass;

        internal static bool BindMap(Type iterator)
        {
            mapState = AccessTools.DeclaredField(iterator, "<>1__state");
            mapScreen = AccessTools.DeclaredField(iterator, "<>4__this");
            mapEntry = AccessTools.DeclaredField(typeof(LoadingScreen), "entry");
            return typeof(System.Collections.IEnumerator).IsAssignableFrom(iterator) &&
                mapState != null && mapState.FieldType == typeof(int) &&
                mapScreen != null && mapScreen.FieldType == typeof(LoadingScreen) &&
                mapEntry != null && mapEntry.FieldType == typeof(MapEntryData);
        }

        static void DropMap()
        {
            if (mapJob == null) return;
            retiringMap = mapJob;
            Release(mapJob);
            mapJob = null;
            mapPath = null;
        }

        // Only strings cross to the worker. If a cancelled read is still
        // draining, skip this prefetch instead of piling up map readers.
        internal static void BeginMap(MapEntryData __0, bool __runOriginal)
        {
            if (!mapAhead || !__runOriginal) return;
            DropMap();
            try
            {
                if (__0 == null || !__0.isCustomMap) return;
                var bundle = GameManager.instance.levelBundle;
                if (bundle && __0.sceneName.EndsWith(bundle.name, StringComparison.InvariantCulture)) return;
                PrepareMap(__0.sceneName);
            }
            catch (Exception) { DropMap(); }
        }

        internal static void PrepareMap(string path)
        {
            string folder = directory;
            if (!mapAhead || folder == null || mapJob != null || (retiringMap != null && !retiringMap.IsCompleted) ||
                string.IsNullOrEmpty(path) || !Path.IsPathRooted(path) ||
                !path.EndsWith(".rfl", StringComparison.OrdinalIgnoreCase)) return;
            mapPath = path;
            mapExpire = Stopwatch.GetTimestamp() + 10L * Stopwatch.Frequency;
            mapJob = VerifyAsync(folder, path, true);
        }

        // On this verified iterator the initial state is 0 and Current is
        // null. Yield a frame without executing or modifying the state machine.
        internal static bool WaitForMap(object __instance, ref bool __result)
        {
            if (mapJob == null || mapJob.IsCompleted) return true;
            try
            {
                if ((int)mapState.GetValue(__instance) != 0 ||
                    ((System.Collections.IEnumerator)__instance).Current != null) return true;
                var entry = (MapEntryData)mapEntry.GetValue(mapScreen.GetValue(__instance));
                if (entry == null || entry.sceneName != mapPath) return true;
                if (Stopwatch.GetTimestamp() >= mapExpire) { DropMap(); return true; }
                ++mapWaitFrames;
                __result = true;
                return false;
            }
            catch (Exception) { DropMap(); return true; }
        }

        static CheckedFile Take(string folder, string path, bool map)
        {
            Task<CheckedFile> task;
            if (map && mapAhead)
            {
                if (mapJob == null || folder != directory || path != mapPath ||
                    mapJob.Status != TaskStatus.RanToCompletion || Stopwatch.GetTimestamp() >= mapExpire)
                {
                    mapBypass++;
                    DropMap();
                    return null;
                }
                task = mapJob;
                mapJob = null;
                mapPath = null;
                mapPrepared++;
                return task.Result;
            }
            if (!map && ahead.TryGetValue(folder + "\n" + path, out task))
            {
                ahead.Remove(folder + "\n" + path);
                ++prepared;
                return task.Result;
            }
            return new CheckedFile(folder, path, map, verified);
        }

        static void Report(bool retry)
        {
            if (retry) retried++; else rejected++;
            if (log != null && (retry ? retried : rejected) == 1)
                log.LogWarning(retry ? "Cache open failed, retrying original bundle" : "Cache validation failed, using original bundle");
        }

        static void Hit(string source)
        {
            if (source.EndsWith(".rfl", StringComparison.OrdinalIgnoreCase)) maps++; else content++;
        }

        internal static T Open<T>(string folder, string source, bool map, bool asynchronous,
                                  Func<string,T> load, Func<T,bool> valid) where T : class
        {
            if (folder == null) return load(source);
            long start = Stopwatch.GetTimestamp();
            CheckedFile file;
            try { file = Take(folder, source, map); }
            catch (Exception) { Report(false); file = null; }
            finally { elapsed += Stopwatch.GetTimestamp() - start; }
            using (file)
            {
                if (file != null && file.Missing) missing++;
                if (file != null && file.Invalid) Report(false);
                if (file == null || file.Pathname == null || Patched(source)) return load(source);
                if (file.Reused) ++reused;
                else if (file.Fast) ++fast;
                else ++full;
                if (file.Audio) ++audio;
                string path = file.Pathname;
                try
                {
                    var result = load(path);
                    if (valid(result))
                    {
                        if (asynchronous) pending.Add(result, source);
                        else Hit(source);
                        return result;
                    }
                }
                catch (Exception) { }
            }
            Report(true);
            return load(source);
        }

        // A non-null create request may still complete without a bundle.
        // At this point the game has finished waiting. Resolve the original
        // once synchronously and leave its own null/error handling intact.
        internal static T Complete<T>(object request, Func<T> read, Func<T,bool> valid, Func<string,T> retry) where T : class
        {
            string source;
            if (request == null || !pending.TryGetValue(request, out source)) return read();
            pending.Remove(request);
            try
            {
                var result = read();
                if (valid(result)) { Hit(source); return result; }
            }
            catch (Exception) { }
            Report(true);
            try { return retry(source); }
            catch (Exception ex)
            {
                // The RFC coroutine already released the read slot. Its null
                // branch calls EndJob(Failed); throwing here strands the worker.
                // A scene load has a different failure contract.
                if (!source.EndsWith(".rfc", StringComparison.OrdinalIgnoreCase)) throw;
                if (log != null) log.LogWarning("Original RFC retry failed: " + ex.GetType().Name);
                return null;
            }
        }

        public static AssetBundle OpenContent(string source)
        {
            return Open<AssetBundle>(directory, source, false, false, AssetBundle.LoadFromFile, b => b);
        }

        public static AssetBundleCreateRequest OpenContentAsync(string source)
        {
            return Open<AssetBundleCreateRequest>(directory, source, false, true, AssetBundle.LoadFromFileAsync, r => r != null);
        }

        public static AssetBundleCreateRequest OpenMap(string source)
        {
            return Open<AssetBundleCreateRequest>(directory, source, true, true, AssetBundle.LoadFromFileAsync, r => r != null);
        }

        public static AssetBundle ReadResult(AssetBundleCreateRequest request)
        {
            return Complete<AssetBundle>(request, () => request.assetBundle, b => b, AssetBundle.LoadFromFile);
        }

        internal static string Summary()
        {
            return "Cache content=" + content + " maps=" + maps + " missing=" + missing +
                " rejected=" + rejected + " retry=" + retried + " prepared=" + prepared + " verifyMs=" + (elapsed * 1000L / Stopwatch.Frequency) +
                " mapPrepared=" + mapPrepared + " mapWaitFrames=" + mapWaitFrames + " mapBypass=" + mapBypass +
                " reused=" + reused + " fast=" + fast + " full=" + full + " audio=" + audio;
        }

        internal static void Shutdown()
        {
            mapAhead = false;
            directory = null;
            ClearAhead(true);
            verified = new ConcurrentDictionary<string, Verified>(StringComparer.OrdinalIgnoreCase);
            try { if (patches != null) patches.UnpatchSelf(); }
            finally { patches = null; log = null; pending = new ConditionalWeakTable<object, string>(); }
        }
    }
}
