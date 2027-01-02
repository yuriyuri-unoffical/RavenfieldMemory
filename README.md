# Ravenfield Memory 0.9.8

## 安装前必读 / Before you install

1. **平台 / Compatibility**　仅支持 Windows 64 位、Steam 正式版 Ravenfield 和 BepInEx 5。暂不支持 Beta 分支、Linux 和 macOS。<br>
   Requires 64-bit Windows, the stable Steam build of Ravenfield and BepInEx 5. Beta branches, Linux and macOS are unsupported.
2. **手动安装 / Manual install**　工坊订阅只会下载压缩包。先安装 BepInEx 5，再将 `RavenfieldMemory.dll` 放入 `BepInEx/plugins/RavenfieldMemory/`。<br>
   Subscribing only downloads the ZIP. Install BepInEx 5, then put `RavenfieldMemory.dll` in `BepInEx/plugins/RavenfieldMemory/`.
3. **首次启动 / First launch**　首次采集目录时，内存占用可能接近原版。8–16 GB 电脑遇到内存紧张时，可按提示安全退出，再手动重启游戏。通常第二次启动就能复用已有记录、降低内存占用。完成采集所需次数取决于可用内存和模组数量。<br>
   Building the catalog can use about as much RAM as the unmodified game. On an 8–16 GB PC, if prompted, quit safely and relaunch the game manually. The second launch usually reuses saved entries and needs less RAM. Larger collections or limited memory may require more launches.
4. **写入范围与卸载 / Files and removal**　插件不改写系统文件、注册表、存档或工坊 Mod 原件。卸载只需退出游戏，删除 `BepInEx/plugins/RavenfieldMemory/`。<br>
   The plugin leaves system files, the registry, saves and original Workshop mods untouched. To uninstall, close the game and delete `BepInEx/plugins/RavenfieldMemory/`.

**给装了上百个 Mod 的《战地模拟器》玩家。** 先看目录和缩略图，等选好阵容再加载模型、贴图和音频。同一阵容换图时，内存允许就直接复用上一局的资源。

