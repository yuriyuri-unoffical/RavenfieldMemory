// Exercise production lobby lifecycle code with a deterministic frame clock.
// Only the loader, patch dispatcher and platform/game objects are stand-ins.
using System;
using System.Reflection;
using System.Collections.Generic;
using Steamworks;
using RavenfieldMemory;

namespace BepInEx.Logging
{
    class ManualLogSource { public void LogInfo(string s) {} public void LogWarning(string s) {} }
}
namespace BepInEx.Bootstrap
{
    class Info { public object Instance = new object(); }
    static class Chainloader { internal static Dictionary<string,Info> PluginInfos = new Dictionary<string,Info>(); }
}
namespace HarmonyLib
{
    class HarmonyMethod
    {
        public MethodInfo method;
        public HarmonyMethod(Type t, string name) { method = t.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static); }
    }
    class Harmony
    {
        static Dictionary<string, MethodInfo> hooks = new Dictionary<string, MethodInfo>();
        public Harmony(string name) {}
        public void Patch(MethodInfo m, HarmonyMethod prefix) { hooks.Add(m.Name, prefix.method); }
        public void UnpatchSelf() { hooks.Clear(); }
        internal static object Run(string name, params object[] args) { return hooks[name].Invoke(null, args); }
    }
    static class AccessTools
    {
        public static FieldInfo DeclaredField(Type t, string name) { return t.GetField(name); }
        public static MethodInfo DeclaredMethod(Type t, string name, Type[] args) { return t.GetMethod(name, args); }
    }
}
namespace Steamworks
{
    struct CSteamID { public ulong m_SteamID; public CSteamID(ulong id) { m_SteamID = id; } }
    struct LobbyEnter_t { public uint m_EChatRoomEnterResponse; public ulong m_ulSteamIDLobby; }
    enum EChatRoomEnterResponse { k_EChatRoomEnterResponseSuccess = 1 }
}
namespace RavenfieldMemory
{
    static class Plugin { public const string Id = "memory.test"; }
    static class Catalog { public static bool HasDeferredPackages, Loading; }
}
namespace RavenM
{
    class LobbySystem
    {
        public bool InLobby, IsLobbyOwner, LobbyDataReady, LoadedServerMods, RequestModReload;
        public CSteamID ActualLobbyID = new CSteamID(0);
        public int entries;
        public void OnLobbyEnter(LobbyEnter_t data) { ++entries; LobbyDataReady = true; }
        public void TriggerModRefresh() {}
    }
}
class GameManager
{
    public static bool instance = true;
    public static bool IsInMainMenu() { return true; }
}
class ModManager
{
    public static ModManager instance = new ModManager();
    public static implicit operator bool(ModManager m) { return m != null; }
    public bool contentHasFinishedLoading = true;
    public int reloads;
    public void ReloadModContent()
    {
        HarmonyLib.Harmony.Run("ReloadModContent");
        Catalog.HasDeferredPackages = false;
        contentHasFinishedLoading = false;
        ++reloads;
    }
}
class RavenMBridgeChecks
{
    static void Check(bool value, string msg) { if (!value) throw new InvalidOperationException(msg); }
    static bool Enter(RavenM.LobbySystem l, uint response)
    {
        return (bool)HarmonyLib.Harmony.Run("OnLobbyEnter", l, new LobbyEnter_t {
            m_ulSteamIDLobby = 71, m_EChatRoomEnterResponse = response });
    }
    static void Main()
    {
        var log = new BepInEx.Logging.ManualLogSource();
        var m = ModManager.instance;
        var l = new RavenM.LobbySystem { IsLobbyOwner = true, InLobby = true };
        Check(!RavenMBridge.Install(log), "unknown plugin must fall back to native");
        BepInEx.Bootstrap.Chainloader.PluginInfos.Add("RavenM", new BepInEx.Bootstrap.Info { Instance = l });
        Check(RavenMBridge.Install(log), "install");
        Check(Enter(l, 2) && !RavenMBridge.Native, "failed Steam join intercepted");
        Check(Enter(l, 1) && RavenMBridge.Native, "already hydrated host blocked");
        l.InLobby = false;
        RavenMBridge.Tick();
        Check(!RavenMBridge.Native && m.reloads == 0, "unnecessary reload");
        Catalog.HasDeferredPackages = true;
        Catalog.Loading = l.InLobby = true;
        Check(!Enter(l, 1) && !Enter(l, 1) && l.ActualLobbyID.m_SteamID == 71, "duplicate or early ready");
        RavenMBridge.Tick();
        Check(m.reloads == 0, "overlapping catalog and lobby loads");
        Catalog.Loading = false;
        RavenMBridge.Tick();
        RavenMBridge.Tick();
        Check(m.reloads == 1 && !l.LobbyDataReady && l.entries == 0, "host load timing");
        m.contentHasFinishedLoading = true;
        RavenMBridge.Tick();
        RavenMBridge.Tick();
        Check(l.LobbyDataReady && l.entries == 1, "missing or repeated callback");
        l.InLobby = false;
        RavenMBridge.Tick();
        Check(m.reloads == 2 && !RavenMBridge.Native, "host did not restore local catalog");
        m.contentHasFinishedLoading = Catalog.HasDeferredPackages = l.InLobby = true;
        Check(!Enter(l, 1), "cold host lost");
        RavenMBridge.Tick();
        l.InLobby = false;
        RavenMBridge.Tick();
        Check(RavenMBridge.Native && m.reloads == 3, "mixed loading after cancellation");
        m.contentHasFinishedLoading = true;
        RavenMBridge.Tick();
        Check(!RavenMBridge.Native && m.reloads == 4 && l.entries == 1, "cancel replayed a stale join");
        m.contentHasFinishedLoading = l.InLobby = true;
        l.IsLobbyOwner = false;
        Check(Enter(l, 1), "client intercepted");
        HarmonyLib.Harmony.Run("TriggerModRefresh", l);
        m.ReloadModContent();
        l.InLobby = false;
        l.LoadedServerMods = l.RequestModReload = m.contentHasFinishedLoading = true;
        RavenMBridge.Tick();
        Check(m.reloads == 5, "client restoration raced RavenM");
        l.LoadedServerMods = l.RequestModReload = false;
        m.ReloadModContent();
        RavenMBridge.Tick();
        Check(m.reloads == 6 && !RavenMBridge.Native, "double reload on client exit");
        RavenMBridge.Shutdown();
        Console.WriteLine("PASS RavenM host, cancellation, re-entry, client restoration, unsupported plugin");
    }
}
