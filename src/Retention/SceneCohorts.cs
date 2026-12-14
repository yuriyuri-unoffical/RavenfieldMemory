using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using UnityObject = UnityEngine.Object;

namespace RavenfieldMemory
{
    // Main thread only. A sample's age is the first observation within
    // the retained window. Survival alone does not establish a leak.
    internal sealed class SceneCohorts
    {
        const int Window = 6;
        const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        enum Kind { Container, Actor, Player, Scene, Graph, Node, Event }
        static readonly string[] Names = Enum.GetNames(typeof(Kind));
        readonly List<Round> rounds = new List<Round>(Window);

        struct Sample
        {
            internal Kind Kind;
            internal WeakReference Weak;
        }

        sealed class Round
        {
            internal int Number, Errors;
            internal readonly List<Sample> Samples = new List<Sample>(64);
        }

        void Add(Round current, Kind kind, object value)
        {
            if (value == null) return;
            UnityObject unity = value as UnityObject;
            if (!ReferenceEquals(unity, null) && !unity) return;
            // Unity equality merges destroyed objects. Compare managed identity
            // instead. Shared objects belong to their earliest observed round.
            foreach (Round round in rounds)
                foreach (Sample item in round.Samples)
                    if (ReferenceEquals(item.Weak.Target, value)) return;
            current.Samples.Add(new Sample { Kind = kind, Weak = new WeakReference(value) });
        }

        static object Read(object owner, string field)
        {
            if (owner == null) return null;
            FieldInfo info = owner.GetType().GetField(field, Fields);
            if (info == null) throw new MissingFieldException(field);
            return info.GetValue(owner);
        }

        void Actors(Round current)
        {
            Add(current, Kind.Player, LocalPlayer.actor);
            Add(current, Kind.Player, LocalPlayer.controller);
            Add(current, Kind.Scene, GameModeBase.activeGameMode);
            var manager = ActorManager.instance;
            if (!manager) return;
            Add(current, Kind.Scene, manager);
            Add(current, Kind.Container, manager.actors);
            Add(current, Kind.Container, manager.aiActorControllers);
            Add(current, Kind.Container, manager.actorData);
            Add(current, Kind.Container, manager.vehicles);
            Add(current, Kind.Container, manager.spawnPoints);
            if (manager.actors != null)
                for (int i = 0; i < Math.Min(16, manager.actors.Count); i++)
                    Add(current, Kind.Actor, manager.actors[i]);
            if (manager.spawnPoints != null)
                for (int i = 0; i < Math.Min(4, manager.spawnPoints.Length); i++)
                    Add(current, Kind.Scene, manager.spawnPoints[i]);
            Add(current, Kind.Container, Read(manager, "actorsDistance"));
            Add(current, Kind.Container, Read(manager, "actorsCanSeeEachOther"));
            Add(current, Kind.Container, Read(manager, "nextTarget"));
            Add(current, Kind.Container, Read(manager, "pendingNextTarget"));
        }

        void Navigation(Round current)
        {
            var manager = PathfindingManager.instance;
            if (!manager) return;
            Add(current, Kind.Scene, manager);
            // Resolve the already referenced A* assembly without adding a
            // game-version-specific build dependency. Never invoke GetNodes.
            Type graphType = typeof(PathfindingManager).GetField("graphToBox").FieldType.GetGenericArguments()[0];
            Type astar = graphType.Assembly.GetType("AstarPath", true);
            object active = astar.GetField("active").GetValue(null);
            if (!(active as UnityObject)) return;
            Add(current, Kind.Scene, active);
            Array graphs = Read(Read(active, "data"), "graphs") as Array;
            if (graphs == null) return;
            for (int g = 0; g < Math.Min(4, graphs.Length); g++)
            {
                object graph = graphs.GetValue(g);
                Add(current, Kind.Graph, graph);
                if (!graphType.IsInstanceOfType(graph)) continue;
                Array tiles = Read(graph, "tiles") as Array;
                if (tiles == null) continue;
                int sampled = 0;
                for (int t = 0; t < Math.Min(64, tiles.Length) && sampled < 4; t++)
                {
                    Array nodes = Read(tiles.GetValue(t), "nodes") as Array;
                    if (nodes == null || nodes.Length == 0) continue;
                    Add(current, Kind.Node, nodes.GetValue(0));
                    sampled++;
                }
            }
        }

