# N8: what a warm upload of a changed program does with 'global retain' values (L12) on the local F2 simulator.
#   -Mode Build (default)  takt build of Retain and of the variants only. Starts neither MosaicL nor a simulator.
#   -Mode Run              MosaicL, a local simulator with its own data folder, uploads, halt and restart by itself.
# Every scenario:  upload Retain (cold) -> write the values -> HALT -> upload the variant (warm) -> record
#                  -> HALT -> upload Retain again (warm) -> record.
# The warm restart is called 'hot' by VSC2M and plc.exe.
# 'Control' uploads Retain over itself: it must keep every retained value, otherwise the procedure proves nothing.
# Only 127.0.0.1 is used. A VSC2M dialog is never answered: the upload is stopped after the time limit.
param(
  [ValidateSet('Build', 'Run')][string]$Mode = 'Build',
  [string[]]$Scenarios = @(),        # empty = all
  [int]$Port = 41700,
  [switch]$NoBuild                   # use the takt.exe as it is, without dotnet build
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
$scripts = (Resolve-Path (Join-Path $repo '..\testing\simulator')).Path
$takt = Join-Path $repo 'src\Takt.Cli\bin\Debug\net10.0\takt.exe'
$tools = 'C:\Program Files (x86)\Teco\Mosaic 2026.1\Application'
$plc = "127.0.0.1:$Port"

$base = Join-Path $repo 'tests\verify\Retain.taktproj'
$catalog = [ordered]@{
  Control = @{ Project = $base; Number = 0 }
  Types   = @{ Project = Join-Path $PSScriptRoot 'RetainTypes.taktproj';   Number = 1 }
  Longer  = @{ Project = Join-Path $PSScriptRoot 'RetainLonger.taktproj';  Number = 2 }
  Shorter = @{ Project = Join-Path $PSScriptRoot 'RetainShorter.taktproj'; Number = 3 }
  Removed = @{ Project = Join-Path $PSScriptRoot 'RetainRemoved.taktproj'; Number = 4 }
  Other   = @{ Project = Join-Path $PSScriptRoot 'RetainOther.taktproj';   Number = 5 }
}
$names = @($Scenarios | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
if ($names.Count -eq 0) { $names = @($catalog.Keys) }
foreach ($n in $names) { if (-not $catalog.Contains($n)) { throw "Unknown scenario '$n'. Known: $($catalog.Keys -join ', ')" } }

if (-not $NoBuild) {
  & dotnet build (Join-Path $repo 'src\Takt.Cli') -nologo -v q | Out-Null
  if ($LASTEXITCODE -ne 0) { throw 'dotnet build failed' }
}

$work = Join-Path $repo 'integration-work\retention'
$stamp = Get-Date -Format 'yyyy-MM-dd_HHmmss'
$results = Join-Path $repo "tests\Integration\results\retention_${stamp}_$($Mode.ToLowerInvariant())"
New-Item -ItemType Directory -Force $results | Out-Null
$summary = Join-Path $results 'summary.txt'

function Write-Both([string]$text) { Write-Host $text; Add-Content -Path $summary -Value $text -Encoding utf8 }

function Build-Takt([string]$project, [string]$dir) {
  if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
  New-Item -ItemType Directory -Force $dir | Out-Null
  $out = & $takt build $project -o $dir 2>&1 | Out-String
  if ($LASTEXITCODE -ne 0) { throw "takt build of $project failed:`n$out" }
}

function Build-Mosaic([string]$project, [string]$dir, [string]$log) {
  Build-Takt $project $dir
  $files = @(Get-ChildItem $dir -Filter *.files)
  if ($files.Count -ne 1) { throw "expected one .files in $dir" }
  $sources = @(Get-Content $files[0].FullName | Where-Object { $_ })
  & (Join-Path $scripts 'New-TestProject.ps1') -Dir $dir -Sources $sources -Target F2 -Name $files[0].BaseName `
    -Libs 'StdLib_V23_20261021.mlb' | Out-Null
  & (Join-Path $scripts 'Invoke-MosaicL.ps1') -ProjectDir $dir -Opts @('-sl', '-ttr') -TimeoutSec 180 6>$null
  $code = $LASTEXITCODE
  Copy-Item (Join-Path $dir 'mosaicl.out.txt') $log -Force
  if ($code -ne 0) { throw "MosaicL failed ($code), see $log" }
}

# One call of a Mosaic command line tool with a time limit. A tool waiting in a dialog is stopped, never answered.
function Invoke-Tool([string]$exe, [string[]]$arguments, [string]$dir, [int]$seconds, [string]$log) {
  $out = Join-Path $results 'tool.out'
  $err = Join-Path $results 'tool.err'
  $p = Start-Process (Join-Path $tools $exe) -ArgumentList $arguments -WorkingDirectory $dir -PassThru -NoNewWindow `
    -RedirectStandardOutput $out -RedirectStandardError $err
  $done = $p.WaitForExit($seconds * 1000)
  if (-not $done) { $p.Kill() } else { $p.WaitForExit() }
  $text = (@(Get-Content $out, $err -ErrorAction SilentlyContinue) -join "`n")
  Remove-Item $out, $err -ErrorAction SilentlyContinue
  Add-Content -Path $log -Encoding utf8 -Value "> $exe $($arguments -join ' ')`n$text`n(exit $(if ($done) { $p.ExitCode } else { 'time limit' }))"
  if (-not $done) { throw "$exe did not finish within $seconds s (a dialog is probably open), see $log" }
  return @{ Code = $p.ExitCode; Text = $text }
}

function Get-PlcMode([string]$dir, [string]$log) { (Invoke-Tool 'VSC2M.exe' @($plc, 'getsw') $dir 30 $log).Text }

function Stop-Plc([string]$dir, [string]$log) {
  for ($i = 0; $i -lt 5; $i++) {
    Start-Sleep -Seconds 2      # the simulator can refuse programming commands which come close together
    $null = Invoke-Tool 'plc.exe' @('local', $plc, 'halt') $dir 30 $log
    Start-Sleep -Seconds 2
    if ((Get-PlcMode $dir $log) -match 'PLC mode is HALT') { return }
  }
  throw "the simulator did not go to HALT, see $log"
}

function Send-Program([string]$dir, [string]$restart, [string]$log) {
  $ttr = Get-ChildItem $dir -Filter *.TTR | Sort-Object LastWriteTime -Descending | Select-Object -First 1
  if (-not $ttr) { throw "no .TTR in $dir" }
  for ($i = 1; ; $i++) {
    Start-Sleep -Seconds 5
    $r = Invoke-Tool 'VSC2M.exe' @($plc, 'upload-ttr', '--restart', $restart) $dir 90 $log
    # shortly after another tool the simulator refuses the service (nothing is changed): wait and try again
    if ($r.Text -notmatch 'holds its programming channel' -or $i -ge 12) { break }
  }
  if ($r.Text -match 'Error|refused') { throw "upload failed, see $log" }
  Start-Sleep -Seconds 3
  if ((Get-PlcMode $dir $log) -notmatch 'PLC mode is RUN') { throw "the PLC is not in RUN after the upload, see $log" }
}

function Invoke-Python([string]$script, [string[]]$arguments, [string]$log) {
  $ErrorActionPreference = 'Continue'
  $helpers = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
  $run = "import runpy, sys; sys.path.insert(0, sys.argv.pop(1)); sys.argv = sys.argv[1:]; runpy.run_path(sys.argv[0], run_name='__main__')"
  $out = & python -I -X utf8 -c $run $helpers $script @arguments 2>&1 | Out-String
  $code = $LASTEXITCODE
  Set-Content -Path $log -Value $out -Encoding utf8
  $pass = @($out -split "`n" | Where-Object { $_ -match '^PASS ' }).Count
  $fail = @($out -split "`n" | Where-Object { $_ -match '^FAIL ' }).Count
  Write-Both ("  {0,-34} checks {1}/{2}{3}" -f (Split-Path $log -Leaf), $pass, ($pass + $fail), $(if ($code) { '  FAILED' } else { '' }))
  if ($pass + $fail -eq 0) { throw "no check was recorded, see $log" }
  return $code
}

Write-Both "date:    $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')"
Write-Both "commit:  $(git -C $repo rev-parse HEAD)"
Write-Both "mode:    $Mode"
Write-Both "MosaicL: $((Get-Item (Join-Path $tools 'MosaicL.exe')).VersionInfo.FileVersion)"

$failed = 0
if ($Mode -eq 'Build') {
  foreach ($n in $names) {
    try { Build-Takt $catalog[$n].Project (Join-Path $work "build\$n"); Write-Both "$n  PASS" }
    catch { $failed++; Write-Both "$n  FAIL  $($_.Exception.Message)" }
  }
}
else {
  $test = Join-Path $PSScriptRoot '..\test_retain.py'
  $observe = Join-Path $PSScriptRoot 'observe_retain.py'
  foreach ($n in $names) {
    $s = $catalog[$n]
    $dir = Join-Path $work $n
    $baseDir = Join-Path $dir 'base'
    $variantDir = Join-Path $dir 'variant'
    $data = Join-Path $dir 'simdata'
    $log = Join-Path $results "$n.tools.log"
    Write-Both "$n"
    try {
      if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
      Build-Mosaic $base $baseDir (Join-Path $results "$n.base.mosaicl.txt")
      Build-Mosaic $s.Project $variantDir (Join-Path $results "$n.variant.mosaicl.txt")
      & (Join-Path $scripts 'Start-F2Simulator.ps1') -Port $Port -Stop | Out-Null
      Start-Sleep -Seconds 1
      & (Join-Path $scripts 'Start-F2Simulator.ps1') -Port $Port -DataDir $data | Out-Null
      if ($LASTEXITCODE -ne 0) { throw 'the simulator did not start' }

      Send-Program $baseDir 'cold' $log
      if (Invoke-Python $test @($plc, $baseDir, 'write') (Join-Path $results "$n.1-write.log")) { throw 'writing the values failed' }
      Stop-Plc $baseDir $log
      Send-Program $variantDir 'hot' $log
      if ($n -eq 'Control') {
        if (Invoke-Python $test @($plc, $variantDir, 'kept') (Join-Path $results "$n.2-kept.log")) {
          throw 'the same program did not keep the retained values: the procedure is not usable'
        }
        Stop-Plc $variantDir $log
        Send-Program $baseDir 'hot' $log
        if (Invoke-Python $test @($plc, $baseDir, 'kept') (Join-Path $results "$n.3-kept.log")) { $failed++ }
      }
      else {
        if (Invoke-Python $observe @($plc, $variantDir, (Join-Path $results "$n.2-variant.json"), "$($s.Number)") `
            (Join-Path $results "$n.2-variant.log")) { $failed++ }
        Stop-Plc $variantDir $log
        Send-Program $baseDir 'hot' $log
        if (Invoke-Python $observe @($plc, $baseDir, (Join-Path $results "$n.3-return.json")) `
            (Join-Path $results "$n.3-return.log")) { $failed++ }
      }
    }
    catch {
      $failed++
      Write-Both "  STOPPED: $($_.Exception.Message)"
      if ($n -eq 'Control') { break }
    }
    finally {
      & (Join-Path $scripts 'Start-F2Simulator.ps1') -Port $Port -Stop | Out-Null
    }
  }
}
Write-Both "total:   $($names.Count) scenarios, $failed failed"
Write-Both "logs:    $results"
exit [int]($failed -gt 0)
