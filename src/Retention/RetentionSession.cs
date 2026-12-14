using System;
using System.Diagnostics;
using BepInEx.Logging;
using UnityEngine.Profiling;

namespace RavenfieldMemory
{
    // Only the verified player can create a session. No Unity objects are retained here.
    internal sealed class RetentionSession
    {
        readonly ManualLogSource log;
        readonly SceneCohorts cohorts;
        readonly PathBuffers buffers;
        internal PathBuffers Buffers { get { return buffers; } }
        readonly bool audit, paths, events, trimBuffers, collect;
        bool playing, sampled, pending, left;
        int sceneHandle;
        float at;
        int round;

        internal RetentionSession(ManualLogSource log, bool audit, bool paths, bool events, bool trimBuffers, bool collect)
        {
            this.log = log;
            this.audit = audit;
            this.paths = paths;
            this.events = events;
            this.trimBuffers = trimBuffers;
            this.collect = collect;
            if (audit) cohorts = new SceneCohorts();
            if (audit || trimBuffers) buffers = new PathBuffers();
        }

        internal void Tick(string phase, float now, float elapsed)
        {
            if (phase != "menu") pending = false;
            if (phase == "match")
            {
                int handle = UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle;
                if (!playing || left || handle != sceneHandle)
                {
                    sceneHandle = handle;
                    playing = true;
                    sampled = left = false;
                    round++;
                }
                if (sampled || elapsed < 9f) return;
                sampled = true;
                Record("playing", true, false);
                return;
            }
            if (phase == "menu" || phase == "loading") left = true;
            if (phase != "menu" || elapsed < 5f || !SingleMenu()) return;
            if (playing)
            {
                playing = false;
                Record("return", false, true);
                at = now;
                pending = collect || audit;
            }
            else if (pending && now - at >= 2f)
            {
                pending = false;
                if (collect)
                {
                    long start = Profiler.GetMonoUsedSizeLong();
                    var clock = Stopwatch.StartNew();
                    GC.Collect();
                    clock.Stop();
                    log.LogInfo("RetentionGC round=" + round + " before=" + start +
                        " after=" + Profiler.GetMonoUsedSizeLong() + " us=" + Micros(clock));
                }
                if (audit) Record("settled", false, false);
            }
        }

        static bool SingleMenu()
        {
            return UnityEngine.SceneManagement.SceneManager.sceneCount == 1 && GameManager.instance &&
                   !GameManager.instance.ingame && GameManager.IsInMainMenu();
        }

        static long Micros(Stopwatch clock)
        {
            return clock.ElapsedTicks * 1000000L / Stopwatch.Frequency;
        }

        void Record(string point, bool track, bool edit)
        {
            var clock = Stopwatch.StartNew();
            string header = "Retention round=" + round + " point=" + point + " ";
            if (buffers != null && sampled)
                log.LogInfo(header + buffers.Capture(track, edit && trimBuffers));
            if (!track && (audit || (edit && paths)))
                log.LogInfo(header + PathPools.Capture(edit && paths));
            if (audit || (edit && events))
                log.LogInfo(header + EventRoots.Capture(edit && events));
            if (audit)
                log.LogInfo(header + (track ? cohorts.Track(round) : cohorts.Snapshot()));
            log.LogInfo(header + "mono=" + Profiler.GetMonoUsedSizeLong() + " gc=" + GC.CollectionCount(0) +
                " probeUs=" + Micros(clock));
        }
    }
}
