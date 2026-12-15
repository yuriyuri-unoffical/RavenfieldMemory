# Hash files as data. Never load or run either assembly.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Dll,
    [string]$RebuiltDll
)
$ErrorActionPreference = 'Stop'
$expected = '84c11a2828ef152456ac067f1e8a9be1e34b45581f179c208499ad5b8f10615b'

function Test-ReleaseFile([string]$Path, [string]$Label) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Missing $Label." }
    $hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne $expected) { throw "$Label SHA-256 mismatch. Observed $hash" }
    Write-Output "PASS v0.9.1 $Label SHA-256 $hash"
}

Test-ReleaseFile $Dll 'release DLL'
if ($PSBoundParameters.ContainsKey('RebuiltDll')) {
    Test-ReleaseFile $RebuiltDll 'deterministic rebuild'
}
