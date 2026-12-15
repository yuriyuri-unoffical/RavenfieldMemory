using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

namespace RavenfieldMemory
{
    internal static class Icons
    {
        const string Id = "org.ravenfield.memory.icons";
        static Harmony patches;
        static BaseUnityPlugin owner;
        static ManualLogSource logger;
        static FieldInfo panel;
        static bool nonReadable, deferred, replay;
        static int queued, loaded, pickers, errors, lastFrame = -1;
        static ConditionalWeakTable<ModInformation, Ticket> waiting;

        sealed class Ticket
        {
            internal FileInfo File;
            internal object Content;
            internal Texture2D Previous;
            internal bool Recovering;
        }

        static MethodInfo Target(Type type, string method, Type returns, params Type[] args)
        {
            if (type == null) throw new MissingMemberException();
            MethodInfo target = AccessTools.DeclaredMethod(type, method, args);
            if (target == null || target.ReturnType != returns) throw new MissingMethodException();
            var existing = Harmony.GetPatchInfo(target);
            if (existing != null && existing.Owners.Count != 0) throw new InvalidOperationException();
            return target;
        }

        internal static MethodInfo TextureLoader()
        {
            var routine = AccessTools.DeclaredMethod(typeof(ModManager), "LoadTextureFileRoutine",
                new[] { typeof(FileInfo), typeof(ModInformation) });
            if (routine == null || routine.IsStatic || routine.ReturnType != typeof(System.Collections.IEnumerator))
                throw new MissingMethodException("LoadTextureFileRoutine iterator");
            var move = AccessTools.EnumeratorMoveNext(routine);
            if (move == null || move.IsStatic || move.DeclaringType.DeclaringType != typeof(ModManager) ||
                move != Target(move.DeclaringType, "MoveNext", typeof(bool)))
                throw new MissingMethodException("LoadTextureFileRoutine.MoveNext");
            return move;
        }

        internal static void Install(BaseUnityPlugin host, ManualLogSource log, bool release, bool defer)
        {
            if (patches != null || !host || (!release && !defer)) return;
            owner = host;
            logger = log;
            queued = loaded = pickers = errors = 0;
            waiting = new ConditionalWeakTable<ModInformation, Ticket>();
            try
            {
                if (!StartupPolicy.PatchBuild(typeof(ModManager).Module.ModuleVersionId)) throw new NotSupportedException();
                var move = TextureLoader();
                var request = Target(typeof(ModManager), "LoadTextureFile", typeof(void), typeof(FileInfo), typeof(ModInformation));
                if (!request.IsStatic) throw new InvalidOperationException();
                patches = new Harmony(Id);
                if (release)
                {
                    patches.Patch(move, transpiler: new HarmonyMethod(typeof(Icons), "Rewrite"));
                    nonReadable = true;
                }
                if (defer)
                {
                    var setup = Target(typeof(ModInformation), "SetupPanel", typeof(void), typeof(ModPanel));
                    var picker = Target(typeof(PickerEntryObject), "SetPreviewImageToModIcon", typeof(void));
                    panel = AccessTools.Field(typeof(ModInformation), "panel");
                    if (panel == null || panel.FieldType != typeof(ModPanel)) throw new MissingFieldException();
                    patches.Patch(setup, postfix: new HarmonyMethod(typeof(Icons), "Bind"));
                    patches.Patch(picker, prefix: new HarmonyMethod(typeof(Icons), "Picker"));
                    // Suppress a request only once both consumers are available.
                    patches.Patch(request, prefix: new HarmonyMethod(typeof(Icons), "Queue"));
                    deferred = true;
                }
                log.LogInfo("Icons release=" + nonReadable + " defer=" + deferred);
            }
            catch (Exception ex)
            {
                Shutdown();
                if (log != null) log.LogWarning("Icon hooks unavailable. Original loading retained. " + ex.GetType().Name);
                throw;
            }
        }

