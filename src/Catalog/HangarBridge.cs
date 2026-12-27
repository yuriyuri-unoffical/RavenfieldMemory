using System;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;

namespace RavenfieldMemory
{
    // JVCO normally attaches its buttons in LoadImageAndData, which the virtual
    // picker bypasses. Run its own row callback and hydrate only on explicit open.
    internal static class HangarBridge
    {
        static Action<VehicleEntryObject> attach;
        static FieldInfo entry;
        static ManualLogSource log;
        static Harmony patches;
        internal static Catalog.Package Displayed { get; private set; }

        internal static void Install(ManualLogSource logger)
        {
            const string id = "com.jelly.vehicleoverkill";
            if (!Chainloader.PluginInfos.ContainsKey(id)) return;
            log = logger;
            try
            {
                var asm = Chainloader.PluginInfos[id].Instance.GetType().Assembly;
                const string ns = "VehicleOverkillDetonation.";
                var marker = asm.GetType(ns + "VehiclePreviewButtonMarker", true);
                var ui = asm.GetType(ns + "VehicleHangarPreviewUi", true);
                var hook = asm.GetType(ns + "VehicleEntryObjectHangarButtonPatch", true);
                entry = AccessTools.DeclaredField(marker, "Entry");
                var open = AccessTools.DeclaredMethod(marker, "Open", Type.EmptyTypes);
                var close = AccessTools.DeclaredMethod(ui, "Close", Type.EmptyTypes);
                if (entry == null || entry.IsStatic || entry.FieldType != typeof(VehicleEntryObject) ||
                    open == null || open.IsStatic || close == null || close.IsStatic)
                    throw new MissingMemberException("JVCO hangar interface changed");
                attach = (Action<VehicleEntryObject>)Delegate.CreateDelegate(typeof(Action<VehicleEntryObject>),
                    AccessTools.DeclaredMethod(hook, "Postfix", new[] { typeof(VehicleEntryObject) }));
                patches = new Harmony(Plugin.Id + ".hangar");
                patches.Patch(open, prefix: new HarmonyMethod(typeof(HangarBridge), "Prepare"));
                patches.Patch(close, postfix: new HarmonyMethod(typeof(HangarBridge), "Closed"));
                log.LogInfo("JVCO hangar enabled");
            }
            catch (Exception ex)
            {
                Shutdown();
                logger.LogWarning("JVCO hangar unavailable: " + ex.Message);
            }
        }

        internal static void Attach(VehicleEntryObject row)
        {
            if (attach == null || !row) return;
            try { attach(row); }
            catch (Exception ex)
            {
                attach = null;
                log.LogWarning("JVCO row hook disabled: " + ex.Message);
            }
        }

        static bool Prepare(object __instance)
        {
            var row = entry.GetValue(__instance) as VehicleEntryObject;
            var data = row ? row.CastedEntry : null;
            if (data == null || data.isTurret || data.vehicle == null) return true;
            var vehicle = data.vehicle;
            if (!vehicle.prefab && !Catalog.EnsureHydrated(vehicle))
            {
                log.LogWarning("JVCO could not load " + data.name);
                return false;
            }
            Displayed = Catalog.OwnerOf(vehicle);
            CatalogPreview.TouchPackage(Displayed);
            return true;
        }

        internal static void Closed() { Displayed = null; }

        internal static void Shutdown()
        {
            if (patches != null) patches.UnpatchSelf();
            patches = null;
            entry = null;
            attach = null;
            Closed();
        }
    }
}
