# Reproducing the RAM tests

The default plugin runs with the installed game and loader. Developer checks are separate. Use Windows x64 and a local PowerShell environment that permits running local scripts. Commands below run at the root of the extracted source tree.

```powershell
.\Test.ps1
.\Test.ps1 -Game $env:RAVENFIELD_DIR
.\Test.ps1 -Game $env:RAVENFIELD_DIR -Scan $env:RAVENFIELD_MODS
```

With no game directory configured, the first command checks memory counters, file URL handling, synthetic GIFs and simulated reloads. Providing the installed game path adds a DLL build and tests against the real dispatcher IL. The optional scan reads bundle headers under a directory you supply. It reports aggregate counts and estimated decompressed bytes. A readable table does not validate the rest of a file. Do not include reparse points or unrelated directories in the scan.

## Instant Action after a match

1. Use two configurations with different skins on both teams, a different primary weapon and a different jeep. Let the first launch build the catalog, then restart and check that the skins are listed as cold in the log.
2. Start a match with the first lineup. At the loadout screen, return to the menu and wait for the catalog menu summary.
3. Load the second configuration. Check both teams, the weapon and the jeep. Change only the second team’s skin, switch back to the first lineup and then choose another previously unused skin.
4. Open the skin picker with uncached portraits. Check that every row gets an image and that Player.log contains no ApplyOverrideMeshSkin exceptions. Restart and check the cached portraits too.
5. Repeat with both Smart and Always. Record the actual release reason, since Smart can also release assets under memory pressure.

## Cache and catalog checks

Use the [offline tool environment](M1.zh-CN.md) and run from the extracted source root.

```powershell
$py = '.\.venv\Scripts\python.exe'
foreach ($name in 'test_cache','test_catalog','test_asset_policy','test_pool') {
    & $py -I -B ".\tests\$name.py"
    if ($LASTEXITCODE) { throw $name }
}
```

Two optional tests read user-selected local inputs. Set RFM_CATALOG_TEST_RFC to an RFC with at least one supported content entry, and RFM_POLICY_TEST_RFC to a known eligible sample. Keep the input files and output private. Without these environment variables the two integration cases are reported as skipped. Passing the Python tests checks file structure and admission decisions only. It cannot verify rendering, dynamic references, playback or memory savings.

## Test protocol for players

1. Use a disposable profile or back up your settings. Keep the same game version, graphics settings, other plugins, background apps and enabled mods across each pair. Record available physical memory and commit headroom. Include one control run without the plugin if you suspect startup incompatibility.
2. Enable Diagnostics / WriteCsv. For baseline A set General / ObserveOnly to true. For B set it to false with both icon options enabled. Keep experimental settings disabled. Restart the game for each change. On a low-memory device start small. Do not force an unstable combination just to obtain a measurement.
3. Wait at the main menu for 15 seconds. Open the mods page, scroll to both ends, inspect visible icons and the picker. Compare entry counts and settings. Use the same match and bots for each run. Stay in the match for at least a minute, then return to the main menu for another 15 seconds. Keep a separate 30-minute run for stability.
4. Compare samples from the same phase. Use the menu interval before opening the mods page to measure startup residency. The built-in phase marker cannot distinguish a submenu or the mods browser from the main menu. For a clean startup reading use a dedicated run that ends at the first menu. Record cold and warm starts separately and alternate A/B order over three or more pairs.
5. Use `.\Summarize.ps1 -Csv <file>` for local results. Add `-Json` to generate a path-free summary. It reports medians over the final 2.5 seconds of each contiguous phase, flags intervals shorter than five seconds, and separates sampled private working set from OS lifetime peaks. Very short phases may be missed during a blocked frame. MiB means 1,048,576 bytes. A blank private working set means the OS did not supply that counter. Do not sum the columns. A lower commit number need not mean less physical memory.
6. Pair corresponding files with `.\Compare.ps1 -Baseline .\A1.csv,.\A2.csv -Optimized .\B1.csv,.\B2.csv -Json`. Delta is the median of per-pair changes in MiB. Negative means lower usage with the plugin. The tool checks phase order and sample sizes, and omits unavailable values. Verify mod selections, game version and workload separately.
7. Before sharing, inspect the summary. Submit only build numbers, approximate system RAM, mod count, configuration, steps, aggregate counters and sanitized errors. Keep user paths, account IDs, original data and full player logs private.

## Experimental checks

- Test the queue separately from icon changes. Compare identical runs with InflightMiB set to 0 and 192. Record the number of dispatches, oversized packets, unknown sizes and stalls. An oversize bundle can exceed the nominal budget when admitted alone.
- Test reload auditing first with AuditReload enabled and RetireReplaced disabled. Only on a disposable profile repeat with RetireReplaced enabled. Load the same content four times, compare UI state, live actor counts, audio and script configuration. Then remove one item and restore it. Changed sets must log a skip and zero removals. Do not enable this experiment with unverified scripts, a campaign in progress, or a second loader patch.
- The shipped plugin never triggers a global asset sweep, clears user configuration or forcibly destroys game-owned prefabs. A reduction in the registration count alone is insufficient. Measure before and after a normal scene transition, and after coming back. Watch for missing content, growing allocations and stale previews.
- An empty collection, Unicode folders, nested paths, identical filenames, maps, third-party readers of icon pixels, incomplete bundles and different game builds require separate runs. Unknown game builds must remain observation-only. Remove the plugin before reporting regressions to game or mod authors.

