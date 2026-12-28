param(
  [ValidateSet('F2', 'K')][string[]]$Target = @('F2', 'K'),
  [string]$MosaicAuto = ''
)
$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$project = Join-Path $repo 'tests\verify\NativeProcesses.taktproj'
$test = Join-Path $PSScriptRoot 'test_nativeprocesses.py'
$script = Join-Path $PSScriptRoot 'Run-Integration.ps1'

# These endpoints are the local Mosaic simulator listeners. Never accept a
# user-supplied PLC endpoint in this test runner.
foreach ($series in $Target) {
  $endpoint = if ($series -eq 'F2') { '127.0.0.1:41700' } else { '127.0.0.1:61682' }
  $args = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $script,
    '-Project', $project, '-Test', $test, '-Target', $series, '-Plc', $endpoint)
  if ($MosaicAuto) { $args += @('-MosaicAuto', $MosaicAuto) }
  & powershell.exe @args
  if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
