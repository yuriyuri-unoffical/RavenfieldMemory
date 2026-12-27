using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using Package = RavenfieldMemory.Catalog.Package;

namespace RavenfieldMemory
{
    internal static class VehiclePreview
    {
        static readonly Type[] cameraArgs = { typeof(Camera), typeof(Texture2D) };
        static readonly Vector3[] corners = new Vector3[4];
        static readonly Dictionary<string, Image> stableImages = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        static ConditionalWeakTable<VehicleInfo, Image> nativeImages = new ConditionalWeakTable<VehicleInfo, Image>();
        static readonly List<Texture2D> textures = new List<Texture2D>();
        static readonly HashSet<string> opened = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static ConditionalWeakTable<VehiclePicker, View> views = new ConditionalWeakTable<VehiclePicker, View>();
        static FieldInfo spawnQueue, nativeQueue, panels, scroll, queued, copies, canCopy;
        static Action<PickerEntryObject, bool> markLoaded;
        static MethodInfo addCopy, forceLayout, enableFilters, renderer;
        static ManualLogSource log;
        static View current;
        static Image reading, rendering;
        static Task<byte[]> read;
        static Package loading, preferred, clonePackage, waitingSkinPackage, cameraSkinPackage;
        static Transform clone;
        static Texture2D scratch, waitingSkinTexture;
        static SkinEntryObject waitingSkin;
        static IEnumerator cameraJob, waitingSkinRender;
        static GamePreview cameraHost;
        static Texture2D cameraDestination;
        static string cameraSkinPath;
        static string finishedSkinPath;
        static Texture2D finishedSkin;
        static bool copiedPixels, warned, copyBatch;
        static int readyFrame = -1;
        static long lastTick, reportAt, renderAt;
        static long openTime, assetTime, finishTime, renderTime, thumbTime, maxFrame, peakResident;
        static int asyncOpens, syncOpens, reopens, memHits, diskHits, renders, deferredOffscreen, deferredPressure;
        internal static bool Active { get; private set; }
        static bool CameraBusy { get { return cameraJob != null || rendering != null || waitingSkin; } }

        sealed class Image
        {
            internal VehicleInfo Vehicle;
            internal Package Owner;
            internal string Path;
            internal Texture2D Texture;
            internal bool DiskChecked, Failed;
        }

        sealed class Row
        {
            internal VehicleEntryObject Item;
            internal IPickerEntryData Entry;
            internal Image Image;
            internal int Generation;
        }

        sealed class View
        {
            internal readonly VehiclePicker Picker;
            internal readonly List<IPickerEntryData> SpawnQueue;
            internal readonly List<Row> Waiting = new List<Row>();
            internal readonly HashSet<VehicleEntryObject> Pending = new HashSet<VehicleEntryObject>();
            internal readonly HashSet<Package> ColdCandidates = new HashSet<Package>();
            internal readonly Dictionary<Package, long> RetryAt = new Dictionary<Package, long>();
            internal int Generation, DirtyFrame, ProjectionFrame = -1, ReadyFrame = -1;
            internal bool SpawnFinished, CanvasRebuilt, IsReady;
            internal Matrix4x4 WorldToViewport;
            internal Rect Clip;
            internal View(VehiclePicker picker)
            {
                Picker = picker;
                // Unlike dataLoadQueue, this list is initialized by the picker constructor.
                SpawnQueue = (List<IPickerEntryData>)spawnQueue.GetValue(picker);
            }
        }

        static FieldInfo Field(Type owner, string name, Type type)
        {
            var field = AccessTools.DeclaredField(owner, name);
            if (field == null || field.IsStatic || field.FieldType != type) throw new MissingFieldException(owner.Name, name);
            return field;
        }

        static MethodInfo Method(Type owner, string name, Type result, params Type[] args)
        {
            var method = AccessTools.DeclaredMethod(owner, name, args);
            if (method == null || method.IsStatic || method.ReturnType != result)
                throw new MissingMethodException(owner.Name, name);
            return method;
        }

