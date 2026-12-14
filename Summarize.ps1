# Aggregate a single plugin CSV. Does not inspect the game, the Workshop, or any other logs.
[CmdletBinding()]
param([Parameter(Mandatory,Position=0)][string]$Csv, [switch]$Json)
$ErrorActionPreference='Stop'
$culture=[System.Globalization.CultureInfo]::InvariantCulture
function Get-MedianMiB([object[]]$Values) {
    $sorted=@($Values | Where-Object {$_ -ne '' -and $null -ne $_} |
        ForEach-Object {[long]::Parse([string]$_,$culture)} | Sort-Object)
    if(!$sorted.Count){return $null}
    $low=[int][math]::Floor(($sorted.Count-1)/2)
    $high=[int][math]::Floor($sorted.Count/2)
    return [math]::Round((0.5*$sorted[$low]+0.5*$sorted[$high])/1MB,1)
}
function Get-IntervalSummary($Block) {
    $last=$Block[$Block.Count-1].stamp
    $length=$last-$Block[0].stamp
    $recent=@($Block | Where-Object {$_.stamp -ge ($last-2.5)})
    [pscustomobject][ordered]@{
        Phase=$Block[0].phase
        StartSeconds=$Block[0].stamp
        DurationSeconds=[math]::Round($length,3)
        Samples=$recent.Count
        AtLeast5s=($length -ge 5)
        PrivateWorkingMiB=Get-MedianMiB $recent.private_working_bytes
        WorkingMiB=Get-MedianMiB $recent.working_bytes
        CommitMiB=Get-MedianMiB $recent.commit_bytes
        AvailableMiB=Get-MedianMiB $recent.available_physical_bytes
        UnityMiB=Get-MedianMiB $recent.unity_allocated_bytes
        MonoMiB=Get-MedianMiB $recent.mono_used_bytes
    }
}
$part=[Collections.Generic.List[object]]::new()
$summary=[Collections.Generic.List[object]]::new()
$last=-1
$high=0L
$working=0L
$commit=0L
Import-Csv -LiteralPath $Csv | ForEach-Object {
    $row=$_
    if ($last -eq -1) {
        foreach ($column in 'seconds','phase','private_working_bytes','working_bytes','commit_bytes',
            'available_physical_bytes','unity_allocated_bytes','mono_used_bytes','os_peak_working_bytes','os_peak_commit_bytes') {
            if ($column -notin $row.PSObject.Properties.Name) {throw 'Missing required CSV column'}
        }
    }
    if ($row.seconds -notmatch '^[0-9]+(\.[0-9]+)?$') {throw 'Invalid timeline'}
    if($row.phase -notin 'startup','loading','menu','match','changing','unknown'){throw 'Not a Ravenfield Memory CSV'}
    $stamp=[double]::Parse($row.seconds,$culture)
    if([double]::IsNaN($stamp) -or [double]::IsInfinity($stamp) -or $stamp -lt $last){throw 'Invalid timeline'}
    $last=$stamp
    $row | Add-Member -NotePropertyName stamp -NotePropertyValue $stamp
    if($part.Count -and $row.phase -ne $part[0].phase){
        $summary.Add((Get-IntervalSummary $part))
        $part.Clear()
    }
    $part.Add($row)
    $high=[math]::Max($high,[long]$row.private_working_bytes)
    $working=[math]::Max($working,[long]$row.os_peak_working_bytes)
    $commit=[math]::Max($commit,[long]$row.os_peak_commit_bytes)
}
if(!$part.Count){throw 'No samples'}
$summary.Add((Get-IntervalSummary $part))
$peaks=[pscustomobject][ordered]@{
    SampledPrivateWorkingMiB=if($high -gt 0){[math]::Round($high/1MB,1)}else{$null}
    ProcessPeakWorkingMiB=[math]::Round($working/1MB,1)
    ProcessPeakCommitMiB=[math]::Round($commit/1MB,1)
}
if($Json){[pscustomobject]@{Peaks=$peaks;Intervals=$summary.ToArray()} | ConvertTo-Json -Depth 5}
else{
    $peaks | Format-List
    $summary | Format-Table Phase,StartSeconds,DurationSeconds,AtLeast5s,PrivateWorkingMiB,WorkingMiB,CommitMiB,AvailableMiB,UnityMiB,MonoMiB -AutoSize
}
