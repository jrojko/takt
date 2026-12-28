# Mosaic integration test of a Takt program.
# -Target F2 (default, stage C):
#   takt build -> Mosaic project (MosaicL) -> stand-alone simulator -> upload + RUN -> python behaviour test over EPSNET.
#   Requires: Mosaic 2026.1 (MosaicL, tecomat.exe, VSC2M), Python 3.
#   Only local simulators are used (Deploy-Ttr refuses non-local addresses).
# -Target K (CP-1000) and L (CP-1001). MosaicL cannot compile for them:
#   takt build --target K|L -> GUI project group copied from the template <TAKT_MOSAIC_TEMPLATES>\K_group or L_group -> MosaicAuto drives the Mosaic GUI
#   (open group, "Prelozit vse" = Build all, save "Zpravy 1" = Messages 1, Ctrl+F9 into the built-in simulator "Mosaic PLC") -> python test
#   on UDP 61682 (genpub=1 for the .pub, X/Y maps from the .prg by prg_iomap.py). Requires testing\mosaic-auto
#   (or -MosaicAuto) with pywin32 + psutil. MosaicAuto refuses Ctrl+F9
#   unless the project uses the simulator (connection=3, mosaicplc=1, EPSNET ident "Sim").
param(
  [Parameter(Mandatory)][string]$Project,      # *.taktproj
  [string]$Test = '',                          # python test (argv: endpoint project_dir); empty = compile only
  [string]$Plc = '127.0.0.1:41700',            # K, L: default 127.0.0.1:61682 (Mosaic PLC)
  [string[]]$Libs = @('StdLib_V23_20261021.mlb'),
  [string]$Takt = '',
  [ValidateSet('F2', 'K', 'L')][string]$Target = 'F2',
  [string]$MosaicAuto = '',                    # K, L: path to mosaic_auto.py
  [ValidateSet('nokey', 'console')][string]$StartMode = 'nokey'   # K, L: how MosaicAuto starts Mosaic if it is not running
)
$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$scripts = Resolve-Path (Join-Path $repo '..\testing\simulator')
$Project = (Resolve-Path $Project).Path
$name = [IO.Path]::GetFileNameWithoutExtension($Project)
if (-not $Takt) { $Takt = Join-Path $repo 'src\Takt.Cli\bin\Debug\net10.0\takt.exe' }
if (-not $PSBoundParameters.ContainsKey('Libs')) {
  # *.taktproj allows // comments (TaktProject.Load); ConvertFrom-Json of PowerShell 5.1 does not -> drop comment lines.
  $declared = ((Get-Content -Raw $Project) -replace '(?m)^\s*//.*$', '' | ConvertFrom-Json).libraries
  if ($declared) { $Libs = @($declared) }
}

