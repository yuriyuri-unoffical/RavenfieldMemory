# Hash files as data. Never load or run either assembly.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Dll,
    [string]$RebuiltDll
)
$ErrorActionPreference = 'Stop'
$expected = '312163cf61ff5347e72b1d06d6ec6be562e835846bef3f28a4809f684cc5595c'

function Test-ReleaseFile([string]$Path, [string]$Label) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Missing $Label." }
    $hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne $expected) { throw "$Label SHA-256 mismatch. Observed $hash" }
    Write-Output "PASS v0.9.8 $Label SHA-256 $hash"
}

Test-ReleaseFile $Dll 'release DLL'
if ($PSBoundParameters.ContainsKey('RebuiltDll')) {
    Test-ReleaseFile $RebuiltDll 'deterministic rebuild'
}
