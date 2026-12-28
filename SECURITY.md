# Reviewing Ravenfield Memory v0.9.7

**DLL SHA-256 / 插件校验值** · 299,520 bytes

```text
6b8c7135cdbb7efbe12745da12de26e5a9f0692317e233a87affdb203446f80b
```

[Verify-v0.9.7.ps1](Verify-v0.9.7.ps1)

请将解压后 `RavenfieldMemory.dll` 的 SHA-256 与上方校验值对照。压缩包的校验值另列在 `SHA256SUMS.txt` 中。

## Check the DLL before installing

Extract `RavenfieldMemory-plugin.zip` into a temporary folder. From that folder, run the following command in PowerShell without starting Ravenfield.

```powershell
(Get-FileHash -Algorithm SHA256 -LiteralPath '.\BepInEx\plugins\RavenfieldMemory\RavenfieldMemory.dll').Hash
```

Compare the result with the DLL hash above. The ZIP files have separate entries in `SHA256SUMS.txt`. If the DLL hash differs, check the version and download source before installing. You can also use [Verify-v0.9.7.ps1](Verify-v0.9.7.ps1).

## Rebuild from the source archive

Extract `RavenfieldMemory-source.zip` and open PowerShell in the extracted `RavenfieldMemory` directory. Use the same source bytes, reference assemblies and compiler. The packaged build uses Windows x64, Steam build 27595107, Unity 2020.3.49f1, BepInEx 5.4.23.5 and Roslyn 4.14.0-3.26424.7 (a528c90a). Compare `build/deterministic/inputs.sha256` to the supplied `inputs.sha256` if your rebuild differs.

```powershell
.\Build.ps1 -Deterministic -Game '<your Ravenfield directory>'
.\Verify-v0.9.7.ps1 -Dll '<extracted release DLL>' -RebuiltDll '.\build\deterministic\RavenfieldMemory.dll'
```

Omit `-RebuiltDll` for a release-only check. Both checks require an exact SHA-256 match without masking the timestamp, module ID or any other bytes. The script reads files as data and never loads the assemblies. The separate legacy compiler used by `Test.ps1` produces a different development DLL.

## Where to look in the runtime code

- [Plugin](src/Plugin.cs) checks the platform and the game and loader versions. [StartupPolicy](src/StartupPolicy.cs) lists the three reviewed `Assembly-CSharp` module IDs (`01e42e23`, `49372f45`, `e9c0a21d`) and two reviewed `AstarPathfindingProject` module IDs (`8934ab06`, `28fc7f0d`). The loader checks plugin IDs and assembly names for RavenM. [RavenMBridge](src/Catalog/RavenMBridge.cs) waits for native content registration before resuming the host callback. RavenM handles matchmaking and the server mod list. [HangarBridge](src/Catalog/HangarBridge.cs) forwards vehicle rows to JVCO. [AnimationFallback](src/AnimationFallback.cs) and [HavenWeaponGuard](src/HavenWeaponGuard.cs) handle missing bones and missing projectile prefabs in HavenM. These change game behavior in memory, including [when mod bundles load](src/Catalog/Catalog.cs). Setting `ObserveOnly = true` and restarting skips patches while allowing diagnostics.
- On an unseen Unity 2020.3.49f1 build MVID, [CatalogContract](src/Catalog/CatalogContract.cs) and [NavigationContract](src/Retention/NavigationContract.cs) read `Assembly-CSharp.dll` and `AstarPathfindingProject.dll` with BepInEx's `Mono.Cecil` and verify exact structural digests of audited cold-field access sites, loader/preview/event signatures and critical method IL. If all contracts match, the build activates automatically; otherwise it fails closed with a specific notice. `AllowUnverifiedBuild` defaults to `false` and remains an explicit opt-in for limited compatibility mode (with an isolated catalog per unverified MVID) if a future update changes audited layouts.
- [CatalogStore](src/Catalog/CatalogStore.cs) checks write access with a uniquely named temporary file removed on close, reads local mod files and creates, replaces or removes records under `BepInEx/RavenfieldMemory/Catalog/`. [CacheRoutes](src/CacheRoutes.cs) reads optional bundle copies from the configured cache and maintains verification records under `BepInEx/RavenfieldMemory/CacheIndex/`.
- [VehicleThumbStore](src/Catalog/VehicleThumbStore.cs) reads and writes 256 × 256 PNG previews under the catalog’s `thumbs/v1/` directory. [SkinThumbnails](src/Catalog/SkinThumbnails.cs) uses separate `skins/native`, `skins/jum-eagle` and `skins/jum-raven` folders. [JumBridge](src/Catalog/JumBridge.cs) detects the optional Jello plugin at runtime and reads both team selections when you continue.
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