        internal static void Install(Harmony harmony, ManualLogSource logger)
        {
            var picker = typeof(VehiclePicker);
            var slots = typeof(MultipleSlotPicker);
            var list = typeof(UIPickerBase);
            var vehicle = typeof(VehicleEntryObject);
            var frame = typeof(GamePreview);
            var targets = new[] {
                Method(list, "SetupEntries", typeof(void)),
                Method(slots, "ClearAllEntries", typeof(void)),
                Method(picker, "FinishedAddingEntries", typeof(void)),
                Method(slots, "ForceLayoutUpdate", typeof(void)),
                Method(picker, "UpdateGrid", typeof(void), typeof(List<PickerEntryObject>)),
                Method(slots, "OnEnable", typeof(void)),
                Method(list, "OnDisable", typeof(void)),
                Method(typeof(PickerEntryGroup), "OnVisibilityToggle", typeof(void), typeof(bool)),
                Method(vehicle, "Update", typeof(void)),
                Method(vehicle, "OnDisable", typeof(void)),
                Method(picker, "Update", typeof(void)),
                Method(picker, "AddCopiedEntries", typeof(void), typeof(int), vehicle),
                Method(frame, "RenderFrame", typeof(void), cameraArgs),
                AccessTools.EnumeratorMoveNext(Method(frame, "RenderCoroutine", typeof(IEnumerator), cameraArgs))
            };
            spawnQueue = Field(list, "entrySpawnQueue", typeof(List<IPickerEntryData>));
            nativeQueue = Field(list, "dataLoadQueue", typeof(Queue<PickerEntryObject>));
            panels = Field(list, "entryPanels", typeof(List<PickerEntryObject>));
            scroll = Field(slots, "scrollRect", typeof(ScrollRect));
            queued = Field(typeof(PickerEntryObject), "queuedLoadImageAndData", typeof(bool));
            markLoaded = (Action<PickerEntryObject, bool>)Delegate.CreateDelegate(typeof(Action<PickerEntryObject, bool>),
                Method(typeof(PickerEntryObject), "set_hasLoadedImageAndData", typeof(void), typeof(bool)));
            copies = Field(picker, "scheduledForRender", typeof(Dictionary<int, List<VehicleEntryObject>>));
            canCopy = Field(picker, "canStartSpawningCopies", typeof(bool));
            Field(frame, "vehiclePreviewCamera", typeof(Camera));
            Field(frame, "vehiclePreviewParent", typeof(Transform));
            Method(vehicle, "SetImage", typeof(void));
            Method(picker, "SortAllByName", typeof(void));
            addCopy = targets[11];
            forceLayout = targets[3];
            enableFilters = Method(list, "SetFiltersInteractable", typeof(void), typeof(bool));
            renderer = targets[13];
            if (renderer == null || renderer.ReturnType != typeof(bool) || renderer.IsStatic ||
                !typeof(IEnumerator).IsAssignableFrom(renderer.DeclaringType)) throw new MissingMethodException("Preview render iterator");
            Field(renderer.DeclaringType, "camera", typeof(Camera));
            Field(renderer.DeclaringType, "destination", typeof(Texture2D));

            // A null Harmony instance is used by the assembly contract check.
            if (harmony == null)
            {
                RewriteUpdate(PatchProcessor.GetOriginalInstructions(targets[10]));
                RewriteCopy(PatchProcessor.GetOriginalInstructions(addCopy));
                RewriteFrame(PatchProcessor.GetOriginalInstructions(targets[12]));
                RewritePixels(PatchProcessor.GetOriginalInstructions(renderer));
                return;
            }
            Patch(harmony, targets[0], "ResetView");
            Patch(harmony, targets[1], "ResetView");
            Patch(harmony, targets[2], null, "Finished");
            Patch(harmony, targets[3], null, "Dirty");
            Patch(harmony, targets[4], null, "Filtered");
            Patch(harmony, targets[5], null, "Enabled");
            Patch(harmony, targets[6], "Disabled");
            Patch(harmony, targets[7], null, "GroupChanged");
            Patch(harmony, targets[8], "UpdateRow");
            Patch(harmony, targets[9], null, "DisabledRow");
            Patch(harmony, targets[10], null, null, "RewriteUpdate");
            Patch(harmony, targets[11], null, null, "RewriteCopy");
            Patch(harmony, targets[12], null, null, "RewriteFrame");
            Patch(harmony, renderer, null, "RenderDone", "RewritePixels", "RenderFault");
            log = logger;
            Canvas.willRenderCanvases += CanvasRebuilt;
            Active = true;
        }

        static void Patch(Harmony harmony, MethodInfo method, string before, string after = null,
            string rewrite = null, string fault = null)
        {
            harmony.Patch(method, Hook(before), Hook(after), Hook(rewrite), Hook(fault), ilmanipulator: null);
        }

        static HarmonyMethod Hook(string name) { return name == null ? null : new HarmonyMethod(typeof(VehiclePreview), name); }
        static MethodInfo Call(string name) { return AccessTools.DeclaredMethod(typeof(VehiclePreview), name); }

        static View State(VehiclePicker picker) { return views.GetValue(picker, p => new View(p)); }

        static void ResetView(UIPickerBase __instance)
        {
            var picker = __instance as VehiclePicker;
            if (!picker) return;
            var state = State(picker);
            ++state.Generation;
            state.SpawnFinished = false;
            MarkDirty(state);
            ClearRows(state);
        }

