# Ravenfield Memory 0.9.8 安装与回退

## 安装前必读 / Before you install

1. **平台 / Compatibility**　仅支持 Windows 64 位、Steam 正式版 Ravenfield 和 BepInEx 5。暂不支持 Beta 分支、Linux 和 macOS。<br>
   Requires 64-bit Windows, the stable Steam build of Ravenfield and BepInEx 5. Beta branches, Linux and macOS are unsupported.
2. **手动安装 / Manual install**　工坊订阅只会下载压缩包。先安装 BepInEx 5，再将 `RavenfieldMemory.dll` 放入 `BepInEx/plugins/RavenfieldMemory/`。<br>
   Subscribing only downloads the ZIP. Install BepInEx 5, then put `RavenfieldMemory.dll` in `BepInEx/plugins/RavenfieldMemory/`.
3. **首次启动 / First launch**　首次采集目录时，内存占用可能接近原版。8–16 GB 电脑遇到内存紧张时，可按提示安全退出，再手动重启游戏。通常第二次启动就能复用已有记录、降低内存占用。完成采集所需次数取决于可用内存和模组数量。<br>
   Building the catalog can use about as much RAM as the unmodified game. On an 8–16 GB PC, if prompted, quit safely and relaunch the game manually. The second launch usually reuses saved entries and needs less RAM. Larger collections or limited memory may require more launches.
4. **写入范围与卸载 / Files and removal**　插件不改写系统文件、注册表、存档或工坊 Mod 原件。卸载只需退出游戏，删除 `BepInEx/plugins/RavenfieldMemory/`。<br>
   The plugin leaves system files, the registry, saves and original Workshop mods untouched. To uninstall, close the game and delete `BepInEx/plugins/RavenfieldMemory/`.

## 安装或更新

