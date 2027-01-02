using System;
using System.Collections.Generic;
using System.Reflection;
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

        static readonly PortraitQueue portraits = new PortraitQueue();
        static readonly List<Texture2D> textures = new List<Texture2D>();
        static bool drawing, warned;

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
            portraits.Add(__0, __1, __2, path);
            return false;
        }

        static bool Bind(PortraitQueue.Job job, byte[] data)
        {
            var texture = SkinThumbnails.Decode(data);
            if (!texture) return false;
            textures.Add(texture);
            var image = (RawImage)job.Target;
            image.texture = texture;
            image.color = Color.white;
            return true;
        }

        static Texture Draw(PortraitQueue.Job job)
        {
            if (!CatalogAccess.HasBody(job.Skin)) return null;
            var image = (RawImage)job.Target;
            var old = image.texture;
            drawing = true;
            try { portrait.Invoke(null, new object[] { image, job.Skin, job.Team }); }
            finally { drawing = false; }
            return image && image.texture != old ? image.texture : null;
        }

        internal static void Tick()
        {
            if (!portraits.Active) return;
            try
            {
                if (!isOpen() || Catalog.Loading) { Close(null); return; }
                portraits.Tick(Bind, Draw);
            }
            catch (Exception ex)
            {
                if (!warned) log.LogWarning("Jello preview: " + ex.Message);
                warned = true;
            }
        }

        internal static void Close(HashSet<Package> keep)
        {
            if (!portraits.Active) return;
            foreach (var texture in textures) if (texture) UnityEngine.Object.Destroy(texture);
            textures.Clear();
            log.LogInfo("Jello portraits cached=" + portraits.Hits + " rendered=" + portraits.Renders);
            portraits.Clear(keep);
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