        static void MarkDirty(View state)
        {
            state.DirtyFrame = Time.frameCount;
            state.CanvasRebuilt = false;
            state.ProjectionFrame = -1;
            state.ReadyFrame = -1;
        }

        static void Dirty(MultipleSlotPicker __instance)
        {
            var picker = __instance as VehiclePicker;
            if (picker) MarkDirty(State(picker));
        }

        static void Finished(VehiclePicker __instance)
        {
            var state = State(__instance);
            state.SpawnFinished = true;
            MarkDirty(state);
        }

        static void Enabled(MultipleSlotPicker __instance)
        {
            var picker = __instance as VehiclePicker;
            if (!picker) return;
            current = State(picker);
            lastTick = 0;
            reportAt = Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency;
            MarkDirty(current);
        }

        static void Disabled(UIPickerBase __instance)
        {
            var picker = __instance as VehiclePicker;
            if (!picker) return;
            var state = State(picker);
            ClearRows(state);
            if (current != state) return;
            Report();
            current = null;
            preferred = null;
            // Give a same-frame TeamConfigPanel.OnEnable a chance to adopt the request.
        }

        static void GroupChanged(PickerEntryGroup __instance)
        {
            if (current != null && __instance.GetComponentInParent<VehiclePicker>() == current.Picker)
                MarkDirty(current);
        }

        static void Filtered(VehiclePicker __instance)
        {
            var state = State(__instance);
            MarkDirty(state);
            Cull(state);
        }

        static void CanvasRebuilt()
        {
            if (current == null || current.CanvasRebuilt) return;
            current.CanvasRebuilt = true;
            current.ReadyFrame = -1;
        }

        internal static bool LayoutReady(bool finished, int pending, bool rebuilt, int frame, int dirtyFrame)
        {
            return finished && pending == 0 && rebuilt && frame > dirtyFrame;
        }

        static bool Ready(View view)
        {
            int frame = Time.frameCount;
            if (view.ReadyFrame != frame)
            {
                view.ReadyFrame = frame;
                view.IsReady = LayoutReady(view.SpawnFinished, view.SpawnQueue.Count, view.CanvasRebuilt, frame, view.DirtyFrame);
            }
            return view.IsReady;
        }

        internal static bool Overlaps(Rect viewport, float left, float right, float bottom, float top)
        {
            return viewport.width > 0 && viewport.height > 0 && left < right && bottom < top &&
                left < viewport.xMax && right > viewport.xMin && bottom < viewport.yMax && top > viewport.yMin;
        }

        static bool Visible(View view, VehicleEntryObject item, int generation)
        {
            if (view != current || generation != view.Generation || !view.Picker || !item ||
                !item.gameObject.activeInHierarchy || item.hasLoadedImageAndData) return false;
            if (view.ProjectionFrame != Time.frameCount)
            {
                view.ProjectionFrame = Time.frameCount;
                var scroller = (ScrollRect)scroll.GetValue(view.Picker);
                var viewport = scroller ? (scroller.viewport ? scroller.viewport : scroller.transform as RectTransform) : null;
                view.Clip = viewport ? viewport.rect : new Rect();
                if (viewport) view.WorldToViewport = viewport.worldToLocalMatrix;
            }
            if (view.Clip.width <= 0 || view.Clip.height <= 0) return false;
            var row = item.transform as RectTransform;
            if (!row) return false;
            var bounds = row.rect;
            if (bounds.width <= 0 || bounds.height <= 0) return false;
            row.GetWorldCorners(corners);
            var first = view.WorldToViewport.MultiplyPoint3x4(corners[0]);
            float left = first.x, right = first.x, bottom = first.y, top = first.y;
            for (int i = 1; i < corners.Length; ++i)
            {
                var point = view.WorldToViewport.MultiplyPoint3x4(corners[i]);
                left = Mathf.Min(left, point.x); right = Mathf.Max(right, point.x);
                bottom = Mathf.Min(bottom, point.y); top = Mathf.Max(top, point.y);
            }
            return Overlaps(view.Clip, left, right, bottom, top) &&
                item.GetComponentInParent<VehiclePicker>() == view.Picker;
        }

        static Image ImageFor(VehicleInfo vehicle)
        {
            string key;
            int id;
            if (!Catalog.TryVehicleIdentity(vehicle, out key, out id))
                return nativeImages.GetValue(vehicle, v => new Image { Vehicle = v, DiskChecked = true });
            string path = VehicleThumbStore.PathFor(CatalogStore.ThumbnailFolder, key, id);
            Image image;
            if (!stableImages.TryGetValue(path, out image))
            {
                image = new Image { Vehicle = vehicle, Owner = Catalog.OwnerOf(vehicle), Path = path };
                stableImages.Add(path, image);
            }
            return image;
        }

