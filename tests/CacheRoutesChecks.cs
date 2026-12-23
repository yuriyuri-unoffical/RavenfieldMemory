// Isolated IL checks and synthetic I/O. No game launch or Unity native calls.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Text;
using HarmonyLib;
using RavenfieldMemory;
using UnityEngine;

static class CacheRoutesChecks
{
    static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e) {
            foreach (var dir in args.Take(2))
            {
                string dll = Path.Combine(dir, new AssemblyName(e.Name).Name + ".dll");
                if (File.Exists(dll)) return Assembly.LoadFrom(dll);
            }
            return null;
        };
        try { Run(args); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    static void Check(bool value, string name)
    {
        if (!value) throw new InvalidOperationException(name);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run(string[] args)
    {
        Check(StartupPolicy.VerifiedBuild(typeof(LoadModWorker).Module.ModuleVersionId), "Unknown game build");
        var argsTypes = new[] { typeof(FileInfo), typeof(ModInformation) };
        VerifyIL(AccessTools.DeclaredMethod(typeof(LoadModWorker), "LoadContentFile", argsTypes), "OpenContent");
        VerifyIL(AccessTools.EnumeratorMoveNext(AccessTools.DeclaredMethod(typeof(LoadModWorker), "LoadContentFileAsync",
            argsTypes)), "OpenContentAsync");
        VerifyIL(MapLoader(), "OpenMap");
        TestRollback();
        string parent = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        string dir = Path.Combine(parent, "cache test " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            foreach (int version in new[] { 6, 7, 8 }) TestFiles(dir, version);
            TestFast(dir);
            if (args.Length > 3)
                foreach (string source in args.Skip(3))
                    Check(Pick(Path.Combine(args[2],"v1"),source).EndsWith(".bundle"), "Generated cache integration");
            Console.WriteLine("PASS cache routes, v1 migration, audio tiers, strict/fast hashes, session reuse, four-way prefetch, StartLevel gate, game IL and fallback. " + CacheRoutes.Summary());
        }
        finally
        {
            CacheRoutes.Shutdown();
            foreach (string file in Directory.GetFiles(dir)) File.Delete(file);
            Directory.Delete(dir);
        }
    }

    static MethodInfo MapLoader()
    {
        return AccessTools.EnumeratorMoveNext(AccessTools.DeclaredMethod(typeof(LoadingScreen),
            "LoadAssetBundleLevelCoroutine", Type.EmptyTypes));
    }

    static void Reject(MethodInfo method, List<CodeInstruction> bad, string reason)
    {
        try { CacheRoutes.Rewrite(bad, method).ToList(); }
        catch (MissingMethodException) { return; }
        throw new InvalidOperationException("Cache accepted " + reason + " in " + method.DeclaringType);
    }

    static void VerifyIL(MethodInfo method, string replacement)
    {
        ILGenerator il;
        var before = PatchProcessor.GetOriginalInstructions(method, out il);
        CheckRewrite(method, replacement, before);
        var shifted = new List<CodeInstruction> { new CodeInstruction(OpCodes.Nop) };
        foreach (var original in before)
        {
            var op = new CodeInstruction(original);
            if (op.opcode == OpCodes.Brfalse) op.opcode = OpCodes.Brfalse_S;
            else if (op.opcode == OpCodes.Brfalse_S) op.opcode = OpCodes.Brfalse;
            else if (op.opcode == OpCodes.Br) op.opcode = OpCodes.Br_S;
            else if (op.opcode == OpCodes.Br_S) op.opcode = OpCodes.Br;
            if (op.opcode == OpCodes.Call || op.opcode == OpCodes.Callvirt) shifted.Add(new CodeInstruction(OpCodes.Nop));
            shifted.Add(op);
        }
        CheckRewrite(method, replacement, shifted);
    }

    static void CheckRewrite(MethodInfo method, string replacement, List<CodeInstruction> before)
    {
        var after = CacheRoutes.Rewrite(before, method).ToList();
        bool async = replacement != "OpenContent";
        int open = before.FindIndex(c => c.Calls(typeof(AssetBundle).GetMethod(
            async ? "LoadFromFileAsync" : "LoadFromFile", new[] { typeof(string) })));
        var changed = new List<int> { open };
        Check(after[open].Calls(typeof(CacheRoutes).GetMethod(replacement)), "Wrong opener");
        if (async)
        {
            int result = before.FindIndex(c => c.Calls(typeof(AssetBundleCreateRequest).GetProperty("assetBundle").GetGetMethod()));
            Check(after[result].Calls(typeof(CacheRoutes).GetMethod("ReadResult")), "Missing async fallback");
            changed.Add(result);
        }
        Check(before.Count == after.Count && before.Select((c, i) => changed.Contains(i) ?
            c.labels.SequenceEqual(after[i].labels) && c.blocks.SequenceEqual(after[i].blocks) :
            ReferenceEquals(c, after[i])).All(ok => ok), "Other instructions changed");
        Reject(method, after, "already patched calls");
        foreach (int i in changed)
        {
            var bad = before.ToList();
            bad[i] = new CodeInstruction(OpCodes.Nop);
            Reject(method, bad, "missing call");
            bad = before.ToList();
            bad.Insert(i, new CodeInstruction(before[i]));
            Reject(method, bad, "ambiguous call");
            bad = before.ToList();
            int argument = before.FindLastIndex(i - 1, op => op.opcode != OpCodes.Nop);
            bad[argument] = new CodeInstruction(OpCodes.Ldstr, "unrelated path");
            Reject(method, bad, "wrong argument");
            bad = before.ToList();
            bad[i + 1] = new CodeInstruction(OpCodes.Pop);
            Reject(method, bad, "discarded result");
        }
        if (!async) return;
        int branch = replacement == "OpenMap" ?
            before.FindLastIndex(changed[1], op => op.opcode == OpCodes.Brfalse || op.opcode == OpCodes.Brfalse_S) :
            before.FindIndex(changed[1], op => op.opcode == OpCodes.Brfalse || op.opcode == OpCodes.Brfalse_S);
        var wrong = before.ToList();
        wrong[branch] = new CodeInstruction(before[branch]) { opcode = OpCodes.Brtrue };
        Reject(method, wrong, "inverted wait or error branch");
        int dispatch = before.FindIndex(op => op.opcode == OpCodes.Switch);
        var labels = (Label[])before[dispatch].operand;
        wrong[branch] = new CodeInstruction(before[branch]) { operand = labels[0] };
        Reject(method, wrong, "wrong branch destination");
        wrong = before.ToList();
        wrong[dispatch] = new CodeInstruction(before[dispatch]) { operand = new[] { labels[0] } };
        Reject(method, wrong, "missing continuation");
    }

    static void Put(List<byte> bytes, long n, int count)
    {
        while (count > 0) bytes.Add((byte)(n >> (8 * --count)));
    }

    static void Align(List<byte> bytes) { while (bytes.Count % 16 != 0) bytes.Add(0); }

    // Metadata fixtures only. Payload bytes are never interpreted as game objects.
    static byte[] Fixture(int version, bool cache)
    {
        var table = new List<byte>(new byte[16]);
        Put(table,cache ? 2 : 1,4);
        if (cache)
        {
            Put(table,131072,4); Put(table,24,4); Put(table,2,2);
            Put(table,8,4); Put(table,8,4); Put(table,0,2);
        }
        else { Put(table,131080,4); Put(table,24,4); Put(table,65,2); }
        Put(table,1,4); Put(table,0,8); Put(table,131080,8); Put(table,4,4); Put(table,0x7800,2);
        int size = table.Count;
        if (!cache) table.InsertRange(0, new byte[] { 240, (byte)(size-15) });
        var bytes = new List<byte>(Encoding.ASCII.GetBytes("UnityFS\0"));
        Put(bytes,version,4);
        bytes.AddRange(Encoding.ASCII.GetBytes("5.x.x\0" + (version == 6 ? "5.6.7f1" : "2020.3.25f1") + "\0"));
        int length = bytes.Count;
        Put(bytes,0,8); Put(bytes,table.Count,4); Put(bytes,size,4);
        Put(bytes,(cache ? 64 : 67) | (version == 8 ? 512 : 0),4);
        if (version > 6) Align(bytes);
        bytes.AddRange(table);
        if (version == 8) Align(bytes);
        bytes.AddRange(new byte[cache ? 32 : 24]);
        bytes[length+7] = checked((byte)bytes.Count);
        return bytes.ToArray();
    }

    static string Hash(byte[] bytes)
    {
        using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
    }

    static string Pick(string dir, string path)
    {
        return CacheRoutes.Open<string>(dir,path,path.EndsWith(".rfl",StringComparison.OrdinalIgnoreCase),false,p => p,p => p != null);
    }

    static void TestFiles(string dir, int version)
    {
        string source = Path.Combine(dir,"地图 " + version + ".rfc"), map = Path.ChangeExtension(source,".rfl");
        byte[] input = Fixture(version,false), output = Fixture(version,true);
        File.WriteAllBytes(source,input);
        File.WriteAllBytes(map,input);
        string key = Path.Combine(dir,Hash(input)), index = key+".sha256", bundle = key+".bundle";
        Check(Pick(dir,source) == source, "Missing index");
        File.WriteAllBytes(bundle,output);
        foreach (string bad in new[] { Hash(output).ToUpperInvariant(), Hash(output)+"\n", new string('0',64), "", Hash(input) })
        {
            File.WriteAllText(index,bad,Encoding.ASCII);
            Check(Pick(dir,source) == source, "Invalid index");
        }
        File.WriteAllText(index,Hash(output),Encoding.ASCII);
        Check(Pick(dir,source) == bundle && Pick(dir,map) == bundle, "Valid pair");
        Check(Pick(null,source) == source, "Disabled route");
        TestSession(dir, source, bundle, index);
        foreach (string patch in new[] { source+".patch",Path.ChangeExtension(source,".patch") })
        {
            File.WriteAllText(patch,"");
            Check(Pick(dir,source) == source, "Patched source");
            File.Delete(patch);
        }
        var changed = (byte[])input.Clone();
        changed[changed.Length-1]++;
        File.WriteAllBytes(source,changed);
        Check(Pick(dir,source) == source, "Same length source edit");
        File.WriteAllBytes(source,input);
        output[output.Length-1]++;
        File.WriteAllBytes(bundle,output);
        Check(Pick(dir,source) == source, "Checksum mismatch");
        output[0]++;
        File.WriteAllBytes(bundle,output);
        File.WriteAllText(index,Hash(output),Encoding.ASCII);
        Check(Pick(dir,source) == source, "Malformed but hashed bundle");
        output = Fixture(version,true);
        File.WriteAllBytes(bundle,output);
        File.WriteAllText(index,Hash(output),Encoding.ASCII);

        TestMapAhead(dir, map, bundle, index, output);
        var ahead = new Queue<FileInfo>();
        ahead.Enqueue(new FileInfo(source));
        CacheRoutes.Prepare(dir, ahead);
        Check(Pick(dir, source) == bundle, "Prefetch hash");
        CacheRoutes.Prepare(dir, ahead);
        File.WriteAllText(source+".patch", "");
        Check(Pick(dir,source) == source, "Late patch arrival");
        File.Delete(source+".patch");
        CacheRoutes.Prepare(dir,ahead);
        Check(CacheRoutes.Open<string>(dir,source,false,true,p => {
            if (p == bundle)
            {
                foreach (var held in new[] {source,bundle,index})
                {
                    bool denied = false;
                    try { using (File.Open(held,FileMode.Open,FileAccess.Write,FileShare.ReadWrite)) { } }
                    catch (IOException) { denied = true; }
                    Check(denied, "Lock lost before handoff");
                }
            }
            return p;
        },p => p != null) == bundle, "Async handoff");
        CacheRoutes.Prepare(dir,ahead);
        CacheRoutes.ClearAhead(true);
        Check(System.Threading.SpinWait.SpinUntil(() => {
            try { using (File.Open(bundle,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) { } return true; }
            catch (IOException) { return false; }
        }, 5000), "Reader survived cancellation");
        Check(CacheRoutes.Summary().Contains("prepared="), "Missing prefetch diagnostics");
        int retries = 0;
        Func<string,string> retry = p => { retries++; return p; };
        var first = CacheRoutes.Open<object>(dir,source,false,true,p => new object(),r => r != null);
        var second = CacheRoutes.Open<object>(dir,map,true,true,p => new object(),r => r != null);
        Check(CacheRoutes.Complete<string>(second,() => null,r => r != null,retry) == map, "Failed map request");
        Check(CacheRoutes.Complete<string>(first,() => { throw new IOException(); },r => r != null,retry) == source, "Failed content request");
        Check(CacheRoutes.Complete<string>(first,() => "untouched",r => true,retry) == "untouched" && retries == 2, "Duplicate retry");
        var broken = CacheRoutes.Open<object>(dir,source,false,true,p => new object(),r => r != null);
        Check(CacheRoutes.Complete<string>(broken, () => null, r => r != null, p => {
            throw new IOException("Retry failed after async completion");
        }) == null, "RFC must hand null back to worker failure path");
        Check(CacheRoutes.Complete<string>(broken, () => "untracked", r => r != null, retry) == "untracked",
            "Failed retry was not retired");
        bool mapFailed=false, originalFailed=false;
        var failedMap = CacheRoutes.Open<object>(dir,map,true,true,p => new object(),r => r != null);
        try { CacheRoutes.Complete<string>(failedMap, () => null, r => r != null,
            p => { throw new IOException("Map retry failed"); }); }
        catch (IOException) { mapFailed=true; }
        try { CacheRoutes.Complete<string>(new object(), () => {throw new IOException("Original failed");},
            r => r != null, retry); }
        catch (IOException) { originalFailed=true; }
        Check(mapFailed && originalFailed, "Map or untouched request error was hidden");
        var cachedRequest = CacheRoutes.Open<object>(dir, source, false, true, p => new object(), r => r != null);
        object originalRequest;
        string payload;
        int asyncRetries = 0;
        Func<string, object> asyncOpen = p => { Check(p == source, "Async retry must open the original"); ++asyncRetries; return new object(); };
        Check(!CacheRoutes.CompleteAsync(cachedRequest, () => (string)null, r => r != null, asyncOpen,
            out payload, out originalRequest) && payload == null && originalRequest != null && asyncRetries == 1,
            "The failed cached RFC did not return an asynchronous request");
        object nestedRetry;
        Check(CacheRoutes.CompleteAsync(originalRequest, () => (string)null, r => r != null, asyncOpen,
            out payload, out nestedRetry) && payload == null && nestedRetry == null && asyncRetries == 1,
            "The failed original request must not retry recursively");
        var asyncRead = typeof(CacheRoutes).GetMethod("TryReadResultAsync", BindingFlags.Static | BindingFlags.NonPublic);
        var asyncBody = PatchProcessor.GetOriginalInstructions(asyncRead);
        Check(asyncBody.Any(op => Equals(op.operand, typeof(AssetBundle).GetMethod("LoadFromFileAsync", new[] { typeof(string) }))) &&
            !asyncBody.Any(op => Equals(op.operand, typeof(AssetBundle).GetMethod("LoadFromFile", new[] { typeof(string) }))),
            "Async RFC fallback must pass the asynchronous Unity opener");
        int calls = 0;
        Check(CacheRoutes.Open<string>(dir,source,false,false,p => {
            calls++; if (p == bundle) throw new IOException(); return p;
        },p => p != null) == source && calls == 2, "Open exception");
        var error = new IOException("original failure");
        try { CacheRoutes.Open<string>(dir,source,false,false,p => { if (p == bundle) return null; throw error; },p => p != null); }
        catch (IOException ex) { if (ReferenceEquals(error,ex)) return; throw; }
        throw new InvalidOperationException("Original exception swallowed");
    }

    static FieldInfo Route(string name)
    {
        return typeof(CacheRoutes).GetField(name, BindingFlags.Static | BindingFlags.NonPublic);
    }

    static int Reused { get { return (int)Route("reused").GetValue(null); } }
    static int Fast { get { return (int)Route("fast").GetValue(null); } }
    static int Full { get { return (int)Route("full").GetValue(null); } }

    static string Receipt(string key, byte[] input, byte[] output, string bundle)
    {
        // Fixture payloads are 24 and 32 bytes. The rest includes UnityFS
        // headers, both block tables and all padding through the first block.
        string body = Hash(input) + " " + Hash(output) + " " + output.Length.ToString("x") + " " +
            File.GetLastWriteTimeUtc(bundle).Ticks.ToString("x") + " " +
            Hash(input.Take(input.Length - 24).ToArray()) + " " + Hash(output.Take(output.Length - 32).ToArray());
        return body + " " + Hash(Encoding.ASCII.GetBytes(key + " " + body));
    }

    static void TestFast(string dir)
    {
        string v1 = Directory.CreateDirectory(Path.Combine(dir, "v1")).FullName;
        string v2 = Directory.CreateDirectory(Path.Combine(dir, "v2")).FullName;
        string local = Directory.CreateDirectory(Path.Combine(dir, "receipts")).FullName;
        Route("indexRoot").SetValue(null, local);
        string source = Path.Combine(dir, "audio.rfc");
        string map = Path.ChangeExtension(source, ".rfl");
        var input = Fixture(8, false);
        var output = Fixture(8, true);
        File.WriteAllBytes(source, input);
        File.Copy(source, map);
        string key = input.Length.ToString("x") + "-" + File.GetLastWriteTimeUtc(source).Ticks.ToString("x") +
            "-" + Hash(input).Substring(0, 32);
        string receipt = Path.Combine(local, "v1", key + ".source");
        string stem = Path.Combine(v1, Hash(input)), bundle = stem + ".bundle";
        File.WriteAllBytes(bundle, output);
        File.WriteAllText(stem + ".sha256", Hash(output), Encoding.ASCII);
        int full = Full, fast = Fast;
        try
        {
            Check(Pick(v1, source) == bundle && Full == ++full, "Legacy full verification");
            Check(File.ReadAllText(receipt) == Receipt(key, input, output, bundle), "Legacy migration record");
            CacheRoutes.Shutdown();
            Check(Pick(v1, source) == bundle && Fast == ++fast, "Legacy cross-start hit");
            CacheRoutes.Shutdown();
            File.WriteAllText(receipt, new string('0', 342));
            Check(Pick(v1, source) == bundle && Full == ++full, "Malformed local receipt trusted");
            CacheRoutes.Shutdown();
            var changed = (byte[])output.Clone();
            var stamp = File.GetLastWriteTimeUtc(bundle);
            changed[changed.Length - 33] ^= 1; // Alignment after the block table.
            File.WriteAllBytes(bundle, changed);
            File.SetLastWriteTimeUtc(bundle, stamp);
            Check(Pick(v1, source) == source, "Cache header changed without a stamp change");
            File.WriteAllBytes(bundle, output);
            File.SetLastWriteTimeUtc(bundle, stamp);
            Check(Pick(v1, source) == bundle && Fast == ++fast, "Recovered fast path");
            changed = (byte[])output.Clone();
            changed[changed.Length - 1] ^= 1;
            File.WriteAllBytes(bundle, changed);
            File.SetLastWriteTimeUtc(bundle, stamp);
            CacheRoutes.StrictFullHash = true;
            Check(Pick(v1, source) == source, "Strict verification accepted a modified payload");
            File.WriteAllBytes(bundle, output);
            File.SetLastWriteTimeUtc(bundle, stamp);
            Check(Pick(v1, source) == bundle && Full == ++full, "Strict full verification");
            CacheRoutes.StrictFullHash = false;
            CacheRoutes.Shutdown();

            string tier = Path.Combine(v2, Hash(input)), audio = tier + ".bundle";
            File.WriteAllBytes(audio, changed);
            File.WriteAllText(tier + ".sha256", Hash(changed), Encoding.ASCII);
            string record = Path.Combine(v2, key + ".source");
            File.WriteAllText(record, Receipt(key, input, changed, audio), Encoding.ASCII);
            Check(Pick(v1, source) == audio && Fast == ++fast, "First-use v2 fast hit");
            Check(Pick(v1, map) == bundle, "Audio cache applied to map");
            fast = Fast;
            File.SetLastWriteTimeUtc(audio, File.GetLastWriteTimeUtc(audio).AddMinutes(1));
            Check(Pick(v1, source) == audio && Full == ++full, "Bundle stamp change skipped full verification");
            CacheRoutes.Shutdown();
            Check(Pick(v1, source) == audio && Fast == ++fast, "Stale builder index hid newer local verification");
            CacheRoutes.Shutdown();
            File.WriteAllBytes(audio, output);
            Check(Pick(v1, source) == source, "Damaged tiered payload");
            File.Delete(tier + ".sha256");
            File.Delete(record);
            Check(Pick(v1, source) == bundle, "Missing v2 did not fall back to v1");
        }
        finally
        {
            CacheRoutes.StrictFullHash = false;
            CacheRoutes.Shutdown();
            Route("indexRoot").SetValue(null, null);
            foreach (var folder in new[] { v1, v2, Path.Combine(local, "v1"), Path.Combine(local, "v2"), local })
            {
                if (!Directory.Exists(folder)) continue;
                foreach (var file in Directory.GetFiles(folder)) File.Delete(file);
                Directory.Delete(folder);
            }
        }
    }

    static void TestSession(string dir, string source, string bundle, string index)
    {
        int hits = Reused;
        foreach (string file in new[] { source, bundle, index })
        {
            Check(Pick(dir, source) == bundle && Reused == ++hits, "No verified session hit");
            File.SetLastWriteTimeUtc(file, File.GetLastWriteTimeUtc(file).AddMinutes(1));
            Check(Pick(dir, source) == bundle && Reused == hits, "Stamp change ignored");
        }
        Route("directory").SetValue(null, dir);
        CacheRoutes.SkipPrefetch = f => true;
        try
        {
            CacheRoutes.Prepare(new Queue<FileInfo>(new[] { new FileInfo(source) }));
            var queue = (System.Collections.IDictionary)Route("ahead").GetValue(null);
            Check(queue.Count == 0, "Cold entry prefetched during registration");
            CacheRoutes.PrepareContent(source);
            for (int i = 1; i < 5; ++i) CacheRoutes.PrepareContent(source + i + ".rfc");
            Check(queue.Count == 4 && !CacheRoutes.ContentReady(source + "4.rfc"), "Prefetch limit");
            Check(System.Threading.SpinWait.SpinUntil(() => CacheRoutes.ContentReady(source), 5000), "Stalled verification");
            Check(Pick(dir, source) == bundle && Reused == ++hits, "Explicit hydration missed verified pair");
            Check(System.Threading.SpinWait.SpinUntil(() => CacheRoutes.ContentReady(source + "4.rfc"), 5000),
                "Slot not reusable");
            // A changed catalog key can abort PLAY before OpenContentAsync consumes
            // a verified RFC. The input, index and bundle must all become writable.
            CacheRoutes.ClearAhead(true);
            CacheRoutes.PrepareContent(source);
            Check(System.Threading.SpinWait.SpinUntil(() => CacheRoutes.ContentReady(source), 5000), "Unconsumed RFC not ready");
            foreach (string file in new[] { source, bundle, index })
            {
                try { using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { } }
                catch (IOException) { continue; }
                throw new InvalidOperationException("Missing prefetch lock before cancellation");
            }
            CacheRoutes.ClearAhead(true);
            Check(queue.Count == 0, "Cancelled hydration kept the prefetch queue");
            foreach (string file in new[] { source, bundle, index })
                using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        }
        finally { CacheRoutes.SkipPrefetch = null; CacheRoutes.Shutdown(); }
        Check(CacheRoutes.ContentReady(source), "Disabled cache blocked hydration");
        Check(Pick(dir, source) == bundle && Reused == hits, "Reused verification across sessions");
    }

    static bool allowLevel, enteredLevel;
    static bool AllowLevel() { return allowLevel; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void StartLevel(MapEntryData entry, GameModeParameters parameters) { enteredLevel = true; }

    static void TestRollback()
    {
        // Simulate a partial install on a managed stand-in. Other owners must
        // survive even when their patch is on the same method.
        var target = AccessTools.DeclaredMethod(typeof(CacheRoutesChecks), "StartLevel");
        var owner = new Harmony("org.ravenfield.memory.cacheroutes");
        var other = new Harmony("org.ravenfield.memory.tests.other");
        try
        {
            Route("patches").SetValue(null, owner);
            other.Patch(target, prefix: new HarmonyMethod(typeof(CacheRoutesChecks), "AllowLevel"));
            owner.Patch(target, prefix: new HarmonyMethod(typeof(CacheRoutes), "BeginMap"));
            Check(Harmony.GetPatchInfo(target).Owners.Contains(owner.Id), "Missing test patch");
            CacheRoutes.Shutdown();
            var owners = Harmony.GetPatchInfo(target).Owners;
            Check(!owners.Contains(owner.Id) && owners.Contains(other.Id) && Route("patches").GetValue(null) == null,
                "Incomplete rollback or foreign patch removed");
        }
        finally { owner.UnpatchSelf(); other.UnpatchSelf(); }
    }

    static void TestLevelGate(string path)
    {
        var target = AccessTools.DeclaredMethod(typeof(CacheRoutesChecks), "StartLevel");
        var harmony = new Harmony("org.ravenfield.memory.tests.level");
        try
        {
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(CacheRoutes), "BeginMap"));
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(CacheRoutesChecks), "AllowLevel") { priority = Priority.First });
            PrepareMap(path);
            allowLevel = enteredLevel = false;
            StartLevel(null, null);
            Check(!enteredLevel && Route("mapJob").GetValue(null) != null, "Skipped level changed map job");
            allowLevel = true;
            StartLevel(null, null);
            Check(enteredLevel && Route("mapJob").GetValue(null) == null, "Admitted level did not run BeginMap");
        }
        finally { harmony.UnpatchSelf(); }
    }

    static void PrepareMap(string path)
    {
        CacheRoutes.PrepareMap(path);
        Task job = (Task)Route("mapJob").GetValue(null);
        Check(job != null && job.Wait(5000), "Map verification did not complete");
    }

    static void TestMapAhead(string dir, string path, string bundle, string index, byte[] bytes)
    {
        var start = AccessTools.DeclaredMethod(typeof(GameManager), "StartLevel",
            new[] { typeof(MapEntryData), typeof(GameModeParameters) });
        Check(start != null && start.IsStatic && start.ReturnType == typeof(void), "StartLevel signature");
        var iterator = MapLoader().DeclaringType;
        Check(CacheRoutes.BindMap(iterator), "Map fields");
        Route("directory").SetValue(null, dir);
        CacheRoutes.PrepareMap(path);
        Check(Route("mapJob").GetValue(null) == null, "Disabled map prefetch");
        Route("mapAhead").SetValue(null, true);
        try
        {
            TestLevelGate(path);
            foreach (string skip in new[] {null, "", "relative.rfl", path + ".rfs", path + ".rfc"})
                CacheRoutes.PrepareMap(skip);
            Check(Route("mapJob").GetValue(null) == null, "Unrelated prefetch");
            Check(Pick(dir,path) == path, "Unexpected synchronous verification");
            PrepareMap(path);
            var request = CacheRoutes.Open<object>(dir,path,true,true,p => {
                Check(p == bundle, "Prefetch route");
                foreach (string held in new[] { path, bundle, index })
                {
                    bool locked = false;
                    try { using (File.Open(held,FileMode.Open,FileAccess.Write,FileShare.ReadWrite)) { } }
                    catch (IOException) { locked = true; }
                    Check(locked, "Map lock lost");
                }
                return new object();
            }, r => r != null);
            Check(CacheRoutes.Complete<string>(request, () => null, r => r != null, p => p) == path, "Map retry");
            PrepareMap(path);
            File.WriteAllText(path+".patch", "");
            Check(Pick(dir,path) == path, "Late map patch");
            File.Delete(path+".patch");
            bytes[bytes.Length - 1]++;
            File.WriteAllBytes(bundle, bytes);
            PrepareMap(path);
            Check(Pick(dir,path) == path, "Corrupt map cache");
            bytes[bytes.Length - 1]--;
            File.WriteAllBytes(bundle, bytes);
            PrepareMap(path);
            CacheRoutes.ClearAhead(true);
            using (File.Open(bundle, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }

            // An explicitly unfinished job exercises the real generated
            // iterator's initial state and Current without invoking Unity.
            Type resultType = Route("mapJob").FieldType.GetGenericArguments()[0];
            Type sourceType = typeof(TaskCompletionSource<>).MakeGenericType(resultType);
            object source = Activator.CreateInstance(sourceType);
            Task pending = (Task)sourceType.GetProperty("Task").GetValue(source, null);
            Route("mapJob").SetValue(null, pending);
            Route("mapPath").SetValue(null, path);
            Route("mapExpire").SetValue(null, long.MaxValue);
            object screen = FormatterServices.GetUninitializedObject(typeof(LoadingScreen));
            var entry = (MapEntryData)FormatterServices.GetUninitializedObject(typeof(MapEntryData));
            entry.sceneName = path;
            AccessTools.DeclaredField(typeof(LoadingScreen), "entry").SetValue(screen, entry);
            var coroutine = (System.Collections.IEnumerator)AccessTools.DeclaredMethod(typeof(LoadingScreen),
                "LoadAssetBundleLevelCoroutine").Invoke(screen, null);
            bool result = false;
            for (int i = 0; i < 3; i++)
                Check(!CacheRoutes.WaitForMap(coroutine, ref result) && result && coroutine.Current == null &&
                    (int)AccessTools.DeclaredField(iterator, "<>1__state").GetValue(coroutine) == 0, "Frame yield");
            entry.sceneName = path + ".other";
            Check(CacheRoutes.WaitForMap(coroutine, ref result), "Different map paused");
            entry.sceneName = path;
            AccessTools.DeclaredField(iterator, "<>1__state").SetValue(coroutine, 1);
            Check(CacheRoutes.WaitForMap(coroutine, ref result), "Resumed iterator paused");
            AccessTools.DeclaredField(iterator, "<>1__state").SetValue(coroutine, 0);
            Route("mapExpire").SetValue(null, 0L);
            Check(CacheRoutes.WaitForMap(coroutine, ref result) && Pick(dir,path) == path, "Timeout fallback");
            CacheRoutes.PrepareMap(path);
            Check(Route("mapJob").GetValue(null) == null, "Unbounded concurrent map readers");
            sourceType.GetMethod("SetCanceled").Invoke(source, null);
            PrepareMap(path);
            Check(CacheRoutes.WaitForMap(coroutine, ref result) && Pick(dir,path) == bundle, "Completed job");
        }
        finally { CacheRoutes.Shutdown(); }
    }
}
