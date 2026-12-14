using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RavenfieldMemory;

// Standalone substitutes. Destroyed Unity wrappers are still CLR references.
namespace UnityEngine
{
    public class Object
    {
        public bool Destroyed;
        public static implicit operator bool(Object item)
        {
            return !ReferenceEquals(item, null) && !item.Destroyed;
        }
    }
}

public static class LocalPlayer
{
    public static UnityEngine.Object actor, controller;
}

public static class GameModeBase
{
    public static UnityEngine.Object activeGameMode;
}

public class ActorManager : UnityEngine.Object
{
    public static ActorManager instance;
    public List<UnityEngine.Object> actors = new List<UnityEngine.Object>();
    public object aiActorControllers = new object(), actorData = new object(), vehicles = new object();
    public UnityEngine.Object[] spawnPoints = { new UnityEngine.Object() };
    public object actorsDistance = new object(), actorsCanSeeEachOther = new object();
    public object nextTarget = new object(), pendingNextTarget = new object();
}

public class PathfindingManager : UnityEngine.Object
{
    public static PathfindingManager instance;
    public Dictionary<RecastGraph, object> graphToBox;
}

public class Tile { public object[] nodes = { new object() }; }
public class MeshBase { protected Tile[] tiles = { null, new Tile() }; }
public class RecastGraph : MeshBase { }
public class AstarData { public RecastGraph[] graphs = { new RecastGraph() }; }
public class AstarPath : UnityEngine.Object
{
    public static AstarPath active;
    public object data = new AstarData();
}

namespace Lua
{
    public class ScriptEvent { }
    public class ScriptEventManager : UnityEngine.Object
    {
        readonly List<WeakReference> events = new List<WeakReference>();
        public void Register(ScriptEvent item) { events.Add(new WeakReference(item)); }
    }
    public class RavenscriptEvents : ScriptEventManager
    {
        public ScriptEvent Global { get; private set; }
        public RavenscriptEvents()
        {
            Global = new ScriptEvent();
            Register(Global);
        }
    }
    public class RavenscriptManager : UnityEngine.Object
    {
        public static RavenscriptManager instance;
        public static RavenscriptEvents events;
    }
}

internal static class SceneCohortsChecks
{
    static void Expect(string line, string key, int value)
    {
        var values = new Dictionary<string, int>();
        foreach (string token in line.Split(' '))
        {
            string[] pair = token.Split('=');
            if (pair.Length != 2) throw new FormatException(token);
            values.Add(pair[0], int.Parse(pair[1]));
        }
        if (values[key] != value) throw new Exception(key + " expected " + value + " in " + line);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Capture(SceneCohorts history)
    {
        var manager = ActorManager.instance = new ActorManager();
        LocalPlayer.actor = new UnityEngine.Object();
        LocalPlayer.controller = new UnityEngine.Object();
        manager.actors.Add(LocalPlayer.actor);
        manager.actors.Add(new UnityEngine.Object());
        manager.actors.Add(new UnityEngine.Object { Destroyed = true });
        GameModeBase.activeGameMode = new UnityEngine.Object();
        PathfindingManager.instance = new PathfindingManager();
        AstarPath.active = new AstarPath();
        Lua.RavenscriptManager.instance = new Lua.RavenscriptManager();
        var events = Lua.RavenscriptManager.events = new Lua.RavenscriptEvents();
        var extra = new Lua.ScriptEvent();
        events.Register(extra);
        events.Register(extra);
        events.Register(null);
        string first = history.Track(1);
        Expect(first, "cohortErrors", 0);
        Expect(first, "cohortNowContainer", 9);
        Expect(first, "cohortNowActor", 1);
        Expect(first, "cohortNowPlayer", 2);
        Expect(first, "cohortNowScene", 5);
        Expect(first, "cohortNowGraph", 1);
        Expect(first, "cohortNowNode", 1);
        Expect(first, "cohortNowEvent", 1);
        Expect(first, "cohortNowN", 20);
        Expect(first, "cohortNowLive", 20);
        Expect(first, "cohortNowShell", 0);
        if (first != history.Track(1)) throw new Exception("duplicate round");
        manager.actors[1].Destroyed = true;
        string second = history.Track(3);
        Expect(second, "cohortPrevShell", 1);
        Expect(second, "cohortPrevLive", 20);
        Expect(second, "cohortNowN", 0);
        if (second != history.Track(2)) throw new Exception("out of order");
        AstarPath.active = new AstarPath { data = new object() };
        string third = history.Track(4);
        Expect(third, "cohortOldShell", 1);
        Expect(third, "cohortErrors", 1);
        Expect(third, "cohortNowScene", 1);
        GC.KeepAlive(extra);
        ActorManager.instance = null;
        LocalPlayer.actor = LocalPlayer.controller = GameModeBase.activeGameMode = null;
        PathfindingManager.instance = null;
        AstarPath.active = null;
        Lua.RavenscriptManager.instance = null;
        Lua.RavenscriptManager.events = null;
    }

    static void Main()
    {
        var history = new SceneCohorts();
        Expect(history.Track(0), "cohortRounds", 0);
        Capture(history);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        string released = history.Snapshot();
        Expect(released, "cohortOldN", 20);
        Expect(released, "cohortOldLive", 0);
        Expect(released, "cohortOldShell", 0);
        Expect(released, "cohortNowLive", 0);
        for (int i = 5; i <= 10; i++) history.Track(i);
        string last = history.Snapshot();
        Expect(last, "cohortRounds", 6);
        Expect(last, "cohortRound", 10);
        Expect(last, "cohortOldN", 0);
        Expect(last, "cohortErrors", 0);
        Console.WriteLine("PASS scene cohorts, identity, destroyed shells, binding failure, weak collection and bounded history");
    }
}
