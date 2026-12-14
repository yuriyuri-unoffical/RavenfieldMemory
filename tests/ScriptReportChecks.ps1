# Use this file's inert block comment as a synthetic log. No write access is needed.
<#
Loading scene C:\PrivateFolder\ExampleScene
Lua Error: Sample_One:(12,5-33): attempt to index a nil value [private text]
<color=red> Error: Sample_One:(12,5-33): attempt to index a nil value</color>
<color=red>Lua Error: Sample_One:(12,5-33): attempt to index a nil value</color>
Rethrow as Lua Error: Sample_One:(12,5-33): copied
 at Lua Error: Sample_One:(12,5-33): copied
Lua Error: Sample_One:(12,8-13,3): attempt to index a nil value
Lua Warning: Sample_One:(12,4-33): attempt to index a nil value [originated as ScriptRuntimeException in Processor.ExecIndex]
<color=red> Warning: Sample_One:(12,4-33): attempt to index a nil value [originated as ScriptRuntimeException in Processor.ExecIndex]</color>
<color=red>Lua Warning: Sample_One:(12,4-33): attempt to index a nil value [originated as ScriptRuntimeException in Processor.ExecIndex]</color>
Lua Warning: Sample_One:(12,4-33): attempt to index a nil value [originated as ScriptRuntimeException in Processor.ExecIndex]
Lua Warning: PrivateToken:(99,1-3): harmless warning
Lua Warning: PrivateToken:(99,1-3): another exception [originated as OtherException in Processor.ExecIndex]
Lua Warning: Lua Error: Sample_One:(12,4-33): echo [originated as ScriptRuntimeException in Processor.ExecIndex]
Rethrow as Lua Warning: PrivateToken:(99,1-3): echo [originated as ScriptRuntimeException in Processor.ExecIndex]
 at Lua Warning: Sample_One:(12,4-33): copied [originated as ScriptRuntimeException in Processor.ExecIndex]
Lua Error: Sample_One:(12,5-33): attempt to call a nil value
Lua Error: Sample_One:(13,3): (in coroutine)
Lua Error: Could not get value with id PrivateToken, no such value exists.
Lua Error: C:\PrivateFolder\Unit_A.lua:(8,10-19): cannot access field secret
Lua Error: /PrivateFolder/Unit_A.lua:8: cannot access field secret
Lua Error: <color=red>PrivateToken</color>:(42,1-2): secret
Lua Error: Hidden123456789:(3,0-5):
Loading scene PrivateSceneB
Lua Warning: Sample_One:(12,4-33): attempt to index a nil value [originated as ScriptRuntimeException in Processor.ExecIndex]
Loading scene PrivateSceneC
Lua Error: Sample_One:(12,0-3): attempt to index a nil value [originated as ScriptRuntimeException in Processor.ExecIndex]
Lua Error: Extra:(21,2-5): Transform child out of bounds
#>
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$report=Join-Path (Split-Path $PSScriptRoot -Parent) 'ScriptReport.ps1'
function Assert-ScriptReport([bool]$Value) {
    if (!$Value) {throw 'Unexpected Lua log summary'}
}
$plain= & $report -Log $PSCommandPath -Json
$rows=$plain | ConvertFrom-Json
Assert-ScriptReport ($plain -notmatch 'Severity|Warning|Private|Sample_One|Unit_A|secret|Hidden|Name|Extra|color|scriptreportchecks')
Assert-ScriptReport ($rows.Count -eq 12 -and ($rows | Measure-Object -Property Count -Sum).Sum -eq 11)
Assert-ScriptReport ($rows[0].Section -eq 0 -and $rows[0].Count -eq 0 -and $rows[9].Section -eq 2 -and $rows[9].Count -eq 0)
Assert-ScriptReport ($rows[1].Section -eq 1 -and $rows[1].Line -eq 12 -and $rows[1].Fault -eq 'NilIndex' -and $rows[1].Count -eq 2)
Assert-ScriptReport ($rows[10].Script -eq $rows[1].Script -and $rows[10].Section -eq 3 -and $rows[11].Fault -eq 'ChildBounds')
$missing=@($rows | Where-Object Fault -eq 'MissingValue')
Assert-ScriptReport ($missing.Count -eq 1 -and $null -eq $missing[0].Line -and $missing[0].Script -eq '-')
$named= & $report -Log $PSCommandPath -Json -IncludeNames
$visible=$named | ConvertFrom-Json
Assert-ScriptReport ($named -notmatch 'Private|secret|Hidden|color|scriptreportchecks')
Assert-ScriptReport ($visible[1].Name -eq 'Sample_One' -and $visible[11].Name -eq 'Extra')
$sameName=@($visible | Where-Object Name -eq 'Unit_A.lua')
Assert-ScriptReport ($sameName.Count -eq 2 -and $sameName[0].Script -ne $sameName[1].Script)
Assert-ScriptReport ($visible.Fault -contains 'NilCall' -and $visible.Fault -contains 'Coroutine' -and $visible.Fault -contains 'Unspecified')
$combined= & $report -Log $PSCommandPath -Json -IncludeWarnings
Assert-ScriptReport ($combined -notmatch 'Private|Sample_One|Name|ExecIndex|originated|color')
$all=$combined | ConvertFrom-Json
$warnings=@($all | Where-Object Severity -eq 'Warning')
$errors=@($all | Where-Object Severity -eq 'Error')
Assert-ScriptReport (($errors | Measure-Object -Property Count -Sum).Sum -eq 11 -and $warnings.Count -eq 2)
Assert-ScriptReport ($warnings[0].Count -eq 2 -and $warnings[0].Section -eq 1 -and $warnings[0].Line -eq 12)
Assert-ScriptReport ($warnings[0].Script -eq $rows[1].Script -and $warnings[0].Fault -eq 'NilIndex')
Assert-ScriptReport ($warnings[1].Count -eq 1 -and $warnings[1].Section -eq 2)
'Script reports passed. Scene sections, duplicate stack filtering, aliases, line numbers and safe local names.'