        void Events(Round current)
        {
            if (!Lua.RavenscriptManager.instance) return;
            var manager = Lua.RavenscriptManager.events;
            if (!manager) return;
            var field = typeof(Lua.ScriptEventManager).GetField("events", Fields);
            var registered = (List<WeakReference>)field.GetValue(manager);
            if (registered == null) return;
            // Read backing fields, never call script properties or mutate the
            // game's weak list. Most recently registered events are at the end.
            var globals = new List<object>();
            foreach (FieldInfo info in typeof(Lua.RavenscriptEvents).GetFields(Fields))
                if (typeof(Lua.ScriptEvent).IsAssignableFrom(info.FieldType))
                    globals.Add(info.GetValue(manager));
            if (globals.Count == 0) throw new MissingFieldException();
            int count = 0;
            for (int i = registered.Count - 1; i >= Math.Max(0, registered.Count - 128) && count < 16; i--)
            {
                var item = registered[i];
                var target = item == null ? null : item.Target as Lua.ScriptEvent;
                if (target == null) continue;
                bool global = false;
                foreach (object value in globals)
                    if (ReferenceEquals(value, target)) { global = true; break; }
                if (global) continue;
                Add(current, Kind.Event, target);
                count++;
            }
        }

        internal string Track(int round)
        {
            if (round <= 0 || (rounds.Count > 0 && rounds[rounds.Count - 1].Number >= round))
                return Snapshot();
            if (rounds.Count == Window) rounds.RemoveAt(0);
            var current = new Round { Number = round };
            rounds.Add(current);
            // A changed optional binding must not disable other categories.
            try { Actors(current); } catch (Exception) { current.Errors++; }
            try { Navigation(current); } catch (Exception) { current.Errors++; }
            try { Events(current); } catch (Exception) { current.Errors++; }
            return Snapshot();
        }

        static void Put(StringBuilder output, string key, int value)
        {
            if (output.Length != 0) output.Append(' ');
            output.Append(key).Append('=').Append(value.ToString(CultureInfo.InvariantCulture));
        }

        void Append(StringBuilder output, string prefix, int start, int end)
        {
            int total = 0, live = 0, shells = 0;
            int[] counts = new int[Names.Length];
            for (int i = start; i < end; i++)
            {
                foreach (Sample item in rounds[i].Samples)
                {
                    total++;
                    object target = item.Weak.Target;
                    if (target == null) continue;
                    live++;
                    counts[(int)item.Kind]++;
                    UnityObject unity = target as UnityObject;
                    if (!ReferenceEquals(unity, null) && !unity) shells++;
                }
            }
            Put(output, prefix + "N", total);
            Put(output, prefix + "Live", live);
            Put(output, prefix + "Shell", shells);
            for (int i = 0; i < Names.Length; i++)
                Put(output, prefix + Names[i], counts[i]);
        }

        internal string Snapshot()
        {
            int n = rounds.Count, errors = 0;
            foreach (Round round in rounds) errors += round.Errors;
            var output = new StringBuilder(640);
            Put(output, "cohortRound", n == 0 ? 0 : rounds[n - 1].Number);
            Put(output, "cohortRounds", n);
            Put(output, "cohortErrors", errors);
            Append(output, "cohortNow", Math.Max(0, n - 1), n);
            Append(output, "cohortPrev", Math.Max(0, n - 2), Math.Max(0, n - 1));
            Append(output, "cohortOld", 0, Math.Max(0, n - 2));
            return output.ToString();
        }
    }
}
