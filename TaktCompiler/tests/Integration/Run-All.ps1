# Runs selected verification programs one after another and keeps the logs with the commit they were made from.
#   -Mode Build   (default) takt build only. Starts neither MosaicL, a simulator nor the Mosaic GUI.
#   -Mode Compile Run-Integration.ps1 without a test: MosaicL (F2) or the Mosaic GUI (K).
#   -Mode Run     Run-Integration.ps1 with the test: local simulator (see Run-Integration.ps1).
# Logs: tests\Integration\results\run_<time>_<target>_<mode>\ (summary.txt, summary.csv, one log per program); local only.
#
#   .\tests\Integration\Run-All.ps1
#   .\tests\Integration\Run-All.ps1 -Mode Run -Programs Toggle,Bits
param(
  [ValidateSet('Build', 'Compile', 'Run')][string]$Mode = 'Build',
  [ValidateSet('F2', 'K', 'L')][string]$Target = 'F2',
  [string[]]$Programs = @(),      # names in this order; empty = all of -Set
  [ValidateSet('All', 'Verify', 'Probes')][string]$Set = 'All',
  [switch]$NoBuild,               # use the takt.exe as it is, without dotnet build
  [string]$ResultsDir = '',
  [switch]$List                   # only print the selected programs and their tests
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path

# --- programs: every tests\verify project and every probe, with the test it has -------------
$catalog = [ordered]@{}
foreach ($f in Get-ChildItem (Join-Path $repo 'tests\verify') -Filter *.taktproj | Sort-Object Name) {
  $n = $f.BaseName
  $test = Join-Path $PSScriptRoot ('test_{0}.py' -f $n.ToLowerInvariant())
  if ($n -eq 'Groups') { $test = Join-Path $PSScriptRoot 'test_groups.py' }
  $skip = ''
  if ($n -eq 'Retain') { $skip = 'the phases of test_retain.py need a restart made by hand (docs\mosaicl-and-simulator.md 3.7)' }
  elseif (-not (Test-Path $test)) { $skip = 'no test' }
  $catalog[$n] = [pscustomobject]@{ Name = $n; Kind = 'Verify'; Project = $f.FullName; Test = $test; SkipRun = $skip }
}
foreach ($f in Get-ChildItem (Join-Path $PSScriptRoot 'probes') -Filter *.taktproj -ErrorAction SilentlyContinue | Sort-Object Name) {
  $catalog[$f.BaseName] = [pscustomobject]@{ Name = $f.BaseName; Kind = 'Probes'; Project = $f.FullName; Test = ''; SkipRun = 'compile probe' }
}

# "powershell -File" passes -Programs a,b as one string
$names = @($Programs | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
if ($names.Count -eq 0) {
  $selected = @($catalog.Values | Where-Object { $Set -eq 'All' -or $_.Kind -eq $Set })
} else {
  $unknown = @($names | Where-Object { -not $catalog.Contains($_) })
  if ($unknown.Count) { throw "unknown programs: $($unknown -join ', '); known: $($catalog.Keys -join ', ')" }
  $selected = @($names | ForEach-Object { $catalog[$_] })
}
if ($List) {
  $selected | ForEach-Object { '{0,-24} {1,-7} {2}' -f $_.Name, $_.Kind, $(if ($_.SkipRun) { "(Run skips: $($_.SkipRun))" } else { Split-Path $_.Test -Leaf }) }
  exit 0
}

# --- the compiler and the facts of this run ----------------------------------------------------
if (-not $NoBuild) {
  & dotnet build (Join-Path $repo 'Takt.slnx') -v q --nologo
  if ($LASTEXITCODE -ne 0) { throw 'dotnet build failed' }
}
$takt = Join-Path $repo 'src\Takt.Cli\bin\Debug\net10.0\takt.exe'
if (-not (Test-Path $takt)) { throw "takt.exe not found ($takt)" }

function Get-FileVersionText($path) {
  if (Test-Path $path) { (Get-Item $path).VersionInfo.FileVersion } else { 'not found' }
}
$stamp = Get-Date -Format 'yyyy-MM-dd_HHmmss'
if (-not $ResultsDir) { $ResultsDir = Join-Path $PSScriptRoot "results\run_${stamp}_${Target}_$Mode" }
New-Item -ItemType Directory -Force $ResultsDir | Out-Null
$mosaic = 'C:\Program Files (x86)\Teco\Mosaic 2026.1\Application'
$changed = @(& git -C $repo status --porcelain)
$header = @(
  "date:    $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')"
  "commit:  $(& git -C $repo rev-parse HEAD)"
  "dirty:   $(if ($changed.Count) { "yes, $($changed.Count) changed paths (changed-files.txt)" } else { 'no' })"
  "takt:    $(& $takt --version); takt.dll compiler SHA-256 $((Get-FileHash (Join-Path (Split-Path $takt) 'Takt.Compiler.dll')).Hash), backend $((Get-FileHash (Join-Path (Split-Path $takt) 'Takt.Backend.XPro.dll')).Hash)"
  "target:  $Target"
  "mode:    $Mode"
  "MosaicL: $(Get-FileVersionText (Join-Path $mosaic 'MosaicL.exe'))"
  "Mosaic:  $(Get-FileVersionText (Join-Path $mosaic 'Mosaic.exe'))"
)
$header | Set-Content -Encoding utf8 (Join-Path $ResultsDir 'summary.txt')
if ($changed.Count) { $changed | Set-Content -Encoding utf8 (Join-Path $ResultsDir 'changed-files.txt') }
$header | ForEach-Object { Write-Host $_ }

# --- runs ---------------------------------------------------------------------------------------
$shell = (Get-Process -Id $PID).Path     # the child uses the same PowerShell as this script
$enc = [Console]::OutputEncoding
$rows = @()
foreach ($p in $selected) {
  $log = Join-Path $ResultsDir "$($p.Name).log"
  if ($Mode -eq 'Run' -and $p.SkipRun) {
    "SKIP $($p.SkipRun)" | Set-Content -Encoding utf8 $log
    $rows += [pscustomobject]@{ Program = $p.Name; Status = 'SKIP'; Passed = 0; Failed = 0; Seconds = 0; Note = $p.SkipRun }
    Write-Host ('{0,-24} SKIP  {1}' -f $p.Name, $p.SkipRun)
    continue
  }
  $started = Get-Date
  $ErrorActionPreference = 'Continue'   # stderr of native tools must not end the whole run
  if ($Mode -eq 'Build') {
    $out = Join-Path $repo "integration-work\runall_build\$Target\$($p.Name)"
    if (Test-Path $out) { Remove-Item -Recurse -Force $out }
    $output = @(& $takt build $p.Project --target $Target -o $out 2>&1 | ForEach-Object { "$_" })
  } else {
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $PSScriptRoot 'Run-Integration.ps1'),
                   '-Project', $p.Project, '-Target', $Target, '-Takt', $takt)
    if ($Mode -eq 'Run') { $arguments += @('-Test', $p.Test) }
    $output = @(& $shell @arguments 2>&1 | ForEach-Object { "$_" })
  }
  $code = $LASTEXITCODE
  $ErrorActionPreference = 'Stop'
  [Console]::OutputEncoding = $enc
  $seconds = [int]((Get-Date) - $started).TotalSeconds
  $output | Set-Content -Encoding utf8 $log

  # Files which Run-Integration leaves in its work folder; only those written by this run.
  $checks = $output
  if ($Mode -ne 'Build') {
    $files = if ($Target -eq 'F2') {
      @("integration-work\$($p.Name)\e2e.log", "integration-work\$($p.Name)\mosaicl.out.txt")
    } else {
      @("integration-work\${Target}_build\$($p.Name)\mosaic_messages.txt", "integration-work\${Target}_build\$($p.Name)\mosaic_auto.json")
    }
    foreach ($relative in $files) {
      $file = Join-Path $repo $relative
      if ((Test-Path $file) -and (Get-Item $file).LastWriteTime -ge $started) {
        Copy-Item $file (Join-Path $ResultsDir "$($p.Name).$(Split-Path $file -Leaf)")
        # On F2 Run-E2E prints the test output only when it fails; e2e.log has it always.
        if ((Split-Path $file -Leaf) -eq 'e2e.log') { $checks = @(Get-Content $file) }
      }
    }
  }
  $passed = @($checks | Where-Object { $_ -cmatch '^PASS ' }).Count
  $failed = @($checks | Where-Object { $_ -cmatch '^FAIL ' }).Count
  $status = if ($code -ne 0 -or $failed) { 'FAIL' } else { 'PASS' }
  $note = ''
  if ($Mode -eq 'Run' -and $status -eq 'PASS' -and $passed -eq 0) { $status = 'FAIL'; $note = 'no check was recorded' }
  if ($status -eq 'FAIL' -and -not $note) { $note = "exit $code" }
  $warnings = @($output | Select-String -Pattern 'warning TK\d{4}' -AllMatches | ForEach-Object { $_.Matches.Value } | Sort-Object -Unique)
  if ($warnings.Count) { $note = (@($note) + $warnings | Where-Object { $_ }) -join '; ' }
  $rows += [pscustomobject]@{ Program = $p.Name; Status = $status; Passed = $passed; Failed = $failed; Seconds = $seconds; Note = $note }
  Write-Host ('{0,-24} {1}  checks {2}/{3}  {4} s  {5}' -f $p.Name, $status, $passed, ($passed + $failed), $seconds, $note)
}

$totals = 'total:   {0} PASS, {1} FAIL, {2} SKIP' -f @($rows | Where-Object Status -eq 'PASS').Count,
  @($rows | Where-Object Status -eq 'FAIL').Count, @($rows | Where-Object Status -eq 'SKIP').Count
$table = $rows | ForEach-Object { '{0,-24} {1,-4} passed {2,4} failed {3,3} {4,5} s  {5}' -f $_.Program, $_.Status, $_.Passed, $_.Failed, $_.Seconds, $_.Note }
@('') + $table + @('', $totals) | Add-Content -Encoding utf8 (Join-Path $ResultsDir 'summary.txt')
$rows | ConvertTo-Csv | Where-Object { $_ -notlike '#TYPE*' } | Set-Content -Encoding utf8 (Join-Path $ResultsDir 'summary.csv')
Write-Host $totals
Write-Host "logs: $ResultsDir"
exit $(if (@($rows | Where-Object Status -eq 'FAIL').Count) { 1 } else { 0 })