        static void Show(VehicleEntryObject item, Texture2D image)
        {
            item.CastedEntry.texture = image;
            queued.SetValue(item, true);
            if (image) item.SetImage();
            else
            {
                CatalogPreview.PreviewUnavailable(item);
                markLoaded(item, true);
            }
            HangarBridge.Attach(item);
        }

        static bool UpdateRow(VehicleEntryObject __instance)
        {
            Offer(__instance);
            return false;
        }

        internal static void Offer(VehicleEntryObject item, bool fromDequeue = false)
        {
            if (!item || item.hasLoadedImageAndData) return;
            var state = current;
            bool pending = state != null && state.Pending.Contains(item);
            if (pending && !fromDequeue) return;
            if (state == null || !state.Picker || !Ready(state) || !Visible(state, item, state.Generation))
            {
                if (fromDequeue)
                {
                    if (pending) DisabledRow(item);
                    else Unqueue(item);
                }
                return;
            }
            if (pending) return;
            var entry = item.CastedEntry;
            if (entry == null || entry.vehicle == null)
            {
                if (fromDequeue) Unqueue(item);
                return;
            }
            var image = ImageFor(entry.vehicle);
            var texture = entry.texture ? entry.texture : image.Texture;
            if (!texture) texture = Catalog.VehicleThumbnail(entry.vehicle);
            if (texture || image.Failed)
            {
                if (texture) ++memHits;
                Show(item, texture);
                return;
            }
            state.Pending.Add(item);
            state.Waiting.Add(new Row { Item = item, Entry = item.entryData, Image = image, Generation = state.Generation });
            queued.SetValue(item, true);
            item.SetTitleAndImage(entry.GetName());
        }

        static void Unqueue(VehicleEntryObject item)
        {
            if (item && !item.hasLoadedImageAndData) queued.SetValue(item, false);
        }

        static void RemoveRow(View state, int index)
        {
            var row = state.Waiting[index];
            state.Waiting.RemoveAt(index);
            state.Pending.Remove(row.Item);
            Unqueue(row.Item);
        }

        static void DisabledRow(VehicleEntryObject __instance)
        {
            if (current == null || !current.Pending.Contains(__instance)) return;
            int index = current.Waiting.FindIndex(row => row.Item == __instance);
            if (index >= 0)
            {
                RemoveRow(current, index);
                ++deferredOffscreen;
            }
        }

        static void ClearRows(View state)
        {
            foreach (var row in state.Waiting) Unqueue(row.Item);
            state.Waiting.Clear();
            state.Pending.Clear();
            state.ColdCandidates.Clear();
            state.RetryAt.Clear();
            var queue = (Queue<PickerEntryObject>)nativeQueue.GetValue(state.Picker);
            if (queue != null)
                while (queue.Count > 0) Unqueue(queue.Dequeue() as VehicleEntryObject);
        }

        static void Cull(View state)
        {
            for (int i = state.Waiting.Count - 1; i >= 0; --i)
            {
                var row = state.Waiting[i];
                if (Visible(state, row)) continue;
                RemoveRow(state, i);
                ++deferredOffscreen;
            }
        }

        static IEnumerable<CodeInstruction> RewriteUpdate(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var update = Method(typeof(MultipleSlotPicker), "Update", typeof(void));
            var site = new ILMatch(code, OpCodes.Call, update);
            if (site.Site != 1 || code[0].opcode != OpCodes.Ldarg_0 || code.Exists(op => op.blocks.Count != 0))
                throw new MissingMethodException("VehiclePicker base update");
            new ILMatch(code, OpCodes.Call, addCopy);
            new ILMatch(code, OpCodes.Call, enableFilters);
            return new[] { code[0], code[1], new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Call, Call("CopyBatch")), new CodeInstruction(OpCodes.Ret) };
        }

        static IEnumerable<CodeInstruction> RewriteCopy(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var site = new ILMatch(code, OpCodes.Callvirt, Method(typeof(UIPickerBase), "ForceLayoutUpdate", typeof(void)));
            site.Before(OpCodes.Ldarg_0);
            site.After(OpCodes.Ret);
            code[site.Site].opcode = OpCodes.Call;
            code[site.Site].operand = Call("LayoutAfterCopy");
            return code;
        }

        static void LayoutAfterCopy(VehiclePicker picker)
        {
            if (!copyBatch) forceLayout.Invoke(picker, null);
        }

