# Compare paired local sessions. No reports are written. Negative changes mean a decrease.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string[]]$Baseline,
    [Parameter(Mandatory)][string[]]$Optimized,
    [switch]$Json
)
$ErrorActionPreference='Stop'
if (!$Baseline.Count -or $Baseline.Count -ne $Optimized.Count) {throw 'Supply equal numbers of paired CSVs.'}
$seen=@{}
function Read-RamSession([string]$Path) {
    $file=Get-Item -LiteralPath $Path
    if ($file.PSIsContainer -or $seen.ContainsKey($file.FullName)) {throw 'Each input must be a distinct CSV file.'}
    $seen[$file.FullName]=$true
    $summary= & "$PSScriptRoot\Summarize.ps1" -Csv $file.FullName -Json | ConvertFrom-Json
    $values=[ordered]@{}
    foreach ($key in 'SampledPrivateWorkingMiB','ProcessPeakWorkingMiB','ProcessPeakCommitMiB') {
        $values["process.$key"]=$summary.Peaks.$key
    }
    $counts=@{menu=0;match=0}
    foreach ($block in $summary.Intervals) {
        $phase=$block.Phase
        if ($phase -notin 'menu','match') {continue}
        $counts[$phase]++
        foreach ($key in 'PrivateWorkingMiB','WorkingMiB','CommitMiB','UnityMiB') {
            $value=$null
            if ($block.AtLeast5s -and $block.Samples -ge 3) {$value=$block.$key}
            $values["$phase$($counts[$phase]).$key"]=$value
        }
    }
    if (!$counts.menu) {throw 'No menu samples. Check the game build and CSV duration.'}
    return $values
}

function Get-RamMedian([double[]]$Data) {
    $sorted=@($Data | Sort-Object)
    $n=$sorted.Count
    $i=[int][math]::Floor($n/2)
    if ($n % 2) {return $sorted[$i]}
    return [math]::Round(($sorted[$i-1]+$sorted[$i])/2,2)
}

$groups=[ordered]@{}
$sequence=$null
for ($i=0; $i -lt $Baseline.Count; $i++) {
    $control=Read-RamSession $Baseline[$i]
    $test=Read-RamSession $Optimized[$i]
    if ($i -eq 0) {
        $sequence=$control.Keys -join ','
        foreach ($key in $control.Keys) {$groups[$key]=[Collections.Generic.List[object]]::new()}
    }
    if (($control.Keys -join ',') -ne $sequence -or ($test.Keys -join ',') -ne $sequence) {
        throw 'The order or count of menu and match phases differs. Compare equivalent runs only.'
    }
    foreach ($key in $control.Keys) {
        $a=$control[$key]
        $b=$test[$key]
        if ($null -eq $a -or $null -eq $b) {continue}
        $groups[$key].Add([pscustomobject]@{A=$a;B=$b;Delta=[math]::Round($b-$a,2)})
    }
}
$rows=@(foreach ($key in $groups.Keys) {
    $set=$groups[$key]
    $a=$b=$change=$low=$high=$null
    if ($set.Count) {
        $a=Get-RamMedian $set.A
        $b=Get-RamMedian $set.B
        $change=Get-RamMedian $set.Delta
        $range=$set.Delta | Measure-Object -Minimum -Maximum
        $low=$range.Minimum
        $high=$range.Maximum
    }
    [pscustomobject][ordered]@{
        Metric=$key;Pairs=$set.Count;Skipped=$Baseline.Count-$set.Count
        Baseline=$a;Optimized=$b;Delta=$change;MinDelta=$low;MaxDelta=$high
    }
})
if ($Json) {ConvertTo-Json -InputObject $rows -Depth 4}
else {$rows | Format-Table -AutoSize}
