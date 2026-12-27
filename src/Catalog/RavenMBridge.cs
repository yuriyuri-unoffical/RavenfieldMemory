using System;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;
using Steamworks;

namespace RavenfieldMemory
{
    // RavenM assigns indices to live prefabs in FinalizeLoadedModContent.
    // A catalog entry cannot stand in for such a prefab, even after hydration:
    // RavenM also tags projectiles and destructibles during native registration.
    internal static class RavenMBridge
    {
        static Harmony patch;
        static ManualLogSource log;
        static FieldInfo inLobby, owner, ready, actualId, serverMods, requestReload;
        static MethodInfo enter;
        static object lobby;
        static LobbyEnter_t saved;
        static bool pending, resuming, restore;
        static ulong activeId;
        static bool Active { get { return lobby != null && (bool)inLobby.GetValue(lobby); } }
        // Keep the current load native if the player leaves midway through a
        // batch. Only the next local reload can return to the catalog.
        internal static bool Native { get { return restore || pending || Active; } }

        static FieldInfo Field(Type type, string name, Type expected)
        {
            var field = AccessTools.DeclaredField(type, name);
            if (field == null || field.IsStatic || field.FieldType != expected) throw new MissingFieldException(name);
            return field;
        }

        internal static bool Install(ManualLogSource logger)
        {
            log = logger;
            try
            {
                // Require an active loader plugin and the lobby lifecycle we know.
                // Updater alone, unsupported forks and partial installs use native loading.
                var plugin = Chainloader.PluginInfos["RavenM"].Instance;
                var asm = plugin.GetType().Assembly;
                var type = asm.GetType("RavenM.LobbySystem", true);
                inLobby = Field(type, "InLobby", typeof(bool));
                owner = Field(type, "IsLobbyOwner", typeof(bool));
                ready = Field(type, "LobbyDataReady", typeof(bool));
                actualId = Field(type, "ActualLobbyID", typeof(CSteamID));
                serverMods = Field(type, "LoadedServerMods", typeof(bool));
                requestReload = Field(type, "RequestModReload", typeof(bool));
                enter = AccessTools.DeclaredMethod(type, "OnLobbyEnter", new[] {typeof(LobbyEnter_t)});
                var refresh = AccessTools.DeclaredMethod(type, "TriggerModRefresh", Type.EmptyTypes);
                if (enter == null || enter.IsStatic || enter.ReturnType != typeof(void) ||
                    refresh == null || refresh.IsStatic || refresh.ReturnType != typeof(void))
                    throw new MissingMethodException("Lobby callbacks");
                patch = new Harmony(Plugin.Id + ".ravenm");
                patch.Patch(enter, prefix: new HarmonyMethod(typeof(RavenMBridge), "Enter"));
                patch.Patch(refresh, prefix: new HarmonyMethod(typeof(RavenMBridge), "ClientReload"));
                patch.Patch(AccessTools.DeclaredMethod(typeof(ModManager), "ReloadModContent", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(RavenMBridge), "Reload"));
                log.LogInfo("RavenM bridge enabled: local catalog, full lobby loading");
                return true;
            }
            catch (Exception ex)
            {
                Shutdown();
                logger.LogWarning("Using native RavenM loading: " + ex.Message);
                return false;
            }
        }

        // Let RavenM choose the server's workshop IDs and perform its usual
        // client reload. This also covers a late join while files are downloading.
        static void ClientReload(object __instance)
        {
            if ((bool)inLobby.GetValue(__instance) && !(bool)owner.GetValue(__instance))
            {
                lobby = __instance;
                log.LogInfo("RavenM client: waiting for native server mod list");
            }
        }

        static void Reload()
        {
            if (lobby == null) return;
            if (Active)
            {
                restore = true;
                log.LogInfo("RavenM native reload: catalog registration suspended");
            }
            else Reset(); // RavenM is already restoring the client's local mods.
        }

        static bool Enter(object __instance, LobbyEnter_t __0)
        {
            if (resuming || __0.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
                return true;
            if (pending && activeId == __0.m_ulSteamIDLobby) return false;
            pending = false;
            lobby = __instance;
            activeId = __0.m_ulSteamIDLobby;
            if (!(bool)owner.GetValue(lobby)) return true;
            var manager = ModManager.instance;
            if (manager && manager.contentHasFinishedLoading && !Catalog.HasDeferredPackages)
            {
                log.LogInfo("RavenM host: full content already loaded");
                return true;
            }
            // Keep the pending room cancellable. Do not let the host send
            // loaded=yes, settings or vehicle indices until native finalization.
            saved = __0;
            actualId.SetValue(lobby, new CSteamID(activeId));
            ready.SetValue(lobby, false);
            pending = true;
            log.LogInfo("RavenM host: waiting for native registration");
            return false;
        }

        internal static void Tick()
        {
            if (lobby == null) return;
            var manager = ModManager.instance;
            if (!Active)
            {
                pending = false;
                if (!restore) { Reset(); return; }
                if (!manager || !manager.contentHasFinishedLoading || !GameManager.instance || !GameManager.IsInMainMenu()) return;
                if ((bool)serverMods.GetValue(lobby) && (bool)requestReload.GetValue(lobby)) return;
                Reset();
                log.LogInfo("RavenM exit: restoring local catalog");
                manager.ReloadModContent();
                return;
            }
            if (!pending || !manager || !manager.contentHasFinishedLoading || Catalog.Loading) return;
            if (!(bool)owner.GetValue(lobby) || ((CSteamID)actualId.GetValue(lobby)).m_SteamID != activeId)
            {
                pending = false;
                return;
            }
            if (Catalog.HasDeferredPackages)
            {
                manager.ReloadModContent();
                return;
            }
            pending = false;
            resuming = true;
            try
            {
                log.LogInfo("RavenM host: native registration complete, resuming lobby");
                enter.Invoke(lobby, new object[] {saved});
            }
            finally { resuming = false; }
        }

        static void Reset()
        {
            lobby = null;
            pending = restore = false;
            activeId = 0;
            saved = default(LobbyEnter_t);
        }

        internal static void Shutdown()
        {
            if (patch != null) patch.UnpatchSelf();
            patch = null;
            Reset();
        }
    }
}