[发布文件 / Releases](https://github.com/yuriyuri-unoffical/RavenfieldMemory/releases) · [安装与回退](docs/INSTALL.zh-CN.md) · [核验指南 / Verification](SECURITY.md) · [Verify-v0.9.8.ps1](Verify-v0.9.8.ps1) · [从源码构建](#build-from-source)

**0.9.8 即时行动预览 / Instant Action preview**

修复从即时行动返回菜单后，切换配置或皮肤时两队的 3D 预览停在上一局的问题。武器和载具会随配置一起更新，选肤页也能正常生成缺少的缩略图。<br>
Fixed the team preview freezing on the previous lineup when switching configurations or skins after an Instant Action match. Weapons and vehicles now update with the lineup, and the skin picker generates missing thumbnails again.

**模组兼容性 / Mod compatibility**

- **Jello’s Class Creator**　修复重启游戏后职业选肤页头像空白、角色和武器预览缺失，以及开局未应用职业皮肤和装备的问题。两队的步兵、驾驶员、炮手和飞行员都可以使用各自的皮肤池。单机实测中，重启后两队的 24 张头像全部从缓存读取。即使跳过编辑器直接开局，16 名 AI 的模型、装备和生命值也都符合职业配置。<br>
  Fixed blank portraits after restarting Ravenfield, missing character and weapon previews, and classes spawning without their selected skins or equipment. Both teams can use separate skin pools for infantry, drivers, gunners and pilots. In single-player testing, all 24 team portraits loaded from cache after a restart. Even when we skipped the editor and started a match directly, all 16 bots had the correct models, equipment and health.

- **[Jello’s Universal Multiskin](https://steamcommunity.com/sharedfiles/filedetails/?id=3678518338)**　修复重启后选肤页头像空白、开局后 AI 没穿上所选皮肤的问题。两个阵营都可选择多款皮肤。<br>
  Fixes blank portraits after a restart and AI spawning without the selected skins. Each team can use multiple skins.
- **皮肤缩略图 / Skin thumbnails**　原版选肤页和 Jello 两个阵营的预览分别缓存。首次查看时生成，重启后直接读图。缺图或文件损坏时自动重画。<br>
  The game’s skin picker and Jello’s two teams each have their own cache. Previews are saved on first view and reused after a restart. Missing or damaged images regenerate automatically.
- **JVCO 1.1.0**　载具缩略图从缓存读取时也会显示装甲预览按钮。打开预览时加载选中的载具，关闭后允许释放资源。<br>
  Cached thumbnails now show the armor preview button. Opening the hangar loads the selected vehicle and keeps it resident until the preview closes.
- **HavenM（12 月 25 日版 / Dec 25 build）**　保留脊柱与头部的位置混合。动画骨骼不可用时回退到角色根节点。AI 遇到没有弹体的武器时按非手雷处理。<br>
  The actor center keeps HavenM’s spine and head blend. Unavailable animated bones fall back to the actor root. AI treats weapons without a projectile as non-grenades.
- **RavenM Community EA40**　单机按需加载。进房后完整加载房间模组，内存占用可能增加。退房回到菜单后恢复按需加载。0.9.7 仅邀请私人房实测中，房主和 11 名 AI 的皮肤、主副武器和生命值均符合职业配置。客户端切换模组清单已在本机模拟，双人同步尚未实测。<br>
  Single-player loads assets on demand. Joining a lobby loads its mods in full and may use more RAM. Leaving restores on-demand loading in the menu. In an invite-only lobby on 0.9.7, the host and 11 bots had the correct skins, primary weapons, sidearms and health. Client mod switching was simulated locally. Two-player sync remains untested.

**[0.9.8 DLL 校验值 / DLL SHA-256](SECURITY.md)**

请将解压后 `RavenfieldMemory.dll` 的 SHA-256 与校验清单中同名文件的数值对照。<br>
Compare the SHA-256 of the extracted `RavenfieldMemory.dll` with its entry in the v0.9.8 checksum list.

**源码公开 · 仅限非商业用途**　按 [PolyForm Noncommercial 1.0.0](LICENSE) 许可使用、修改和分享。分发时请附许可全文或链接，并保留 [署名声明](NOTICE.md)。许可仅覆盖本项目自有代码，不包含游戏、工坊内容或第三方依赖。

## 0.9.0 历史实测 · 300 个 Mod，进菜单少等约 92 秒

以下菜单和对局数据来自 [0.9.0 测试与 CSV](docs/benchmarks/)，只反映当时的版本、配置和硬件。

2026-12-14 插电实测。菜单测试固定 300 个 Mod、366 个 RFC。基线用同一 DLL 开启 `ObserveOnly`，优化补丁为零。首次采集耗时 **78.78 秒**，之后两次启动直接登记了 340 个包，剩余 26 个由游戏正常加载。

| 菜单指标 | 仅监测 | 0.9.0 后续两次平均 | 变化 |
|---|---:|---:|---:|
| 进菜单 | 104.72 秒 | **12.64 秒** | −87.9% |
| 私有工作集 | 8,815.7 MiB | **1,503.5 MiB** | −82.9% |
| 私有提交量 | 16,196.5 MiB | **3,247.3 MiB** | −80.0% |

### 进局要等多久？

另用 170 个 RFC、32 个变更器和 64 个参战位置，连续玩两张地图。优化组开启 Smart 复用、音频和地图缓存。下表取两轮均值，时间包含切图和部署。

| 地图 | 从开局到进入对局 | 私有工作集 | 平均 FPS |
|---|---:|---:|---:|
| 首局 · 群岛 | 29.33 → 35.05 秒 | 8,921 → 5,438 MiB | 46.88 → 45.67 |
| 同阵容第二局 · 硫磺岛 | 53.47 → 18.83 秒 | 10,811 → 5,992 MiB | 35.26 → 34.55 |

**首局多等了 5.72 秒**，因为部分加载推迟到选好阵容之后。第二局两次均复用 85 个包，模组回填耗时低于 1 毫秒，完整开局平均少等 34.64 秒。两图平均 FPS 略降。换阵容、内存紧张或没有缓存时，结果会不同。

测试机为 Core Ultra 9 185H、RTX 4060 Laptop、32 GB 内存。使用 Unity batchmode 和 D3D11，帧率取开局后第 5 至 35 秒，不能直接推算全屏表现。基线首轮第二局在采样后触发低内存保护，未完成整局。[逐轮记录、异常与测试限制](docs/benchmarks/README.md)

## 为什么能省内存？

1. **菜单只登记需要的信息。** 原版在进菜单前就加载启用的内容包。首次运行时，插件从游戏取得条目和缩略图。以后用文件大小、修改时间和头部摘要检查变动，新增或更新的包重新采集。遇到缺失、损坏或不支持的目录记录，交给游戏正常加载。
2. **预览和开局时补齐资源。** 预览时加载对应模型，开局时按双方阵容和启用的变更器，最多四路并发加载。模型和脚本对象填回原来的条目，尽量保留预设和脚本已有的引用。[两阶段加载细节](docs/M2.zh-CN.md)
3. **连局保留能复用的包。** Smart 在内存充足时保留上一局资源。换装先释放不再需要的包，再补齐新增部分。内存紧张或回菜单满 5 分钟时回收，保护当前预览。
4. **减少重复驻留。** 工坊图标按需解码，上传后释放 CPU 副本。静态网格优化在 0.9.3 新配置中默认关闭。手动开启后会排除碰撞等仍需读取数据的用途。可选的本地工具能增量构建 LZ4 分块缓存，并让符合条件的长音频压缩驻留。[工坊和本地 Mods 缓存步骤](docs/INSTALL.zh-CN.md#可选加速)
5. **清理退局后仍被引用的资源。** 寻路线程结束后解除旧节点数组引用，修正 Lua 对象缓存对失效对象的判断，并处理残留的渲染纹理和重复战绩回调。[跨局内存追踪](docs/RETENTION.zh-CN.md)

早期专项测试中，[地图 B 进入时间从 44.60 秒降至 12.54 秒，第三次退局失效 Lua 代理从 4,528 降至 0](docs/M1-RESULTS.zh-CN.md)。另一次[寻路清理对照](docs/RETENTION.zh-CN.md)中，第三次退局清理从 1,038 ms 降至 388 ms。这些测试的版本和配置与上面的 0.9.0 复测不同。

## 首次启动与升级

关闭游戏，安装 BepInEx 5 x64 后，把插件 ZIP 解压到含 `ravenfield.exe` 的目录。仅保留一份 `BepInEx/plugins/RavenfieldMemory/RavenfieldMemory.dll`。工坊更新后需要重新解压插件，升级保留已有配置。日常使用无需 Python。

- **采集目录时**，`Indexing new mods` 表示插件正在登记新包。若出现 `Loading paused`，下次启动仍可复用已写入的目录记录。选择 `Quit Safely & Restart (Recommended)` 只会退出游戏，请从 Steam 手动重新启动。也可以释放内存，等待队列自动恢复。`Continue Anyway` 只跳过本次暂停，内存不足时继续加载可能导致卡死或崩溃。
- **已有配置时**，检查 `BepInEx/config/org.ravenfield.memory.cfg`。0.9.3 的新配置在 `[Memory]` 下默认使用 `ReleaseStaticMeshes = false`。旧版若已设为 `true`，升级会保留该值。若某些 Mod 需要读取网格顶点，可改为 `false` 后重启。
- **开局失败时**，记录 `Failed to load` 后的文件名和原因，点 `Close` 返回菜单。若已标记该包交给游戏原生加载，请重启游戏。若标记写入失败或问题反复出现，将 `[Loading]` 下的 `TwoStageLoading` 改为 `false` 并重启。

## 已知限制

- 首次采集、模组更新或遇到不适合按需加载的包时，游戏仍需完整加载资源。触发内存保护后，插件会暂停新的加载任务，已开始的任务仍会占用内存。若多次重启仍停在同一处，请减少启用的模组。
- RavenM Community EA40 建房时若已有按需加载的条目，请等待模组重载完成。RavenM 接口不匹配时，本次启动使用游戏原生加载。
- 进入主菜单后，如果看到降级提示，请查看原因。点右上角的 `X` 可手动关闭，提示也会在约 12 秒后自动消失。详情见 `BepInEx/LogOutput.log`。若启动时无法写入 `BepInEx/RavenfieldMemory/Catalog/`，插件会停用两阶段加载。
- 部分 Mod 或插件会在菜单阶段直接读取资源。可先关闭 `TwoStageLoading`。若要停用全部优化，在 `[General]` 下设置 `ObserveOnly = true` 后重启。

[0.6.0 连局实测、开关与回退](docs/RETENTION.zh-CN.md) · [0.5.1 安装缓存与回退](docs/M1.zh-CN.md) · [大库和真实对阵实测](docs/M1-RESULTS.zh-CN.md) · [0.9.0 两阶段加载](docs/M2.zh-CN.md) · [0.4.1 连局与兼容性](docs/M0-041.zh-CN.md) · [Shader 实验](docs/SHADERS.zh-CN.md) · [全库普查与首轮 M0 验收](docs/M0.zh-CN.md) · [复现资产普查](tools/census/README.zh-CN.md) · [0.3.0 退局与脚本保护](docs/SCRIPTS.zh-CN.md) · [0.2.0 连局与重载实测](docs/SESSIONS.zh-CN.md) · [优化路线](docs/ROADMAP.zh-CN.md) · [已验证结果与局限](docs/STATUS.zh-CN.md) · [测试协议](docs/TESTING.md)

## 运行与停用

0.9.8 默认内置三份已核验的 Assembly-CSharp（旧版 `01e42e23`、Steam 正式版 27380233 的 `49372f45`、Steam 正式版 27595107 的 `e9c0a21d`）。遇到未来的 Unity 2020.3.49f1 热更新时，插件会先用 `Mono.Cecil` 自动核验全部目录读写点、运行时结构与 A* 导航契约；契约完全匹配时自动完整启用，无需改配置。只有游戏真正修改了内部结构且未开启实验开关时，插件才会安全停用并给出明确提示。仅当 BepInEx 成功加载插件时才能显示降级提示。

**Future Steam updates**  Reviewed builds (`01e42e23`, `49372f45`, `e9c0a21d`) activate immediately. On future Unity 2020.3.49f1 hotfixes with a new MVID, the plugin automatically runs read-only structural contract checks (`CatalogContract` + `NavigationContract`) via BepInEx's `Mono.Cecil` and activates normally if all audited fields, access sites and critical IL match. If a game update genuinely changes internal layouts, the plugin fails closed with a specific notice; advanced users can optionally try `[General]` → `AllowUnverifiedBuild = true` for limited compatibility mode (isolated per-MVID catalog, skipping unverified modules). Check `BepInEx/LogOutput.log` for verification details.

1. 先关闭游戏。若曾安装 RF Load Guard、RF Pooled 等旧实验版，请先移出插件目录并备份。检测到旧版插件 ID 时本插件只观察。请勿将其他插件或游戏文件一起删除。
2. 将插件 ZIP 解压到已装 BepInEx 的游戏根目录，得到 `BepInEx/plugins/RavenfieldMemory/RavenfieldMemory.dll`。按平常方式启动。无需复制作者的工坊内容、缓存、配置或测试程序。
3. 首次运行后可以查看 `BepInEx/LogOutput.log` 中的 Ravenfield Memory 行。正常开启图标优化会出现 `Icons release=True defer=True`。若显示 `No patches` 或 `Icon hooks unavailable`，先核对版本与补丁冲突。
4. 更改 `BepInEx/config/org.ravenfield.memory.cfg` 后重启。若有图标或兼容问题，可用 ObserveOnly 排查。完全停用只需退出游戏，把本插件文件夹移出 plugins。
5. 本插件不改变订阅、启用项、存档和原始文件。读取像素的其他插件可能依赖图标保留 CPU 副本，或者要求启动时图标已经可用。需要在登记阶段读像素时，关闭 OnDemand 和 ReleaseCpuCopy 两项，或启用 ObserveOnly。只关闭 ReleaseCpuCopy 仍会延迟取图。浏览大量图片后部分贴图仍会留在内存。

## 0.9.8 配置默认值

下表是新配置的默认值。升级会保留已有设置。已安装本地分块缓存时，首次生成配置会自动打开 `BundleCache` 和 `VerifyAhead`。

| Section / Key | 默认 | 行为 |
|---|---|---|
| General / ObserveOnly | false | 打开后不安装任何行为补丁，适合建立同一台电脑的对照 |
| General / AllowUnverifiedBuild | false | 同一 Unity 版本遇到新 MVID 时，可手动试用有限兼容模式。按模块检查，失败跳过，目录单独采集。[适用范围与回退](docs/INSTALL.zh-CN.md#后续游戏热修) |
| Diagnostics / Monitor | true | 本地记录启动、内容加载、菜单、对局阶段的内存数值 |
| Diagnostics / MatchHistory | false | 在已核验版本记录每局 Update 间隔分位数、慢帧计数和内存。独立于 Monitor、WriteCsv，纯观察模式也能用 |
| Diagnostics / WriteCsv | false | 约每 250 毫秒记录一次，要求 Monitor 已开启。每次启动产生独立文件，长期使用请按需关闭 |
| Icons / ReleaseCpuCopy | true | 图标解码后不保留 CPU 可读副本，保留原始显示分辨率 |
| Icons / OnDemand | true | 仅延后普通图标。地图及非本地盘符等跳过延迟。列表每帧至多发起一次新解码，选择器可能同步读盘 |
| Diagnostics / Retention | false | 采样最多六轮旧局对象、寻路缓冲与脚本事件，使用 RetentionReport.ps1 阅读 |
| Experimental / TrimPathBuffers | true | 在经过核验的寻路系统完成销毁后，释放已停止工作线程的空搜索数组。自动跳过其他版本及有冲突的销毁钩子 |
| Experimental / TrimPathReferences | true | 清除闲置连接数组中已销毁节点的引用，保留数组与活动节点 |
| Experimental / TrimEventReferences | true | 退局后尝试释放已脱离且脚本已死亡的最后调用记录，不重置脚本环境 |
| Experimental / CollectOnMenu | false | 退局在菜单稳定后执行一次托管 GC，可能产生明显停顿 |
| Loading / TwoStageLoading | true | 按包建立本地目录，后续按需加载。RavenM 房间内改为完整加载 |
| Loading / ReleasePolicy | Smart | 仅在物理可用内存至少 3072 MiB、提交余量至少 4096 MiB 时保留上局资源。菜单停留五分钟后释放。Always 在退回稳定菜单后释放全部非预览包 |
| Loading / StrictFullHash | false | 打开后每次启动首次使用缓存时计算完整 SHA-256。默认核验长度、UTC 时间、UnityFS 文件头与块表指纹 |
| Memory / ReleaseStaticMeshes | false | 开启后，回填时释放纯渲染网格的 CPU 副本。依赖读取顶点的脚本可能受影响 |
| Loading / VerifyMapsAhead | true | BundleCache 与 VerifyAhead 同时开启时，在后台校验一张选中的自定义地图，加载协程逐帧等待 |
| Diagnostics / AssetCensus | false | 需要 Monitor。菜单和对局稳定后扫描资产数量、可读性和运行时大小。会干扰计时，单独测量 |
| Fixes / ObjectCache | true | 修正原有 Lua 清理器读取的键字段，保留原清理周期和弱引用判断 |
| Fixes / TextAssetSnapshot | false | 内容登记完成后解除最后一次文本资源比对数组的引用，保留游戏原有的来源登记 |
| Fixes / HavenWeaponGuard | true | HavenM 的 AI 遇到无弹体武器时跳过手雷检查 |
| Fixes / AnimationFallback | true | 动画骨骼查询缺少有效动画器、骨架或目标变换时，回退到角色根位置。独立的布娃娃路径不变 |
| Fixes / SceneResources | true | 在新预览相机启动后解绑已销毁相机的分辨率事件。退回单场景菜单时处理失效拥有者的私有后台渲染纹理和过期引用 |
| Fixes / MissingEvent | true | 对场景物件最后的空事件调用做保护。已有的事件及订阅异常仍走原路径 |
| Fixes / MapImages | true | 移除地图 PNG 预览图 CPU 副本。需要像素读回时关闭 |
| Fixes / PickerCache | false | 在重新登记完成且没有待绘制项目时，释放载具预览缓存中过期的字典项，保留其他引用 |
| Diagnostics / ShaderCandidates | false | 使用本地索引统计可共享材质，优先于 ShaderReuse，保留原绑定 |
| Experimental / ShaderReuse | false | 根据本地索引和运行时核验共用重复 Shader。参见 [准备与回退](docs/SHADERS.zh-CN.md) |
| Experimental / RetireChangedSelection | false | 需要 RetireReplaced。改选后只处理前后都启用且能核对的项目。保留退出选择项目的旧查找表 |
| Experimental / GuardCopyRotation | true | 仅目标丢失的帧跳过旋转同步，重新绑定后恢复 |
| Experimental / RetryFaultingUpdates | false | 同一脚本实例的 Update 连续八次在同一位置访问空值时，改为每 0.25 秒重试，成功即恢复。可能影响脚本时序 |
| Experimental / DeduplicateTracker | true | 避免在同一管理器上重复注册同一内置战绩统计回调。可能改变原本重复计数的战绩 |
| Experimental / TraceSurvivors | false | 附带开启重载审计。按加载代次记录 Unity 对象和可能留存它们的集合，扫描本身有开销 |
| Experimental / CollectAfterReload | true | 需要显式开启 RetireReplaced，旧配置保留原值。只在确认已移除旧登记引用且主菜单空闲时请求一次 Unity 闲置回收，可能造成明显停顿 |
| Experimental / AuditReload | false | 追踪游戏五类登记表的变化，只记计数 |
| Experimental / RetireReplaced | false | 额外读取原包核对指纹。默认仅在同一批内容每项均能核对时尝试移除旧登记引用。可能延长载入，尚未验证全部脚本，限测试环境 |
| Loading / BundleCache | 缓存目录存在时开启 | 加载已核验的本地 RFC、RFL 缓存，自动安装同名冲突检查 |
| Loading / CacheRoot | 空 | 默认 BepInEx/RavenfieldMemory/Cache，可指定绝对路径 |
| Loading / VerifyAhead | 缓存目录存在时开启 | 需打开缓存。提前核验最多四个内容包，期间短暂阻止写入 |
| Loading / DynamicAdmission | false | 设为 true 时强制启用队列内存保护。开启 TwoStageLoading 时，首次建目录的首个队列、物理内存总量 ≤ 20 GiB 的电脑以及至少含 8 个待采集新包的队列都会自动启用保护 |
| Loading / ReserveMiB | 1536 | 提交余量保留值，另计下一包估值 |
| Loading / FreePhysicalMiB | 1536 | 可用物理内存保留值 |
| Experimental / InflightMiB | 0 | 按游戏请求顺序读取 UnityFS 块表，限制同时在途的估算解包量。0 表示没有手动预算，内存保护启用时采用 256 MiB。未知或超大文件会独占放行。该值不是整个进程的 RAM 上限 |

## 连续开几局后变卡

旧版中的 GuardHudSource、CollectOnReturn、UnloadOnReturn、PruneSceneCache 不再生效。运行前备份原配置，避免重复创建同名分组。重启后生效。0.3.0 文档只记录历史实验。

~~~ini
[Diagnostics]
MatchHistory = true
AssetCensus = false

[Fixes]
ObjectCache = true
TextAssetSnapshot = false
SceneResources = true
MissingEvent = true
AnimationFallback = true
HavenWeaponGuard = true

[Experimental]
GuardCopyRotation = true
~~~

1. 先用 General / ObserveOnly 记录一轮无补丁基线，再做固定图标设置的单项对照。五次进入同一场景，分别回菜单停留至少 12 秒，保留每次启动的日志。
2. 分开测试 Fixes 中的选项和 Experimental / DeduplicateTracker。若战绩、菜单、角色或脚本异常，关闭对应选项并重启。避免将开启 AssetCensus 的帧时间当成正常表现。
3. 在解压后的源码目录中读取该轮日志。只能对比同样的场景、复活人数、脚本和画质。请勿上传包含私有路径的原始日志。

~~~powershell
.\MatchReport.ps1 -Log '<本轮 LogOutput.log 的路径>'
.\MatchReport.ps1 -Log '<本轮 LogOutput.log 的路径>' -Json
~~~

- point 的 menu 是菜单稳定五秒时的采样，playing 是游戏识别为对局五秒后的采样，end 是结束或离开时汇总。第 0 轮是首次进入菜单。短暂途经的菜单可能没有采样。直接重开且引擎没有经过可识别的过渡阶段时，记录可能合并。当前测试覆盖返回主菜单再开局。
- P95ms、P99ms 是相邻 Update 的墙钟间隔分位数，按 0.25 毫秒向上分桶。Slow33 与 Slow100 为达到 33.33 及 100 毫秒的帧数。统计排除开局前五秒、游戏暂停和前台失焦期间。载入、切场景及插件自身耗时仍可能影响读数。后台测试的间隔不等于前台呈现的帧率。
- Tracker 是该局观察到的内置结算回调份数。它持续增长可以说明重复订阅，不能单独解释卡顿。先查看 P95ms、P99ms、长帧数有没有逐局上升，再核对 PrivateMiB、MonoMiB 和 FreeMiB。重复开局与手动重载 Mod 是两条不同的路径。

### 排查重复报错

如果回调和内存数值稳定，但游戏仍然卡顿，先检查 Unity 的日志。游戏退出后，在本机运行下列命令。大日志采用逐行读取，脚本会从源码包本地编译一个只读计数器，运行时插件不依赖此工具。

~~~powershell
$folder = Join-Path $env:USERPROFILE 'AppData\LocalLow\SteelRaven7\RavenfieldSteam'
.\PlayerReport.ps1 -Log "$folder\Player.log"
.\PlayerReport.ps1 -Log "$folder\Player-prev.log" -Json
.\ScriptReport.ps1 -Log "$folder\Player.log" -IncludeWarnings
.\ScriptReport.ps1 -Log "$folder\Player-prev.log" -IncludeWarnings -IncludeNames -Json
~~~

Section 为按 Loading scene 文本划分的日志段，0 表示第一处分段前，段数不等于完成局数。NullReferences 统计空引用错误的起始行，BoneStackLines 和 RotationStackLines 是特定调用栈行数，UnreadableLines 是不可读资源提示行数，IndexErrors 和 VertexErrors 是具体读取失败行数。这些计数有重叠。MaxUnloadMs 是该段内 Unity 闲置对象清理记录的最大毫秒数。加载日志带有完整细分时，使用 -Json 查看同一次最长回收的 LoadedAtMax 存活对象数、MarkMsAtMax 对象标记耗时和 MarkPercentAtMax 标记耗时占比。没有对应记录的字段留空。此工具不识别责任 Mod，也不会屏蔽报错。

ScriptReport 按脚本、行号、错误类型与场景段统计。默认只看 Lua Error。部分版本把运行时异常列为 Lua Warning，使用 -IncludeWarnings 单列这类记录。脚本编号仅在同一日志内有效，-IncludeNames 仅供本机定位。详见[脚本排查与实测](docs/SCRIPTS.zh-CN.md)。

若慢帧与报错同步增长，先备份配置，使用同一地图和人数，对比无额外变更器、使用游戏原始外观、恢复原组合的情况，每次只改变一个变量。若卡顿仅在某张地图出现，优先做 A→B→A 的同进程对照。保留日志的时间范围，避免用旧文件推断当前版本。

## 重载诊断

TraceSurvivors 日志的各类对象按“当前总数/较早代次且连续可见的数量”显示。首次加载前的对象只计入总数。textSnapshot 是加载器保留的文本快照长度及其中早期对象数量。configOutsideList 表示未出现在当前变更器列表的配置键。两者均只读。扫描通过整数 ID 对比相邻快照，每张表最多 20 万条，超过时停止追踪。未被采样到的生灭、ID 复用、其他场景或脚本新建对象会影响判读。一次扫描只能表明对象可见，不能证明全部持有关系。

RetireChangedSelection 允许跨选择核对，在整个项目进出选择时保留其表以供旧存档解析。内容暂时缺失、回调失败、含战役组件或有补丁的批次跳过清理。没有删除变更器配置键。RetireReplaced 完成来源、顺序和引用核验，等待游戏的内容初始化回调正常返回后再次核验。CollectAfterReload 只能在确实移除了旧登记引用时触发，首次启动、普通连局、改选或加载失败均不会据此触发。插件调用 `Resources.UnloadUnusedAssets()`，由 Unity 判断哪些资源可以回收。此时菜单可能会短暂停顿。如果其他插件在重载后缺少资源，请关闭 `CollectAfterReload` 并重启游戏。

## 图标兼容范围

- 延迟路径仅处理固定盘标准路径下不超过 2 MiB 的普通 icon.png。同步解码前检查格式，PNG 与 JPEG 的单边不超过 4096，总像素不超过 4,194,304。GIF 只显示第一帧，画布单边最多 2048。识别失败或尺寸超限时改用游戏原来的异步请求。它仍可能加载大图或无法显示损坏的文件。
- 文件临时被占用时，等待约 0.3 秒再请求一次。已绑定的列表和选择器会在有限时间内等待结果。若文件持续不可读，可能需要重新打开列表或重新加载。插件不会反复重试。固定盘下的目录链接仍可能指向远端。慢盘、快速滚动和一次显示很多选择器时仍可能卡顿。

资源重载实验仅适合隔离测试。改选后可能一直跳过清理，需要重启游戏。它只在修改列表本身发生错误时尝试撤销。后续其他脚本出错不会自动还原旧引用。

## 自测 RAM

开启 WriteCsv，冷启动和热启动分开记录。CSV 位于 `BepInEx/RavenfieldMemory`。从源代码目录运行以下命令，路径换成自己的文件。

```powershell
.\Summarize.ps1 -Csv '<RAM CSV 文件>'
.\Summarize.ps1 -Csv '<RAM CSV 文件>' -Json
```

优先看 PrivateWorkingMiB 及 CommitMiB，结合 WorkingMiB、AvailableMiB、UnityMiB 判断。空的私有工作集表示系统未提供此计数。不同列存在重叠，不能相加。工具汇总连续阶段最后 2.5 秒的中位数，菜单和 Mod 列表同属菜单阶段，测纯菜单时应避免打开列表。未知程序集只记录 unknown 阶段。采样来自主线程，长帧之间可能漏采，系统提供的进程峰值另列。

### 在自己的 Mod 库里比较

先以 ObserveOnly 采集 A，再以默认功能采集 B。保持本局 Mod、设置、地图、人数和操作相同。每次都重新启动游戏。重复三对以上并轮换先后顺序。以下示例假设已经分别保留对应的六个 CSV 文件。

~~~powershell
.\Compare.ps1 -Baseline .\A1.csv -Optimized .\B1.csv
.\Compare.ps1 -Baseline .\A1.csv,.\A2.csv,.\A3.csv -Optimized .\B1.csv,.\B2.csv,.\B3.csv -Json
~~~

脚本按输入顺序将每个 A 与对应 B 配对。Delta 是各对 B 减 A 的中位数，负数代表减少。MinDelta 和 MaxDelta 给出范围，单位均为 MiB。菜单和实战按出现顺序编号。某阶段不足五秒、末段不足三个样本或指标缺失时，该对指标计入 Skipped。阶段顺序或次数不同会拒绝合并。脚本不能核实两次的 Mod 是否一致。不要混合冷启动和热启动。

## 可选的音频检查

[音频候选检查工具](tools/audio/README.zh-CN.md) 对用户指定的可信 RFC 做离线、只读的引用检查。它单独使用 Python，游戏插件无需启动它。输出以 PCM16 折算的体积估计，不能代表实测内存收益。当前插件未改音频播放或预载。

## Build from source

Use Windows PowerShell or PowerShell 7 with .NET Framework 4.x, Visual Studio 2022 Build Tools (Roslyn), and the stable 64-bit Steam game with BepInEx 5 installed. Run these commands in the extracted v0.9.8 source directory. The build references local game assemblies without copying them. It does not download or install files into the game.

```powershell
$env:RAVENFIELD_DIR = '<your Ravenfield directory>'
.\Test.ps1 -Game $env:RAVENFIELD_DIR
.\Pack.ps1 -Deterministic -Game $env:RAVENFIELD_DIR
```

The v0.9.8 release archives and checksums go to `dist/0.9.8/`. Use [Verify-v0.9.8.ps1](Verify-v0.9.8.ps1) with the [verification guide](SECURITY.md) to check the extracted release DLL.

Run `.\Test.ps1` without a configured game path for the synthetic tests. Pass `-Scan <mod folder>` alongside `-Game` for an optional read-only header census. To compile only, use `.\Build.ps1 -Game '<your Ravenfield directory>'`. The built DLL is under `build/`.

### Deterministic builds

For a local reproducibility check, run the following commands in two clean copies of the same source with identical line endings, compiler and dependency bytes.

```powershell
.\Build.ps1 -Game '<your Ravenfield directory>' -Deterministic
Get-FileHash .\build\deterministic\RavenfieldMemory.dll -Algorithm SHA256
```

The script finds Roslyn with `vswhere`. To choose a specific installation, add `-RoslynCsc '<full path to Roslyn\csc.exe>'`. Compare the two DLL hashes. Check `build/deterministic/inputs.sha256` for differences in source, references and compiler files.

Do not attach an entire BepInEx log, local mod index or game folder to a bug report. Include the game build, loader version, aggregate counters, what happened and any sanitized errors. Review [the test protocol](docs/TESTING.md) and [known limitations](#已知限制).
