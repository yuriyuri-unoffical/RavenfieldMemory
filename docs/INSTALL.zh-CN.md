# Ravenfield Memory 0.9.0 安装与回退

## 安装

1. 关闭游戏。使用 Windows 64 位 Ravenfield 和 BepInEx 5。若装过旧版，先移走旧 DLL，避免重复加载。
2. 把 `RavenfieldMemory-plugin.zip` 解压到含 `ravenfield.exe` 的目录。确认文件位于 `BepInEx\plugins\RavenfieldMemory\RavenfieldMemory.dll`。
3. 正常启动。如需自动启用下方的可选缓存，请在首次启动前建好。首次会自动采集模组目录，可能要等几分钟。第二次起，未变更的模组按需加载。开局出现 `Loading mods` 时请等进度完成。

默认保留上一局使用的资源，方便同阵容连玩。内存紧张或回菜单满 5 分钟时会释放，当前预览继续保留。想每局都释放，在 `BepInEx\config\org.ravenfield.memory.cfg` 的 `[Loading]` 下改为 `ReleasePolicy = Always`。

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

关闭游戏，在配置的 `[General]` 下改为 `ObserveOnly = true` 可停用全部优化。要卸载，移走 `BepInEx\plugins\RavenfieldMemory` 文件夹即可。若要回收磁盘空间，可另删 `BepInEx\RavenfieldMemory` 下的 `Catalog`、`CacheIndex` 和 `Cache` 目录。保留原模组和存档。
