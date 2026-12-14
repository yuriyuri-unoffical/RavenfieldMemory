using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Lua;
using MoonSharp.Interpreter;

namespace RavenfieldMemory
{
    internal static class EventRoots
    {
        const BindingFlags Fields = BindingFlags.Instance | BindingFlags.DeclaredOnly |
            BindingFlags.Public | BindingFlags.NonPublic;

        // Main thread only. The caller requests trimming once after a settled menu return.
        internal static string Capture(bool trim)
        {
            try
            {
                if (!RavenscriptManager.instance || !RavenscriptManager.events || !RavenscriptManager.engine)
                    return "evOk=0 evTrimmed=0";
                bool menu = trim && GameManager.instance && !GameManager.instance.ingame && GameManager.IsInMainMenu();
                return Scan(RavenscriptManager.events, RavenscriptManager.engine, menu);
            }
            catch { return "evOk=0 evTrimmed=-1"; }
        }

        static T Read<T>(Type owner, object instance, string field)
        {
            return (T)owner.GetField(field, Fields).GetValue(instance);
        }

        // UnsafeInvoke leaves the most recent listener behind. A detached listener
        // can still be in use while the event stack unwinds, including on reentry.
        sealed class Slots
        {
            readonly FieldInfo last = typeof(ScriptEvent).GetField("invokingListener", Fields);
            readonly FieldInfo listeners = typeof(ScriptEvent).GetField("eventListeners", Fields);
            readonly FieldInfo script, data;

            internal Slots()
            {
                script = last.FieldType.GetField("script", Fields);
                data = last.FieldType.GetField("data", Fields);
            }

            internal object DetachedDead(ScriptEvent ev, out int count, ref int unknown)
            {
                var list = (IList)listeners.GetValue(ev);
                count = list.Count;
                var slot = last.GetValue(ev);
                if (slot == null) return null;
                for (int i = 0; i < count; i++)
                    if (ReferenceEquals(slot, list[i])) return null;
                var weak = script.GetValue(slot) as WeakReference;
                if (weak == null) { unknown++; return null; }
                object target = weak.Target;
                if (target == null) return slot;
                if (!(target is ScriptedBehaviour)) { unknown++; return null; }
                return (ScriptedBehaviour)target ? null : slot;
            }

            internal DynValue Data(object slot) { return (DynValue)data.GetValue(slot); }

            internal bool Clear(ScriptEvent ev, object slot, Stack<ScriptEvent> stack)
            {
                int count, unknown = 0;
                if (stack.Count != 0 || !ReferenceEquals(DetachedDead(ev, out count, ref unknown), slot)) return false;
                last.SetValue(ev, null);
                return true;
            }
        }

        // No retained references between snapshots. Counts describe registration
        // rows before any edits. The game's coroutine prunes expired weak rows.
        static string Scan(RavenscriptEvents manager, ScriptEngine engine, bool menu)
        {
            var rows = Read<List<WeakReference>>(typeof(ScriptEventManager), manager, "events");
            var stack = Read<Stack<ScriptEvent>>(typeof(ScriptEventManager), manager, "eventCallStack");
            var globals = new HashSet<ScriptEvent>();
            foreach (var field in typeof(RavenscriptEvents).GetFields(Fields))
                if (typeof(ScriptEvent).IsAssignableFrom(field.FieldType))
                {
                    var ev = (ScriptEvent)field.GetValue(manager);
                    if (ev != null) globals.Add(ev);
                }

            // HashSet<string> does not implement the non-generic ICollection on this build.
            int env = Read<Dictionary<int, Table>>(typeof(ScriptEngine), engine, "environments").Count;
            int loaded = Read<HashSet<string>>(typeof(ScriptEngine), engine, "loadedSources").Count;
            int paths = Read<Dictionary<int, string>>(typeof(ScriptEngine), engine, "sourcePaths").Count;
            bool allow = menu && stack.Count == 0 &&
                typeof(ScriptEvent).Module.ModuleVersionId == new Guid("01e42e23-7b0e-4530-876b-1f40739138ce");
            var pending = allow ? new List<KeyValuePair<ScriptEvent, object>>() : null;
            var slots = new Slots();
            var types = new int[Enum.GetNames(typeof(DataType)).Length];
            int gone = 0, global = 0, other = 0, empty = 0, listeners = 0, unknown = 0;
            int dead = 0, globalDead = 0, data = 0, globalData = 0, trimmed = 0;
            foreach (var row in rows)
            {
                if (row == null) { unknown++; continue; }
                object target = row.Target;
                if (target == null) { gone++; continue; }
                var ev = target as ScriptEvent;
                if (ev == null) { unknown++; continue; }
                bool shared = globals.Contains(ev);
                if (shared) global++; else other++;
                int count;
                object slot = slots.DetachedDead(ev, out count, ref unknown);
                listeners += count;
                if (count == 0) empty++;
                if (slot == null) continue;
                dead++;
                if (shared) globalDead++;
                var value = slots.Data(slot);
                if (value != null)
                {
                    data++;
                    if (shared) globalData++;
                    int index = (int)value.Type;
                    if ((uint)index >= (uint)types.Length) { unknown++; continue; }
                    types[index]++;
                }
                if (allow) pending.Add(new KeyValuePair<ScriptEvent, object>(ev, slot));
            }

            // Count every row first, including duplicates. Recheck each slot so a
            // duplicate registration cannot clear or count the same pointer twice.
            // Never edit the listener, Lua data, registry, subscriptions or VM.
            if (allow)
                foreach (var item in pending)
                    if (slots.Clear(item.Key, item.Value, stack)) trimmed++;

            var line = new StringBuilder("evOk=1 evRows=" + rows.Count + " evGone=" + gone +
                " evGlobal=" + global + " evOther=" + other + " evEmpty=" + empty +
                " evListeners=" + listeners + " evDepth=" + stack.Count + " evUnknown=" + unknown +
                " lastDead=" + dead + " lastGlobal=" + globalDead + " lastOther=" + (dead - globalDead) +
                " lastDataRef=" + data + " lastGlobalData=" + globalData + " lastOtherData=" + (data - globalData));
            for (int i = 0; i < types.Length; i++)
                line.Append(" lastData").Append((DataType)i).Append('=').Append(types[i]);
            return line.Append(" luaEnv=").Append(env).Append(" luaLoaded=").Append(loaded)
                .Append(" luaPaths=").Append(paths).Append(" evTrimAllowed=").Append(allow ? 1 : 0)
                .Append(" evTrimmed=").Append(trimmed).ToString();
        }
    }
}
