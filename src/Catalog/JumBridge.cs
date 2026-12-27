using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using Package = RavenfieldMemory.Catalog.Package;

namespace RavenfieldMemory
{
    // Optional integration with Jello's Universal Multiskin. Keep the plugin's
    // own renderer, choice rules and spawn patches in charge of appearance.
    internal static class JumBridge
    {
        internal const string Id = "com.ravenfield.jellosuniiversalmultiskin";
        static ManualLogSource log;
        static Harmony patches;
        static Func<int, List<ActorSkin>> selected;
        static Func<bool> isOpen;
        static FieldInfo passthrough;
        static MethodInfo portrait;

        sealed class Job
        {
            internal ActorSkin Skin;
            internal RawImage Image;
            internal int Team;
            internal string Path;
            internal Package Owner;
            internal Task<byte[]> Read;
        }

        static readonly Queue<Job> pending = new Queue<Job>();
        static readonly Queue<Job> reading = new Queue<Job>();
        static readonly Queue<Queue<Job>> missing = new Queue<Queue<Job>>();
        static readonly Dictionary<Package, Queue<Job>> groups = new Dictionary<Package, Queue<Job>>();
        static readonly List<Texture2D> textures = new List<Texture2D>();
        static bool drawing, active, warned;
        static Package loading;
        static int hits, renders;

