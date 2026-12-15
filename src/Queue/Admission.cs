using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using BepInEx.Logging;
using HarmonyLib;

namespace RavenfieldMemory
{
    // A gate on the existing ready -> dequeue branch. A denied request follows
    // the game's normal not-ready path. No dequeue, polling loop or new worker.
    internal static class Admission
    {
        const string Owner = "org.ravenfield.memory.queue";
        static Harmony harmony;
        static MethodInfo target, transpiler;
        static ManualLogSource logger;
        internal static Action<Queue<FileInfo>> Prepare;
        internal static Func<Queue<FileInfo>, bool> ProtectQueue;
        internal static Func<FileInfo, bool> ColdHit;
        static int budget;
        static bool cache;
        internal static bool Active { get { return budget > 0; } }
        static LoadPressure settings, paused;
        static WeakReference blocked;
        static long retryAt;

        internal static LoadPressure Waiting
        {
            get { return paused != null && paused.Waiting && BlockedQueue != null ? paused : null; }
        }
        internal static Queue<FileInfo> BlockedQueue
        {
            get { return blocked == null ? null : blocked.Target as Queue<FileInfo>; }
        }
        static ConditionalWeakTable<Queue<FileInfo>, Run> runs;

        internal static MethodInfo Dispatcher()
        {
            var routine = AccessTools.DeclaredMethod(typeof(ModManager), "LoadAllModContent", new[] { typeof(int) });
            if (routine == null || routine.IsStatic || routine.ReturnType != typeof(System.Collections.IEnumerator))
                throw new MissingMethodException("LoadAllModContent iterator");
            var move = AccessTools.EnumeratorMoveNext(routine);
            if (move == null || move.IsStatic || move.DeclaringType.DeclaringType != typeof(ModManager) ||
                move.ReturnType != typeof(bool) || move.GetParameters().Length != 0)
                throw new MissingMethodException("LoadAllModContent.MoveNext");
            return move;
        }

        internal static void Install(ManualLogSource log, int budgetMiB, LoadPressure policy = null, bool cacheEnabled = false)
        {
            if (budgetMiB <= 0 || harmony != null) return;
            logger = log;
            settings = policy;
            cache = cacheEnabled;
            try
            {
                if (!StartupPolicy.PatchBuild(typeof(ModManager).Module.ModuleVersionId)) throw new NotSupportedException();
                target = Dispatcher();
                var info = Harmony.GetPatchInfo(target);
                if (info != null && info.Transpilers.Count != 0) throw new InvalidOperationException();
                transpiler = AccessTools.DeclaredMethod(typeof(Admission), "Patch");
                runs = new ConditionalWeakTable<Queue<FileInfo>, Run>();
                harmony = new Harmony(Owner);
                harmony.Patch(target, transpiler: new HarmonyMethod(transpiler));
                budget = budgetMiB;
                log.LogInfo("Queue enabled budgetMiB=" + budgetMiB + " dynamic=" + (policy != null));
            }
            catch (Exception e)
            {
                Warn("Queue unavailable", e);
                Shutdown();
                throw;
            }
        }

        internal static void Shutdown()
        {
            Prepare = null;
            ProtectQueue = null;
            ColdHit = null;
            budget = 0;
            cache = false;
            retryAt = 0;
            blocked = null;
            settings = paused = null;
            try
            {
                if (harmony != null && target != null && transpiler != null)
                    harmony.Unpatch(target, transpiler);
            }
            catch (Exception e) { Warn("Queue inactive, unpatch failed", e); }
            harmony = null;
            target = transpiler = null;
            runs = null;
            logger = null;
        }

        static void Warn(string text, Exception e)
        {
            try { if (logger != null) logger.LogWarning(text + " reason=" + e.GetType().Name); }
            catch (Exception) { }
        }

