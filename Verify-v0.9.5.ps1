# Hash files as data. Never load or run either assembly.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Dll,
    [string]$RebuiltDll
)
$ErrorActionPreference = 'Stop'
$expected = '88e80366c2ba2f2cc925aae149aaaa00b91c94b2c879f76243bcc0d13b66bfa3'

function Test-ReleaseFile([string]$Path, [string]$Label) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Missing $Label." }
    $hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne $expected) { throw "$Label SHA-256 mismatch. Observed $hash" }
    Write-Output "PASS v0.9.5 $Label SHA-256 $hash"
}

Test-ReleaseFile $Dll 'release DLL'
if ($PSBoundParameters.ContainsKey('RebuiltDll')) {
    Test-ReleaseFile $RebuiltDll 'deterministic rebuild'
}
