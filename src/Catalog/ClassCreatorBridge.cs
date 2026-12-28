using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Entry = WeaponManager.WeaponEntry;
using Package = RavenfieldMemory.Catalog.Package;

namespace RavenfieldMemory
{
    internal static class ClassCreatorBridge
    {
        const string Id = "com.ravenfield.ravenclasscreator";
        static ManualLogSource log;
        static Harmony patches;
        static ClassCreatorPools pools;
        static FieldInfo config, itemSkin, weaponObject;
        static Func<bool> classesActive, restricted;
        static Func<string, ActorSkin> resolveSkin;
        static Func<string, int, bool, Entry> findWeapon;
        static readonly PortraitQueue portraits = new PortraitQueue();
        static readonly Dictionary<string, Texture2D> images = new Dictionary<string, Texture2D>();
        static bool warned;

        internal static void Install(ManualLogSource logger)
        {
            if (!Chainloader.PluginInfos.ContainsKey(Id)) return;
            log = logger;
            try
            {
                var asm = Chainloader.PluginInfos[Id].Instance.GetType().Assembly;
                var runtime = asm.GetType("RavenClassCreator.ClassRuntimeState", true);
                var index = asm.GetType("RavenClassCreator.ClassCreatorContentIndex", true);
                var studio = asm.GetType("RavenClassCreator.ClassPreviewStudio", true);
                var lookup = asm.GetType("RavenClassCreator.WeaponLookup", true);
                var item = asm.GetType("RavenClassCreator.ClassCreatorContentIndex+SkinItem", true);
                var view = asm.GetType("RavenClassCreator.ClassPreviewStudio+PreviewActorView", true);
                config = AccessTools.DeclaredField(runtime, "ActiveConfig");
                itemSkin = AccessTools.DeclaredField(item, "skin");
                weaponObject = AccessTools.DeclaredField(view, "weaponObject");
                if (config == null || !config.IsStatic || itemSkin == null || itemSkin.FieldType != typeof(ActorSkin) ||
                    weaponObject == null || weaponObject.FieldType != typeof(GameObject))
                    throw new MissingMemberException("Class Creator fields changed");
                pools = new ClassCreatorPools(config.FieldType);
                classesActive = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>),
                    AccessTools.PropertyGetter(runtime, "ClassesActive"));
                restricted = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>),
                    AccessTools.PropertyGetter(runtime, "RestrictLoadoutToConfig"));
                resolveSkin = (Func<string, ActorSkin>)Delegate.CreateDelegate(typeof(Func<string, ActorSkin>),
                    AccessTools.DeclaredMethod(runtime, "ResolveActorSkin", new[] { typeof(string) }));
                findWeapon = (Func<string, int, bool, Entry>)Delegate.CreateDelegate(typeof(Func<string, int, bool, Entry>),
                    AccessTools.DeclaredMethod(lookup, "Find", new[] { typeof(string), typeof(int), typeof(bool) }));
                patches = new Harmony(Plugin.Id + ".classcreator");
                Patch(index, "GetPortrait", "Portrait", false, typeof(Texture), item, typeof(int));
                Patch(studio, "ApplySkin", "PreviewSkin", false, typeof(void), typeof(Actor), typeof(ActorSkin));
                Patch(index, "ResolveWeaponCategory", "Category", false, typeof(string), typeof(Entry));
                foreach (var method in new[] { "GatherWeaponCandidates", "PickWeaponEntry" })
                    patches.Patch(AccessTools.DeclaredMethod(studio, method),
                        transpiler: new HarmonyMethod(typeof(ClassCreatorBridge), "PreviewChecks"));
                Patch(studio, "ApplyWeapon", "HoldWeapon", true, typeof(bool), view, typeof(Entry));
                Patch(runtime, "ApplySkinSafe", "InGameSkin", false, typeof(void), typeof(Actor), typeof(ActorSkin));
                foreach (var window in new[] { "RccWindow", "ClassMenuUi" })
                    Patch(asm.GetType("RavenClassCreator." + window, true), "Hide", "Close", true, typeof(void));
                logger.LogInfo("Jello Class Creator enabled");
            }
            catch (Exception ex)
            {
                Shutdown();
                logger.LogWarning("Jello Class Creator unavailable: " + ex.Message);
            }
        }

        static void Patch(Type type, string method, string hook, bool after, Type result, params Type[] args)
        {
            var target = AccessTools.DeclaredMethod(type, method, args);
            if (target == null || target.ReturnType != result) throw new MissingMethodException(type.Name, method);
            var patch = new HarmonyMethod(typeof(ClassCreatorBridge), hook);
            patches.Patch(target, prefix: after ? null : patch, postfix: after ? patch : null);
        }

        // RCC binds the returned Texture to multiple cards immediately. Keep
        // its identity stable while the queue fills it on the Unity thread.
        static bool Portrait(object __0, int __1, ref Texture __result)
        {
            if (__0 == null || __1 < 0 || __1 > 1 || !RuntimePortraitGenerator.instance) return true;
            var skin = (ActorSkin)itemSkin.GetValue(__0);
            var path = SkinThumbnails.PathFor(skin, __1);
            if (path == null) return true;
            Texture2D image;
            if (!images.TryGetValue(path, out image) || !image)
            {
                image = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                image.SetPixels(new Color[4]);
                image.Apply();
                images[path] = image;
                portraits.Add(image, skin, __1, path);
            }
            __result = image;
            return false;
        }

        static bool Bind(PortraitQueue.Job job, byte[] data)
        {
            var texture = (Texture2D)job.Target;
            return ImageConversion.LoadImage(texture, data, true) &&
                texture.width == VehicleThumbStore.Size && texture.height == VehicleThumbStore.Size;
        }

        static Texture Draw(PortraitQueue.Job job)
        {
            if (!RuntimePortraitGenerator.instance || job.Skin.characterSkin == null || !job.Skin.characterSkin.mesh)
                return null;
            var texture = (Texture2D)job.Target;
            // Match the format and mip chain used by RuntimePortraitGenerator.
            if (!texture.Resize(VehicleThumbStore.Size, VehicleThumbStore.Size, TextureFormat.ARGB32, true)) return null;
            texture.Apply();
            RuntimePortraitGenerator.Render(texture, job.Skin.characterSkin, job.Team);
            return texture;
        }

        internal static void Tick()
        {
            if (!portraits.Active) return;
            if (Catalog.Loading) { Close(); return; }
            try { portraits.Tick(Bind, Draw); }
            catch (Exception ex)
            {
                if (!warned) log.LogWarning("Class Creator portrait: " + ex.Message);
                warned = true;
            }
        }

        // Studio clones can remain visible longer than the preview eviction
        // timeout. Track the displayed objects, not every candidate in a pool.
        static void PreviewSkin(Actor __0, ActorSkin __1)
        {
            if (__0 && CatalogAccess.Skin(__1)) CatalogPreview.Show(__0.transform, __1);
        }

        // The stock automatic tag is already in the catalog. Preserve the
        // original entry's empty tag array until the game requests it.
        static bool Category(Entry __0, ref string __result)
        {
            if (__0 == null || __0.prefab || (__0.tags != null && __0.tags.Length != 0)) return true;
            var tags = Catalog.AutomaticTags(__0);
            if (tags == null || tags.Length == 0 || string.IsNullOrWhiteSpace(tags[0])) return true;
            __result = tags[0].Trim().ToUpperInvariant();
            return false;
        }

        // Both methods test entry.prefab != null. A pool can contain hundreds
        // of rifles. Only load the one actually drawn by RCC's weighted picker.
        static IEnumerable<CodeInstruction> PreviewChecks(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            var code = new List<CodeInstruction>(instructions);
            var prefab = typeof(Entry).GetField("prefab");
            var different = AccessTools.DeclaredMethod(typeof(UnityEngine.Object), "op_Inequality");
            int i = code.FindIndex(c => c.LoadsField(prefab));
            if (i < 0 || i != code.FindLastIndex(c => c.LoadsField(prefab)) || i + 2 >= code.Count ||
                code[i + 1].opcode != OpCodes.Ldnull || !code[i + 2].Calls(different) ||
                code[i + 1].labels.Count != 0 || code[i + 2].labels.Count != 0)
                throw new MissingMethodException("Class Creator preview check changed");
            code[i].opcode = OpCodes.Call;
            code[i].operand = AccessTools.DeclaredMethod(typeof(ClassCreatorBridge),
                original.Name == "GatherWeaponCandidates" ? "Candidate" : "PreviewWeapon");
            for (int j = i + 1; j <= i + 2; ++j)
            {
                code[j].opcode = OpCodes.Nop;
                code[j].operand = null;
            }
            return code;
        }

        static bool Candidate(Entry entry) { return entry.prefab || Catalog.IsCatalogWeapon(entry); }

        static bool PreviewWeapon(Entry entry)
        {
            if (!CatalogAccess.Weapon(entry) || !entry.prefab) return false;
            CatalogPreview.TouchPackage(Catalog.OwnerOf(entry));
            return true;
        }

        static void HoldWeapon(object __0, Entry __1, bool __result)
        {
            if (!__result || __0 == null) return;
            var clone = (GameObject)weaponObject.GetValue(__0);
            if (clone) CatalogPreview.Show(clone.transform, __1);
        }

        // Also cover assignments changed after PLAY by other plugins.
        static void InGameSkin(ActorSkin __1)
        {
            if (__1 != null && (__1.characterSkin == null || !__1.characterSkin.mesh)) Catalog.EnsureHydrated(__1);
        }

        internal static void IncludeSelection(HashSet<Package> selected)
        {
            if (patches == null) return;
            try
            {
                if (classesActive())
                {
                    bool nativeOnly = restricted();
                    pools.Visit(config.GetValue(null),
                        name => selected.Add(Catalog.OwnerOf(resolveSkin(name))),
                        (team, name) => {
                            if (nativeOnly) return;
                            selected.Add(Catalog.OwnerOf(findWeapon(name, team, true)));
                            selected.Add(Catalog.OwnerOf(findWeapon(name, team, false)));
                        });
                }
            }
            catch (Exception ex) { log.LogWarning("Class Creator loadout: " + ex.Message); }
            Clear(selected);
        }

        internal static void Close() { Clear(null); }

        static void Clear(HashSet<Package> keep)
        {
            if (!portraits.Active) return;
            foreach (var texture in images.Values) if (texture) UnityEngine.Object.Destroy(texture);
            images.Clear();
            log.LogInfo("Class Creator portraits cached=" + portraits.Hits + " rendered=" + portraits.Renders);
            portraits.Clear(keep);
        }

        internal static void Shutdown()
        {
            Close();
            if (patches != null) patches.UnpatchSelf();
            patches = null;
            config = itemSkin = weaponObject = null;
            pools = null;
            resolveSkin = null;
            findWeapon = null;
            classesActive = restricted = null;
            warned = false;
            log = null;
        }
    }
}