        internal static string Summary()
        {
            return "iconsDeferred=" + queued + " panelRequests=" + loaded +
                " pickerRequests=" + pickers + " iconErrors=" + errors;
        }

        internal static void Shutdown()
        {
            owner = null;
            deferred = nonReadable = false;
            waiting = null;
            panel = null;
            try { if (patches != null) patches.UnpatchSelf(); }
            catch (Exception ex) { Warn(ex); }
            patches = null;
            logger = null;
        }

        static void Warn(Exception ex)
        {
            if (++errors <= 4 && logger != null)
                logger.LogWarning("Icon fallback " + ex.GetType().Name);
        }

        internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var get = AccessTools.Method(typeof(UnityWebRequestTexture), "GetTexture", new[] { typeof(string) });
            var field = AccessTools.Field(typeof(ModInformation), "iconTexture");
            var content = AccessTools.Method(typeof(DownloadHandlerTexture), "GetContent", new[] { typeof(UnityWebRequest) });
            if (get == null || !get.IsStatic || get.ReturnType != typeof(UnityWebRequest) ||
                field == null || field.IsStatic || field.FieldType != typeof(Texture2D) || content == null)
                throw new InvalidOperationException("Missing icon loader members");
            int call = -1, store = -1;
            for (int i = 0; i < code.Count; i++)
            {
                if (code[i].Calls(get))
                {
                    if (call >= 0) throw new InvalidOperationException();
                    call = i;
                }
                if (code[i].opcode == OpCodes.Stfld && Equals(code[i].operand, field))
                {
                    if (store >= 0) throw new InvalidOperationException("Ambiguous icon store");
                    store = i;
                }
            }
            if (call < 0 || code[call].opcode != OpCodes.Call || store <= call + 1 || !code[store - 1].Calls(content))
                throw new InvalidOperationException("Unexpected icon decode");
            code[call] = new CodeInstruction(code[call]) { operand = AccessTools.Method(typeof(Icons), "DisplayRequest") };
            return code;
        }

        public static UnityWebRequest DisplayRequest(string raw)
        {
            if (nonReadable)
            {
                try
                {
                    string url = IconPath.LocalUrl(raw);
                    if (url != null) return UnityWebRequestTexture.GetTexture(url, true);
                }
                catch (Exception ex) { Warn(ex); }
            }
            return UnityWebRequestTexture.GetTexture(raw);
        }

        static bool Queue(FileInfo __0, ModInformation __1)
        {
            if (!deferred || !owner || replay || __1 == null) return true;
            waiting.Remove(__1);
            try
            {
                if (__0 == null || __1.content == null || __1.content.allContent == null ||
                    !String.Equals(__0.Name, "icon.png", StringComparison.OrdinalIgnoreCase) ||
                    !IconPath.IsLocal(__0.FullName) || !__0.Exists || __0.Length <= 0 || __0.Length > IconPath.Limit) return true;
                foreach (var file in __1.content.allContent)
                    if (file == null || IconPath.IsMap(file.Extension)) return true;
                // Workshop mods start with a live 4x4 placeholder. Only replace
                // the same reference we observed, never a later user texture.
                var ticket = new Ticket { File = __0, Content = __1.content, Previous = __1.iconTexture };
                waiting.Add(__1, ticket);
                var target = panel.GetValue(__1) as ModPanel;
                if (target) Attach(__1, target);
                queued++;
                return false;
            }
            catch (Exception ex) { waiting.Remove(__1); Warn(ex); return true; }
        }

        static void Bind(ModInformation __instance, ModPanel __0)
        {
            if (!deferred || !owner || !__0) return;
            try { Attach(__instance, __0); }
            catch (Exception ex) { Warn(ex); Resolve(__instance, true); }
        }

        static void Attach(ModInformation mod, ModPanel target)
        {
            var row = target.GetComponent<IconRow>();
            Ticket ticket;
            if (!waiting.TryGetValue(mod, out ticket))
            {
                if (row) row.ResetBinding();
                return;
            }
            if (!row) row = target.gameObject.AddComponent<IconRow>();
            row.Bind(mod, target);
        }

