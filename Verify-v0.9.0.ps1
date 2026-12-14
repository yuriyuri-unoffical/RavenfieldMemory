# Read files as data. Never load, execute or modify the plugin.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Dll,
    [string]$RebuiltDll
)
$ErrorActionPreference = 'Stop'
$expected = '557ee19702929353f5db9ed0104a1b23ab2d6e3cd94fd0f6b991b578ae9c025f'

function Read-PluginBytes([string]$Path) {
    $file = Get-Item -LiteralPath $Path
    if ($file.PSIsContainer -or $file.Length -ne 200704) { throw 'Unexpected v0.9.0 file size.' }
    return ,([IO.File]::ReadAllBytes($file.FullName))
}
function Get-ByteDigest([byte[]]$Bytes) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($sha.ComputeHash($Bytes)).Replace('-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
}

$published = Read-PluginBytes $Dll
$hash = Get-ByteDigest $published
if ($hash -ne $expected) { throw "Release DLL SHA-256 mismatch. Observed $hash" }
Write-Output "PASS v0.9.0 release DLL SHA-256 $hash"
if (!$PSBoundParameters.ContainsKey('RebuiltDll')) { return }

# The offsets below apply ONLY to the exact, hash-pinned v0.9.0 image.
# Legacy csc emits the same module ID in the GUID heap and a generated type name.
$rebuilt = Read-PluginBytes $RebuiltDll
Write-Output "Local rebuild SHA-256 $(Get-ByteDigest $rebuilt)"
$guidOffset = 184044
$nameOffset = 147888
$timestampOffset = 136
$id = [Guid]::new([byte[]]$rebuilt[$guidOffset..($guidOffset+15)])
$text = [Text.Encoding]::ASCII.GetString($rebuilt, $nameOffset, 36)
if ($text -cne $id.ToString('D').ToUpperInvariant()) { throw 'Inconsistent compiler-generated module IDs.' }

# Substitute only the COFF timestamp and the two representations of the MVID
# in memory. Every remaining byte must match the pinned release.
[Array]::Copy($published, $timestampOffset, $rebuilt, $timestampOffset, 4)
[Array]::Copy($published, $nameOffset, $rebuilt, $nameOffset, 36)
[Array]::Copy($published, $guidOffset, $rebuilt, $guidOffset, 16)
if ((Get-ByteDigest $rebuilt) -ne $expected) {
    throw 'Rebuild differs beyond timestamp and module ID. Check source, compiler and references.'
}
Write-Output 'PASS rebuild matches v0.9.0 except for the timestamp and module ID.'
