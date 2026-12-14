# Reviewing Ravenfield Memory v0.9.0

This is a maintainer's guide to the [v0.9.0 source](https://github.com/yuriyuri-unoffical/RavenfieldMemory/tree/v0.9.0) and release files. Independent reviews are welcome.

**[VirusTotal report for the extracted DLL](https://www.virustotal.com/gui/file/557ee19702929353f5db9ed0104a1b23ab2d6e3cd94fd0f6b991b578ae9c025f)** · On 2026-12-14, 0 of 69 vendors flagged this sample as malicious. Results may change. A scan can miss problems, and a matching hash only confirms file identity.

## Check the DLL before installing

Extract the plugin ZIP into a temporary folder. Open PowerShell in that folder and run the following command without launching the game.

```powershell
(Get-FileHash -Algorithm SHA256 -LiteralPath '.\BepInEx\plugins\RavenfieldMemory\RavenfieldMemory.dll').Hash
```

Compare the result with the **RavenfieldMemory.dll** entry in [SHA256SUMS.txt](https://github.com/yuriyuri-unoffical/RavenfieldMemory/releases/download/v0.9.0/SHA256SUMS.txt). Letter case does not matter.

```text
557ee19702929353f5db9ed0104a1b23ab2d6e3cd94fd0f6b991b578ae9c025f
```

The [GitHub release](https://github.com/yuriyuri-unoffical/RavenfieldMemory/releases/tag/v0.9.0) puts `LICENSE` and `NOTICE.md` inside the ZIP. The local package prepared for Steam Workshop puts them beside it. The two ZIPs have different hashes. Both contained the same DLL when checked locally. If your **DLL** differs, leave it uninstalled and check the version and download source.

## Review or build from source

You can inspect the DLL in ILSpy without running the plugin. To build your own copy, review the [v0.9.0 build script](https://github.com/yuriyuri-unoffical/RavenfieldMemory/blob/v0.9.0/Build.ps1) and run it from the extracted source directory on Windows with Ravenfield and BepInEx 5 installed.

```powershell
.\Build.ps1 -Game '<your Ravenfield directory>'
```

The script compiles the C# files under `src/` against local dependencies and writes `build/RavenfieldMemory.dll`. The v0.9.0 compiler generates a fresh timestamp and module ID on rebuild, so your copy can have a different SHA-256.

### Compare a local rebuild with the release

For this check use the [original source ZIP](https://github.com/yuriyuri-unoffical/RavenfieldMemory/releases/download/v0.9.0/RavenfieldMemory-source.zip) and its build script above. The optional [Verify-v0.9.0.ps1](Verify-v0.9.0.ps1) helper was added after release. Review it and run it from this checkout, pointing it at both files.

```powershell
.\Verify-v0.9.0.ps1 -Dll '<extracted release DLL>' -RebuiltDll '<locally built DLL>'
```

The helper first checks the **unmodified** release hash. For the rebuild only, it compares the bytes after accounting for the PE timestamp and the module ID in its binary and text forms. It reads both files without loading or modifying them. This comparison passed locally using .NET Framework csc 14.8.10001.0 and the same game and loader references. A different toolchain may produce other differences. The [optional Roslyn build](README.md#deterministic-builds) uses a different compiler and has its own output hash.

## Where to look in the runtime code

- [Plugin.Awake](src/Plugin.cs) checks the game and loader versions and selects Harmony patches. These change game behavior in memory, including [when mod bundles load](src/Catalog/Catalog.cs). Setting `ObserveOnly = true` and restarting skips patches while allowing diagnostics.
- [CatalogStore](src/Catalog/CatalogStore.cs) reads local mod files and creates, replaces or removes records under `BepInEx/RavenfieldMemory/Catalog/`. [CacheRoutes](src/CacheRoutes.cs) reads optional bundle copies from the configured cache and maintains verification records under `BepInEx/RavenfieldMemory/CacheIndex/`.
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
