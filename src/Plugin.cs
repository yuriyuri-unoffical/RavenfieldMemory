using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.Profiling;

namespace RavenfieldMemory
{
    [BepInPlugin(Id, "Ravenfield Memory", Version)]
    [BepInProcess("ravenfield.exe")]
    [BepInProcess("ravenfield.x86_64")]
    [BepInProcess("RavenfieldSteam")]
    [BepInDependency("local.ravenfield.loadguard", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency("local.ravenfield.rfpooled", BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Id = "org.ravenfield.memory";
        public const string Version = "0.9.7";
        bool supported, verified, monitor, icons, reload, queue, disabled, catalog;
        bool tracker, rotation, retry, objectCache, scenes, snapshot, animation, census, played, previews, shaders, events, routes;
        ReloadMaintenance maintenance;
        MatchHistory history;
        RetentionSession retention;
        MemoryWarning warning;
        Action installLoading;
        Assembly gameAssembly;
        string notice;
        float noticeUntil, checkMenuAt;
        bool showNotice, denied;
        float next, entered;
        string previous;
        bool stable;
        StreamWriter csv;
        int lines;
        ulong highWater;
        const string Header = "seconds,frame,phase,working_bytes,private_working_bytes,commit_bytes,available_physical_bytes,process_commit_headroom_bytes,unity_allocated_bytes,unity_reserved_bytes,mono_used_bytes,os_peak_working_bytes,os_peak_commit_bytes";

        void Awake()
        {
            try { Initialize(); }
            catch (UnauthorizedAccessException) { Notify("Inactive (cannot write configuration)", "未启用，无法写入配置文件"); }
            catch (Exception ex)
            {
                Logger.LogWarning("Initialization stopped: " + ex.GetType().Name);
                Notify("Inactive (initialization failed)", "未启用，初始化失败");
            }
        }

        void Initialize()
        {
            monitor = Config.Bind("Diagnostics", "Monitor", true, "Log local RAM counters at phase changes. No network traffic.").Value;
            bool inspect = Config.Bind("Diagnostics", "Retention", false, "Trace six rounds of weak references and retired navigation buffers. Adds sampling overhead.").Value;
            bool trimBuffers = Config.Bind("Experimental", "TrimPathBuffers", true, "Retire per-worker search buffers only after verified graph shutdown.").Value;
            bool trimPaths = Config.Bind("Experimental", "TrimPathReferences", true, "Forget destroyed nodes in returned connection arrays after a match.").Value;
            bool trimEvents = Config.Bind("Experimental", "TrimEventReferences", true, "Release stale detached event listeners on return to menu.").Value;
            bool collectMenu = Config.Bind("Experimental", "CollectOnMenu", false, "Request one managed collection on a stable return to menu. Can cause a pause.").Value;
            bool rounds = Config.Bind("Diagnostics", "MatchHistory", false, "Log per-match frame interval percentiles and RAM on a verified build. Independent of CSV.").Value;
            bool save = Config.Bind("Diagnostics", "WriteCsv", false, "Write a new local CSV per session. Requires Monitor.").Value;
            bool observe = Config.Bind("General", "ObserveOnly", false, "Install no patches. Still allow local memory diagnostics. Restart after changing settings.").Value;
            bool optIn = Config.Bind("General", "AllowUnverifiedBuild", StartupPolicy.AllowUnverifiedDefault,
                "Experimental. Try compatible modules if a Unity 2020.3.49f1 game update fails automatic contract verification. Restart after changing.").Value;
            bool release = Config.Bind("Icons", "ReleaseCpuCopy", true, "Discard CPU-readable copies of mod icons. Turn off for mods reading pixel data.").Value;
            bool defer = Config.Bind("Icons", "OnDemand", true, "Load eligible icons only when needed.").Value;
            census = Config.Bind("Diagnostics", "AssetCensus", false, "Per-class runtime estimates at stable menu and match boundaries. Requires Monitor. Expensive, for measurement only.").Value;
            bool shaderReuse = Config.Bind("Experimental", "ShaderReuse", false, "Share verified shaders using a locally generated index. Requires restart to restore original sources.").Value;
            bool shaderAudit = Config.Bind("Diagnostics", "ShaderCandidates", false, "Measure eligible indexed shader references without changing them. Overrides ShaderReuse.").Value;
            bool guardEvent = Config.Bind("Fixes", "MissingEvent", true, "Guard the final invocation of a missing scene object event. Preserve all initialized callbacks.").Value;
            bool mapImages = Config.Bind("Fixes", "MapImages", true, "Discard CPU-readable copies of map PNG previews. Disable for scripts that inspect pixels.").Value;
            bool picker = Config.Bind("Fixes", "PickerCache", false, "Release stale vehicle picker dictionary references after a successful reload.").Value;
            bool fixCache = Config.Bind("Fixes", "ObjectCache", true, "Use the underlying Unity object in the built-in Lua cache cleaner.").Value;
            bool fixScene = Config.Bind("Fixes", "SceneResources", true, "Retire confirmed dead owners' private scene resources after returning to the menu.").Value;
            bool fixTexts = Config.Bind("Fixes", "TextAssetSnapshot", false, "Experimental. Release the final TextAsset array after registration. May affect later indirect lookups.").Value;
            bool fixAnimation = Config.Bind("Fixes", "AnimationFallback", true, "Use the actor root for center queries if the animated skeleton is unavailable.").Value;
            bool havenWeapon = Config.Bind("Fixes", "HavenWeaponGuard", true, "Treat weapons without a projectile as non-grenades in HavenM AI.").Value;
            bool backoff = Config.Bind("Experimental", "RetryFaultingUpdates", false, "After eight identical nil-index failures, retry only the failing script Update every 0.25 seconds until success. May affect script timing.").Value;
            bool guardRotation = Config.Bind("Experimental", "GuardCopyRotation", true, "Skip only frames when CopyRotation has no live target.").Value;
            bool audit = Config.Bind("Experimental", "AuditReload", false, "Track repeated registrations on menu content reload.").Value;
            bool retire = Config.Bind("Experimental", "RetireReplaced", false, "Try to retire verified previous registrations after a same-set reload. Experimental.").Value;
            bool selection = Config.Bind("Experimental", "RetireChangedSelection", false, "With RetireReplaced, also retire verified duplicates in projects that stay active after a selection change. Preserve disabled project lookups.").Value;
            bool deduplicate = Config.Bind("Experimental", "DeduplicateTracker", true, "Avoid re-registering the same built-in results tracker at match start. May change duplicate scoring.").Value;
            bool trace = Config.Bind("Experimental", "TraceSurvivors", false, "Scan object IDs at load and scene boundaries. Diagnostic only. May cause pauses.").Value;
            bool collect = Config.Bind("Experimental", "CollectAfterReload", true, "Request unused-asset collection once after a verified retirement. Requires RetireReplaced. May pause the game.").Value;
            bool twoStage = Config.Bind("Loading", "TwoStageLoading", true, "Cache eligible RFC entries on first load and load their assets on demand on later starts.").Value;
            var policy = Config.Bind("Loading", "ReleasePolicy", ReleasePolicy.Smart, "Smart keeps the previous selection for up to five minutes when memory permits. Always releases non-preview bundles on menu return.").Value;
            bool meshes = Config.Bind("Memory", "ReleaseStaticMeshes", StartupPolicy.ReleaseStaticMeshesDefault, "Advanced opt-in. Drop CPU copies of render-only meshes after loading a catalog package.").Value;
            bool strictHash = Config.Bind("Loading", "StrictFullHash", false, "Require full checksums before the first use of each cache pair in this session.").Value;
            string cacheRoot = Config.Bind("Loading", "CacheRoot", "", "Absolute local cache directory. Empty selects BepInEx/RavenfieldMemory/Cache.").Value;
            string root = string.IsNullOrWhiteSpace(cacheRoot)
                ? Path.Combine(Paths.BepInExRootPath, "RavenfieldMemory", "Cache")
                : cacheRoot.Trim();
            bool localRoot = root.Length >= 3 && root[1] == ':' && (root[2] == '\\' || root[2] == '/');
            bool hasCache = localRoot && Directory.Exists(root);
            bool useCache = Config.Bind("Loading", "BundleCache", hasCache, "Use locally built, verified LZ4 cache files for supported packages.").Value;
            bool ahead = Config.Bind("Loading", "VerifyAhead", hasCache, "Read and check up to four RFC files ahead in the cache queue. Briefly holds read locks on local files.").Value;
            bool mapsAhead = Config.Bind("Loading", "VerifyMapsAhead", true, "Verify one selected custom map in the background. Requires BundleCache and VerifyAhead.").Value;
            bool pressure = Config.Bind("Loading", "DynamicAdmission", false, "Always check memory before dispatch. Two-stage loading also guards first scans, large batches and systems up to 20 GiB automatically.").Value;
            int reserve = Config.Bind("Loading", "ReserveMiB", 1536,
                new ConfigDescription("Minimum commit headroom after allowing for the next decoded package.", new AcceptableValueRange<int>(256, 32768))).Value;
            int free = Config.Bind("Loading", "FreePhysicalMiB", 1536,
                new ConfigDescription("Pause when available physical memory falls below this limit.", new AcceptableValueRange<int>(256, 16384))).Value;
            int budget = Config.Bind("Experimental", "InflightMiB", 0,
                new ConfigDescription("Estimated concurrent RFC decode budget. Zero preserves game scheduling.",
                    new AcceptableValueRange<int>(0, 8192))).Value;

            if (monitor && save) OpenCsv();
            gameAssembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Assembly-CSharp");
            Guid build = gameAssembly == null ? Guid.Empty : gameAssembly.ManifestModule.ModuleVersionId;
            string unity = Application.unityVersion;
            bool platform = typeof(BaseUnityPlugin).Assembly.GetName().Version.Major == 5 &&
                IntPtr.Size == 8 && Application.platform == RuntimePlatform.WindowsPlayer &&
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("STEAM_COMPAT_DATA_PATH")) &&
                Environment.GetEnvironmentVariable("SteamDeck") != "1";
            bool conflict = Chainloader.PluginInfos.ContainsKey("local.ravenfield.loadguard") ||
                            Chainloader.PluginInfos.ContainsKey("local.ravenfield.rfpooled");
            bool contractVerified = false;
            if (platform && unity == StartupPolicy.ExpectedUnity && build != Guid.Empty &&
                !StartupPolicy.KnownBuild(build) && !conflict)
            {
                try { contractVerified = CatalogContract.TryVerifyFull(Paths.ManagedPath, build); }
                catch (Exception ex) { Logger.LogWarning("Build contract check failed: " + ex.GetType().Name); }
            }
            supported = StartupPolicy.ConfigureBuild(build, unity, platform, optIn && !observe && !conflict, contractVerified);
            verified = supported && StartupPolicy.VerifiedBuild(build);
            string source = StartupPolicy.KnownBuild(build) ? "known" : verified ? "contract" : supported ? "trial" : "none";
            Logger.LogInfo("Assembly-CSharp MVID=" + build + " verified=" + verified + " source=" + source + " AllowUnverifiedBuild=" + optIn);
            if (verified && !conflict &&
                (inspect || (!observe && (trimPaths || trimEvents || trimBuffers || collectMenu))))
                Attempt("navigation verification", delegate { ConfigureNavigation(unity, platform); });
            if (verified && rounds)
                Attempt("match history", delegate { history = new MatchHistory(Logger); });
            if (verified && !conflict &&
                (inspect || (!observe && (trimPaths || trimEvents || trimBuffers || collectMenu))))
                Attempt("retention", delegate {
                    retention = new RetentionSession(Logger, inspect, !observe && trimPaths, !observe && trimEvents,
                        !observe && trimBuffers, !observe && collectMenu);
                });
            if (retention != null && !observe && trimBuffers)
                Attempt("early navigation retirement", delegate { NavigationShutdown.Install(Logger, retention.Buffers); });
            if (!supported || conflict || observe)
            {
                Logger.LogInfo("No patches. Verified build=" + verified + " legacy plugin=" + conflict + " observe only=" + observe);
                if (!supported) NotifyUnsupported(platform, unity, build);
                else if (conflict) Notify("Inactive (LoadGuard or RFPoolEd conflict)", "未启用，检测到旧版插件冲突");
                return;
            }
            if (!verified)
            {
                Logger.LogWarning("Unverified build: skipping retention, shader reuse, reload, mesh release and extended diagnostics");
                Notify("Unverified build. Limited compatibility mode", "未核验版本，正在尝试兼容模式，部分优化已跳过");
                shaderReuse = shaderAudit = audit = retire = trace = meshes = census = false;
            }
            if (backoff) Attempt("update retry", delegate { UpdateGuard.Install(Logger); retry = true; });
            if (shaderReuse || shaderAudit) Attempt("shader reuse", delegate { ShaderReuse.Install(Logger, shaderAudit); shaders = true; });
            if (guardEvent) Attempt("scene event", delegate { MissingEvent.Install(Logger); events = true; });
            if (mapImages) Attempt("map previews", delegate { PreviewImages.Install(Logger, true, false); previews = true; });
            if (picker) Attempt("picker cache", delegate { PreviewImages.Install(Logger, false, true); previews = true; });
            if (fixCache) Attempt("object cache", delegate { ObjectCacheFix.Install(Logger); objectCache = true; });
            if (fixScene) Attempt("scene resources", delegate { SceneResources.Install(Logger); scenes = true; });
            if (fixTexts) Attempt("text assets", delegate { TextAssetScan.Install(Logger); snapshot = true; });
            if (fixAnimation) Attempt("animation", delegate { AnimationFallback.Install(Logger); animation = true; });
            if (verified && havenWeapon) Attempt("HavenM projectile", delegate { HavenWeaponGuard.Install(Logger); });
            if (guardRotation) Attempt("rotation", delegate { RotationGuard.Install(Logger); rotation = true; });
            if (deduplicate) Attempt("tracker", delegate { TrackerGuard.Install(Logger); tracker = true; });
            if (release || defer) Attempt("icons", delegate { Icons.Install(this, Logger, release, defer); icons = true; });
            if (audit || retire || trace) Attempt("reload", delegate { ReloadAudit.Install(Logger, retire, selection); reload = true; });
            if (reload && (trace || (collect && retire))) Attempt("maintenance", delegate {
                maintenance = new ReloadMaintenance(Logger, trace, collect && retire);
            });
            // BepInEx populates PluginInfos incrementally in Awake. Start runs
            // after the other plugins' Awake methods, before mod dispatch.
            installLoading = delegate {
                bool needsBridge = StartupPolicy.NeedsRavenMBridge(twoStage, Chainloader.PluginInfos.Keys,
                    AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName().Name));
                if (needsBridge && (!verified || !RavenMBridge.Install(Logger)))
                {
                    twoStage = false;
                    Notify("Using native mod loading for this RavenM version", "当前 RavenM 版本使用原版模组加载");
                }
                bool first = false;
                if (twoStage && !verified)
                {
                    try { CatalogContract.Check(Paths.ManagedPath, build); }
                    catch (Exception ex)
                    {
                        Logger.LogWarning("Catalog preflight failed: " + ex.GetType().Name + " " + ex.Message);
                        twoStage = false;
                        Notify("TwoStageLoading skipped (unverified game layout)", "游戏结构未通过检查，已跳过两阶段加载");
                    }
                }
                if (twoStage)
                {
                    try { first = CatalogStore.PrepareDirectory(verified ? Guid.Empty : build); }
                    catch (Exception ex)
                    {
                        Logger.LogWarning("Catalog write check failed: " + ex.GetType().Name);
                        twoStage = false;
                        Notify("TwoStageLoading disabled (cannot write catalog)", "无法写入目录，已停用两阶段加载");
                    }
                }
                bool always = StartupPolicy.GuardEveryQueue(pressure, twoStage, SystemInfo.systemMemorySize);
                if (twoStage || pressure || budget > 0 || useCache) Attempt("queue", delegate {
                    Admission.Install(Logger, budget > 0 ? budget : int.MaxValue,
                        always || twoStage ? new LoadPressure(reserve, reserve + 1536, free) : null, useCache);
                    queue = Admission.Active;
                    if (twoStage && !always) Admission.ProtectQueue = files => {
                        bool protect = first || StartupPolicy.LargeBatch(files, CatalogStore.IsNew);
                        first = false;
                        return protect;
                    };
                });
                if (useCache) Attempt("cache routes", delegate {
                    if (!Admission.Active) throw new InvalidOperationException("Cache requires the dispatch guard");
                    if (!localRoot) throw new ArgumentException("A local absolute cache path is required");
                    CacheRoutes.StrictFullHash = strictHash;
                    CacheRoutes.Install(Logger, Path.GetFullPath(root), ahead && mapsAhead);
                    if (ahead) Admission.Prepare = CacheRoutes.Prepare;
                    routes = true;
                });
                if (!twoStage) return;
                if (!Admission.Active)
                {
                    Notify("TwoStageLoading disabled (loader conflict)", "加载队列冲突，已停用两阶段加载");
                    return;
                }
                Attempt("two-stage loading", delegate {
                    Catalog.Install(this, Logger, policy, meshes, reserve, reserve + 1536, free);
                    catalog = true;
                    Admission.ColdHit = CatalogStore.Hit;
                });
                if (!catalog && !denied) Notify("TwoStageLoading disabled (patch conflict)", "补丁冲突，已停用两阶段加载");
            };
        }

        void Start()
        {
            if (installLoading == null) return;
            Attempt("loading", installLoading);
            installLoading = null;
            if (!catalog) RavenMBridge.Shutdown();
        }

        void Notify(string english, string chinese)
        {
            notice = "Ravenfield Memory " + Version + ": " + english + ".\n" + chinese + "。 See BepInEx/LogOutput.log.";
            noticeUntil = checkMenuAt = 0;
            Logger.LogWarning("Ravenfield Memory " + Version + ": " + english);
        }

        void NotifyUnsupported(bool platform, string unity, Guid build)
        {
            if (!platform)
                Notify("Inactive (requires Windows x64 Steam Stable build and BepInEx 5)", "未启用，需要 Windows 64 位、Steam 正式版和 BepInEx 5");
            else if (unity != StartupPolicy.ExpectedUnity)
                Notify("Inactive (requires Unity " + StartupPolicy.ExpectedUnity + "; detected " + unity + ")",
                    "未启用，需要 Unity " + StartupPolicy.ExpectedUnity + "，当前为 " + unity);
            else if (build == Guid.Empty)
                Notify("Inactive (Assembly-CSharp module not found)", "未启用，未找到游戏程序集 Assembly-CSharp");
            else
                Notify("Inactive (game update changed internal layout; wait for plugin update or set AllowUnverifiedBuild=true)",
                    "未启用，游戏更新修改了内部结构，请等待插件更新，或在配置中将 AllowUnverifiedBuild 设为 true 尝试兼容模式");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void ConfigureNavigation(string unity, bool platform)
        {
            Guid navBuild = typeof(AstarPath).Module.ModuleVersionId;
            bool navContract = false;
            if (!StartupPolicy.KnownNavigation(navBuild))
                navContract = NavigationContract.TryVerify(Paths.ManagedPath, navBuild);
            bool navOk = StartupPolicy.ConfigureNavigation(navBuild, unity, platform, navContract);
            string navSource = StartupPolicy.KnownNavigation(navBuild) ? "known" : navOk ? "contract" : "none";
            Logger.LogInfo("AstarPathfindingProject MVID=" + navBuild + " verified=" + navOk + " source=" + navSource);
        }

        internal void NotifyCatalogDenied()
        {
            if (denied) return;
            denied = true;
            Notify("Write access denied (check BepInEx folder)", "写入受限，请检查 BepInEx 目录权限");
        }

        // The menu scene is already active while mods are loading. On an
        // unverified build read the readiness flag only if it still exists.
        bool MenuReady()
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if (scene.buildIndex != 1 && (string.IsNullOrEmpty(scene.name) || !scene.name.StartsWith("Menu", StringComparison.OrdinalIgnoreCase))) return false;
            if (verified) return GamePhase() == "menu";
            if (gameAssembly == null) return true;
            try
            {
                var type = gameAssembly.GetType("ModManager");
                if (type == null) return true;
                var singleton = type.GetField("instance", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
                var ready = type.GetField("contentHasFinishedLoading");
                if (singleton == null || ready == null || ready.FieldType != typeof(bool)) return true;
                object manager = singleton.GetValue(null);
                return manager != null && (bool)ready.GetValue(manager);
            }
            catch (Exception) { return true; }
        }

        void Attempt(string part, Action install)
        {
            try { install(); }
            catch (UnauthorizedAccessException) { NotifyCatalogDenied(); }
            catch (Exception ex)
            {
                Logger.LogWarning(part + " unavailable: " + ex.GetType().Name + " " + ex.Message);
                if (!denied && !part.EndsWith(" shutdown", StringComparison.Ordinal))
                    Notify("Skipped " + part + " (compatibility check)", "已跳过不兼容的模块，详情见日志");
            }
        }

        void OpenCsv()
        {
            try
            {
                string folder = Path.Combine(Paths.BepInExRootPath, "RavenfieldMemory");
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, "ram-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) +
                    "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".csv");
                csv = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
                csv.WriteLine(Header);
            }
            catch (Exception ex) { CloseCsv(); Logger.LogWarning("CSV unavailable: " + ex.GetType().Name); }
        }

        void CloseCsv()
        {
            if (csv == null) return;
            try { csv.Dispose(); } catch (IOException) { }
            csv = null;
        }

        // Keep game-specific types out of the inactive startup and notice paths.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static string GamePhase()
        {
            if (ModManager.instance == null) return "startup";
            if (!ModManager.instance.contentHasFinishedLoading) return "loading";
            if (GameManager.instance == null) return "changing";
            if (GameManager.IsInMainMenu()) return "menu";
            if (GameManager.instance.ingame && ActorManager.instance != null && ActorManager.instance.isInitialized)
                return "match";
            return "changing";
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool IdleMenu()
        {
            return UnityEngine.SceneManagement.SceneManager.sceneCount == 1 && !GameManager.instance.ingame;
        }

        void OnGUI()
        {
            if (catalog)
            {
                Catalog.DrawProgress();
                if (Catalog.Indexing && !warning)
                {
                    GUI.depth = -100;
                    float width = Math.Min(560, Screen.width - 16);
                    GUI.Box(new Rect((Screen.width - width) / 2, 12, width, 36),
                        "Ravenfield Memory: Indexing new mods (first run only, normal RAM usage)...");
                }
            }
            if (notice == null || !showNotice) return;
            GUI.depth = -100;
            float w = Math.Min(600, Screen.width - 20), x = Screen.width - w - 10;
            var style = new GUIStyle(GUI.skin.label) { wordWrap = true };
            float h = style.CalcHeight(new GUIContent(notice), w - 58) + 18;
            GUI.Box(new Rect(x, 10, w, h), "");
            GUI.Label(new Rect(x + 10, 18, w - 58, h - 12), notice, style);
            if (GUI.Button(new Rect(x + w - 38, 18, 30, 26), "X")) notice = null;
        }

        void Update()
        {
            if (catalog) RavenMBridge.Tick();
            if (notice != null && Time.realtimeSinceStartup >= checkMenuAt)
            {
                float time = Time.realtimeSinceStartup;
                checkMenuAt = time + 0.25f;
                showNotice = MenuReady();
                if (showNotice && noticeUntil == 0) noticeUntil = time + 12;
                if (noticeUntil > 0 && time >= noticeUntil) notice = null;
            }
            if (routes && Admission.Prepare != null) CacheRoutes.ClearAhead(Admission.Waiting != null);
            if (queue)
            {
                if (Admission.Waiting != null && !warning) warning = gameObject.AddComponent<MemoryWarning>();
                else if (warning && Admission.Waiting == null) Destroy(warning);
            }
            if (history != null)
            {
                try { history.Tick(); }
                catch (Exception ex)
                {
                    history = null;
                    Logger.LogWarning("Match history stopped: " + ex.GetType().Name);
                }
            }
            if (maintenance != null)
            {
                try { maintenance.Tick(); }
                catch (Exception ex)
                {
                    maintenance = null;
                    ReloadAudit.BeforeLoad = null;
                    Logger.LogWarning("Menu maintenance stopped: " + ex.GetType().Name);
                }
            }
            if (catalog) Catalog.PreviewTick();
            if ((!monitor || disabled) && !scenes && !catalog && retention == null) return;
            float now = Time.realtimeSinceStartup;
            if (now < next) return;
            next = now + (csv != null ? 0.25f : 1f);
            try
            {
                string phase = supported ? GamePhase() : "unknown";
                bool changed = phase != previous;
                if (changed) { previous = phase; entered = now; stable = false; }
                if (catalog && changed && phase != "menu" && !Catalog.Loading) Catalog.ReleaseDeferred();
                bool marker = !stable && now - entered >= 5 && (phase == "menu" || phase == "match");
                if (marker) stable = true;
                if ((scenes || catalog) && phase == "match") played = true;
                if (stable && phase == "menu" && IdleMenu() && !Catalog.Loading)
                {
                    if (played)
                    {
                        played = false;
                        if (scenes) Attempt("scene cleanup", SceneResources.OnMenu);
                        if (catalog) Attempt("catalog cleanup", delegate { Catalog.OnStableMenu(entered); });
                    }
                    else if (catalog) Catalog.MenuTick(now);
                }
                if (retention != null)
                {
                    try { retention.Tick(phase, now, now - entered); }
                    catch (Exception ex)
                    {
                        retention = null;
                        Attempt("navigation shutdown", NavigationShutdown.Shutdown);
                        Logger.LogWarning("Retention stopped: " + ex.GetType().Name);
                    }
                }
                if (!monitor || disabled) return;
                if (census && supported && marker)
                {
                    try { Logger.LogInfo(AssetCensus.Capture(phase)); }
                    catch (Exception ex) { census = false; Logger.LogWarning("Census stopped: " + ex.GetType().Name); }
                }
                MemoryCounters.Sample sample;
                if (!MemoryCounters.TryRead(out sample)) throw new NotSupportedException();
                highWater = Math.Max(highWater, sample.PrivateWorking);
                if (csv == null && !changed && !marker) return;
                long unity = Profiler.GetTotalAllocatedMemoryLong();
                if (csv != null)
                {
                    csv.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0:F3},{1},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11},{12}",
                        now, Time.frameCount, phase, sample.Working, sample.PrivateWorking == 0 ? "" : sample.PrivateWorking.ToString(CultureInfo.InvariantCulture),
                        sample.Commit, sample.Available, sample.CommitHeadroom, unity, Profiler.GetTotalReservedMemoryLong(),
                        Profiler.GetMonoUsedSizeLong(), sample.PeakWorking, sample.PeakCommit));
                    if (++lines % 16 == 0 || marker || changed) csv.Flush();
                }
                if (!changed && !marker) return;
                Logger.LogInfo("RAM phase=" + phase + " stable=" + marker + " working=" + sample.Working +
                    " privateWorking=" + (sample.PrivateWorking == 0 ? "n/a" : sample.PrivateWorking.ToString()) +
                    " commit=" + sample.Commit + " unity=" + unity + " available=" + sample.Available);
                if (marker && phase == "menu")
                {
                    if (routes) Logger.LogInfo(CacheRoutes.Summary());
                    if (shaders) Logger.LogInfo("Shader reuse " + ShaderReuse.Summary());
                    if (icons) Logger.LogInfo(Icons.Summary());
                    if (reload) Logger.LogInfo(ReloadAudit.Summary());
                }
            }
            catch (Exception ex)
            {
                disabled = true;
                CloseCsv();
                Logger.LogWarning("Memory monitoring stopped: " + ex.GetType().Name);
            }
        }

        void OnDisable()
        {
            if (catalog) Catalog.CancelLoad();
        }

        void OnDestroy()
        {
            Attempt("RavenM shutdown", RavenMBridge.Shutdown);
            CloseCsv();
            if (highWater > 0) Logger.LogInfo("Sampled private working set peak bytes=" + highWater);
            Attempt("navigation shutdown", NavigationShutdown.Shutdown);
            if (retry) Attempt("retry shutdown", UpdateGuard.Shutdown);
            if (rotation) Attempt("rotation shutdown", RotationGuard.Shutdown);
            if (objectCache) Attempt("object cache shutdown", ObjectCacheFix.Shutdown);
            if (scenes) Attempt("scene resources shutdown", SceneResources.Shutdown);
            if (shaders) Attempt("shader shutdown", ShaderReuse.Shutdown);
            if (events) Attempt("scene event shutdown", MissingEvent.Shutdown);
            if (previews) Attempt("preview shutdown", PreviewImages.Shutdown);
            if (snapshot) Attempt("text assets shutdown", TextAssetScan.Shutdown);
            if (animation) Attempt("animation shutdown", AnimationFallback.Shutdown);
            Attempt("HavenM projectile shutdown", HavenWeaponGuard.Shutdown);
            if (tracker) Attempt("tracker shutdown", TrackerGuard.Shutdown);
            if (reload) Attempt("reload shutdown", ReloadAudit.Shutdown);
            if (warning) Destroy(warning);
            if (catalog) Attempt("catalog shutdown", Catalog.Remove);
            if (routes) Attempt("cache shutdown", CacheRoutes.Shutdown);
            if (queue) Attempt("queue shutdown", Admission.Shutdown);
            if (icons) Attempt("icon shutdown", Icons.Shutdown);
            StartupPolicy.ResetBuild();
        }
    }
}