        static void CopyBatch(VehiclePicker picker)
        {
            if (!(bool)canCopy.GetValue(picker)) return;
            var scheduled = (Dictionary<int, List<VehicleEntryObject>>)copies.GetValue(picker);
            if (scheduled.Count == 0) return;
            var entries = (List<PickerEntryObject>)panels.GetValue(picker);
            bool changed = false;
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < 4 && scheduled.Count > 0 && (i == 0 || Elapsed(start) < Stopwatch.Frequency * 4 / 1000); ++i)
            {
                var groups = scheduled.GetEnumerator();
                groups.MoveNext();
                var group = groups.Current;
                int last = group.Value.Count - 1;
                var source = last >= 0 ? group.Value[last] : null;
                if (last >= 0) group.Value.RemoveAt(last);
                if (group.Value.Count == 0) scheduled.Remove(group.Key);
                if (source)
                {
                    int before = entries.Count;
                    copyBatch = true;
                    try { addCopy.Invoke(picker, new object[] { group.Key, source }); }
                    catch (TargetInvocationException ex)
                    {
                        log.LogWarning("Vehicle picker slot copy failed: " + ex.InnerException);
                    }
                    finally { copyBatch = false; }
                    for (int row = before; row < entries.Count; ++row)
                        if (entries[row] && entries[row].gameObject.activeSelf) changed = true;
                }
            }
            if (changed)
            {
                forceLayout.Invoke(picker, null);
                MarkDirty(State(picker));
            }
            if (scheduled.Count == 0)
            {
                picker.SortAllByName();
                enableFilters.Invoke(picker, new object[] { true });
                forceLayout.Invoke(picker, null);
                MarkDirty(State(picker));
            }
        }

        static IEnumerable<CodeInstruction> RewriteFrame(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var start = Method(typeof(MonoBehaviour), "StartCoroutine", typeof(Coroutine), typeof(IEnumerator));
            var factory = Method(typeof(GamePreview), "RenderCoroutine", typeof(IEnumerator), cameraArgs);
            var site = new ILMatch(code, OpCodes.Call, start);
            site.Before(OpCodes.Call, factory);
            site.Before(OpCodes.Ldarg_2);
            site.Before(OpCodes.Ldarg_1);
            site.Before(OpCodes.Ldarg_0);
            site.Before(OpCodes.Ldarg_0);
            site.After(OpCodes.Pop);
            site.After(OpCodes.Ret);
            site.Verify();
            code[site.Site].operand = Call("StartRender");
            code.Insert(site.Site, new CodeInstruction(OpCodes.Ldarg_2));
            code.Insert(site.Site, new CodeInstruction(OpCodes.Ldarg_1));
            return code;
        }

        static IEnumerable<CodeInstruction> RewritePixels(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var copy = AccessTools.DeclaredMethod(typeof(Graphics), "CopyTexture", new[] { typeof(Texture), typeof(Texture) });
            var site = new ILMatch(code, OpCodes.Call, copy);
            new ILMatch(code, OpCodes.Callvirt, Method(typeof(Camera), "Render", typeof(void)));
            site.After(OpCodes.Ldc_I4_0);
            site.After(OpCodes.Ret);
            code.Insert(site.Site + 1, new CodeInstruction(OpCodes.Ldarg_0));
            code.Insert(site.Site + 2, new CodeInstruction(OpCodes.Call, Call("PixelsCopied")));
            return code;
        }

        internal static bool SkinMayRender(SkinEntryObject row)
        {
            if (!Active || !CameraBusy || !row.gameObject.activeInHierarchy) return true;
            if (!row.hasLoadedImageAndData) UIPickerBase.QueueLoadData(row);
            return false;
        }

        // SkinEntryObject yields once before it calls RenderSkinPreview and
        // replaces the shared clone. Reserve the slot for that gap as well.
        internal static void ReserveSkin(SkinEntryObject row, IEnumerator iterator)
        {
            if (!Active) return;
            waitingSkin = row;
            waitingSkinRender = iterator;
            waitingSkinTexture = row.CastedEntry.texture;
            waitingSkinPackage = Catalog.OwnerOf(row.CastedEntry.skin);
        }

        internal static void ReleaseSkin(IEnumerator iterator)
        {
            if (!ReferenceEquals(waitingSkinRender, iterator)) return;
            waitingSkin = null;
            waitingSkinRender = null;
            waitingSkinTexture = null;
            waitingSkinPackage = null;
        }

        static Coroutine StartRender(GamePreview host, IEnumerator iterator, Camera camera, Texture2D destination)
        {
            if (camera != host.vehiclePreviewCamera) return host.StartCoroutine(iterator);
            if (cameraJob != null || (waitingSkin && waitingSkinTexture != destination)) return null;
            if (waitingSkin)
            {
                cameraSkinPath = SkinThumbnails.PathFor(waitingSkin.CastedEntry.skin, -1);
                cameraSkinPackage = waitingSkinPackage;
                ReleaseSkin(waitingSkinRender);
            }
            cameraJob = iterator;
            cameraHost = host;
            cameraDestination = destination;
            copiedPixels = false;
            try { return host.StartCoroutine(iterator); }
            catch { EndRender(false); throw; }
        }

        static void PixelsCopied(IEnumerator iterator)
        {
            if (ReferenceEquals(cameraJob, iterator)) copiedPixels = true;
        }

        static void RenderDone(IEnumerator __instance, bool __result)
        {
            if (!__result && ReferenceEquals(cameraJob, __instance)) EndRender(copiedPixels);
        }

        static Exception RenderFault(IEnumerator __instance, Exception __exception)
        {
            if (__exception != null && ReferenceEquals(cameraJob, __instance)) EndRender(false);
            return __exception;
        }

        static void EndRender(bool success)
        {
            if (rendering != null && ReferenceEquals(cameraDestination, scratch))
            {
                renderTime += Elapsed(renderAt);
                if (success) readyFrame = Time.frameCount;
                else
                {
                    rendering.Failed = true;
                    rendering = null;
                }
            }
            // The picker can assign the sprite before RenderCoroutine copies
            // the pixels. Only the camera completion knows if a render succeeded.
            if (success && cameraSkinPath != null)
            {
                finishedSkinPath = cameraSkinPath;
                finishedSkin = cameraDestination;
            }
            cameraSkinPath = null;
            cameraHost = null;
            cameraJob = null;
            cameraDestination = null;
            CatalogPreview.TouchPackage(cameraSkinPackage);
            CatalogPreview.Hold(cameraSkinPackage);
            cameraSkinPackage = null;
        }

        static void BeginRender(Image image)
        {
            if (CameraBusy) return;
            var host = GamePreview.instance;
            if (!host || !host.gameObject.activeInHierarchy || !host.vehiclePreviewCamera || !host.vehiclePreviewParent) return;
            if (!scratch) scratch = new Texture2D(512, 512, TextureFormat.ARGB32, false);
            rendering = image;
            renderAt = Stopwatch.GetTimestamp();
            readyFrame = -1;
            var parent = host.vehiclePreviewParent;
            var previous = parent.childCount == 0 ? null : parent.GetChild(parent.childCount - 1);
            try
            {
                GamePreview.RenderVehiclePreview(image.Vehicle.prefab, -1, scratch);
                var latest = parent.childCount == 0 ? null : parent.GetChild(parent.childCount - 1);
                bool created = latest && latest != previous;
                if (!created || cameraJob == null)
                {
                    // The game can catch an Instantiate failure without reporting it to its caller.
                    image.Failed = true;
                    rendering = null;
                }
                if (created)
                {
                    clone = latest;
                    clonePackage = image.Owner;
                }
            }
            catch (Exception ex)
            {
                image.Failed = true;
                rendering = null;
                log.LogWarning("Vehicle preview render: " + ex.GetType().Name);
            }
        }

        static bool FinishThumbnail()
        {
            if (rendering == null || readyFrame < 0 || readyFrame >= Time.frameCount) return false;
            var image = rendering;
            rendering = null;
            ++renders;
            CatalogPreview.TouchPackage(image.Owner);
            long start = Stopwatch.GetTimestamp();
            int size = VehicleThumbStore.Size;
            var previous = RenderTexture.active;
            RenderTexture target = null;
            Texture2D result = null;
            try
            {
                target = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32);
                Graphics.Blit(scratch, target);
                RenderTexture.active = target;
                result = new Texture2D(size, size, TextureFormat.RGBA32, false);
                result.ReadPixels(new Rect(0, 0, size, size), 0, 0, false);
                if (image.Path != null)
                {
                    try { VehicleThumbStore.EnqueueWrite(image.Path, ImageConversion.EncodeToPNG(result)); }
                    catch (Exception) { WarnCache(); }
                }
                // Apply the downsampled CPU pixels, never the GPU-only scratch texture.
                result.Apply(false, true);
                image.Texture = result;
                textures.Add(result);
                result = null;
            }
            catch (Exception ex)
            {
                image.Failed = true;
                log.LogWarning("Vehicle preview thumbnail: " + ex.GetType().Name);
            }
            finally
            {
                RenderTexture.active = previous;
                if (target) RenderTexture.ReleaseTemporary(target);
                if (result) Object.Destroy(result);
                thumbTime += Elapsed(start);
            }
            return true;
        }

        static void FinishRead(View state)
        {
            if (read == null || !read.IsCompleted) return;
            var image = reading;
            var task = read;
            read = null;
            reading = null;
            if (!Wanted(state, image, null)) return;
            image.DiskChecked = true;
            if (task.Status != TaskStatus.RanToCompletion || task.Result == null) return;
            Texture2D texture = null;
            long start = Stopwatch.GetTimestamp();
            try
            {
                texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!ImageConversion.LoadImage(texture, task.Result, true)) return;
                image.Texture = texture;
                textures.Add(texture);
                texture = null;
                ++diskHits;
            }
            catch (Exception) { WarnCache(); }
            finally
            {
                if (texture) Object.Destroy(texture);
                thumbTime += Elapsed(start);
            }
        }

        static bool Wanted(View state, Image image, Package package)
        {
            if (state == null) return false;
            foreach (var row in state.Waiting)
                if ((image != null ? row.Image == image : row.Image.Owner == package && row.Image.DiskChecked &&
                    !row.Image.Texture && !row.Image.Failed) && Visible(state, row)) return true;
            return false;
        }

        static bool Visible(View state, Row row)
        {
            return Visible(state, row.Item, row.Generation) && ReferenceEquals(row.Entry, row.Item.entryData);
        }

        static bool WaitingForThumbnail(View view, Package package)
        {
            if (package == null) return false;
            foreach (var row in view.Waiting)
                if (row.Image.Owner == package && !row.Image.DiskChecked && Visible(view, row)) return true;
            return false;
        }

        static Image Pick(View state)
        {
            Image first = null, samePackage = null, firstRead = null, samePackageRead = null;
            for (int i = state.Waiting.Count - 1; i >= 0; --i)
            {
                var row = state.Waiting[i];
                var image = row.Image;
                if (image.Texture || image.Failed)
                {
                    Show(row.Item, image.Texture);
                    RemoveRow(state, i);
                }
                else if (!image.DiskChecked)
                {
                    firstRead = image;
                    if (preferred != null && image.Owner == preferred) samePackageRead = image;
                }
                else if (image.Vehicle.prefab)
                {
                    first = image;
                    if (preferred != null && image.Owner == preferred) samePackage = image;
                }
                else if (image.Owner == null || image.Owner.Unavailable || image.Owner.Resident) image.Failed = true;
                if (image.Owner != null && image.Owner.Resident && !image.Texture && !image.Failed)
                    CatalogPreview.TouchPackage(image.Owner);
            }
            if (read == null && firstRead != null)
            {
                reading = samePackageRead ?? firstRead;
                read = VehicleThumbStore.BeginRead(reading.Path);
            }
            return samePackage ?? first;
        }

        static void StartCold(View view, long now)
        {
            // Give the just-hydrated package first use of its resident prefabs,
            // including rows still checking their disk thumbnail.
            if (preferred != null && preferred.Resident &&
                (Wanted(view, null, preferred) || WaitingForThumbnail(view, preferred))) return;
            view.ColdCandidates.Clear();
            foreach (var row in view.Waiting)
            {
                var image = row.Image;
                var package = image.Owner;
                if (package == null || package.Resident || package.Unavailable || !image.DiskChecked ||
                    image.Texture || image.Failed || image.Vehicle.prefab || !Visible(view, row) ||
                    !view.ColdCandidates.Add(package)) continue;

                long retry;
                if (view.RetryAt.TryGetValue(package, out retry) && now < retry) continue;
                if (!CatalogPreview.Admit(package))
                {
                    view.RetryAt[package] = now + Stopwatch.Frequency / 2;
                    ++deferredPressure;
                    continue;
                }

                view.RetryAt.Remove(package);
                if (!Wanted(view, null, package)) continue;
                loading = package;
                loading.Request();
                return;
            }
        }

        static void Work(View view, long now)
        {
            bool ready = view != null && view.Picker && Ready(view);
            if (ready) Cull(view);
            if (!FinishThumbnail() && (ready || view == null)) FinishRead(view);
            if (rendering == null && cameraJob == null && clone) DestroyClone();
            if (loading != null)
            {
                if (view == null || (ready && !Wanted(view, null, loading))) loading.AbandonPreview();
                else if (ready)
                {
                    loading.AdoptForLoad();
                    loading.Request();
                    if (loading.Poll())
                    {
                        if (loading.Resident)
                        {
                            CatalogPreview.TouchPackage(loading);
                            preferred = loading;
                        }
                        loading = null;
                    }
                }
                if (loading != null && !loading.InFlight) loading = null;
            }
            if (!ready) return;
            var next = Pick(view);
            if (next != null && !CameraBusy) BeginRender(next);
            if (loading == null) StartCold(view, now);
        }

        internal static void Tick()
        {
            if (finishedSkinPath != null)
            {
                SkinThumbnails.Save(finishedSkinPath, finishedSkin);
                finishedSkinPath = null;
                finishedSkin = null;
            }
            if (cameraJob != null && (!cameraHost || !cameraHost.gameObject.activeInHierarchy)) EndRender(false);
            bool menu = !Catalog.Loading && ModManager.instance && ModManager.instance.contentHasFinishedLoading &&
                GameManager.instance && GameManager.IsInMainMenu();
            long now = Stopwatch.GetTimestamp();
            var view = menu ? current : null;
            if (view != null && lastTick != 0) maxFrame = Math.Max(maxFrame, now - lastTick);
            lastTick = view == null ? 0 : now;
            Work(view, now);
            if (menu)
            {
                long reserved = loading != null && !loading.Resident && loading.InFlight ? loading.DecodedSize : 0;
                peakResident = Math.Max(peakResident, CatalogPreview.ResidentEstimate + reserved);
                CatalogPreview.Prune(false);
            }
            if (VehicleThumbStore.TakeWarning()) WarnCache();
            if (view != null && now >= reportAt && (view.Waiting.Count != 0 || loading != null || rendering != null))
            {
                Report();
                reportAt = now + 5 * Stopwatch.Frequency;
            }
        }

        static void DestroyClone()
        {
            if (clone) Object.Destroy(clone.gameObject);
            CatalogPreview.Hold(clonePackage);
            clone = null;
            clonePackage = null;
        }

        internal static bool Pinned(Package package)
        {
            return package == HangarBridge.Displayed || package == loading || (clone && package == clonePackage) ||
                (rendering != null && package == rendering.Owner) ||
                (waitingSkin && package == waitingSkinPackage) || package == cameraSkinPackage ||
                (package == preferred && current != null &&
                    (Wanted(current, null, package) || WaitingForThumbnail(current, package)));
        }

        internal static void AdoptForLoad(HashSet<Package> selected)
        {
            foreach (var package in selected) package.AdoptForLoad();
            if (loading == null) return;
            if (!selected.Contains(loading)) loading.AbandonPreview();
            else loading = null;
        }

        internal static void Opened(Package package, bool sync, bool retry)
        {
            if (package != loading && !(sync && current != null)) return;
            if (sync) ++syncOpens;
            else ++asyncOpens;
            if (!retry && !opened.Add(package.Key)) ++reopens;
        }

        internal static void Phase(Package package, string phase, long start)
        {
            if (package != loading) return;
            long time = Elapsed(start);
            if (phase == "open") openTime += time;
            else if (phase == "asset") assetTime += time;
            else finishTime += time;
        }

        static long Elapsed(long start) { return Stopwatch.GetTimestamp() - start; }
        static long Ms(long ticks) { return ticks * 1000 / Stopwatch.Frequency; }

        static void Report()
        {
            log.LogInfo("Vehicle preview openMs=" + Ms(openTime) + " assetMs=" + Ms(assetTime) + " finishMs=" +
                Ms(finishTime) + " renderMs=" + Ms(renderTime) + " thumbMs=" + Ms(thumbTime) + " maxFrameMs=" +
                Ms(maxFrame) + " asyncOpens=" + asyncOpens + " syncOpens=" + syncOpens + " reopens=" + reopens +
                " memHits=" + memHits + " diskHits=" + diskHits + " renders=" + renders +
                " deferredOffscreen=" + deferredOffscreen + " deferredPressure=" + deferredPressure +
                " peakResidentEstBytes=" + peakResident);
        }

        static void WarnCache()
        {
            if (warned) return;
            warned = true;
            log.LogWarning("Thumbnail cache unavailable for one or more images.");
        }

        internal static void Clear()
        {
            if (!Active) return;
            cameraSkinPath = finishedSkinPath = null;
            finishedSkin = null;
            if (current != null)
            {
                ClearRows(current);
                ++current.Generation;
                MarkDirty(current);
            }
            if (loading != null)
            {
                loading.CancelRequest();
                if (!loading.InFlight) loading = null;
            }
            preferred = null;
            if (rendering != null && cameraJob != null && cameraHost)
            {
                cameraHost.StopCoroutine(cameraJob);
                EndRender(false);
            }
            rendering = reading = null;
            read = null;
            // A submitted camera coroutine still owns scratch until its GPU copy.
            if (cameraJob == null) DestroyClone();
            foreach (var texture in textures) if (texture) Object.Destroy(texture);
            textures.Clear();
            stableImages.Clear();
            nativeImages = new ConditionalWeakTable<VehicleInfo, Image>();
            opened.Clear();
        }

        internal static void Shutdown()
        {
            if (!Active) return;
            Clear();
            Canvas.willRenderCanvases -= CanvasRebuilt;
            if (cameraJob != null && cameraHost) cameraHost.StopCoroutine(cameraJob);
            EndRender(false);
            ReleaseSkin(waitingSkinRender);
            DestroyClone();
            if (scratch) Object.Destroy(scratch);
            scratch = null;
            current = null;
            views = new ConditionalWeakTable<VehiclePicker, View>();
            Active = false;
        }
    }
}
