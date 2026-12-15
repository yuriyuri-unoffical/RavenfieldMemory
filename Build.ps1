[CmdletBinding()]
param(
    [string]$Game = $env:RAVENFIELD_DIR,
    [switch]$Deterministic,
    [string]$RoslynCsc
)
$ErrorActionPreference = 'Stop'
if ($RoslynCsc -and !$Deterministic) { throw 'Use -RoslynCsc with -Deterministic.' }
if ([string]::IsNullOrWhiteSpace($Game)) { throw 'Pass -Game <Ravenfield directory> or set RAVENFIELD_DIR.' }
$Game = (Resolve-Path -LiteralPath $Game).Path
$core = Join-Path $Game 'BepInEx\core'
$managed = Join-Path $Game 'ravenfield_Data\Managed'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$refs = @("$core\BepInEx.dll","$core\0Harmony.dll","$core\Mono.Cecil.dll","$managed\netstandard.dll")
foreach ($lib in 'Assembly-CSharp','AstarPathfindingProject','UnityEngine','UnityEngine.CoreModule','UnityEngine.AnimationModule','UnityEngine.UnityWebRequestModule',
    'UnityEngine.UnityWebRequestTextureModule','UnityEngine.AudioModule','UnityEngine.AssetBundleModule','UnityEngine.UI','UnityEngine.UIModule',
    'UnityEngine.PhysicsModule','UnityEngine.ParticleSystemModule','UnityEngine.IMGUIModule','UnityEngine.ImageConversionModule','UnityEngine.JSONSerializeModule','com.rlabrecque.steamworks.net') {
    $refs += "$managed\$lib.dll"
}
$flags = @('/nologo','/warnaserror+','/optimize+','/target:library','/codepage:65001')
$dest = Join-Path $PSScriptRoot 'build'
$sources = @(Get-ChildItem -LiteralPath "$PSScriptRoot\src" -File -Recurse -Filter '*.cs' | Sort-Object FullName | ForEach-Object FullName)
$compilerFiles = @($compiler)
if ($Deterministic) {
    if (!$RoslynCsc) {
        $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
        if (Test-Path -LiteralPath $vswhere -PathType Leaf) {
            $RoslynCsc = & $vswhere -latest -products '*' -find 'MSBuild\Current\Bin\Roslyn\csc.exe' | Select-Object -First 1
        }
    }
    if (!$RoslynCsc) { throw 'Roslyn not found. Pass -RoslynCsc <path to Roslyn\csc.exe>.' }
    $compiler = (Resolve-Path -LiteralPath $RoslynCsc).Path
    $roslyn = Split-Path -Path $compiler -Parent
    $compilerFiles = @($compiler, "$roslyn\Microsoft.CodeAnalysis.dll", "$roslyn\Microsoft.CodeAnalysis.CSharp.dll")
    $refs += @("$managed\mscorlib.dll","$managed\System.dll","$managed\System.Core.dll")
    $flags += @('/noconfig','/nostdlib+','/deterministic+','/debug-','/langversion:5')
    $dest = Join-Path $dest 'deterministic'
    # Relative paths and ordinal ordering keep checkout paths and locale out of the build.
    $sources = [string[]]@($sources | ForEach-Object { $_.Substring($PSScriptRoot.Length + 1) })
    [Array]::Sort($sources, [StringComparer]::Ordinal)
}
foreach($file in $compilerFiles+$refs) {
    if(!(Test-Path -LiteralPath $file -PathType Leaf)){throw "Required local dependency missing: $(Split-Path $file -Leaf)"}
}
$flags += @($refs | ForEach-Object { "/reference:$_" })
New-Item -ItemType Directory -Force -Path $dest | Out-Null
if ($Deterministic) { Push-Location -LiteralPath $PSScriptRoot }
try {
    & $compiler @flags "/out:$dest\RavenfieldMemory.dll" @sources
    if($LASTEXITCODE -ne 0){throw 'Compilation failed.'}
    if ($Deterministic) {
        $inputs = [ordered]@{'Build.ps1'=$PSCommandPath}
        foreach ($file in $sources) { $inputs[$file.Replace('\','/')] = $file }
        foreach ($file in $refs) { $inputs[$file.Substring($Game.TrimEnd('\').Length + 1).Replace('\','/')] = $file }
        foreach ($file in $compilerFiles) { $inputs['Roslyn/' + [IO.Path]::GetFileName($file)] = $file }
        $lines = foreach ($item in $inputs.GetEnumerator()) {
            (Get-FileHash -LiteralPath $item.Value -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $item.Key
        }
        [IO.File]::WriteAllLines("$dest\inputs.sha256", [string[]]$lines, [Text.UTF8Encoding]::new($false))
    }
} finally {
    if ($Deterministic) { Pop-Location }
}
Get-FileHash -LiteralPath "$dest\RavenfieldMemory.dll"
