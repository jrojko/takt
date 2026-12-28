# X8: Y frame contents between calls (does LINK/ULNK clear the frame?). Fresh F2 simulator, EPSNET read.
param([string]$Plc = '127.0.0.1:41700')
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$scripts = Resolve-Path (Join-Path $here '..\..\..\..\..\testing\simulator')
$dir = Join-Path $here '..\..\..\..\integration-work\X8'
if (Test-Path $dir) { Remove-Item -Recurse -Force $dir }
New-Item -ItemType Directory -Force $dir | Out-Null
Copy-Item (Join-Path $here 'frame.mos') (Join-Path $dir 'frame.mos')
& (Join-Path $scripts 'New-TestProject.ps1') -Dir $dir -Sources @('frame.mos') -Target F2 -Name X8 | Out-Null
$test = Join-Path $here 'test_x8.py'
$helpers = Resolve-Path (Join-Path $here '..\..')
$wrapper = Join-Path $dir 'run_test.py'
"import runpy, sys; sys.path.insert(0, r'$helpers'); sys.argv = [r'$test', sys.argv[1], r'$dir']; runpy.run_path(r'$test', run_name='__main__')" | Set-Content -Encoding ascii $wrapper
$port = [int]($Plc.Split(':')[1])
& (Join-Path $scripts 'Start-F2Simulator.ps1') -Port $port -Stop | Out-Null
Start-Sleep -Milliseconds 500
$ErrorActionPreference = 'Continue'
& (Join-Path $scripts 'Run-E2E.ps1') -ProjectDir $dir -Test $wrapper -Plc $Plc -StartSimulator
$code = $LASTEXITCODE
Copy-Item (Join-Path $dir 'e2e.log') (Join-Path $here 'result.txt') -Force
exit $code