        static void Picker(PickerEntryObject __instance)
        {
            if (!deferred || !owner) return;
            try
            {
                var entry = __instance.entryData;
                if (entry == null) return;
                var mod = entry.GetMod();
                Ticket ticket;
                if (!Resolve(mod, true) && waiting.TryGetValue(mod, out ticket))
                    owner.StartCoroutine(RefreshPicker(mod, ticket, __instance, entry));
            }
            catch (Exception ex) { Warn(ex); }
        }

        // A picker needs dimensions before it returns. List rows share a single
        // decode per frame. No background completion can race a panel rebind.
        internal static bool Resolve(ModInformation mod, bool immediate)
        {
            Ticket ticket;
            if (!deferred || !owner || mod == null || !waiting.TryGetValue(mod, out ticket)) return true;
            if (ticket.Recovering) return false;
            if (!immediate && lastFrame == Time.frameCount) return false;
            waiting.Remove(mod);
            if (!ReferenceEquals(mod.content, ticket.Content) ||
                !ReferenceEquals(mod.iconTexture, ticket.Previous)) return true;
            if (immediate) pickers++;
            else { lastFrame = Time.frameCount; loaded++; }
            Texture2D texture = null;
            try
            {
                byte[] data = IconPath.Read(ticket.File.FullName);
                if (data == null) throw new IOException();
                // Unknown encodings and unusually large images stay on Unity's
                // asynchronous path. Never send them to the synchronous decoder.
                if (!IconPath.CanDecode(data)) return Recover(mod, ticket, false);
                if (data.Length >= 3 && data[0] == 'G' && data[1] == 'I' && data[2] == 'F')
                    texture = FirstFrame(data);
                else
                {
                    // Match the game's single-level request. Auto-generated mips
                    // change bilinear results when the menu downscales an icon.
                    texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                    if (!ImageConversion.LoadImage(texture, data, nonReadable)) throw new InvalidDataException();
                }
                if (!texture) throw new InvalidDataException();
                mod.iconTexture = texture;
                texture = null; // ownership now belongs to the game
                RefreshPanel(mod, ticket);
            }
            catch (Exception ex)
            {
                Warn(ex);
                if (texture) UnityEngine.Object.Destroy(texture);
                if (ReferenceEquals(mod.iconTexture, ticket.Previous))
                    return Recover(mod, ticket, ex is IOException);
            }
            return true;
        }

        static void RefreshPanel(ModInformation mod, Ticket ticket)
        {
            var current = panel.GetValue(mod) as ModPanel;
            if (!current) return;
            var row = current.GetComponent<IconRow>();
            if (row && row.Owns(mod) && current.image &&
                (!current.image.texture || current.image.texture == ticket.Previous))
                current.SetIconTexture(mod.iconTexture);
        }

        static bool Current(ModInformation mod, Ticket ticket)
        {
            Ticket current;
            if (!deferred || !owner || !waiting.TryGetValue(mod, out current) ||
                !ReferenceEquals(ticket, current)) return false;
            if (ReferenceEquals(mod.content, ticket.Content)) return true;
            waiting.Remove(mod);
            return false;
        }

        static bool Recover(ModInformation mod, Ticket ticket, bool delay)
        {
            if (!owner || !ModManager.instance) return true;
            try
            {
                ticket.Recovering = true;
                waiting.Add(mod, ticket);
                owner.StartCoroutine(WatchOriginal(mod, ticket, delay));
                return false;
            }
            catch (Exception retry) { Warn(retry); if (Current(mod, ticket)) waiting.Remove(mod); return true; }
        }