## Repeated matches

Run five full matches in the same process with a fixed map, bot count and configuration. Exercise victory and return to the menu for at least ten seconds. Do not reload mods between matches. Repeat separately with different maps, with actively running scripts and with a long firefight. Record the foreground frame timings as well as menu memory and note any initial shader compilation.

Enable Diagnostics / MatchHistory for each group. Start with all experimental options off. Compare DeduplicateTracker alone, then enable Fixes / ObjectCache alongside it. Check for one tracker hook, stable gameplay, scoring, scripted object lookups, controller state, UI and collision effects. Retain exception counts in each group. A cache entry count cannot substitute for a CPU profile or a comparison of time spent per frame.

~~~powershell
.\MatchReport.ps1 -Log '<local loader log>' -Json
.\PlayerReport.ps1 -Log '<local Unity log>' -Json
~~~

MatchReport prints the game's frame-to-frame Update intervals. The first five seconds after entering the detected match state are excluded. A phase transition may occur before the player spawns, so also collect a fixed mid-match interval. Distinguish screen refresh and rendering from Update timing. PlayerReport groups text lines by scene load markers. Counts overlap and there may be multiple markers per match. Neither tool sends any data.

For the separate manual reload tests, TraceSurvivors can add visible pauses. Compare the same load with and without tracing. Test CollectAfterReload only with RetireReplaced and check for zero collections after startup, changed selection, failure or while playing. Do not use this as a per-match or periodic collection mechanism.

## M0 diagnostics

Follow [the census instructions](../tools/census/README.zh-CN.md) for the offline scan, unit tests and diagnostic switches. Compare the same manifest and icons on both runs. Keep diagnostic resource scans outside foreground frame windows. Record both the ordered metadata and the sorted multiset, including separate ID mappings. If the manifests differ, compare two unmodified runs before attributing the difference. Do not substitute name-only parity for preview and configuration tests.

Check that the built-in cleanup coroutine still executes. Count dead Unity keys separately from live script-event objects. Check every menu after twelve seconds. Compare render texture object counts with IsCreated and observed owners. Run an explicit negative case with a missing animator, then a live animated character and a ragdoll. Retain old save lookup paths when a selection changes. Exercise a missing content directory and changed project files as failure cases. Check that no option changes the enabled state.

## Memory after returning to the menu

Run an unchanged A → B → A sequence in separate processes with identical loader settings. Enable Diagnostics / Retention to identify retired paths. Run `.\RetentionReport.ps1 -Log $log -Json` for the numeric summary. Compare TrimPathBuffers off versus on, keeping CollectOnMenu, TrimEventReferences, TrimPathReferences and VerifyMapsAhead off for that pair. Where possible measure the same scripted workload through a natural victory as a separate group. Compare each menu with the initial menu of the same process. Report working set, commit and Mono separately. Counting references cannot demonstrate bytes saved.

Test the permissions to retire a graph independently. Reject unknown build IDs, active workers, replacement arrays, an unconfirmed update thread, another active graph and retained links. Exercise a return lasting less than five seconds before the next round and a long stable return. Record any missed captures. Count actual map hits separately from prefetched jobs. Include changing the selected map, cancellation, file patching and corruption.

## Jello Class Creator

Use an isolated game copy with two modded rifles, a sidearm, gear and at least four distinct skin packages. Record the original Class Creator behavior with Memory absent. Leave the default two-stage loader on for the following checks.

1. Start once to build the catalog. Open all four skin pickers. Check the textures bound to the cards, both team colors and the weapon thumbnails and categories. Save and reload a class per team. Confirm that the preview actors wear the selected meshes and hold the expected weapons.
2. Restart the process and repeat with cached images. Before opening a 3D preview, verify that reading all portraits leaves the models unloaded. Remove one cached portrait from the test copy and verify a single redraw.
3. Set distinct infantry, driver, gunner and pilot skins. With loadout restrictions off, remove the test weapons from the native team selection. Launch directly with the class configuration, skipping the editor. Compare the actual meshes on live actors with their current role, inspect the equipped weapon entries, and enter each seat type on each team.
4. Turn class application off and confirm no class-only packages load. Re-enable classes with loadout restrictions on. Only team-enabled weapons should be available. Also check Universal Multiskin with the same team selections and confirm a single match start.

## Build and packaging

`.\Build.ps1 -Game <directory>` outputs build/RavenfieldMemory.dll. Run `.\Pack.ps1` after final tests. It creates two archives from a whitelist, rereads each entry and records SHA-256 hashes. The binary archive contains one DLL. The source archive contains no binaries or game data. Unpack the source into an empty directory and repeat the test and build commands. The legacy compiler may assign different module IDs to successive builds, so match a published binary against its supplied digest. Check NOTICE.md before publishing.
