# Hash files as data. Never load or run either assembly.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Dll,
    [string]$RebuiltDll
)
$ErrorActionPreference = 'Stop'
$expected = '6b8c7135cdbb7efbe12745da12de26e5a9f0692317e233a87affdb203446f80b'

function Test-ReleaseFile([string]$Path, [string]$Label) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Missing $Label." }
    $hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne $expected) { throw "$Label SHA-256 mismatch. Observed $hash" }
    Write-Output "PASS v0.9.7 $Label SHA-256 $hash"
}

Test-ReleaseFile $Dll 'release DLL'
if ($PSBoundParameters.ContainsKey('RebuiltDll')) {
    Test-ReleaseFile $RebuiltDll 'deterministic rebuild'
}