1. 关闭游戏，先安装 BepInEx 5 x64。如装过 RF Load Guard 或 RF Pooled 等旧实验版，先移出插件目录并备份。升级时只保留一份 `RavenfieldMemory.dll`。
2. 从 [GitHub 发布页](https://github.com/yuriyuri-unoffical/RavenfieldMemory/releases) 下载 `RavenfieldMemory-plugin.zip`，或订阅后在 Steam 库的 `steamapps/workshop/content/636480/3855959144/` 找到同名文件。按[校验指南](../SECURITY.md)核对解压后的 DLL。
3. 把压缩包解压到含 `ravenfield.exe` 的目录。确认 `BepInEx/plugins/RavenfieldMemory/RavenfieldMemory.dll` 存在。工坊更新后需要手动重新解压。若要自动启用下方的可选缓存，请在首次生成配置前建好。
4. 启动游戏，看到 `Indexing new mods` 时，插件正在采集新模组，首次可能要等几分钟。已完成的记录会逐包保存，后续启动时复用。新增、更新或不适合按需加载的模组仍可能需要完整加载。开局出现 `Loading mods` 时请等待进度完成。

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

## 选择菜单

从 0.9.5 升级时只需替换 DLL，已有目录可继续使用。以下功能随已核验构建的两阶段加载生效。

- 皮肤预览保存在 `BepInEx/RavenfieldMemory/Catalog/thumbs/v1/skins/` 下。原版、Jello 鹰队和渡鸦队各用一个子目录。升级皮肤包后会重新生成。想手动刷新时，退出游戏再删除这个缩略图目录即可。
- 载具选择页按可见区域加载预览。符合条件的载具缩略图会保存在 `BepInEx/RavenfieldMemory/Catalog/thumbs/v1/`，下次启动可复用。
- 快速筛选、搜索或返回打断皮肤预览后，再次显示该格时会继续加载。
- 皮肤或载具包读取失败时，格子保留真实名称。退出游戏前可在 BepInEx/LogOutput.log 搜索 `Catalog hydrate failed`，查看包名和原因。待工坊下载完成后重新启动游戏。
- 在 MODS 页切换项目后，点 **RELOAD MOD CONTENT** 并等重载完成，再打开选择页。已关闭的项目仍可在 MODS 管理页重新启用。

## 后续游戏热修

0.9.8 默认支持旧版 `01e42e23`、Steam 正式版 27380233 的 `49372f45` 以及 Steam 正式版 27595107 的 `e9c0a21d`（均为程序集 MVID 前八位），无需开实验开关。

后续若游戏推送同一 Unity 版本（`2020.3.49f1`）的小型热修并生成新的 MVID，插件会在启动时自动用 `Mono.Cecil` 核验所有冷字段读写点、关键方法签名与 A* 导航结构；若结构完全一致，会**自动以已核验状态完整启用**并继续复用已有目录与缩略图缓存。

只有当游戏大改了插件依赖的内部结构导致自动契约检查未通过时，插件才会安全停用并提示“游戏更新修改了内部结构”。此时建议等待对应插件更新；如需提前试用有限兼容模式，可关游戏后在 `BepInEx/config/org.ravenfield.memory.cfg` 的 `[General]` 下将 `AllowUnverifiedBuild = false` 改为 `true` 并重启（仍需 Windows x64、BepInEx 5 和 Unity 2020.3.49f1，未经核验的游戏版本与 RavenM 同时使用时采用原生加载）。

兼容模式会跳过检查失败的模块，暂不执行连局引用清理、着色器复用、重载实验及静态网格释放等操作。两阶段加载还会核对游戏方法签名和资源字段的访问位置。未知版本按完整 MVID 单独建目录，首次采集时内存可能升高。通过这些检查仍可能遇到兼容问题。异常时改回 `false` 并重启，查看 `BepInEx/LogOutput.log`。

## 首次采集遇到内存不足

启用两阶段加载后，首次建目录时，插件会在第一个加载队列中自动检查可用内存和系统提交余量。此后，如果电脑物理内存总量不超过 20 GiB，或同一队列中有至少 8 个待采集的新包，也会启用保护。一个 Mod 可能包含多个内容包。

余量不足时会暂停队列，显示 `Loading paused`。已写入的目录记录保留在 `BepInEx/RavenfieldMemory/Catalog/`。可释放内存后等待自动继续，或使用提示中的按钮。

- **Quit Safely & Restart (Recommended)** 只退出游戏。等游戏完全退出，再从 Steam 手动启动，以便复用已保存的记录。
- **Continue Anyway** 只跳过当前这次暂停。继续加载仍可能导致卡死或崩溃。若多次重启仍停在同一处，请减少启用的模组。

## 配置与已知限制

修改配置前先退出游戏，编辑 `BepInEx/config/org.ravenfield.memory.cfg` 后重新启动。升级会保留以前的设置。以下为 0.9.8 **新配置**的默认值。

| 分组 | 默认设置 | 说明 |
|---|---|---|
| `[Fixes]` | `HavenWeaponGuard = true` | HavenM 的 AI 将无弹体武器视为非手雷。 |
| `[Loading]` | `TwoStageLoading = true` | 启用目录采集和按需加载。RavenM 房间内完整加载。无法识别 RavenM 接口时，本次启动使用原生加载。 |
| `[Loading]` | `DynamicAdmission = false` | 默认仍允许上述自动保护。设为 `true` 可强制启用队列内存保护。 |
| `[Loading]` | `ReleasePolicy = Smart` | 内存充足时复用上一局资源，内存紧张或回菜单满 5 分钟时释放，保留当前预览。要每局都释放非预览资源，可选 `Always`。 |
| `[Memory]` | `ReleaseStaticMeshes = false` | 保留静态网格的 CPU 副本，供需要读取顶点的脚本使用。旧版配置为 `true` 时，需手动改为 `false` 才会采用新默认值。 |

- **进入主菜单时看到降级提示**，可查看原因后点 `X` 关闭，约 12 秒后提示也会自行消失。查看 `BepInEx/LogOutput.log` 中与 Ravenfield Memory 有关的行，核对游戏版本、加载器和旧插件。反馈时只提供去掉用户名及本地路径的报错片段。
- **看到 `cannot write catalog` 或 `Write access denied` 时**，插件无法写入目录。启动时检查未通过会停用两阶段加载。请检查当前用户是否可以写入 `BepInEx/RavenfieldMemory/Catalog/`，再重新启动。
- **开局显示 `Failed to load`**，请记下文件名与原因，点 `Close` 返回菜单。若已标记为由游戏原生加载，重启游戏后再试。若标记保存失败或仍无法开局，将 `[Loading]` 下的 `TwoStageLoading` 改为 `false` 并重启。

## 可选加速

日常游戏无需 Python。想加速首次开局，可用 Python 3.11 在本机生成分级音频缓存。解压源码包，在含 `tools` 的文件夹打开 PowerShell，依次运行下列命令。输入游戏目录和工坊的 `steamapps\workshop\content\636480` 目录，也可输入本地 Mods 目录。

```powershell
$game = Read-Host '游戏根目录'
$mods = Read-Host '模组目录'
py -3.11 -m venv .venv
$py = '.\.venv\Scripts\python.exe'
& $py -m pip install UnityPy==1.25.4 lz4==4.4.5
& $py -I -B .\tools\cache\build_cache.py $mods "$game\BepInEx\RavenfieldMemory\Cache" --audio-tiers
```

短于 2 秒的音效保持原样，符合条件的较长音频采用压缩驻留。只使用自己生成的缓存。原模组保持不变，更新模组后可重跑最后一行。若已有配置，退出游戏，将 `[Loading]` 下的 `BundleCache` 和 `VerifyAhead` 改为 `true`，`CacheRoot` 留空后重启。需要完整校验时设 `StrictFullHash = true`。

## 停用或卸载

- **停用优化**　退出游戏，把配置中 `[General]` 下的 `ObserveOnly` 设为 `true`，重启后只做监测。
- **卸载插件**　退出游戏，删除 `BepInEx/plugins/RavenfieldMemory/` 即可。只取消订阅不会移除手动安装的插件。请保留其他插件和 BepInEx 本身。
- **可选清理**　若要回收磁盘空间，可另删 `BepInEx/RavenfieldMemory/` 下的 `Catalog`、`CacheIndex` 和 `Cache`。删除 `Catalog` 会清除已采集的记录。无需删除工坊内容或存档。
