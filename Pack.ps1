[CmdletBinding()]
param(
    [switch]$Deterministic,
    [string]$Game = $env:RAVENFIELD_DIR,
    [string]$RoslynCsc
)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression
$root = $PSScriptRoot
$out = Join-Path $root 'dist'
$buildDir = Join-Path $root 'build'
if ($Deterministic) {
    & "$root\Build.ps1" -Deterministic -Game $Game -RoslynCsc $RoslynCsc | Out-Null
    $out = Join-Path $out '0.9.7'
    $buildDir = Join-Path $buildDir 'deterministic'
} elseif ($RoslynCsc -or $PSBoundParameters.ContainsKey('Game')) {
    throw 'Use -Game or -RoslynCsc with -Deterministic.'
} else {
    $out = Join-Path $out '0.9.7-dev'
}
New-Item -ItemType Directory -Force -Path $out | Out-Null
$sources = @(
    'SECURITY.md','Verify-v0.9.7.ps1','docs/WORKSHOP-0.9.7.txt',
    'tests/VehiclePreviewChecks.cs','tests/VehiclePreviewRuntimeChecks.cs','tests/VehicleThumbStoreChecks.cs',
    'tests/SkinPreviewChecks.cs','tests/PickerReloadChecks.cs',
    'src/StartupPolicy.cs','tests/StartupChecks.cs','tests/RavenMBridgeChecks.cs','src/HavenWeaponGuard.cs','tests/MemoryPauseChecks.cs','tests/CatalogLoadingChecks.cs','tests/ClassCreatorPoolChecks.cs',
    'src/ILMatch.cs','tests/UpdateGuardChecks.cs','tests/IconILChecks.cs','tests/CatalogContractChecks.cs','tests/CatalogILChecks.cs',
    'docs/benchmarks/README.md','docs/benchmarks/menu.csv','docs/benchmarks/rounds.csv','docs/INSTALL.zh-CN.md','tests/CatalogRetentionChecks.cs',
    '.gitignore','Build.ps1','Test.ps1','Pack.ps1','Summarize.ps1','Compare.ps1','MatchReport.ps1','RetentionReport.ps1','tests/RetentionReportChecks.ps1','PlayerReport.ps1','README.md','NOTICE.md',
    'docs/ROADMAP.zh-CN.md','docs/STATUS.zh-CN.md','docs/SESSIONS.zh-CN.md','docs/TESTING.md',
    'ScriptReport.ps1','tools/ScriptLog.cs','docs/SCRIPTS.zh-CN.md',
    'src/UpdateGuard.cs','src/UpdateRetry.cs','tests/UpdateRetryChecks.cs',
    'docs/M0.zh-CN.md','tools/census/scan.py','tools/census/report.py','tools/census/test_report.py',
    'tools/census/test_scan.py','tools/census/README.zh-CN.md',
    'tests/ScriptReportChecks.ps1','tests/ObjectCacheChecks.cs','tests/SceneResourceChecks.cs',
    'docs/M1.zh-CN.md','docs/M1-RESULTS.zh-CN.md','docs/M2.zh-CN.md','docs/M0-041.zh-CN.md','docs/SHADERS.zh-CN.md','tests/ShaderSourceChecks.cs','src/ShaderSource.cs','src/ShaderReuse.cs','tests/ShaderReuseChecks.cs','tests/ShaderReuseRuntimeChecks.cs','tests/MissingEventChecks.cs','src/MissingEvent.cs','tools/census/shader_index.py','tests/SceneResourcesILChecks.cs','src/PreviewImages.cs','tests/PreviewChecks.cs','tests/TextAssetScanChecks.cs','tests/AnimationFallbackChecks.cs',
    'tests/RotationChecks.cs','src/ScriptGuards.cs','src/AssetCensus.cs','src/SceneResources.cs','src/ObjectCacheFix.cs','src/TextAssetScan.cs','src/AnimationFallback.cs',
    'docs/RETENTION.zh-CN.md','docs/retention.png',
    'src/Retention/NavigationContract.cs','src/Retention/NavigationShutdown.cs','src/Retention/RetentionSession.cs','src/Retention/PathPools.cs','src/Retention/PathBuffers.cs','src/Retention/SceneCohorts.cs','src/Retention/EventRoots.cs',
    'tests/RetentionSessionChecks.cs','tests/PathPoolsChecks.cs','tests/PathBuffersChecks.cs','tests/SceneCohortsChecks.cs','tests/EventRootsChecks.cs',
    'src/TrackerGuard.cs','src/FrameWindow.cs','src/MatchHistory.cs','src/MemoryCounters.cs','src/Plugin.cs',
    'src/Icons/GifPreview.cs','src/Icons/IconPath.cs','src/Icons/Icons.cs',
    'src/Queue/UnityFsSize.cs','src/Queue/Admission.cs','src/Queue/MemoryWarning.cs','src/Queue/LoadPressure.cs','src/ContentDigest.cs','tests/DigestChecks.cs','src/CacheRoutes.cs','tests/CacheRoutesChecks.cs',
    'tests/test_pool.py','tools/cache/plan_pool.py','tools/catalog/scan_entries.py','tests/test_catalog.py','tools/catalog/InspectBindings.ps1','tools/cache/asset_policy.py','tests/test_asset_policy.py','tools/cache/build_cache.py','tests/test_cache.py',
    'src/Reload/GenerationIndex.cs','src/Reload/Survivors.cs','src/Reload/ReloadMaintenance.cs',
    'src/Reload/ReloadAudit.cs','src/Reload/Retirement.cs',
    'tools/LogCounters.cs','tools/audio/inspect_audio.py','tools/audio/test_audio.py','tools/audio/README.zh-CN.md',
    'tests/FrameChecks.cs','tests/GenerationChecks.cs','tests/ReportChecks.ps1','tests/CounterChecks.cs','tests/IconChecks.cs','tests/QueueTests.cs','tests/ReloadChecks.cs'
)
$sources += @(Get-ChildItem -LiteralPath "$root\src\Catalog" -File -Filter '*.cs' | Sort-Object Name | ForEach-Object { "src/Catalog/$($_.Name)" })
if(Test-Path -LiteralPath "$root\LICENSE" -PathType Leaf){$sources+='LICENSE'}
function Write-LocalZip {
    param([string]$Name,[System.Collections.IDictionary]$Items)
    $dest=Join-Path $out $Name
    $temp=Join-Path $out ([guid]::NewGuid().ToString('N')+'.tmp')
    $stream=[IO.File]::Open($temp,'CreateNew','Write','None')
    try {
        $zip=[IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Create,$true)
        try {
            foreach($pair in $Items.GetEnumerator()){
                $item=Get-Item -LiteralPath $pair.Value -Force
                if($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw "Invalid package entry $($pair.Key)"}
                $entry=$zip.CreateEntry($pair.Key)
                $entry.LastWriteTime=[DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
                $writer=$entry.Open()
                try {
                    $bytes=[IO.File]::ReadAllBytes($item.FullName)
                    $writer.Write($bytes,0,$bytes.Length)
                } finally {$writer.Dispose()}
            }
        } finally {$zip.Dispose()}
    } finally {$stream.Dispose()}
    $stream=[IO.File]::OpenRead($temp)
    try {
        $zip=[IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Read)
        try {
            if($zip.Entries.Count -ne $Items.Count){throw 'Unexpected archive entries'}
            foreach($entry in $zip.Entries){
                $reader=$entry.Open()
                try {
                    $observed=(Get-FileHash -Algorithm SHA256 -InputStream $reader).Hash
                    $expected=(Get-FileHash -Algorithm SHA256 -LiteralPath $Items[$entry.FullName]).Hash
                    if($observed -ne $expected){throw 'Archive readback failed'}
                } finally {$reader.Dispose()}
            }
        } finally {$zip.Dispose()}
    } finally {$stream.Dispose()}
    if([IO.File]::Exists($dest)){
        $backup=$temp+'.previous'
        [IO.File]::Replace($temp,$dest,$backup)
        [IO.File]::Delete($backup)
    }else{[IO.File]::Move($temp,$dest)}
    Get-FileHash -LiteralPath $dest
}
$binary=Get-Item -LiteralPath "$buildDir\RavenfieldMemory.dll"
if ($Deterministic) {
    foreach ($item in $binary.FullName,"$buildDir\inputs.sha256","$root\Verify-v0.9.7.ps1","$root\SECURITY.md") {
        Copy-Item -LiteralPath $item -Destination $out -Force
    }
}
$files=[ordered]@{}
foreach($relative in $sources){
    $item=Get-Item -LiteralPath (Join-Path $root $relative) -Force
    if($relative.StartsWith('src/') -and $item.LastWriteTimeUtc -gt $binary.LastWriteTimeUtc){throw 'Source changed. Rebuild before packaging.'}
    $files["RavenfieldMemory/$relative"]=$item.FullName
}
$hashes=@(
    Write-LocalZip 'RavenfieldMemory-source.zip' $files
    Write-LocalZip 'RavenfieldMemory-plugin.zip' ([ordered]@{'BepInEx/plugins/RavenfieldMemory/LICENSE'=(Join-Path $root 'LICENSE');'BepInEx/plugins/RavenfieldMemory/NOTICE.md'=(Join-Path $root 'NOTICE.md');'BepInEx/plugins/RavenfieldMemory/RavenfieldMemory.dll'=$binary.FullName})
    Get-FileHash -LiteralPath $binary.FullName
    if ($Deterministic) {
        Get-FileHash -LiteralPath "$out\inputs.sha256","$out\SECURITY.md","$out\Verify-v0.9.7.ps1"
    }
)
$hashes | ForEach-Object {"$($_.Hash.ToLowerInvariant())  $(Split-Path $_.Path -Leaf)"} | Set-Content "$out\SHA256SUMS.txt" -Encoding ASCII
Get-Content "$out\SHA256SUMS.txt"
