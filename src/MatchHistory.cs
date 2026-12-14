using System;
using System.Diagnostics;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Profiling;

namespace RavenfieldMemory
{
    // No patch and no scene reference. Keep timing independent of the optional
    // resource census so it can run on real player machines without scans.
    internal sealed class MatchHistory
    {
        readonly ManualLogSource log;
        readonly FrameWindow frames = new FrameWindow();
        readonly FieldInfo completed = AccessTools.Field(typeof(VictoryUi), "gameEnded");
        readonly FieldInfo callback = AccessTools.Field(typeof(ActorManager), "onVehicleDestroyed");
        int round;
        string phase;
        bool inMatch, ready, ended;
        float since, checkEnd;
        long previous;

        internal MatchHistory(ManualLogSource log) { this.log = log; }

        string Listeners()
        {
            var manager = ActorManager.instance;
            if (!manager || callback == null) return "";
            int copies = 0;
            var handlers = callback.GetValue(manager) as Delegate;
            if (handlers != null)
                foreach (var entry in handlers.GetInvocationList())
                    if (ReferenceEquals(entry.Target, GameManager.gameResultsTracker) &&
                        entry.Method.Name == "OnVehicleDestroyed") copies++;
            return " trackerHooks=" + copies;
        }

        void Record(string stage, bool timed)
        {
            MemoryCounters.Sample s;
            string memory = MemoryCounters.TryRead(out s) ?
                " privateWorking=" + (s.PrivateWorking == 0 ? "na" : s.PrivateWorking.ToString()) +
                " commit=" + s.Commit + " available=" + s.Available : "";
            log.LogInfo("round=" + round + " point=" + stage + memory +
                " unity=" + Profiler.GetTotalAllocatedMemoryLong() + " mono=" + Profiler.GetMonoUsedSizeLong() +
                (stage == "playing" ? Listeners() : "") + (timed ? frames.ToString() : ""));
        }

        void End()
        {
            ended = true;
            previous = 0;
            if (inMatch) Record("end", true);
        }

        internal void Tick()
        {
            float now = Time.realtimeSinceStartup;
            string current = Plugin.GamePhase();
            if (current != phase)
            {
                if (inMatch && !ended) End();
                phase = current;
                ready = false;
                since = now;
                previous = 0;
                inMatch = current == "match";
                if (inMatch)
                {
                    round++;
                    frames.Reset();
                    ended = false;
                    checkEnd = 0;
                }
            }
            if (!ready && now-since >= 5)
            {
                ready = true;
                if (inMatch) Record("playing", false);
                else if (phase == "menu") Record("menu", false);
            }
            if (!inMatch || !ready || ended) return;
            if (now >= checkEnd)
            {
                checkEnd = now + 0.25f;
                if (GameManager.gameOver || (completed != null && VictoryUi.instance &&
                    (bool)completed.GetValue(VictoryUi.instance))) { End(); return; }
            }
            if (Time.timeScale <= 0 || !Application.isFocused && !Application.isBatchMode)
            {
                previous = 0;
                return;
            }
            long tick = Stopwatch.GetTimestamp();
            if (previous != 0) frames.Add((tick-previous) * 1000.0 / Stopwatch.Frequency);
            previous = tick;
        }
    }
}
