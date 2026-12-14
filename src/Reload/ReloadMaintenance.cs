using System;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Profiling;

namespace RavenfieldMemory
{
    // This helper never owns a prefab or a scene object. Collection is optional,
    // runs after a verified same-set replacement, and does not require CSV.
    internal sealed class ReloadMaintenance
    {
        readonly ManualLogSource log;
        readonly bool collect;
        readonly CollectionGate gate = new CollectionGate();
        readonly FieldInfo disk = AccessTools.Field(typeof(ModManager), "workerIsReadingDisk");
        readonly FieldInfo bundle = AccessTools.Field(typeof(ModManager), "workerIsLoadingBundle");
        Survivors trace;
        AsyncOperation operation;
        int seen, pendingFrame, running;
        float inspectAt, since;
        string phase;
        bool stable;
        long previous, largestGap, start;
        long beforeUnity;
        ulong beforeRam;

        internal ReloadMaintenance(ManualLogSource log, bool track, bool collect)
        {
            this.log = log;
            this.collect = collect;
            if (track)
            {
                trace = new Survivors();
                ReloadAudit.BeforeLoad = BeforeLoad;
            }
        }

        void BeforeLoad(int generation)
        {
            if (operation == null) Scan("before", generation-1);
        }

        void Scan(string label, int generation)
        {
            if (trace == null) return;
            try { log.LogInfo(trace.Capture(label, generation)); }
            catch (Exception ex)
            {
                trace = null;
                ReloadAudit.BeforeLoad = null;
                log.LogWarning("Survivor diagnostics stopped: " + ex.GetType().Name);
            }
        }

        internal bool Idle()
        {
            var manager = ModManager.instance;
            bool noGameplay;
            return manager && manager.contentHasFinishedLoading && GameManager.instance &&
                GameManager.IsInMainMenu() && !GameManager.IsIngame(out noGameplay) &&
                !GameManager.IsPlayingCampaign() && !GameManager.IsTestingContentMod() &&
                !LoadContentDialog.hasError && disk != null && bundle != null &&
                disk.FieldType == typeof(bool) && bundle.FieldType == typeof(bool) &&
                !(bool)disk.GetValue(manager) && !(bool)bundle.GetValue(manager);
        }

        static ulong PrivateWorking()
        {
            MemoryCounters.Sample sample;
            return MemoryCounters.TryRead(out sample) ? sample.PrivateWorking : 0;
        }

        static string Milliseconds(long ticks)
        {
            return (ticks * 1000.0 / Stopwatch.Frequency).ToString("F1", CultureInfo.InvariantCulture);
        }

        void StartCollection()
        {
            beforeRam = PrivateWorking();
            beforeUnity = Profiler.GetTotalAllocatedMemoryLong();
            running = seen;
            largestGap = 0;
            start = previous = Stopwatch.GetTimestamp();
            operation = Resources.UnloadUnusedAssets();
            if (operation == null) throw new InvalidOperationException("No operation");
            log.LogInfo("collection=started generation=" + running);
        }

        string RamDelta()
        {
            ulong ram = PrivateWorking();
            return ram == 0 || beforeRam == 0 ? "na" : ((long)ram-(long)beforeRam).ToString();
        }

        void Measure()
        {
            long now = Stopwatch.GetTimestamp();
            largestGap = Math.Max(largestGap, now-previous);
            previous = now;
            if (!operation.isDone) return;
            operation = null;
            log.LogInfo("collection=completed generation=" + running + " elapsedMs=" + Milliseconds(now-start) +
                " maxUpdateGapMs=" + Milliseconds(largestGap) +
                " privateDelta=" + RamDelta() +
                " unityDelta=" + (Profiler.GetTotalAllocatedMemoryLong()-beforeUnity));
            if (running == ReloadAudit.Generation && ReloadAudit.FinishedThisLoad)
                Scan("collected", running);
        }

        internal void Tick()
        {
            if (operation != null) Measure();
            if (!ReloadAudit.FinishedThisLoad) return;
            int generation = ReloadAudit.Generation;
            if (generation != seen)
            {
                seen = generation;
                phase = null;
                inspectAt = 0;
                // Allow original callbacks to unwind. If anything was busy,
                // forgo this generation instead of queuing a delayed unload.
                pendingFrame = collect && operation == null && ReloadAudit.RetiredThisLoad && Idle()
                    ? Time.frameCount + 2 : 0;
                if (operation == null) Scan("loaded", seen);
            }
            if (pendingFrame != 0 && Time.frameCount >= pendingFrame)
            {
                pendingFrame = 0;
                if (gate.TryStart(seen, ReloadAudit.RetiredThisLoad, Idle(), operation != null))
                    StartCollection();
            }
            if (trace == null || operation != null) return;
            float now = Time.realtimeSinceStartup;
            if (now < inspectAt) return;
            inspectAt = now + 0.2f;
            string name = Plugin.GamePhase();
            if (phase != name) { phase = name; since = now; stable = false; }
            if (!stable && now-since >= 5 && (name == "menu" || name == "match"))
            {
                stable = true;
                Scan(name, seen);
            }
        }
    }
}
