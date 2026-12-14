[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$log=Join-Path $root 'build\retention-example.log'
@(
  '[Info   :Other] Retention round=7 point=playing mono=99 probeUs=9'
  '[Info   :Ravenfield Memory] Retention round=1 point=playing bufferWorkers=80'
  '[Info   :Ravenfield Memory] Retention round=2 point=playing bufferSlots=2 bufferOlder=3 private=abc'
  '[Info   :Ravenfield Memory] Retention round=2 point=playing mono=2097152 gc=3 probeUs=500'
  '[Info   :Ravenfield Memory] Navigation shutdown bufferStatus=2 bufferCleared=2 us=18050'
  '[Info   :Ravenfield Memory] Retention round=2 point=return evOk=1 evEmpty=8 evTrimmed=2'
  '[Info   :Ravenfield Memory] Retention round=2 point=return mono=1048576 private=123 probeUs=250'
  '[Info   :Ravenfield Memory] RetentionGC round=2 before=1048576 after=524288 us=75000'
  '[Info   :Ravenfield Memory] Cache content=156 maps=2 verifyMs=24 mapPrepared=2 mapWaitFrames=10 mapBypass=0'
  '[Info   :Ravenfield Memory] Retention round=2 point=settled evOk=0'
) | Set-Content -LiteralPath $log -Encoding utf8
$json = & "$root\RetentionReport.ps1" $log -Json
$r=$json|ConvertFrom-Json
if($r.Count -ne 5 -or $r[0].Round -ne 2 -or $r[0].MonoMiB -ne 2 -or $r[0].DurationMs -ne 0.5 -or
   $r[0].Older -ne 3 -or $null -ne $r[0].Workers -or $r[1].Released -ne 2 -or $r[1].DurationMs -ne 18.05 -or
   $r[2].EventCleared -ne 2 -or $r[2].Empty -ne 8 -or $null -ne $r[2].Older -or $r[3].DurationMs -ne 75 -or
   $r[3].MonoMiB -ne 0.5 -or $r[4].MapPrepared -ne 2 -or $json -match 'private|abc'){
    throw 'Unexpected retention report'
}
'PASS numeric retention report, mixed sources, boundaries and incomplete samples'
