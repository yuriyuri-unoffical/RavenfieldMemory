using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace RavenfieldMemory
{
    // No Unity objects or mod descriptors are kept alive by the audit between callbacks.
    internal static partial class ReloadAudit
    {
        const string Owner = "org.ravenfield.memory.reload";
        const int Kinds = 5;
        static Harmony patches;
        static ManualLogSource logger;
        static bool enabled, changedSelection;
        static int generation;
        static string summary = "reload=off";
        static Batch current, previous;
        static readonly List<WeakReference> oldRoots = new List<WeakReference>();
        internal static int Generation { get { return generation; } }
        internal static Action<int> BeforeLoad;
        internal static bool FinishedThisLoad { get; private set; }
        internal static bool RetiredThisLoad
        {
            get { return FinishedThisLoad && previous != null && previous.Removed > 0; }
        }

        sealed class Slot
        {
            internal WeakReference Table;
            internal readonly List<WeakReference> Before = new List<WeakReference>();
            internal readonly List<WeakReference> Added = new List<WeakReference>();
            internal readonly List<string> Files = new List<string>();
        }

        sealed class Source
        {
            internal WeakReference Mod, Content;
            internal bool Active, Enabled;
            internal readonly Slot[] Slots = new Slot[Kinds];
        }

        sealed class Job
        {
            internal Source Source;
            internal bool Started, Registered, Done;
            internal string Digest;
            internal long Length, WriteTime;
        }

        sealed class Batch
        {
            internal WeakReference Manager;
            internal bool Completing;
            internal readonly List<Source> Mods = new List<Source>();
            internal readonly Dictionary<string,Job> Jobs = new Dictionary<string,Job>(StringComparer.Ordinal);
            internal int Started, Registered, Done, Errors, Prefix, Removed = 0;
            internal readonly int[] Before = new int[Kinds], After = new int[Kinds];
            internal string Status = "ok";
            internal void Skip(string reason) { if (Status == "ok") Status = reason; }
        }

        // Each Harmony invocation owns its own token. A nested callback must
        // never finish a newer batch or gain access to its predecessor.
        sealed class Completion
        {
            internal Batch Load, Prior;
            internal string Blocked;
        }

        static IList[] Lists(ModInformation m)
        {
            return new IList[] { m.weaponContentMods, m.vehicleContentMods, m.skinContentMods,
                                 m.mutatorContentMods, m.campaignContentMods };
        }

        static void Hook(Type type, string method, string name, bool after)
        {
            var target = AccessTools.Method(type, method);
            if (target == null) throw new MissingMethodException();
            var patch = new HarmonyMethod(typeof(ReloadAudit), name);
            patches.Patch(target, after ? null : patch, after ? patch : null);
        }

        internal static void Install(ManualLogSource log, bool retire, bool allowSelectionChange = false)
        {
            if (patches != null) return;
            logger = log;
            enabled = retire;
            changedSelection = retire && allowSelectionChange;
            try
            {
                patches = new Harmony(Owner);
                Hook(typeof(ModManager), "ReloadModContent", "Begin", false);
                Hook(typeof(LoadModWorker), "LoadContentFileAsync", "StartJob", false);
                Hook(typeof(ModManager), "LoadModContentFromObject", "Registered", true);
                Hook(typeof(ModManager), "OnAsyncWorkerJobDone", "Done", false);
                Hook(typeof(LoadContentDialog), "AppendError", "Error", false);
                var target = AccessTools.Method(typeof(GameManager), "OnAllContentLoaded");
                if (target == null) throw new MissingMethodException();
                patches.Patch(target, new HarmonyMethod(typeof(ReloadAudit), "Prepare"),
                    new HarmonyMethod(typeof(ReloadAudit), "Finish"),
                    finalizer: new HarmonyMethod(typeof(ReloadAudit), "OnFailure"));
                summary = "reload=ready";
            }
            catch (Exception e)
            {
                Shutdown();
                summary = "reload=unsupported reason=" + e.GetType().Name;
                if (log != null) log.LogWarning(summary);
                throw;
            }
        }

        static void Begin(ModManager __instance)
        {
            FinishedThisLoad = false;
            try
            {
                bool overlap = current != null;
                var b = current = new Batch { Manager = new WeakReference(__instance) };
                generation++;
                try { if (BeforeLoad != null) BeforeLoad(generation); } catch { }
                if (overlap) b.Skip("overlap");
                var active = __instance.GetActiveMods();
                foreach (var m in __instance.mods)
                {
                    var s = new Source { Mod = new WeakReference(m), Content = new WeakReference(m.content),
                        Active = active.Contains(m), Enabled = m.enabled };
                    b.Mods.Add(s);
                    var tables = Lists(m);
                    for (int i = 0; i < Kinds; i++)
                    {
                        var a = s.Slots[i] = new Slot { Table = new WeakReference(tables[i]) };
                        foreach (object item in tables[i]) a.Before.Add(new WeakReference(item));
                        b.Before[i] += a.Before.Count;
                    }
                    if (!s.Active) continue;
                    foreach (FileInfo file in m.content.GetGameContent())
                        b.Jobs.Add(file.FullName, new Job { Source = s });
                }
                summary = "reload=loading generation=" + generation + " before=" + Counts(b.Before);
            }
            catch { Fault(); }
        }

        static void Fault() { if (current != null) current.Skip("audit-error"); }

        static void StartJob(FileInfo __0, ModInformation __1)
        {
            var b = current;
            if (b == null) return;
            try
            {
                var j = b.Jobs[__0.FullName];
                if (j.Started || !ReferenceEquals(j.Source.Mod.Target, __1)) b.Skip("dispatch");
                if (enabled && b.Status == "ok") Fingerprint(b, j, __0.FullName);
                j.Started = true;
                b.Started++;
            }
            catch { Fault(); }
        }

        static void Registered(ModContentInformation __0)
        {
            var b = current;
            if (b == null) return;
            try
            {
                string file = __0.bundlePath;
                var j = b.Jobs[file];
                if (!j.Started || j.Registered || j.Done || !ReferenceEquals(j.Source.Mod.Target, __0.sourceMod))
                    b.Skip("registration");
                if (enabled && __0.HasPatchData()) b.Skip("patch");
                var root = __0.contentObject;
                Component[] parts = { root.GetComponent<WeaponContentMod>(), root.GetComponent<VehicleContentMod>(),
                    root.GetComponent<ActorSkinContentMod>(), root.GetComponent<MutatorContentMod>(),
                    root.GetComponent<CampaignContentMod>() };
                if (enabled && parts[4]) b.Skip("campaign");
                for (int i = 0; i < Kinds; i++)
                    if (parts[i])
                    {
                        j.Source.Slots[i].Files.Add(file);
                        j.Source.Slots[i].Added.Add(new WeakReference(parts[i]));
                    }
                j.Registered = true;
                b.Registered++;
            }
            catch { Fault(); }
        }

        static void Done(FileInfo __0, LoadModWorker.State __1)
        {
            var b = current;
            if (b == null) return;
            try
            {
                var j = b.Jobs[__0.FullName];
                if (j.Done || !j.Registered || __1 != LoadModWorker.State.Success) b.Skip("worker");
                j.Done = true;
                b.Done++;
            }
            catch { Fault(); }
        }

        static void Error()
        {
            if (current != null) { current.Errors++; current.Skip("load-error"); }
        }

        static void Inspect(Batch b, bool record)
        {
            var manager = ModManager.instance;
            if (b.Started != b.Jobs.Count || b.Registered != b.Started || b.Done != b.Started)
                b.Skip("incomplete");
            if (!ReferenceEquals(b.Manager.Target, manager) || !manager.contentHasFinishedLoading ||
                b.Mods.Count != manager.mods.Count) b.Skip("changed");
            var files = enabled ? new HashSet<string>(StringComparer.Ordinal) : null;
            for (int index = 0; index < b.Mods.Count; index++)
            {
                var s = b.Mods[index];
                var mod = (ModInformation)s.Mod.Target;
                if (index >= manager.mods.Count || !ReferenceEquals(mod, manager.mods[index]) ||
                    s.Active != mod.IsActive() || s.Enabled != mod.enabled ||
                    !ReferenceEquals(s.Content.Target, mod.content)) b.Skip("changed");
                if (enabled && s.Active)
                {
                    if (mod.contentError) b.Skip("content-error");
                    foreach (FileInfo file in mod.content.GetGameContent())
                    {
                        Job job;
                        if (!files.Add(file.FullName) || !b.Jobs.TryGetValue(file.FullName, out job) ||
                            !ReferenceEquals(s, job.Source)) b.Skip("files");
                    }
                }
                var tables = Lists(mod);
                for (int i = 0; i < Kinds; i++)
                {
                    var a = s.Slots[i];
                    IList list = tables[i];
                    if (record) b.After[i] += list.Count;
                    if (!ReferenceEquals(a.Table.Target, list) || list.Count != a.Before.Count + a.Added.Count)
                        b.Skip("table");
                    int n = 0;
                    foreach (var item in a.Before)
                    {
                        if (record) oldRoots.Add(item);
                        if (n >= list.Count || !ReferenceEquals(item.Target, list[n])) b.Skip("prefix");
                        else if (record) b.Prefix++;
                        n++;
                    }
                    foreach (var item in a.Added)
                    {
                        if (n >= list.Count || !ReferenceEquals(item.Target, list[n])) b.Skip("tail");
                        n++;
                    }
                }
            }
            if (enabled && files.Count != b.Jobs.Count) b.Skip("files");
        }

        static void Prepare(out Completion __state)
        {
            __state = null;
            var b = current;
            if (b == null) return;
            if (b.Completing) { b.Skip("reentrant"); return; }
            b.Completing = true;
            __state = new Completion { Load = b, Prior = previous };
            previous = null;
            oldRoots.Clear();
            try
            {
                // Configuration and campaign setup still need the original lists.
                if (!enabled) return;
                Inspect(b, false);
                __state.Blocked = SceneBlock();
            }
            catch { b.Skip("audit-error"); }
        }

        // A void Harmony finalizer observes an exception without suppressing it.
        static void OnFailure(Completion __state, Exception __exception)
        {
            if (__exception == null || __state == null || !ReferenceEquals(current, __state.Load)) return;
            current = previous = null;
            FinishedThisLoad = false;
            summary = "reload=skipped generation=" + generation + " status=original-threw removed=0";
        }

        static void Finish(Completion __state, bool __runOriginal)
        {
            if (__state == null || !ReferenceEquals(current, __state.Load)) return;
            var b = current;
            try
            {
                if (!__runOriginal) b.Skip("original-skipped");
                Inspect(b, true);
                int configs = ModManager.instance.mutatorConfiguration.Count;
                if (!ReferenceEquals(current, b)) return;
                string result = enabled ? Decide(b, __state.Prior, __state.Blocked) : "observe";
                if (b.Status == "ok" && (result == "baseline" || result == "retired" ||
                    result == "different-load" || result == "observe")) previous = b;
                summary = "reload=" + result + " generation=" + generation + " status=" + b.Status +
                    " jobs=" + b.Jobs.Count + " started=" + b.Started + " registered=" + b.Registered +
                    " done=" + b.Done + " errors=" + b.Errors + " before=" + Counts(b.Before) +
                    " after=" + Counts(b.After) + " prefix=" + b.Prefix + " removed=" + b.Removed +
                    " configurations=" + configs;
                FinishedThisLoad = __runOriginal;
            }
            catch { previous = null; summary = "reload=skipped generation=" + generation + " status=audit-error"; }
            finally { if (ReferenceEquals(current, b)) current = null; }
            try { if (logger != null) logger.LogInfo(Summary()); } catch { }
        }

        static string Counts(int[] counts) { return String.Join(",", Array.ConvertAll(counts, n => n.ToString())); }

        internal static string Summary()
        {
            try
            {
                int live = 0;
                foreach (var weak in oldRoots) if (weak.Target as Component) live++;
                return summary + " oldLive=" + live;
            }
            catch { return summary; }
        }

        internal static void Shutdown()
        {
            try { if (patches != null) patches.UnpatchSelf(); }
            catch { }
            current = previous = null;
            logger = null;
            patches = null;
            oldRoots.Clear();
            changedSelection = false;
            generation = 0;
            BeforeLoad = null;
            FinishedThisLoad = false;
            summary = "reload=off";
        }
    }
}
