[CmdletBinding()]
param([string]$Game = $env:RAVENFIELD_DIR, [string]$Scan)
$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$dest = Join-Path $PSScriptRoot 'build'
New-Item -ItemType Directory -Force -Path $dest | Out-Null
function Invoke-LocalCheck {
    param([string]$Suite,[string[]]$Sources,[string[]]$Options=@(),[string[]]$Parameters=@())
    $exe = Join-Path $dest ($Suite+'.exe')
    & $csc /nologo /target:exe /platform:x64 /warnaserror+ /optimize+ /langversion:5 "/out:$exe" @Options @Sources "src\StartupPolicy.cs" "tests\$Suite.cs"
    if($LASTEXITCODE -ne 0){throw "$Suite compilation failed"}
    & $exe @Parameters
    if($LASTEXITCODE -ne 0){throw "$Suite failed"}
}
Push-Location -LiteralPath $PSScriptRoot
try{
    & "$PSScriptRoot\tests\ReportChecks.ps1"
    & "$PSScriptRoot\tests\ScriptReportChecks.ps1"
    & "$PSScriptRoot\tests\RetentionReportChecks.ps1"
    Invoke-LocalCheck DigestChecks @('src\ContentDigest.cs')
    Invoke-LocalCheck StartupChecks @()
    Invoke-LocalCheck RavenMBridgeChecks @('src\Catalog\RavenMBridge.cs')
    Invoke-LocalCheck MemoryPauseChecks @('src\Queue\LoadPressure.cs')
    Invoke-LocalCheck CatalogLoadingChecks @('src\Catalog\CatalogLoading.cs')
    Invoke-LocalCheck ClassCreatorPoolChecks @('src\Catalog\ClassCreatorPools.cs')
    Invoke-LocalCheck VehicleThumbStoreChecks @('src\Catalog\VehicleThumbStore.cs') @('/reference:System.Drawing.dll')
    Invoke-LocalCheck VehiclePreviewRuntimeChecks @('src\Catalog\VehiclePreview.cs','src\Catalog\VehicleThumbStore.cs',
        'src\Catalog\CatalogPreview.cs','src\Queue\LoadPressure.cs','src\ILMatch.cs') @('/reference:System.Drawing.dll')
    Invoke-LocalCheck UpdateRetryChecks @('src\UpdateRetry.cs')
    Invoke-LocalCheck ShaderReuseRuntimeChecks @('src\ContentDigest.cs','src\ShaderReuse.cs')
    Invoke-LocalCheck ShaderReuseChecks @('src\ContentDigest.cs','src\ShaderReuse.cs') @('/define:SHADER_REUSE_CHECKS')
    Invoke-LocalCheck SceneResourceChecks @('src\ILMatch.cs','src\SceneResources.cs')
    Invoke-LocalCheck RetentionSessionChecks @('src\Retention\RetentionSession.cs')
    Invoke-LocalCheck CatalogRetentionChecks @('src\Catalog\CatalogRetention.cs')
    Invoke-LocalCheck SceneCohortsChecks @('src\Retention\SceneCohorts.cs')
    Invoke-LocalCheck FrameChecks @('src\FrameWindow.cs')
    Invoke-LocalCheck GenerationChecks @('src\Reload\GenerationIndex.cs')
    Invoke-LocalCheck CounterChecks @('src\MemoryCounters.cs')
    Invoke-LocalCheck IconChecks @('src\Icons\IconPath.cs','src\Icons\GifPreview.cs')
    Invoke-LocalCheck ReloadChecks @('src\Reload\ReloadAudit.cs','src\Reload\Retirement.cs') @('/define:RELOAD_CHECKS')
    if (!$Game) {
        if ($Scan) {throw 'Pass -Game for the optional header census.'}
        Write-Output 'No game path provided. Skipping plugin build and game dispatcher tests.'
    } else {
        $Game = (Resolve-Path -LiteralPath $Game).Path
        & "$PSScriptRoot\Build.ps1" -Game $Game
        $core = Join-Path $Game 'BepInEx\core'
        $managed = Join-Path $Game 'ravenfield_Data\Managed'
        $refs = @("$core\BepInEx.dll","$core\0Harmony.dll","$managed\netstandard.dll")
        foreach($item in 'Assembly-CSharp','AstarPathfindingProject','UnityEngine','UnityEngine.CoreModule','UnityEngine.AnimationModule','UnityEngine.ImageConversionModule','UnityEngine.UI','UnityEngine.UIModule','UnityEngine.AssetBundleModule','com.rlabrecque.steamworks.net'){
            $refs += "$managed\$item.dll"
        }
        $options = @($refs | ForEach-Object { "/reference:$_" })
        $parameters = @($core,$managed)
        if($Scan){$parameters+=(Resolve-Path -LiteralPath $Scan).Path}
        $bindings = & "$PSScriptRoot\tools\catalog\InspectBindings.ps1" -Game $Game | ConvertFrom-Json
        if ($bindings.changed -or $bindings.sites.Count -ne 64) { throw 'Catalog binding audit changed' }
        Write-Output "PASS catalog access audit ($($bindings.sites.Count) sites)"
        Invoke-LocalCheck CatalogContractChecks @('src\Catalog\CatalogContract.cs','src\Retention\NavigationContract.cs') @("/reference:$core\Mono.Cecil.dll") @($core,$managed)
        Invoke-LocalCheck CatalogILChecks @() $options @($core,$managed)
        Invoke-LocalCheck SkinPreviewChecks @('src\ILMatch.cs','src\Catalog\SkinPreview.cs') $options @($core,$managed)
        Invoke-LocalCheck PickerReloadChecks @('src\Catalog\PickerReload.cs') $options @($core,$managed)
        Invoke-LocalCheck VehiclePreviewChecks @() $options @($core,$managed)
        Invoke-LocalCheck PathBuffersChecks @('src\Retention\PathBuffers.cs') $options @($core,$managed)
        Invoke-LocalCheck PathPoolsChecks @('src\Retention\PathPools.cs') $options @($core,$managed)
        Invoke-LocalCheck EventRootsChecks @('src\Retention\EventRoots.cs') $options @($core,$managed)
        Invoke-LocalCheck RotationChecks @('src\ILMatch.cs','src\ScriptGuards.cs') $options @($core,$managed)
        Invoke-LocalCheck UpdateGuardChecks @('src\ILMatch.cs','src\ScriptGuards.cs','src\UpdateGuard.cs','src\UpdateRetry.cs') $options @($core,$managed)
        Invoke-LocalCheck IconILChecks @('src\Icons\Icons.cs','src\Icons\IconPath.cs','src\Icons\GifPreview.cs') ($options + @("/reference:$managed\UnityEngine.UnityWebRequestModule.dll","/reference:$managed\UnityEngine.UnityWebRequestTextureModule.dll")) @($core,$managed)
        Invoke-LocalCheck CacheRoutesChecks @('src\ContentDigest.cs','src\CacheRoutes.cs','src\Queue\UnityFsSize.cs') $options @($core,$managed)
        Invoke-LocalCheck ShaderSourceChecks @('src\ShaderSource.cs','src\ContentDigest.cs','src\ShaderReuse.cs') ($options + @('/define:SHADER_REUSE_CHECKS')) @($core,$managed)
        Invoke-LocalCheck MissingEventChecks @('src\MissingEvent.cs') $options @($core,$managed)
        Invoke-LocalCheck SceneResourcesILChecks @('src\ILMatch.cs','src\SceneResources.cs') $options @($core,$managed)
        Invoke-LocalCheck PreviewChecks @('src\PreviewImages.cs') $options @($core,$managed)
        Invoke-LocalCheck AnimationFallbackChecks @('src\ILMatch.cs','src\AnimationFallback.cs') $options @($core,$managed)
        Invoke-LocalCheck ObjectCacheChecks @('src\ObjectCacheFix.cs') $options @($core,$managed)
        Invoke-LocalCheck TextAssetScanChecks @('src\TextAssetScan.cs') $options $parameters
        Invoke-LocalCheck QueueTests @('src\TrackerGuard.cs','src\Queue\Admission.cs','src\Queue\UnityFsSize.cs','src\Queue\LoadPressure.cs','src\MemoryCounters.cs') $options $parameters
    }
} finally { Pop-Location }
