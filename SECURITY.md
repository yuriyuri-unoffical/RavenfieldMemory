# Reviewing Ravenfield Memory v0.9.1

**DLL SHA-256 / 插件校验值** · 227,840 bytes

```text
84c11a2828ef152456ac067f1e8a9be1e34b45581f179c208499ad5b8f10615b
```

This maintainer's guide covers the v0.9.1 Windows plugin. A matching hash establishes file identity. On 2026-12-15, [VirusTotal](https://www.virustotal.com/gui/file/84c11a2828ef152456ac067f1e8a9be1e34b45581f179c208499ad5b8f10615b) reported 0 of 68 vendors flagging this DLL. Results can change. Neither a checksum nor a scan guarantees safety. No independent security audit is claimed.

请从可信发布页取得校验清单，核对解压后的 DLL。校验一致仅代表文件相同。2026-12-15 本版 DLL 的扫描结果为 0/68，结果可能变化，不能代替独立审计。

## Check the DLL before installing

Extract `RavenfieldMemory-plugin.zip` into a temporary folder. From that folder, run the following command in PowerShell without starting Ravenfield.

```powershell
(Get-FileHash -Algorithm SHA256 -LiteralPath '.\BepInEx\plugins\RavenfieldMemory\RavenfieldMemory.dll').Hash
```

Compare the result with the `RavenfieldMemory.dll` entry in the v0.9.1 `SHA256SUMS.txt` from the [project releases](https://github.com/yuriyuri-unoffical/RavenfieldMemory/releases). The ZIP files have separate entries. Stop before installing if a digest differs. Review the [verification script](Verify-v0.9.1.ps1) before running it.

## Rebuild from the source archive

Extract `RavenfieldMemory-source.zip` and open PowerShell in the extracted `RavenfieldMemory` directory. Use the same source bytes, reference assemblies and compiler. The packaged build uses Windows x64, Steam build 27380233, Unity 2020.3.49f1, BepInEx 5.4.23.5 and Roslyn 4.14.0-3.26424.7 (a528c90a). Compare `build/deterministic/inputs.sha256` to the supplied `inputs.sha256` if your rebuild differs.

```powershell
.\Build.ps1 -Deterministic -Game '<your Ravenfield directory>'
.\Verify-v0.9.1.ps1 -Dll '<extracted release DLL>' -RebuiltDll '.\build\deterministic\RavenfieldMemory.dll'
```

Omit `-RebuiltDll` for a release-only check. Both checks require an exact SHA-256 match without masking the timestamp, module ID or any other bytes. The script reads files as data and never loads the assemblies. The separate legacy compiler used by `Test.ps1` produces a different development DLL.

## Where to look in the runtime code

- [Plugin](src/Plugin.cs) checks the platform and the game and loader versions. [StartupPolicy](src/StartupPolicy.cs) lists the two reviewed module IDs. The loader checks plugin IDs and assembly names for RavenM before installing two-stage loading. These change game behavior in memory, including [when mod bundles load](src/Catalog/Catalog.cs). Setting `ObserveOnly = true` and restarting skips patches while allowing diagnostics.
- `AllowUnverifiedBuild` defaults to `false`. On an unknown MVID, explicit opt-in still requires the same platform, BepInEx major version and Unity 2020.3.49f1. Before trying two-stage loading, [CatalogContract](src/Catalog/CatalogContract.cs) reads the installed Assembly-CSharp.dll with BepInEx's Mono.Cecil and compares its module ID, selected loader signatures and direct field accesses. This cannot detect every behavior change, reflection or other plugins. Each unverified MVID gets a separate catalog.
- [CatalogStore](src/Catalog/CatalogStore.cs) checks write access with a uniquely named temporary file removed on close, reads local mod files and creates, replaces or removes records under `BepInEx/RavenfieldMemory/Catalog/`. [CacheRoutes](src/CacheRoutes.cs) reads optional bundle copies from the configured cache and maintains verification records under `BepInEx/RavenfieldMemory/CacheIndex/`.
- [Admission](src/Queue/Admission.cs) uses local memory counters before dispatch. The [safe exit button](src/Queue/MemoryWarning.cs) calls `Application.Quit()`. Start the game again manually. Completed catalog records are already on disk.
- BepInEx manages `BepInEx/config/org.ravenfield.memory.cfg` and normally logs to `BepInEx/LogOutput.log`. Local RAM logging defaults to on. Session CSV output under `BepInEx/RavenfieldMemory/` defaults to off.
- [Icons.DisplayRequest](src/Icons/Icons.cs) optimizes eligible `file://` icon requests. The fallback passes the game's original input to `UnityWebRequestTexture.GetTexture(raw)`. The separate fixed-drive check applies to deferred loading.

Search `src/` for `DllImport` to review all ten Windows imports.

| Source | Imports | Purpose |
| --- | ---: | --- |
| [ContentDigest](src/ContentDigest.cs) | 6 | Compute SHA-256 using `bcrypt.dll` |
| [MemoryCounters](src/MemoryCounters.cs) | 3 | Read game process and system memory counters via `kernel32.dll` and `psapi.dll` |
| [IconPath](src/Icons/IconPath.cs) | 1 | Check drive type via `GetDriveTypeW` in `kernel32.dll` |

The optional [log reader](PlayerReport.ps1) and [cache builder](tools/cache/build_cache.py) run separately. They can read a Unity log you select or write cache files to a directory you choose.

## Report a concern

For a checksum mismatch, [open an issue](https://github.com/yuriyuri-unoffical/RavenfieldMemory/issues) with the version, download source and DLL hash. Omit usernames, local paths and raw logs. For sensitive findings, use GitHub's private vulnerability reporting option if available. Otherwise, request a private contact in an issue and keep technical details private.
