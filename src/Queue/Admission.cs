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
        static long limit;
        internal static bool Active { get { return limit > 0; } }
        static LoadPressure pressure;
        static WeakReference blocked;
        static long retryAt;

        internal static LoadPressure Waiting
        {
            get { return pressure != null && pressure.Waiting && BlockedQueue != null ? pressure : null; }
        }
        internal static Queue<FileInfo> BlockedQueue
        {
            get { return blocked == null ? null : blocked.Target as Queue<FileInfo>; }
        }
        static ConditionalWeakTable<Queue<FileInfo>, Run> runs;

        internal static void Install(ManualLogSource log, int budgetMiB, LoadPressure policy = null)
        {
            if (budgetMiB <= 0 || harmony != null) return;
            logger = log;
            pressure = policy;
            try
            {
                Type state = typeof(ModManager).GetNestedType("<LoadAllModContent>d__83", BindingFlags.NonPublic);
                if (state == null) throw new MissingMemberException();
                target = AccessTools.DeclaredMethod(state, "MoveNext", Type.EmptyTypes);
                if (target == null || target.ReturnType != typeof(bool)) throw new MissingMethodException();
                var info = Harmony.GetPatchInfo(target);
                if (info != null && info.Transpilers.Count != 0) throw new InvalidOperationException();
                transpiler = AccessTools.DeclaredMethod(typeof(Admission), "Patch");
                runs = new ConditionalWeakTable<Queue<FileInfo>, Run>();
                harmony = new Harmony(Owner);
                harmony.Patch(target, transpiler: new HarmonyMethod(transpiler));
                limit = (long)budgetMiB << 20;
                log.LogInfo("Queue enabled budgetMiB=" + budgetMiB + " dynamic=" + (pressure != null));
            }
            catch (Exception e)
            {
                Warn("Queue unavailable", e);
                Shutdown();
            }
        }

        internal static void Shutdown()
        {
            Prepare = null;
            limit = retryAt = 0;
            blocked = null;
            pressure = null;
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
            MethodInfo ready = AccessTools.DeclaredMethod(typeof(LoadModWorker), "IsReadyToAcceptNewItem");
            MethodInfo take = AccessTools.DeclaredMethod(typeof(Queue<FileInfo>), "Dequeue");
            int i = code.FindIndex(ins => ins.Calls(ready));
            if (i < 5 || i+4 >= code.Count || code.FindLastIndex(ins => ins.Calls(ready)) != i ||
                code[i-5].opcode != OpCodes.Ldarg_0 || code[i-4].opcode != OpCodes.Ldfld ||
                code[i-3].opcode != OpCodes.Ldfld || ((FieldInfo)code[i-3].operand).FieldType != typeof(LoadModWorker[]) ||
                (code[i-2].opcode != OpCodes.Ldloc_S && code[i-2].opcode != OpCodes.Ldloc) ||
                code[i-1].opcode != OpCodes.Ldelem_Ref ||
                (code[i+1].opcode != OpCodes.Brfalse_S && code[i+1].opcode != OpCodes.Brfalse) ||
                code[i+2].opcode != OpCodes.Ldarg_0 || code[i+3].opcode != OpCodes.Ldfld ||
                ((FieldInfo)code[i+3].operand).FieldType != typeof(Queue<FileInfo>) || !code[i+4].Calls(take))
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
            if (!ready || limit == 0) return ready;
            try
            {
                if (files.Count == 0) return ready;
                Run run;
                if (!runs.TryGetValue(files, out run))
                {
                    run = new Run(workers.Length, limit, null);
                    runs.Add(files, run);
                }
                if (pressure != null && ReferenceEquals(files, BlockedQueue) &&
                    System.Diagnostics.Stopwatch.GetTimestamp() < retryAt) return false;
                if (!run.Admit(files.Peek(), workers, slot, pressure))
                {
                    if (pressure != null && pressure.Waiting)
                    {
                        if (!ReferenceEquals(files, BlockedQueue))
                        {
                            blocked = new WeakReference(files);
                            if (logger != null) logger.LogWarning("Loading paused for memory. No packages skipped. Pending=" +
                                files.Count + " commitMiB=" + pressure.CommitMiB + " physicalMiB=" + pressure.AvailableMiB);
                        }
                        retryAt = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency / 4;
                    }
                    return false;
                }
                if (blocked != null)
                {
                    blocked = null;
                    if (logger != null) logger.LogInfo("Memory queue resumed. Pending=" + files.Count);
                }
                if (Prepare != null) Prepare(files);
                if (files.Count == 1)
                {
                    runs.Remove(files);
                    if (logger != null) logger.LogInfo(run.Report() + (pressure == null ? "" :
                        " drained=" + pressure.Drains + " collections=" + pressure.Collections + " pauses=" + pressure.Pauses));
                }
                return true;
            }
            catch (Exception e)
            {
                limit = 0;
                blocked = null;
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
            bool patched;
            int admitted, unknown, large, parallel;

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
                    var action = policy.Check(known, headroom, physical, pendingBytes, busy);
                    if (action == LoadPressure.Decision.Collect) GC.Collect(0);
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
