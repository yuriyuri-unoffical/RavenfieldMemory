// Isolated CLR checks against the installed assemblies. Never call the native scene API.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using Lua;
using MoonSharp.Interpreter;
using RavenfieldMemory;

static class EventRootsChecks
{
    const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;

    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs ev) {
            foreach (string dir in args.Take(2))
            {
                string path = Path.Combine(dir, new AssemblyName(ev.Name).Name + ".dll");
                if (File.Exists(path)) return Assembly.LoadFrom(path);
            }
            return null;
        };
        try { Run(); }
        catch (Exception error)
        {
            for (var ex = error; ex != null; ex = ex.InnerException)
                Console.Error.WriteLine(ex.GetType().Name + " " + ex.Message);
            Environment.ExitCode = 1;
        }
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static T Wrapper<T>(bool alive) where T : class
    {
        var instance = (T)FormatterServices.GetUninitializedObject(typeof(T));
        // On this build IsNativeObjectAlive only compares m_CachedPtr against zero.
        // The marker is never dereferenced or handed to Unity.
        if (alive) typeof(UnityEngine.Object).GetField("m_CachedPtr", Hidden).SetValue(instance, new IntPtr(1));
        return instance;
    }

    static object Attach(ScriptEvent ev, WeakReference owner, DynValue data, bool subscribed)
    {
        var last = typeof(ScriptEvent).GetField("invokingListener", Hidden);
        var slot = Activator.CreateInstance(last.FieldType);
        last.FieldType.GetField("script").SetValue(slot, owner);
        last.FieldType.GetField("data").SetValue(slot, data);
        last.SetValue(ev, slot);
        if (subscribed)
            ((IList)typeof(ScriptEvent).GetField("eventListeners", Hidden).GetValue(ev)).Add(slot);
        return slot;
    }

    static void Expect(string line, string expected)
    {
        var tokens = line.Split(' ');
        foreach (var token in expected.Split(' '))
            Check(tokens.Contains(token), "Missing " + token + " in " + line);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Run()
    {
        Check(typeof(ScriptEvent).Module.ModuleVersionId == new Guid("01e42e23-7b0e-4530-876b-1f40739138ce"),
            "Unknown Assembly-CSharp");
        Expect(EventRoots.Capture(false), "evOk=0 evTrimmed=0");
        var vm = Wrapper<RavenscriptManager>(true);
        var manager = Wrapper<RavenscriptEvents>(true);
        var engine = Wrapper<ScriptEngine>(true);
        typeof(RavenscriptManager).GetField("_events", Hidden).SetValue(vm, manager);
        typeof(RavenscriptManager).GetField("_engine", Hidden).SetValue(vm, engine);
        RavenscriptManager.instance = vm;

        var table = new Table(null);
        var env = new Dictionary<int, Table> { { 9, table } };
        var loaded = new HashSet<string> { "a", "b", "c" };
        var paths = new Dictionary<int, string> { { 0, "a" }, { 1, "b" } };
        typeof(ScriptEngine).GetField("environments", Hidden).SetValue(engine, env);
        typeof(ScriptEngine).GetField("loadedSources", Hidden).SetValue(engine, loaded);
        typeof(ScriptEngine).GetField("sourcePaths", Hidden).SetValue(engine, paths);
        var rows = new List<WeakReference>();
        var stack = new Stack<ScriptEvent>();
        typeof(ScriptEventManager).GetField("events", Hidden).SetValue(manager, rows);
        typeof(ScriptEventManager).GetField("eventCallStack", Hidden).SetValue(manager, stack);
        var field = typeof(RavenscriptEvents).GetField("<onMatchEnd>k__BackingField", Hidden);
        var global = (ScriptEvent)Activator.CreateInstance(field.FieldType);
        field.SetValue(manager, global);
        var events = new[] { global, new ScriptEvent(), new ScriptEvent(), new ScriptEvent(),
            new ScriptEvent(), new ScriptEvent(), new ScriptEvent() };
        foreach (var ev in events) rows.Add(new WeakReference(ev));
        rows.Add(new WeakReference(null));

        var destroyed = Wrapper<ScriptedBehaviour>(false);
        var live = Wrapper<ScriptedBehaviour>(true);
        var payload = DynValue.NewTable(table);
        var detached = Attach(global, new WeakReference(null), payload, false);
        Attach(events[1], new WeakReference(destroyed), DynValue.NewNumber(1), false);
        Attach(events[2], new WeakReference(null), null, false);
        var attached = Attach(events[3], new WeakReference(destroyed), payload, true);
        var active = Attach(events[4], new WeakReference(live), payload, false);
        var missing = Attach(events[5], null, payload, false);
        var unknown = Attach(events[6], new WeakReference(table), payload, false);
        var last = typeof(ScriptEvent).GetField("invokingListener", Hidden);
        var scan = typeof(EventRoots).GetMethod("Scan", BindingFlags.Static | BindingFlags.NonPublic);
        Func<string> menu = delegate { return (string)scan.Invoke(null, new object[] { manager, engine, true }); };
        const string initial = "evOk=1 evRows=8 evGone=1 evGlobal=1 evOther=6 evEmpty=6 evUnknown=2 evListeners=1 " +
            "lastDead=3 lastGlobal=1 lastOther=2 lastDataRef=2 lastGlobalData=1 lastOtherData=1 " +
            "lastDataTable=1 lastDataNumber=1 lastDataString=0 luaEnv=1 luaLoaded=3 luaPaths=2";
        Expect(EventRoots.Capture(false), initial + " evTrimAllowed=0 evTrimmed=0");
        stack.Push(global);
        stack.Push(global);
        Expect(menu(), initial + " evDepth=2 evTrimAllowed=0 evTrimmed=0");
        stack.Pop();
        Expect(menu(), initial + " evDepth=1 evTrimAllowed=0 evTrimmed=0");
        stack.Pop();
        Expect(menu(), initial + " evDepth=0 evTrimAllowed=1 evTrimmed=3");
        Check(events.Take(3).All(ev => last.GetValue(ev) == null), "Detached slots survived");
        Check(ReferenceEquals(last.GetValue(events[3]), attached) && ReferenceEquals(last.GetValue(events[4]), active) &&
            ReferenceEquals(last.GetValue(events[5]), missing) && ReferenceEquals(last.GetValue(events[6]), unknown),
            "A protected slot changed");
        Check(ReferenceEquals(last.FieldType.GetField("data").GetValue(detached), payload) &&
            ReferenceEquals(payload.Table, env[9]) && loaded.SetEquals(new[] { "a", "b", "c" }) &&
            paths[0] == "a" && paths[1] == "b", "Shared script state changed");
        Expect(menu(), "evRows=8 evListeners=1 lastDead=0 lastDataRef=0 evTrimmed=0");
        rows.Add(new WeakReference(global));
        Attach(global, new WeakReference(null), DynValue.Nil, false);
        Expect(menu(), "evRows=9 evGlobal=2 lastDead=2 lastDataRef=2 lastDataNil=2 evTrimmed=1");
        GC.KeepAlive(destroyed);
        GC.KeepAlive(live);
        GC.KeepAlive(events);
        Console.WriteLine("PASS Lua event ownership, data types, cache counts, reentry, protected slots and repeated cleanup");
    }
}
