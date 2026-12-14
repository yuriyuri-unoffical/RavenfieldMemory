# Extract only the numeric fields emitted by MatchHistory. Never echo arbitrary log lines.
[CmdletBinding()]
param([Parameter(Mandatory,Position=0)][string]$Log,[switch]$Json)
$ErrorActionPreference='Stop'
function Get-SizeMiB([object]$Value){
    if($null -eq $Value -or $Value -eq 'na'){return $null}
    return [Math]::Round([double]$Value/1MB,1)
}
$rows=@(Get-Content -LiteralPath $Log -Encoding UTF8 | ForEach-Object {
    if($_ -match '^\[Info\s*:\s*Ravenfield Memory\]\s+round=(\d+) point=(menu|playing|end)\s'){
        $id=[int]$Matches[1]
        $stage=$Matches[2]
        $data=@{}
        foreach($field in [regex]::Matches($_,'\s([a-zA-Z0-9]+)=(na|>1000|[0-9]+(?:\.[0-9]+)?)(?=\s|$)')){
            $value=$field.Groups[2].Value
            if ($value -eq 'na'){continue}
            if ($value -ne '>1000'){$value=[double]::Parse($value,[cultureinfo]::InvariantCulture)}
            $data[$field.Groups[1].Value]=$value
        }
        if ($data.ContainsKey('unity') -and $data.ContainsKey('mono')){
            [pscustomobject][ordered]@{
                Round=$id;Point=$stage;PrivateMiB=Get-SizeMiB $data.privateWorking
                CommitMiB=Get-SizeMiB $data.commit;FreeMiB=Get-SizeMiB $data.available
                UnityMiB=Get-SizeMiB $data.unity;MonoMiB=Get-SizeMiB $data.mono
                Tracker=$data.trackerHooks;Seconds=$data.seconds;Frames=$data.frames
                P50ms=$data.p50Ms;P95ms=$data.p95Ms;P99ms=$data.p99Ms
                Slow33=$data.slow33;Slow100=$data.slow100;WorstMs=$data.worstMs
            }
        }
    }
})
if(!$rows.Count){throw 'No match history found. Check Diagnostics / MatchHistory and the game build.'}
if($Json){ConvertTo-Json -InputObject $rows -Depth 3}
else{$rows | Format-Table Round,Point,PrivateMiB,CommitMiB,UnityMiB,MonoMiB,Tracker,Seconds,P50ms,P95ms,P99ms,Slow33,Slow100 -AutoSize}