        internal static void Install(ManualLogSource logger)
        {
            if (!Chainloader.PluginInfos.ContainsKey(Id)) return;
            log = logger;
            try
            {
                var asm = Chainloader.PluginInfos[Id].Instance.GetType().Assembly;
                var ui = asm.GetType("ActorSkinSelector.SkinSelectorUI", true);
                var pool = asm.GetType("ActorSkinSelector.SkinPool", true);
                var gate = asm.GetType("ActorSkinSelector.Patch_GameManager_StartLevel", true);
                selected = (Func<int, List<ActorSkin>>)Delegate.CreateDelegate(typeof(Func<int, List<ActorSkin>>),
                    AccessTools.DeclaredMethod(pool, "GetSelected", new[] { typeof(int) }));
                isOpen = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), AccessTools.PropertyGetter(ui, "IsOpen"));
                passthrough = AccessTools.DeclaredField(gate, "AllowPassthrough");
                portrait = AccessTools.DeclaredMethod(ui, "TryRenderPortrait",
                    new[] { typeof(RawImage), typeof(ActorSkin), typeof(int) });
                if (passthrough == null || !passthrough.IsStatic || passthrough.IsInitOnly ||
                    passthrough.FieldType != typeof(bool) || portrait == null || !portrait.IsStatic ||
                    portrait.ReturnType != typeof(void)) throw new MissingMemberException("Jello interface changed");
                patches = new Harmony(Plugin.Id + ".jum");
                patches.Patch(portrait, prefix: new HarmonyMethod(typeof(JumBridge), "QueuePortrait"));
                logger.LogInfo("Jello multiskin enabled");
            }
            catch (Exception ex)
            {
                Shutdown();
                logger.LogWarning("Jello multiskin unavailable: " + ex.Message);
            }
        }

        static bool QueuePortrait(RawImage __0, ActorSkin __1, int __2)
        {
            if (drawing || !__0 || __2 < 0 || __2 > 1 || !isOpen()) return true;
            var path = SkinThumbnails.PathFor(__1, __2);
            if (path == null) return true;
            active = true;
            pending.Enqueue(new Job { Image = __0, Skin = __1, Team = __2, Path = path, Owner = Catalog.OwnerOf(__1) });
            return false;
        }

        static void Miss(Job job)
        {
            Queue<Job> group;
            if (job.Owner == null || !groups.TryGetValue(job.Owner, out group))
            {
                group = new Queue<Job>();
                if (job.Owner != null) groups.Add(job.Owner, group);
                missing.Enqueue(group);
            }
            group.Enqueue(job);
        }

        static void ReadImages()
        {
            while (reading.Count < 4 && pending.Count > 0)
            {
                var next = pending.Dequeue();
                if (!next.Image) continue;
                next.Read = VehicleThumbStore.BeginRead(next.Path);
                reading.Enqueue(next);
            }
            while (reading.Count > 0 && reading.Peek().Read.IsCompleted)
            {
                var job = reading.Dequeue();
                if (!job.Image) continue;
                var texture = job.Read.IsFaulted ? null : SkinThumbnails.Decode(job.Read.Result);
                job.Read = null;
                if (!texture) { Miss(job); continue; }
                textures.Add(texture);
                job.Image.texture = texture;
                job.Image.color = Color.white;
                ++hits;
            }
        }

        // A cold miss needs the bundle, but only until its portraits are drawn.
        // Use the same asynchronous requests and headroom limits as vehicles.
        static void RenderOne()
        {
            if (missing.Count == 0) return;
            var group = missing.Peek();
            var job = group.Peek();
            var owner = job.Owner;
            if (!job.Image && loading != null) loading.AbandonPreview();
            if (job.Image && owner != null && !owner.Resident && !owner.Unavailable)
            {
                if (loading == null)
                {
                    // Don't let a large pack block every smaller portrait.
                    if (owner.InFlight || !CatalogPreview.Admit(owner))
                    {
                        missing.Enqueue(missing.Dequeue());
                        return;
                    }
                    loading = owner;
                }
                owner.Request();
                if (!owner.Poll()) return;
            }
            loading = null;
            group.Dequeue();
            if (group.Count == 0)
            {
                missing.Dequeue();
                if (owner != null) groups.Remove(owner);
            }
            if (!job.Image || (owner != null && !owner.Resident)) return;
            CatalogPreview.TouchPackage(owner);
            CatalogPreview.Hold(owner);
            var old = job.Image.texture;
            drawing = true;
            try { portrait.Invoke(null, new object[] { job.Image, job.Skin, job.Team }); }
            finally { drawing = false; }
            if (job.Image && job.Image.texture && job.Image.texture != old)
            {
                ++renders;
                SkinThumbnails.Save(job.Path, job.Image.texture);
            }
        }

        internal static void Tick()
        {
            if (!active) return;
            try
            {
                if (!isOpen() || Catalog.Loading) { Close(null); return; }
                ReadImages();
                RenderOne();
            }
            catch (Exception ex)
            {
                if (!warned) log.LogWarning("Jello preview: " + ex.Message);
                warned = true;
            }
        }

        internal static void Close(HashSet<Package> keep)
        {
            if (!active) return;
            active = false;
            if (loading != null && (keep == null || !keep.Contains(loading))) loading.AbandonPreview();
            loading = null;
            foreach (var texture in textures) if (texture) UnityEngine.Object.Destroy(texture);
            textures.Clear();
            pending.Clear();
            reading.Clear();
            missing.Clear();
            groups.Clear();
            log.LogInfo("Jello portraits cached=" + hits + " rendered=" + renders);
            hits = renders = 0;
        }

        internal static bool IncludeSelection(HashSet<Package> packages)
        {
            if (passthrough == null || !(bool)passthrough.GetValue(null)) return false;
            try
            {
                for (int team = 0; team < 2; ++team)
                    foreach (var skin in selected(team)) packages.Add(Catalog.OwnerOf(skin));
            }
            catch (Exception ex) { log.LogWarning("Jello skin selection: " + ex.Message); }
            Close(packages);
            return true;
        }

        // Jello restores its gate when Continue returns. A disk hit can leave
        // all models cold, so the original call may resume several frames later.
        internal static void Resume(Action start)
        {
            bool before = (bool)passthrough.GetValue(null);
            try { passthrough.SetValue(null, true); start(); }
            finally { passthrough.SetValue(null, before); }
        }

        internal static void Shutdown()
        {
            Close(null);
            if (patches != null) patches.UnpatchSelf();
            patches = null;
            selected = null;
            isOpen = null;
            passthrough = null;
            portrait = null;
            warned = false;
            log = null;
        }
    }
}
