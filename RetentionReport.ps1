# Local logs only. Return fixed columns containing numbers and known phase names.
[CmdletBinding()]
param([Parameter(Mandatory,Position=0)][string]$Log,[switch]$Json)
$ErrorActionPreference='Stop'
function Get-RetentionUnit($Value,[long]$Divisor) {
    if ($null -ne $Value) { [Math]::Round([double]$Value/$Divisor,2) }
}
$info='^\[Info\s*:\s*Ravenfield Memory\]\s+'
$pending=$lastRound=$lastPhase=$null
$rows=@(Get-Content -LiteralPath $Log -Encoding UTF8 | ForEach-Object {
    $id=$null
    if ($_ -cmatch ($info+'Retention round=([0-9]+) point=(playing|return|settled) ')) {
        $id=[long]$Matches[1]
        $phase=$Matches[2]
    } elseif ($_ -cmatch ($info+'RetentionGC round=([0-9]+) ')) {
        $id=[long]$Matches[1]
        $phase='gc'
    } elseif ($_ -cmatch ($info+'Navigation shutdown bufferStatus=')) {
        $phase='shutdown'
    } elseif ($_ -cmatch ($info+'Cache content=[0-9]+ .* mapPrepared=')) {
        $phase='cache'
    } else { return }

    $values=@{}
    foreach ($pair in [regex]::Matches($_,'\s([A-Za-z0-9]+)=(-?[0-9]{1,18})(?=\s|$)')) {
        $values[$pair.Groups[1].Value]=[long]$pair.Groups[2].Value
    }
    if ($phase -in 'playing','return','settled') {
        if ($null -eq $pending -or $id -ne $lastRound -or $phase -ne $lastPhase) {
            $pending=@{}
            $lastRound=$id
            $lastPhase=$phase
        }
        foreach ($key in $values.Keys) { $pending[$key]=$values[$key] }
        if (!$values.ContainsKey('probeUs')) { return }
        $values=$pending
        $pending=$null
    }
    if ($phase -eq 'gc') { $values.mono=$values.after }
    if ($null -ne $values.probeUs) { $values.us=$values.probeUs }
    [pscustomobject][ordered]@{
        Round=$id; Point=$phase; MonoMiB=Get-RetentionUnit $values.mono 1MB
        DurationMs=Get-RetentionUnit $values.us 1000
        Slots=$values.bufferSlots; Older=$values.bufferOlder; Released=$values.bufferCleared
        Workers=$values.bufferWorkers; Status=$values.bufferStatus
        PoolDead=$values.pathDeadRefs; PoolCleared=$values.pathClearedRefs
        Empty=$values.evEmpty; Detached=$values.lastDead; EventCleared=$values.evTrimmed
        EventGlobals=$values.evGlobal; Environments=$values.luaEnv; Sources=$values.luaLoaded
        PreviousShells=$values.cohortPrevShell; OldShells=$values.cohortOldShell
        CohortErrors=$values.cohortErrors; EventOk=$values.evOk
        Maps=$values.maps; MapPrepared=$values.mapPrepared; MapWaitFrames=$values.mapWaitFrames
        MapBypass=$values.mapBypass; VerifyMs=$values.verifyMs
    }
})
if (!$rows.Count) { throw 'No retention measurements. Enable Diagnostics / Retention on a verified build.' }
if ($Json) { ConvertTo-Json -InputObject $rows -Depth 3 }
else { $rows | Format-Table Round,Point,MonoMiB,DurationMs,Slots,Older,Released,PoolDead,Empty,PreviousShells,MapPrepared -AutoSize }
