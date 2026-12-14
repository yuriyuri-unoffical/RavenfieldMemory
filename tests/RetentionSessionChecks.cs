using System;
using System.Collections.Generic;
using RavenfieldMemory;

namespace BepInEx.Logging
{
    sealed class ManualLogSource
    {
        public readonly List<string> Lines = new List<string>();
        public void LogInfo(string message) { Lines.Add(message); }
    }
}
namespace UnityEngine.Profiling
{
    static class Profiler { public static long GetMonoUsedSizeLong() { return 42; } }
}
namespace UnityEngine.SceneManagement
{
    struct Scene { public int handle; }
    static class SceneManager
    {
        public static int sceneCount = 1, handle = 1;
        public static Scene GetActiveScene() { return new Scene { handle = handle }; }
    }
}
class GameManager
{
    public static GameManager instance = new GameManager();
    public bool ingame;
    public static bool menu;
    public static bool IsInMainMenu() { return menu; }
    public static implicit operator bool(GameManager g) { return g != null; }
}
namespace RavenfieldMemory
{
    class SceneCohorts
    {
        public string Track(int round) { return "tracked=" + round; }
        public string Snapshot() { return "snapshot"; }
    }
    class PathBuffers
    {
        public string Capture(bool track, bool edit) { return track ? "trackedBuffer" : (edit ? "trimBuffer" : "observeBuffer"); }
    }
    class PathPools
    {
        public static string Capture(bool edit) { return edit ? "trimPool" : "observePool"; }
    }
    class EventRoots
    {
        public static string Capture(bool edit) { return edit ? "trimEvent" : "observeEvent"; }
    }
}
static class RetentionSessionChecks
{
    static BepInEx.Logging.ManualLogSource log = new BepInEx.Logging.ManualLogSource();
    static int Count(string s) { return log.Lines.FindAll(x => x.Contains(s)).Count; }
    static void Check(bool ok) { if (!ok) throw new Exception("Retention session invariant"); }
    static void Main()
    {
        GameManager.menu = true;
        var session = new RetentionSession(log, true, true, true, true, true);
        session.Tick("menu", 6, 6);
        Check(log.Lines.Count == 0);
        session.Tick("match", 10, 1);
        session.Tick("match", 20, 11);
        session.Tick("match", 30, 21);
        Check(Count("tracked=1") == 1 && Count("trackedBuffer") == 1 && Count("trim") == 0);
        session.Tick("changing", 32, 1);
        session.Tick("menu", 34, 1);
        UnityEngine.SceneManagement.SceneManager.sceneCount = 2;
        session.Tick("menu", 40, 6);
        UnityEngine.SceneManagement.SceneManager.sceneCount = 1;
        GameManager.instance.ingame = true;
        session.Tick("menu", 41, 7);
        GameManager.instance.ingame = false;
        GameManager.menu = false;
        session.Tick("menu", 42, 8);
        Check(Count("trim") == 0);
        GameManager.menu = true;
        session.Tick("menu", 43, 9);
        session.Tick("menu", 44, 10);
        Check(Count("trim") == 3 && Count("RetentionGC") == 0);
        session.Tick("changing", 44.5f, 0);
        session.Tick("menu", 53, 7);
        Check(Count("RetentionGC") == 0);
        session.Tick("match", 60, 1);
        session.Tick("menu", 70, 6);
        session.Tick("menu", 72, 8);
        session.Tick("menu", 79, 15);
        Check(Count("RetentionGC") == 1 && Count("trimBuffer") == 1 && Count("trimPool") == 2 && Count("trimEvent") == 2);
        log.Lines.Clear();
        session = new RetentionSession(log, true, false, false, false, false);
        session.Tick("match", 110, 10);
        session.Tick("menu", 121, 6);
        session.Tick("menu", 124, 9);
        Check(Count("trim") == 0 && Count("RetentionGC") == 0 && Count("snapshot") == 2);
        session.Tick("match", 147, 14);
        session.Tick("menu", 150, 1);
        session.Tick("match", 170, 12);
        Check(Count("tracked=3") == 1 && Count("trackedBuffer") == 3);
        UnityEngine.SceneManagement.SceneManager.handle = 2;
        session.Tick("match", 193, 15);
        Check(Count("tracked=4") == 1 && Count("trackedBuffer") == 4);
        Console.WriteLine("PASS retention transitions, observe, startup, cancelled return, short round and single collection");
    }
}