if ($Target -ne 'F2') {
  # Native tools write progress to stderr; under redirection PowerShell 5.1 with 'Stop' would turn that into an error.
  # Python output is UTF-8 (PYTHONIOENCODING) and decoded as such, so Czech MosaicAuto messages stay readable.
  function Invoke-Native {
    $ErrorActionPreference = 'Continue'
    $exe, $rest = $args
    $enc = [Console]::OutputEncoding
    $env:PYTHONIOENCODING = 'utf-8'
    try { [Console]::OutputEncoding = [Text.Encoding]::UTF8; & $exe @rest 2>&1 | ForEach-Object { Write-Host $_ } }
    finally { [Console]::OutputEncoding = $enc }
  }
  if (-not $PSBoundParameters.ContainsKey('Plc')) { $Plc = '127.0.0.1:61682' }
  if (-not $MosaicAuto) { $MosaicAuto = Join-Path $repo '..\testing\mosaic-auto\mosaic_auto.py' }
  if (-not (Test-Path $MosaicAuto)) { Write-Host "INTEGRATION FAIL: MosaicAuto not found ($MosaicAuto)"; exit 1 }
  $MosaicAuto = (Resolve-Path $MosaicAuto).Path
  $group = "${Target}_$name"
  $groupDir = Join-Path $repo "integration-work\$group"
  $mpr = "$groupDir.mpr"
  $build = Join-Path $repo "integration-work\${Target}_build\$name"
  $kproj = if ($Target -eq 'L') { 'L_APP' } else { 'K_D2_TON' }   # template project that includes only its own app.mos
  $proj = Join-Path $groupDir $kproj

  # 1. takt build
  # Empty the folder instead of deleting it (a process may have it as its working directory).
  if (Test-Path $build) { Get-ChildItem $build -Force | Remove-Item -Recurse -Force }
  Invoke-Native $Takt build $Project --target $Target -o $build
  if ($LASTEXITCODE -ne 0) { Write-Host "INTEGRATION FAIL: takt build"; exit 1 }

  # 2. GUI project group from the template. A group open in Mosaic keeps its files locked
  #    (never delete it under Mosaic) -> MosaicAuto closes it first if it is the open one.
  Invoke-Native python $MosaicAuto --close --group $mpr
  if ($LASTEXITCODE -ne 0) { Write-Host "INTEGRATION FAIL: MosaicAuto could not close $group"; exit 1 }
  if (Test-Path $groupDir) {
    try { Remove-Item -Recurse -Force $groupDir -ErrorAction Stop }
    catch { Write-Host "INTEGRATION FAIL: cannot replace $groupDir ($($_.Exception.Message))"; exit 1 }
  }
  # K: CP-1000, L: CP-1001. Mosaic keeps the CPU type of a project, so the K template cannot be switched to L.
  if (-not $env:TAKT_MOSAIC_TEMPLATES) { throw 'Set TAKT_MOSAIC_TEMPLATES to the folder with the template groups K_group / L_group (see testing\README.md in the repository root).' }
  $templates = $env:TAKT_MOSAIC_TEMPLATES
  Copy-Item -Recurse (Resolve-Path (Join-Path $templates "${Target}_group")) $groupDir
  Copy-Item (Join-Path $templates "${Target}_group.mpr") $mpr -Force
  # Project paths in a group file are relative to the group folder; Mosaic needs the shared settings as <group>.cfg.
  Copy-Item (Join-Path $groupDir "${Target}_group.cfg") (Join-Path $groupDir "$group.cfg") -Force
  # stale maps would point the test at old addresses (.mapx/.mapy: prg_iomap.py would keep them)
  Get-ChildItem $groupDir -Recurse -Include *.map, *.mapx, *.mapy | Remove-Item

  # Generated files into the project; the .mak includes them (order of <name>.files) instead of app.mos,
  # libraries as declared by the project file (copied from the Mosaic LIB folder like New-TestProject.ps1).
  Get-ChildItem $build -File | Where-Object { $_.Extension -ne '.files' } | Copy-Item -Destination $proj -Force
  $sources = @(Get-Content (Join-Path $build "$name.files") | Where-Object { $_ })
  # A task configuration among the ST sources (library project, D-057) replaces the template's .mcf: the GUI compiles the
  # .mcf of the project, and a second CONFIGURATION with the same RESOURCE would be a redeclaration.
  $configs = @($sources | Where-Object { $_ -match '\.st$' -and ((Get-Content (Join-Path $build $_) -Raw) -match '(?m)^\s*CONFIGURATION\b') })
  if ($configs.Count -gt 1) { Write-Host "INTEGRATION FAIL: more than one CONFIGURATION ($($configs -join ', '))"; exit 1 }
  if ($configs.Count -eq 1) {
    Copy-Item (Join-Path $build $configs[0]) (Join-Path $proj "$kproj.mcf") -Force
    $sources = @($sources | Where-Object { $_ -ne $configs[0] })
    Write-Host "task configuration $($configs[0]) -> $kproj.mcf"
  }
  $libSrc = 'C:\Program Files (x86)\Teco\Mosaic 2026.1\LIB'
  New-Item -ItemType Directory -Force (Join-Path $proj 'LocalLib') | Out-Null   # not in the L template
  foreach ($l in $Libs) {
    if (-not (Test-Path (Join-Path $proj "LocalLib\$l"))) { Copy-Item (Join-Path $libSrc $l) (Join-Path $proj 'LocalLib') -Force }
  }
  $makPath = Join-Path $proj "$kproj.mak"
  $cp1250 = [Text.Encoding]::GetEncoding(1250)
  $mak = [IO.File]::ReadAllText($makPath, $cp1250) -replace "`r`n", "`n"
  $libLines = ($Libs | ForEach-Object { "#uselib `"LocalLib\$_`"" }) -join "`n"
  $mak = $mak -replace '(?ms)^#uselib .*?(?=^#endlibs)', "$libLines`n"
  $srcLines = ($sources | ForEach-Object { "#usefile `"$_`"" }) -join "`n"
  if ($mak -notmatch '(?m)^#usefile "app\.mos"\s*$') { Write-Host "INTEGRATION FAIL: template $kproj.mak has no app.mos"; exit 1 }
  $mak = $mak -replace '(?m)^#usefile "app\.mos"\s*$', $srcLines
  [IO.File]::WriteAllText($makPath, ($mak -replace "`n", "`r`n"), $cp1250)
  # The research template has "Generovat soubor PUBLIC" off; with genpub=1 the GUI writes <project>.pub like MosaicL -epub.
  $plcPath = Join-Path $proj "$kproj.PLC"
  $plcSettings = [IO.File]::ReadAllText($plcPath, $cp1250)   # (not $plc: PowerShell names are case-insensitive, $Plc is the endpoint)
  if ($plcSettings -notmatch '(?m)^genpub=[01]\r?$') { Write-Host "INTEGRATION FAIL: template $kproj.PLC has no genpub"; exit 1 }
  $plcSettings = $plcSettings -replace '(?m)^genpub=0(\r?)$', 'genpub=1$1'
  # Only loopback addresses may reach Mosaic: the template carries the addresses of the machine it was made on.
  $plcSettings = $plcSettings -replace '(?m)^(ipaddr2?|slTRdomain)=[^\r\n]*', '$1="127.0.0.1"'
  [IO.File]::WriteAllText($plcPath, $plcSettings, $cp1250)

  # 3. Mosaic GUI: build all, messages, and (with a test) Ctrl+F9 into the simulator
  $autoArgs = @($MosaicAuto, '--group', $mpr, '--project', $kproj, '--start-mode', $StartMode,
                '--messages', (Join-Path $build 'mosaic_messages.txt'), '--json', (Join-Path $build 'mosaic_auto.json'))
  if ($Test) { $autoArgs += '--run' }
  Invoke-Native python @autoArgs
  $code = $LASTEXITCODE
  if ($code -ne 0) {
    if (Test-Path (Join-Path $build 'mosaic_messages.txt')) { Get-Content (Join-Path $build 'mosaic_messages.txt') -Encoding Default | Write-Host }
    $why = @{ 1 = 'Mosaic compile errors'; 3 = 'project is not on the simulator'; 4 = 'simulator not in RUN' }[$code]
    if (-not $why) { $why = 'MosaicAuto failed' }
    Write-Host "INTEGRATION FAIL $name ($Target): $why"
    exit 1
  }
  # The GUI writes no .mapx/.mapy (X/Y images); derive them from the symbol table of the compiled .prg.
  Invoke-Native python -I (Join-Path $PSScriptRoot 'prg_iomap.py') $proj
  if ($LASTEXITCODE -ne 0) { Write-Host "INTEGRATION FAIL $name ($Target): prg_iomap"; exit 1 }
  # D-075: the layout rule of takt against the .map of this compile (a program with constant offsets must not run otherwise)
  $layoutJson = Join-Path $build "$name.layout.json"
  if (Test-Path $layoutJson) {
    $kmap = @(Get-ChildItem (Join-Path $proj 'Sysgen') -Filter *.map)[0].FullName
    Invoke-Native python -I (Join-Path $PSScriptRoot 'layout_verify.py') $layoutJson $kmap
    if ($LASTEXITCODE -ne 0) { Write-Host "INTEGRATION FAIL $name ($Target): layout_verify"; exit 1 }
    # D-092: the same gate in takt (no Python), the export catalog and its addresses, web templates and entities.json v2
    Invoke-Native $Takt mosaic-verify $Project -o $build --map $kmap
    if ($LASTEXITCODE -ne 0) { Write-Host "INTEGRATION FAIL $name ($Target): mosaic-verify"; exit 1 }
    # the tests read the catalog with addresses, entities.json v2 and www/ next to the project (as on F2)
    foreach ($out in @("$name.export.json", 'entities.json', 'www')) {
      if (Test-Path (Join-Path $build $out)) { Copy-Item -Recurse -Force (Join-Path $build $out) $proj }
    }
  }
  if (-not $Test) { Write-Host "INTEGRATION PASS $name ($Target, compile only)"; exit 0 }

  # 4. behaviour test against the Mosaic PLC simulator (-I: isolated interpreter, helper dir added explicitly)
  $Test = (Resolve-Path $Test).Path
  $ErrorActionPreference = 'Continue'
  # Isolated Python ignores PYTHONIOENCODING. Keep both test streams UTF-8 for Invoke-Native.
  $testOutputEncoding = "sys.stdout.reconfigure(encoding='utf-8'); sys.stderr.reconfigure(encoding='utf-8')"
  Invoke-Native python -I -c "import runpy, sys; $testOutputEncoding; sys.path.insert(0, r'$PSScriptRoot'); sys.path.insert(0, r'$(Split-Path $Test)'); sys.argv = [r'$Test', r'$Plc', r'$proj']; runpy.run_path(r'$Test', run_name='__main__')"
  $code = $LASTEXITCODE
  Write-Host ("INTEGRATION " + ($(if ($code -eq 0) { 'PASS' } else { 'FAIL' })) + " $name ($Target)")
  exit $code
}

$work = Join-Path $repo "integration-work\$name"
if (Test-Path $work) { Remove-Item -Recurse -Force $work }
New-Item -ItemType Directory -Force $work | Out-Null

# 1. takt build
& $Takt build $Project -o $work
if ($LASTEXITCODE -ne 0) { Write-Host "INTEGRATION FAIL: takt build"; exit 1 }

# 2. Mosaic project around the generated files, in the order takt build wrote into <name>.files
#    (ST adapters of [IecExport] types, ST sources of the project, generated xPRO).
$sources = @(Get-Content (Join-Path $work "$name.files") | Where-Object { $_ })
# Libraries of the project file ($Libs, resolved above) go into the Mosaic project too, e.g. for ST sources.
& (Join-Path $scripts 'New-TestProject.ps1') -Dir $work -Sources $sources -Target F2 -Name $name -Libs $Libs | Out-Null

if (-not $Test) {
  $null = & (Join-Path $scripts 'Invoke-MosaicL.ps1') -ProjectDir $work -Opts @('-sl') 6>&1
  $code = $LASTEXITCODE
  $layoutJson = Join-Path $work "$name.layout.json"
  if ($code -eq 0 -and (Test-Path $layoutJson)) {
    $fmap = @(Get-ChildItem (Join-Path $work 'Sysgen') -Filter *.map)[0].FullName
    & python -I (Join-Path $PSScriptRoot 'layout_verify.py') $layoutJson $fmap
    if ($LASTEXITCODE -ne 0) { $code = 1 }
    & $Takt mosaic-verify $Project -o $work --map $fmap
    if ($LASTEXITCODE -ne 0) { $code = 1 }
  }
  Write-Host ("INTEGRATION " + ($(if ($code -eq 0) { 'PASS' } else { 'FAIL' })) + " $name (compile only)")
  exit $code
}
$Test = (Resolve-Path $Test).Path

# A simulator still running an older program makes VSC2M ask 'User program update interrupts PLC current
# program execution' (GUI dialog). Always start from a fresh simulator without a program instead.
$port = [int]($Plc.Split(':')[1])
& (Join-Path $scripts 'Start-F2Simulator.ps1') -Port $port -Stop | Out-Null
Start-Sleep -Milliseconds 500
# 3. compile, simulator, upload, test
$wrapper = Join-Path $work 'run_test.py'
# D-075: before the test, the layout rule of takt is compared with the .map of this compile (exit 1 = do not run the program);
# D-092: then takt mosaic-verify (the same gate without Python, export catalog with addresses, web templates, entities.json v2)
$verify = "import glob, os; sys.path.insert(0, r'$PSScriptRoot'); import layout_verify; j = os.path.join(r'$work', '$name.layout.json'); m = glob.glob(os.path.join(r'$work', 'Sysgen', '*.map')); rc = layout_verify.main([j, m[0]]) if os.path.exists(j) and m else 0; sys.exit(rc) if rc else None; import subprocess; rc = subprocess.run([r'$Takt', 'mosaic-verify', r'$Project', '-o', r'$work', '--map', m[0]]).returncode if m else 0; sys.exit(rc) if rc else None"
"import runpy, sys; sys.path.insert(0, r'$(Split-Path $Test)'); $verify; sys.argv = [r'$Test', sys.argv[1], r'$work']; runpy.run_path(r'$Test', run_name='__main__')" | Set-Content -Encoding ascii $wrapper
$ErrorActionPreference = 'Continue'   # python writes to stderr on failure; Run-E2E reports the exit code
# -epub/-pub: Mosaic writes the PUBLIC exports (.pub, SendRoot\TecoApi.pub) that HA metadata refers to (stage F).
& (Join-Path $scripts 'Run-E2E.ps1') -ProjectDir $work -Test $wrapper -Plc $Plc -StartSimulator -CompileOpts '-sl', '-ttr', '-epub', '-pub'
$code = $LASTEXITCODE
Write-Host ("INTEGRATION " + ($(if ($code -eq 0) { 'PASS' } else { 'FAIL' })) + " $name")
exit $code
