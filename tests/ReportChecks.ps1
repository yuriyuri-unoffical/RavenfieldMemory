[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$source=Split-Path $PSScriptRoot -Parent
$folder=Join-Path $source 'build'
New-Item -ItemType Directory -Path $folder -Force | Out-Null
$compare=Join-Path $source 'Compare.ps1'
function New-TestTrace([string]$Name,[int]$Private,[int]$Ticks=8,[string]$LastPhase='menu') {
    $path=Join-Path $folder ("check-"+$Name+".csv")
    $rows=for ($i=0;$i -le $Ticks;$i++){
        $value=if ($Private -eq 0) {''} elseif ($i -lt 4) {100MB} else {$Private * 1MB}
        [pscustomobject][ordered]@{
            seconds=$i;frame=$i;phase=$(if ($i -eq $Ticks) {$LastPhase} else {'menu'})
            working_bytes=120MB;private_working_bytes=$value;commit_bytes=256MB
            available_physical_bytes=1GB;process_commit_headroom_bytes=2GB;unity_allocated_bytes=90MB
            unity_reserved_bytes=98MB;mono_used_bytes=12MB;os_peak_working_bytes=128MB;os_peak_commit_bytes=300MB
        }
    }
    $rows | Export-Csv -LiteralPath $path -Encoding ASCII -NoTypeInformation
    return $path
}
function Assert-Report([bool]$Value) {
    if (!$Value) {throw 'Unexpected RAM comparison output'}
}
$a=New-TestTrace a 80
$b=New-TestTrace b 40
$c=New-TestTrace c 60
$d=New-TestTrace d 50
$empty=New-TestTrace missing 0
$short=New-TestTrace short 4 3
$different=New-TestTrace match 40 8 'match'
$rows= & $compare -Baseline $a,$c -Optimized $b,$d -Json | ConvertFrom-Json
$menu=$rows | Where-Object Metric -eq 'menu1.PrivateWorkingMiB'
Assert-Report ($menu.Pairs -eq 2 -and $menu.Baseline -eq 70 -and $menu.Optimized -eq 45 -and
    $menu.Delta -eq -25 -and $menu.MinDelta -eq -40 -and $menu.MaxDelta -eq -10)
$rows= & $compare -Baseline $a,$c -Optimized $empty,$short -Json | ConvertFrom-Json
$menu=$rows | Where-Object Metric -eq 'menu1.PrivateWorkingMiB'
Assert-Report ($menu.Skipped -eq 2 -and $null -eq $menu.Delta)
foreach ($bad in $different,$a) {
    $refused=$false
    try { & $compare -Baseline $a -Optimized $bad -Json | Out-Null }
    catch { $refused=$_.Exception.Message -match 'order or count|distinct CSV' }
    Assert-Report $refused
}
'RAM reports passed. Paired medians, range, missing private counter, short and mismatched phases, duplicate paths.'

$history=Join-Path $folder 'check-matches.log'
@(
    'Some other plugin wrote text here'
    '[Info   :Ravenfield Memory] round=0 point=menu privateWorking=na unity=1048576 mono=0'
    '[Info   :Ravenfield Memory] round=1 point=playing privateWorking=2097152 unity=1048576 mono=0 trackerHooks=1'
    '[Info   :Ravenfield Memory] round=1 point=end privateWorking=2097152 unity=1048576 mono=0 seconds=8.45 p50Ms=10.25 p99Ms=>1000 slow100=1 private=sensitive'
    '[Info   :AnotherPlugin] round=8 point=menu unity=1 mono=0'
) | Set-Content -LiteralPath $history -Encoding ASCII
$json= & "$source\MatchReport.ps1" -Log $history -Json
$historyRows=$json|ConvertFrom-Json
Assert-Report ($historyRows.Count -eq 3 -and $null -eq $historyRows[0].PrivateMiB -and $historyRows[1].Tracker -eq 1)
Assert-Report ($historyRows[2].P99ms -eq '>1000' -and $historyRows[2].P50ms -eq 10.25 -and $json -notmatch 'sensitive')
'Match report passed. Missing readings, timing overflow, numerical fields and filtering.'

$player=Join-Path $folder 'check-unity.log'
@(
    'NullReferenceException: message'
    'Loading scene PrivateScene'
    '  at CopyRotation.LateUpdate ()'
    '  at ActiveRaggy.HumanBoneTransformAnimated (UnityEngine.HumanBodyBones bone)'
    'Not allowed to access triangles/indices on mesh PrivateName (isReadable is false)'
    'Unloading 40 unused Assets to reduce memory usage. Loaded Objects now: 321.'
    'Total: 102.761000 ms (FindLiveObjects: 2 ms CreateObjectMapping: 3 ms MarkObjects: 95 ms DeleteObjects: 2.761 ms)'
    'Unloading 4 unused Assets to reduce memory usage. Loaded Objects now: 111.'
    'Total: 12.000000 ms (FindLiveObjects: 1 ms)'
) | Set-Content -LiteralPath $player -Encoding ASCII
$filtered= & "$source\PlayerReport.ps1" -Log $player -Json
$parts=$filtered | ConvertFrom-Json
Assert-Report ($parts.Count -eq 2 -and $parts[0].NullReferences -eq 1 -and $parts[1].BoneStackLines -eq 1)
Assert-Report ($parts[1].IndexErrors -eq 1 -and $parts[1].UnreadableLines -eq 1 -and $parts[1].RotationStackLines -eq 1)
Assert-Report ($parts[1].MaxUnloadMs -eq 102.76 -and $parts[1].UnloadPasses -eq 2 -and $filtered -notmatch 'Private')
Assert-Report ($parts[1].LoadedAtMax -eq 321 -and $parts[1].MarkMsAtMax -eq 95 -and $parts[1].DeleteMsAtMax -eq 2.761)
Assert-Report ($parts[1].MarkPercentAtMax -eq [Math]::Round(9500/102.761,2) -and $parts[1].MappingMsAtMax -eq 3)
@(
    'Unloading 4 unused Assets to reduce memory usage. Loaded Objects now: 111.'
    'Total: 10 ms (FindLiveObjects: 1 ms MarkObjects: 5 ms)'
    'Unloading 7 unused Assets to reduce memory usage. Loaded Objects now: 999.'
    'Loading scene PrivateScene'
    'Total: 112 ms (FindLiveObjects: 1 ms)'
    'Total: NaN ms (FindLiveObjects: 1 ms)'
    'Total: 113 ms (FindLiveObjects: 1 ms MarkObjects: 10 ms)'
    'Total: 114 ms (FindLiveObjects: 1 ms)'
) | Set-Content -LiteralPath $player -Encoding ASCII
$latest= & "$source\PlayerReport.ps1" -Log $player -Json | ConvertFrom-Json
Assert-Report ($latest[0].MarkPercentAtMax -eq 50 -and $latest[1].UnloadPasses -eq 3)
Assert-Report ($latest[1].MaxUnloadMs -eq 114 -and $null -eq $latest[1].LoadedAtMax -and $null -eq $latest[1].MarkMsAtMax)
'Player log counts, scene boundaries, timing and redaction passed.'
