[CmdletBinding()]
param([string]$Game = $env:RAVENFIELD_DIR)
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($Game)) { throw 'Pass -Game <Ravenfield directory> or set RAVENFIELD_DIR.' }
$Game = (Resolve-Path -LiteralPath $Game).Path
$core = Join-Path $Game 'BepInEx\core'
$managed = Join-Path $Game 'ravenfield_Data\Managed'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$refs = @("$core\BepInEx.dll","$core\0Harmony.dll","$managed\netstandard.dll")
foreach ($lib in 'Assembly-CSharp','AstarPathfindingProject','UnityEngine','UnityEngine.CoreModule','UnityEngine.AnimationModule','UnityEngine.UnityWebRequestModule',
    'UnityEngine.UnityWebRequestTextureModule','UnityEngine.AudioModule','UnityEngine.AssetBundleModule','UnityEngine.UI','UnityEngine.UIModule',
    'UnityEngine.PhysicsModule','UnityEngine.ParticleSystemModule','UnityEngine.IMGUIModule','UnityEngine.ImageConversionModule','UnityEngine.JSONSerializeModule','com.rlabrecque.steamworks.net') {
    $refs += "$managed\$lib.dll"
}
foreach($file in @($compiler)+$refs) {
    if(!(Test-Path -LiteralPath $file -PathType Leaf)){throw "Required local dependency missing: $(Split-Path $file -Leaf)"}
}
$flags = @('/nologo','/warnaserror+','/optimize+','/target:library') + @($refs | ForEach-Object { "/reference:$_" })
$dest = Join-Path $PSScriptRoot 'build'
New-Item -ItemType Directory -Force -Path $dest | Out-Null
$sources = @(Get-ChildItem -LiteralPath "$PSScriptRoot\src" -File -Recurse -Filter '*.cs' | Sort-Object FullName | ForEach-Object FullName)
& $compiler @flags "/out:$dest\RavenfieldMemory.dll" @sources
if($LASTEXITCODE -ne 0){throw 'Compilation failed.'}
Get-FileHash -LiteralPath "$dest\RavenfieldMemory.dll"
