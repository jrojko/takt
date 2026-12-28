# Builds a project from ONE plain ST source (no Takt output) and measures StNaNComparisons.st on a local simulator.
#   -Target K   Mosaic GUI (MosaicAuto) and the built-in simulator "Mosaic PLC" on 127.0.0.1:61682
#   -Target L   the same for CP-1001 (series L), template group L_group
#   -Target F2  MosaicL and the stand-alone simulator on 127.0.0.1:41700
# -Source other than the default needs its own -Test, or none (compile only).
# The ST source must contain PROGRAM prgMain. The listing of the ST compiler is copied next to the results.
#
#   .\tests\Integration\probes\Run-StNaNProbe.ps1 -Target K
param(
  [ValidateSet('F2', 'K', 'L')][string]$Target = 'K',
  [string]$Source = (Join-Path $PSScriptRoot 'StNaNComparisons.st'),
  [string]$Test = (Join-Path $PSScriptRoot 'st_nan_probe.py'),
  [string]$MosaicAuto = ''
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
$Source = (Resolve-Path $Source).Path
$name = [IO.Path]::GetFileNameWithoutExtension($Source)
if ($Test) { $Test = (Resolve-Path $Test).Path }
$stamp = Get-Date -Format 'yyyy-MM-dd_HHmmss'
$results = Join-Path $repo "tests\Integration\results\probe_${stamp}_${Target}_$name"
New-Item -ItemType Directory -Force $results | Out-Null
$cp1250 = [Text.Encoding]::GetEncoding(1250)
function Write-Crlf($path, $text) {
  [IO.File]::WriteAllText($path, ((($text -replace "`r`n", "`n").TrimEnd("`n") + "`n") -replace "`n", "`r`n"), $cp1250)
}
$configuration = @"
CONFIGURATION StProbe
  RESOURCE CPM
    TASK FreeWheeling(Number := 0);
    PROGRAM Main WITH FreeWheeling : prgMain ();
  END_RESOURCE
END_CONFIGURATION
"@
$testBootstrap = { param($endpoint, $projectDir)
  "import runpy, sys; sys.stdout.reconfigure(encoding='utf-8'); sys.path.insert(0, r'$(Join-Path $repo 'tests\Integration')'); sys.argv = [r'$Test', r'$endpoint', r'$projectDir', r'$results']; runpy.run_path(r'$Test', run_name='__main__')"
}
$env:PYTHONIOENCODING = 'utf-8'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

if ($Target -ne 'F2') {
  if (-not $MosaicAuto) { $MosaicAuto = Join-Path $repo '..\testing\mosaic-auto\mosaic_auto.py' }
  $MosaicAuto = (Resolve-Path $MosaicAuto).Path
  $group = "${Target}_$name"
  $groupDir = Join-Path $repo "integration-work\$group"
  $mpr = "$groupDir.mpr"
  & python $MosaicAuto --close --group $mpr
  if ($LASTEXITCODE -ne 0) { throw "MosaicAuto could not close $group" }
  if (Test-Path $groupDir) { Remove-Item -Recurse -Force $groupDir }
  if (-not $env:TAKT_MOSAIC_TEMPLATES) { throw 'Set TAKT_MOSAIC_TEMPLATES to the folder with the template groups K_group / L_group (see testing\README.md in the repository root).' }
  $templates = $env:TAKT_MOSAIC_TEMPLATES
  Copy-Item -Recurse (Resolve-Path (Join-Path $templates "${Target}_group")) $groupDir
  Copy-Item (Join-Path $templates "${Target}_group.mpr") $mpr -Force
  Copy-Item (Join-Path $groupDir "${Target}_group.cfg") (Join-Path $groupDir "$group.cfg") -Force
  Get-ChildItem $groupDir -Recurse -Include *.map, *.mapx, *.mapy, *.mas | Remove-Item
  $kproj = if ($Target -eq 'L') { 'L_APP' } else { 'K_D2_TON' }
  $proj = Join-Path $groupDir $kproj
  Write-Crlf (Join-Path $proj "$name.st") ([IO.File]::ReadAllText($Source))
  Write-Crlf (Join-Path $proj "$kproj.mcf") $configuration
  $makPath = Join-Path $proj "$kproj.mak"
  $mak = [IO.File]::ReadAllText($makPath, $cp1250)
  if ($mak -notmatch '(?m)^#usefile "app\.mos"') { throw "template $kproj.mak has no app.mos" }
  $mak = $mak -replace '#usefile "app\.mos"', "#usefile `"$name.st`""
  Write-Crlf $makPath $mak
  $plcPath = Join-Path $proj "$kproj.PLC"
  $plcSettings = [IO.File]::ReadAllText($plcPath, $cp1250) -replace '(?m)^(ipaddr2?|slTRdomain)=[^\r\n]*', '$1="127.0.0.1"'
  [IO.File]::WriteAllText($plcPath, $plcSettings, $cp1250)
  $arguments = @($MosaicAuto, '--group', $mpr, '--project', $kproj,
                 '--messages', (Join-Path $results 'mosaic_messages.txt'), '--json', (Join-Path $results 'mosaic_auto.json'))
  if ($Test) { $arguments += '--run' }
  & python @arguments
  $code = $LASTEXITCODE
  Get-ChildItem (Join-Path $proj 'Sysgen') -Filter "$name*.mas" -ErrorAction SilentlyContinue | Copy-Item -Destination $results
  if ($code -ne 0) { Write-Host "PROBE FAIL: MosaicAuto exit $code"; exit 1 }
  if (-not $Test) { Write-Host "PROBE PASS (compile only); results: $results"; exit 0 }
  & python -I -c (& $testBootstrap '127.0.0.1:61682' $proj) 2>&1 | Tee-Object -FilePath (Join-Path $results 'probe.log')
  $code = $LASTEXITCODE
} else {
  $scripts = (Resolve-Path (Join-Path $repo '..\testing\simulator')).Path
  $work = Join-Path $repo "integration-work\$name"
  if (Test-Path $work) { Remove-Item -Recurse -Force $work }
  New-Item -ItemType Directory -Force $work | Out-Null
  Write-Crlf (Join-Path $work "$name.st") ([IO.File]::ReadAllText($Source))
  & (Join-Path $scripts 'New-TestProject.ps1') -Dir $work -Sources "$name.st" -Target F2 -Name $name -Mcf $configuration | Out-Null
  if (-not $Test) {
    $null = & (Join-Path $scripts 'Invoke-MosaicL.ps1') -ProjectDir $work -Opts @('-sl') 6>&1
    $code = $LASTEXITCODE
  } else {
    $port = 41700
    & (Join-Path $scripts 'Start-F2Simulator.ps1') -Port $port -Stop | Out-Null
    Start-Sleep -Milliseconds 500
    $wrapper = Join-Path $work 'run_test.py'
    $bootstrap = (& $testBootstrap '__ENDPOINT__' $work) -replace "r'__ENDPOINT__'", 'sys.argv_in'
    "import sys; sys.argv_in = sys.argv[1]; $bootstrap" | Set-Content -Encoding utf8 $wrapper
    & (Join-Path $scripts 'Run-E2E.ps1') -ProjectDir $work -Test $wrapper -Plc "127.0.0.1:$port" -StartSimulator -CompileOpts '-sl', '-ttr'
    $code = $LASTEXITCODE
    if (Test-Path (Join-Path $work 'e2e.log')) { Copy-Item (Join-Path $work 'e2e.log') $results }
  }
  Get-ChildItem (Join-Path $work 'Sysgen') -Filter "$name*.mas" -ErrorAction SilentlyContinue | Copy-Item -Destination $results
  if (Test-Path (Join-Path $work 'mosaicl.out.txt')) { Copy-Item (Join-Path $work 'mosaicl.out.txt') $results }
}
Write-Host ($(if ($code -eq 0) { 'PROBE PASS' } else { 'PROBE FAIL' }) + "; results: $results")
exit $code
