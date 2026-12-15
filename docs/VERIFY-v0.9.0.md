# Ravenfield Memory v0.9.0 · DLL 核验 / DLL verification

**[VirusTotal · 0/69 detections · 2026-12-14](https://www.virustotal.com/gui/file/557ee19702929353f5db9ed0104a1b23ab2d6e3cd94fd0f6b991b578ae9c025f)** · [v0.9.0 source](https://github.com/yuriyuri-unoffical/RavenfieldMemory/tree/v0.9.0) · [SHA256SUMS.txt](https://github.com/yuriyuri-unoffical/RavenfieldMemory/releases/download/v0.9.0/SHA256SUMS.txt)

**RavenfieldMemory.dll · SHA-256 · 200,704 bytes**

```text
557ee19702929353f5db9ed0104a1b23ab2d6e3cd94fd0f6b991b578ae9c025f
```

## 核对下载文件 / Check the download

0.9.0 的工坊和 GitHub 压缩包把许可证放在不同位置，因此 ZIP 校验值不同。解压后，在包含 `BepInEx` 文件夹的目录打开 PowerShell，执行以下命令，核对上方 DLL 校验值。

The v0.9.0 Workshop and GitHub packages place the license files in different folders, so their ZIP hashes differ. Extract the plugin, open PowerShell in the directory containing `BepInEx` and compare the result with the DLL hash above.

```powershell
(Get-FileHash -Algorithm SHA256 -LiteralPath '.\BepInEx\plugins\RavenfieldMemory\RavenfieldMemory.dll').Hash
```

## 从源码复核 / Compare a local build

下载 [0.9.0 源码 ZIP](https://github.com/yuriyuri-unoffical/RavenfieldMemory/releases/download/v0.9.0/RavenfieldMemory-source.zip)，解压后把 [Verify-v0.9.0.ps1](../Verify-v0.9.0.ps1) 放在 `Build.ps1` 旁边。用装有 BepInEx 5 的 Windows x64 版 Ravenfield 作为编译依赖。

Extract the v0.9.0 source ZIP and save the verification script next to [Build.ps1](https://github.com/yuriyuri-unoffical/RavenfieldMemory/blob/v0.9.0/Build.ps1). From that directory, run these commands using your Windows x64 game installation with BepInEx 5.

```powershell
.\Build.ps1 -Game '<your Ravenfield directory>'
.\Verify-v0.9.0.ps1 -Dll '<extracted release DLL>' -RebuiltDll '.\build\RavenfieldMemory.dll'
```

脚本先核对发布 DLL 的完整 SHA-256，再比较本地编译结果。0.9.0 编译器每次都会生成新的时间戳和模块标识，脚本只在内存中对齐这两项后比较其余字节。

The script verifies the full SHA-256 of the published DLL first. The v0.9.0 compiler generates a new timestamp and module ID for each build. The script normalizes those fields in memory and compares all remaining bytes.

## 代码与文件读写 / Source and file access

| 0.9.0 源码 / Source | 用途 / Purpose |
| --- | --- |
| [Plugin.cs](https://github.com/yuriyuri-unoffical/RavenfieldMemory/blob/v0.9.0/src/Plugin.cs) · [Catalog.cs](https://github.com/yuriyuri-unoffical/RavenfieldMemory/blob/v0.9.0/src/Catalog/Catalog.cs) | 版本检查、加载补丁与 `ObserveOnly` 开关 / Version checks, loading patches and the observation-only option |
| [CatalogStore.cs](https://github.com/yuriyuri-unoffical/RavenfieldMemory/blob/v0.9.0/src/Catalog/CatalogStore.cs) · [CacheRoutes.cs](https://github.com/yuriyuri-unoffical/RavenfieldMemory/blob/v0.9.0/src/CacheRoutes.cs) | 读取本地 Mod，在 `BepInEx/RavenfieldMemory/` 下维护目录和校验记录 / Read local mods and maintain catalog and cache records |
| [Icons.cs](https://github.com/yuriyuri-unoffical/RavenfieldMemory/blob/v0.9.0/src/Icons/Icons.cs) | 本地图标请求和原版加载回退 / Local icon requests and fallback to the game's loader |
| [ContentDigest.cs](https://github.com/yuriyuri-unoffical/RavenfieldMemory/blob/v0.9.0/src/ContentDigest.cs) · [MemoryCounters.cs](https://github.com/yuriyuri-unoffical/RavenfieldMemory/blob/v0.9.0/src/MemoryCounters.cs) · [IconPath.cs](https://github.com/yuriyuri-unoffical/RavenfieldMemory/blob/v0.9.0/src/Icons/IconPath.cs) | 调用 Windows 接口计算 SHA-256、读取内存计数和检查驱动器类型 / Windows calls for SHA-256, memory counters and drive type |

BepInEx 在 `BepInEx/config/org.ravenfield.memory.cfg` 中保存设置，默认日志位于 `BepInEx/LogOutput.log`。<br>
BepInEx stores settings in `BepInEx/config/org.ravenfield.memory.cfg` and logs to `BepInEx/LogOutput.log` by default.
