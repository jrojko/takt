param(
  [Parameter(Mandatory)][string]$ProjectDir,   # Mosaic project (Foxtrot 2 target, compiled by MosaicL)
  [Parameter(Mandatory)][string]$Test,         # python test script (gets host:port as argv[1])
  [string]$Plc = '127.0.0.1:41682',
  [switch]$StartSimulator,                     # try to start tecomat.exe if nothing listens on $Plc
  [string[]]$CompileOpts = @('-sl', '-ttr')    # MosaicL options (e.g. add -epub -pub for PUBLIC exports)
)
# End-to-end: compile -> (start simulator) -> upload -> RUN -> run test -> PASS/FAIL.
# Exit code 0 = PASS. Each step logs into <ProjectDir>\e2e.log.
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$log = Join-Path $ProjectDir 'e2e.log'
"=== E2E $(Get-Date -Format s) $ProjectDir" | Set-Content $log
function Step($name, [scriptblock]$body) {
  Write-Host "--- $name"; "--- $name" | Add-Content $log
  $global:LASTEXITCODE = 0
  $out = & $body 2>&1 | Out-String
  $out | Add-Content $log
  if ($LASTEXITCODE -ne 0) { Write-Host $out; Write-Host "E2E FAIL at '$name' (exit $LASTEXITCODE)"; exit 1 }
}

# 1. compile (+ .ttr package); remove stale packages first
Get-ChildItem $ProjectDir -Filter *.TTR -ErrorAction SilentlyContinue | Remove-Item
Step "compile (MosaicL $($CompileOpts -join ' '))" { & (Join-Path $here 'Invoke-MosaicL.ps1') $ProjectDir -Opts $CompileOpts -TimeoutSec 180 }

# 2. simulator present?
$port = [int]($Plc.Split(':')[1])
$listening = Get-NetUDPEndpoint -LocalPort $port -ErrorAction SilentlyContinue
if (-not $listening) {
  if ($StartSimulator) {
    Step 'start simulator' { & (Join-Path $here 'Start-F2Simulator.ps1') -Port $port }
  } else { Write-Host "No simulator listening on UDP $port (start it in Mosaic or use -StartSimulator)"; exit 1 }
}

# 3. upload + RUN
Step 'deploy (VSC2M upload-ttr --restart cold)' { & (Join-Path $here 'Deploy-Ttr.ps1') $ProjectDir -Plc $Plc }

# 4. test
Step "test $Test" { python -I $Test $Plc; }
Write-Host "E2E PASS"; "E2E PASS" | Add-Content $log
exit 0
