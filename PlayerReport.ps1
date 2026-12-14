# Read only an existing local log. Return numeric fields only.
[CmdletBinding()]
param([Parameter(Mandatory,Position=0)][string]$Log,[switch]$Json)
$ErrorActionPreference='Stop'
$item=Get-Item -LiteralPath $Log
if($item.PSIsContainer){throw 'Supply one Unity Player.log or Player-prev.log file.'}
if(!('RavenfieldMemory.Tools.GameLogSection' -as [type])){
    Add-Type -LiteralPath "$PSScriptRoot\tools\LogCounters.cs"
}
$parts=[RavenfieldMemory.Tools.GameLogSection]::Scan($item.FullName)
if($Json){ConvertTo-Json -InputObject $parts -Depth 3}
else{$parts | Format-Table -AutoSize}