        internal static IEnumerable<CodeInstruction> Patch(IEnumerable<CodeInstruction> input)
        {
            var code = new List<CodeInstruction>(input);
            MethodInfo ready = AccessTools.DeclaredMethod(typeof(LoadModWorker), "IsReadyToAcceptNewItem", Type.EmptyTypes);
            MethodInfo take = AccessTools.DeclaredMethod(typeof(Queue<FileInfo>), "Dequeue", Type.EmptyTypes);
            if (ready == null || ready.IsStatic || ready.ReturnType != typeof(bool) || take == null)
                throw new InvalidOperationException("Missing dispatch methods");
            int i = code.FindIndex(ins => ins.Calls(ready));
            if (i < 5 || i+4 >= code.Count || code.FindLastIndex(ins => ins.Calls(ready)) != i ||
                code[i-5].opcode != OpCodes.Ldarg_0 || code[i-4].opcode != OpCodes.Ldfld ||
                code[i-3].opcode != OpCodes.Ldfld || ((FieldInfo)code[i-3].operand).FieldType != typeof(LoadModWorker[]) ||
                !code[i-2].IsLdloc() || code[i-2].opcode == OpCodes.Ldloca || code[i-2].opcode == OpCodes.Ldloca_S ||
                code[i-1].opcode != OpCodes.Ldelem_Ref || code[i].opcode != OpCodes.Callvirt ||
                (code[i+1].opcode != OpCodes.Brfalse_S && code[i+1].opcode != OpCodes.Brfalse) ||
                code[i+2].opcode != OpCodes.Ldarg_0 || code[i+3].opcode != OpCodes.Ldfld ||
                ((FieldInfo)code[i+3].operand).FieldType != typeof(Queue<FileInfo>) || !code[i+4].Calls(take) ||
                code[i+4].opcode != OpCodes.Callvirt || code[i+1].labels.Count != 0 || code[i+1].blocks.Count != 0)
                throw new InvalidOperationException("Unsupported dispatch loop");
            code.InsertRange(i+1, new[] {
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldfld, code[i+3].operand),
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldfld, code[i-4].operand),
                new CodeInstruction(OpCodes.Ldfld, code[i-3].operand),
                new CodeInstruction(code[i-2].opcode, code[i-2].operand),
                new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(Admission), "Permit"))
            });
            return code;
        }

        public static bool Permit(bool ready, Queue<FileInfo> files, LoadModWorker[] workers, int slot)
        {
            if (paused != null && paused.Quitting) return false;
            if (!ready || !Active) return ready;
            try
            {
                if (files.Count == 0) return ready;
                Run run;
                if (!runs.TryGetValue(files, out run))
                {
                    run = Run.Begin(files, workers.Length, budget, settings, cache);
                    runs.Add(files, run);
                }
                if (run.Native)
                {
                    if (files.Count == 1) runs.Remove(files);
                    return true;
                }
                var pressure = run.Policy;
                if (pressure != null && ReferenceEquals(files, BlockedQueue) &&
                    System.Diagnostics.Stopwatch.GetTimestamp() < retryAt) return false;
                if (!run.Admit(files.Peek(), workers, slot, pressure))
                {
                    if (pressure != null && pressure.Waiting)
                    {
                        if (!ReferenceEquals(files, BlockedQueue))
                        {
                            blocked = new WeakReference(files);
                            paused = pressure;
                            if (logger != null) logger.LogWarning("Loading paused for memory. No packages skipped. Pending=" +
                                files.Count + " commitMiB=" + pressure.CommitMiB + " physicalMiB=" + pressure.AvailableMiB);
                        }
                        retryAt = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency / 4;
                    }
                    return false;
                }
                if (ReferenceEquals(files, BlockedQueue))
                {
                    blocked = null;
                    paused = null;
                    if (logger != null) logger.LogInfo("Memory queue resumed. Pending=" + files.Count);
                }
                if (Prepare != null) Prepare(files);
                if (files.Count == 1)
                {
                    runs.Remove(files);
                    if (logger != null) logger.LogInfo(run.Report() + (pressure == null ? "" :
                        " drained=" + pressure.Drains + " pauses=" + pressure.Pauses));
                }
                return true;
            }
            catch (Exception e)
            {
                budget = 0;
                blocked = null;
                paused = null;
                Warn("Queue disabled", e);
                return ready;
            }
        }

        internal sealed class Run
        {
            readonly long[] reserved;
            readonly HashSet<string>[] names;
            HashSet<string> nextNames;
            int collisions;
            readonly long max;
            readonly Func<FileInfo,long> measure;
            FileInfo pending;
            long pendingBytes, waits, peak;
            bool patched, cold;
            int admitted, unknown, large, parallel;
            internal LoadPressure Policy { get; private set; }
            internal bool Native { get; private set; }

            // Decide exactly once, before the first dequeue. An automatic gate
            // on a warm library should not scan every UnityFS header again.
            internal static Run Begin(Queue<FileInfo> files, int workers, int budgetMiB, LoadPressure policy, bool cacheEnabled)
            {
                bool protect = policy != null && (ProtectQueue == null || ProtectQueue(files));
                if (protect && budgetMiB == int.MaxValue) budgetMiB = 256;
                return new Run(workers, (long)budgetMiB << 20, null) {
                    Policy = protect ? policy.ForQueue() : null,
                    Native = budgetMiB == int.MaxValue && !cacheEnabled && Prepare == null
                };
            }

            internal Run(int workers, long budget, Func<FileInfo,long> estimate)
            {
                reserved = new long[workers];
                names = new HashSet<string>[workers];
                max = budget;
                measure = estimate;
            }

            internal bool Admit(FileInfo next, LoadModWorker[] workers, int slot, LoadPressure policy = null)
            {
                // Cache only the blocked queue head, including failed reads.
                if (!Object.ReferenceEquals(next, pending))
                {
                    nextNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    pendingBytes = measure == null ? UnityFsSize.Measure(next, nextNames, out patched) : measure(next);
                    cold = policy != null && pendingBytes > 0 && !patched && ColdHit != null && ColdHit(next);
                    pending = next;
                }
                // A patched bundle keeps its exclusive queue slot. Pressure
                // still sees its real decoded length, not the unknown fallback.
                long cost = pendingBytes > 0 && !patched ? pendingBytes : max;
                long used = 0;
                int busy = 0;
                for (int i = 0; i < workers.Length; ++i)
                {
                    if (i == slot || workers[i].IsReadyToAcceptNewItem()) continue;
                    if (names[i] != null && names[i].Overlaps(nextNames))
                    {
                        ++collisions;
                        ++waits;
                        return false;
                    }
                    // Untracked active workers also demand exclusive access.
                    if (reserved[i] <= 0 || reserved[i] > max-used || cost > max-used-reserved[i] ||
                        (policy != null && (cost > LoadPressure.Exclusive || reserved[i] > LoadPressure.Exclusive)))
                    {
                        ++waits;
                        return false;
                    }
                    used += reserved[i];
                    ++busy;
                }
                if (policy != null)
                {
                    ulong headroom, physical;
                    bool known = MemoryCounters.TryHeadroom(out headroom, out physical);
                    var action = policy.Check(known, headroom, physical, pendingBytes, busy, cold);
                    if (action != LoadPressure.Decision.Proceed) { ++waits; return false; }
                }
                reserved[slot] = cost;
                names[slot] = nextNames;
                ++admitted;
                if (pendingBytes <= 0) ++unknown;
                if (cost > max) ++large;
                peak = Math.Max(peak, used+cost);
                parallel = Math.Max(parallel, busy+1);
                pending = null;
                pendingBytes = 0;
                return true;
            }

            internal string Report()
            {
                return "Queue dispatched=" + admitted + " waitChecks=" + waits +
                    " nameWaitChecks=" + collisions + " unknownSolo=" + unknown + " oversizedSolo=" + large + " maxConcurrent=" + parallel +
                    " peakEstimatedBytes=" + peak + " limitBytes=" + max;
            }
        }
    }
}