        // The game only writes iconTexture when its request finishes. A row
        // which was already bound must be refreshed separately. Never update a
        // reused row, or hold on to an unsuccessful request indefinitely.
        static System.Collections.IEnumerator WatchOriginal(ModInformation mod, Ticket ticket, bool delay)
        {
            if (delay) yield return new WaitForSecondsRealtime(0.3f);
            if (!Current(mod, ticket)) yield break;
            if (!ReferenceEquals(mod.iconTexture, ticket.Previous)) { waiting.Remove(mod); yield break; }
            bool started = false;
            try { replay = true; ModManager.LoadTextureFile(ticket.File, mod); started = true; }
            catch (Exception retry) { Warn(retry); }
            finally { replay = false; }
            float end = Time.realtimeSinceStartup + 10f;
            while (started && Time.realtimeSinceStartup < end && Current(mod, ticket) &&
                ReferenceEquals(mod.iconTexture, ticket.Previous)) yield return null;
            if (!Current(mod, ticket)) yield break;
            waiting.Remove(mod);
            if (mod.iconTexture && !ReferenceEquals(mod.iconTexture, ticket.Previous))
            {
                try { RefreshPanel(mod, ticket); }
                catch (Exception ex) { Warn(ex); }
            }
        }

        static System.Collections.IEnumerator RefreshPicker(ModInformation mod, Ticket ticket,
            PickerEntryObject picker, IPickerEntryData entry)
        {
            float end = Time.realtimeSinceStartup + 11f;
            while (picker && ReferenceEquals(picker.entryData, entry) && Current(mod, ticket) &&
                Time.realtimeSinceStartup < end) yield return null;
            Ticket newer;
            if (!deferred || !owner || !picker || !ReferenceEquals(picker.entryData, entry) ||
                !ReferenceEquals(mod.content, ticket.Content) || waiting.TryGetValue(mod, out newer) ||
                !mod.iconTexture || ReferenceEquals(mod.iconTexture, ticket.Previous)) yield break;
            try
            {
                if (ReferenceEquals(entry.GetMod(), mod) && (!picker.image || picker.image.texture == ticket.Previous))
                    picker.SetPreviewImageToModIcon();
            }
            catch (Exception ex) { Warn(ex); }
        }

        static Texture2D FirstFrame(byte[] data)
        {
            int w, h;
            byte[] rgba;
            if (!GifPreview.TryDecode(data, out w, out h, out rgba)) return null;
            int stride = w*4;
            var line = new byte[stride];
            for (int y=0; y<h/2; ++y)
            {
                int a=y*stride, b=(h-y-1)*stride;
                Buffer.BlockCopy(rgba,a,line,0,stride);
                Buffer.BlockCopy(rgba,b,rgba,a,stride);
                Buffer.BlockCopy(line,0,rgba,b,stride);
            }
            var result = new Texture2D(w, h, TextureFormat.RGBA32, false);
            try { result.LoadRawTextureData(rgba); result.Apply(false, nonReadable); return result; }
            catch { UnityEngine.Object.Destroy(result); throw; }
        }
    }

    public sealed class IconRow : MonoBehaviour
    {
        WeakReference target;
        RectTransform view, row;
        float next;

        internal bool Owns(ModInformation mod) { return target != null && ReferenceEquals(target.Target, mod); }
        internal void ResetBinding() { enabled = false; target = null; row = view = null; }
        internal void Bind(ModInformation mod, ModPanel panel)
        {
            target = new WeakReference(mod);
            var scroll = panel.GetComponentInParent<ScrollRect>();
            view = !scroll ? null : (scroll.viewport ? scroll.viewport : scroll.transform as RectTransform);
            row = panel.transform as RectTransform;
            next = 0;
            enabled = true;
        }

        void LateUpdate()
        {
            var mod = target == null ? null : target.Target as ModInformation;
            if (mod == null) { ResetBinding(); return; }
            if (Time.unscaledTime < next) return;
            if (view && row)
            {
                float y = view.InverseTransformPoint(row.TransformPoint(row.rect.center)).y;
                float margin = Mathf.Max(180f, row.rect.height);
                if (y < view.rect.yMin - margin || y > view.rect.yMax + margin)
                {
                    next = Time.unscaledTime + 0.10f;
                    return;
                }
            }
            if (Icons.Resolve(mod, false)) ResetBinding();
        }
    }
}
