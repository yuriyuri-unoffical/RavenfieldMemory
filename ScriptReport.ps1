# Scan a Unity log locally. Script IDs are assigned independently per file.
[CmdletBinding()]
param(
    [Parameter(Mandatory,Position=0)][string]$Log,
    [switch]$IncludeNames,
    [switch]$IncludeWarnings,
    [switch]$Json
)
$ErrorActionPreference='Stop'
if (!('RavenfieldMemory.Tools.ScriptLog' -as [type])) {
    Add-Type -LiteralPath "$PSScriptRoot\tools\ScriptLog.cs"
}
try {
    $item=Get-Item -LiteralPath $Log
    if ($item.PSIsContainer -or $item -isnot [System.IO.FileInfo]) {throw 'File required'}
    $rows=[RavenfieldMemory.Tools.ScriptLog]::Scan($item.FullName,$IncludeNames.IsPresent,$IncludeWarnings.IsPresent)
}
catch {
    throw 'Cannot read this Unity log. Supply one readable file with at most 65,536 distinct report rows.'
}
$fields=@('Section','Script','Line','Fault','Count')
if ($IncludeWarnings) {$fields+='Severity'}
if ($IncludeNames) {$fields+='Name'}
if ($Json) {ConvertTo-Json -InputObject @($rows | Select-Object -Property $fields) -Depth 3}
else {$rows | Format-Table -Property $fields -AutoSize}
