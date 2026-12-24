# Hash files as data. Never load or run either assembly.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Dll,
    [string]$RebuiltDll
)
$ErrorActionPreference = 'Stop'
$expected = 'acd938bd801bd31297fc499e1415e45f21084937083829c4c377db20e3bea687'

function Test-ReleaseFile([string]$Path, [string]$Label) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Missing $Label." }
    $hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne $expected) { throw "$Label SHA-256 mismatch. Observed $hash" }
    Write-Output "PASS v0.9.4 $Label SHA-256 $hash"
}

Test-ReleaseFile $Dll 'release DLL'
if ($PSBoundParameters.ContainsKey('RebuiltDll')) {
    Test-ReleaseFile $RebuiltDll 'deterministic rebuild'
}
