# Prepares Mosaic GUI projects for the CP-1000 (series K) check of generated Takt code.
# MosaicL cannot compile for K, so compilation and RUN happen in the Mosaic GUI (built-in simulator "Mosaic PLC").
# Copies the GUI project group <TAKT_MOSAIC_TEMPLATES>\K_group (projects K_D2_TON, K_E1_CAI, K_C1_MIX) to integration-work\K_takt and replaces
# only the sources:
#   -Set C (default):  K_D2_TON <- Toggle,  K_E1_CAI <- Features, K_C1_MIX <- X5 (ST adapter + xPRO)
#   -Set D (stage D):  K_D2_TON <- Groups,  K_E1_CAI <- Types,    K_C1_MIX <- Features
#   -Set E (stage E):  K_C1_MIX <- Export ([IecExport] adapter + ST user code + Takt program)
#   -Set F (stage F):  K_C1_MIX <- Public (PUBLIC mirror in ST + Takt program, entities.json next to the project)
#   -Set G (D-035):    K_D2_TON <- ShortCircuit
#   -Set H (D-036):    K_D2_TON <- LocalArrays, K_E1_CAI <- X8 (hand-written xPRO: frame contents, block move)
#   -Set I (D-042):    K_D2_TON <- Export, K_E1_CAI <- Types, K_C1_MIX <- X9 (this from base X: LEAX byte %X0)
param([string]$Takt = '', [ValidateSet('C', 'D', 'E', 'F', 'G', 'H', 'I')][string]$Set = 'C')
$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')
if (-not $env:TAKT_MOSAIC_TEMPLATES) { throw 'Set TAKT_MOSAIC_TEMPLATES to the folder with the template groups K_group / L_group (see testing\README.md in the repository root).' }
$src = Resolve-Path (Join-Path $env:TAKT_MOSAIC_TEMPLATES 'K_group')
# Each set has its own group folder: a group open in the Mosaic GUI keeps its files locked.
$group = @{ C = 'K_takt'; D = 'K_takt_d'; E = 'K_takt_e'; F = 'K_takt_f'; G = 'K_takt_g'; H = 'K_takt_h'; I = 'K_takt_i' }[$Set]
$dst = Join-Path $repo "integration-work\$group"
if (-not $Takt) { $Takt = Join-Path $repo 'src\Takt.Cli\bin\Debug\net10.0\takt.exe' }
if (Test-Path $dst) {
  try { Remove-Item -Recurse -Force $dst -ErrorAction Stop }
  catch { throw "Cannot replace $dst - close the project group $group in Mosaic first. ($($_.Exception.Message))" }
}
Copy-Item -Recurse $src $dst
Copy-Item (Join-Path $env:TAKT_MOSAIC_TEMPLATES 'K_group.mpr') (Join-Path $repo "integration-work\$group.mpr")
# Project paths in a group file are relative to the folder named after the group, so they stay unchanged.
# Mosaic also requires the group's shared settings as <group>\<group>.cfg (same content as the source group's file).
Copy-Item (Join-Path $dst 'K_group.cfg') (Join-Path $dst "$group.cfg") -Force

function Write-Crlf($path, $text) {
  $t = (($text -replace "`r`n", "`n").TrimEnd("`n") + "`n") -replace "`n", "`r`n"
  [IO.File]::WriteAllText($path, $t, [Text.Encoding]::GetEncoding(1250))
}
$tmp = Join-Path $repo 'integration-work\K_build'
New-Item -ItemType Directory -Force $tmp | Out-Null
$pairs = switch ($Set) {
  'C' { @(@('Toggle', 'K_D2_TON'), @('Features', 'K_E1_CAI')) }
  'D' { @(@('Groups', 'K_D2_TON'), @('Types', 'K_E1_CAI'), @('Features', 'K_C1_MIX')) }
  'G' { @(@('ShortCircuit', 'K_D2_TON')) }
  'H' { @(@('LocalArrays', 'K_D2_TON')) }
  'I' { @(@('Types', 'K_E1_CAI')) }
  default { @() }
}
# A single pair comes out of switch unrolled into two strings.
if ($pairs.Count -gt 0 -and $pairs[0] -isnot [array]) { $pairs = @(,$pairs) }
foreach ($pair in $pairs) {
  & $Takt build (Join-Path $repo "tests\verify\$($pair[0]).taktproj") --target K -o $tmp
  if ($LASTEXITCODE -ne 0) { throw "takt build $($pair[0]) failed" }
  # Write into the xPRO file the GUI project actually includes (K_D2_TON/K_C1_MIX: app.mos, K_E1_CAI: oo.mos).
  $mak = Get-Content (Join-Path $dst "$($pair[1])\$($pair[1]).mak")
  $mos = $mak | Where-Object { $_ -match '^#usefile\s+"([^"\\]+\.mos)"\s*$' } | ForEach-Object { $Matches[1] } | Select-Object -First 1
  if (-not $mos) { throw "no user .mos in $($pair[1]).mak" }
  Copy-Item (Join-Path $tmp "$($pair[0]).mos") (Join-Path $dst "$($pair[1])\$mos") -Force
}
if ($Set -eq 'E') {
  # Export: declarations, ST adapter + ST user code (lib.ST), generated xPRO (app.mos). The template project includes only
  # lib.ST and app.mos, so the declarations file is added to its .mak in front of lib.ST.
  $out = Join-Path $tmp 'Export'
  & $Takt build (Join-Path $repo 'tests\verify\Export.taktproj') --target K -o $out
  if ($LASTEXITCODE -ne 0) { throw 'takt build Export failed' }
  $proj = Join-Path $dst 'K_C1_MIX'
  Copy-Item (Join-Path $out 'Export.decl.mos') (Join-Path $proj 'decl.mos') -Force
  Write-Crlf (Join-Path $proj 'lib.ST') ((Get-Content -Raw (Join-Path $out 'Export.iec.st')) + "`n" + (Get-Content -Raw (Join-Path $out 'Export_user.st')))
  Copy-Item (Join-Path $out 'Export.mos') (Join-Path $proj 'app.mos') -Force
  $makPath = Join-Path $proj 'K_C1_MIX.mak'
  $mak = (Get-Content -Raw $makPath) -replace '#usefile "lib.ST"', "#usefile `"decl.mos`"`r`n#usefile `"lib.ST`""
  Write-Crlf $makPath $mak
} elseif ($Set -eq 'I') {
  # Export into K_D2_TON (which includes only app.mos): declarations and ST go in front of app.mos.
  $out = Join-Path $tmp 'Export'
  & $Takt build (Join-Path $repo 'tests\verify\Export.taktproj') --target K -o $out
  if ($LASTEXITCODE -ne 0) { throw 'takt build Export failed' }
  $proj = Join-Path $dst 'K_D2_TON'
  Copy-Item (Join-Path $out 'Export.decl.mos') (Join-Path $proj 'decl.mos') -Force
  Write-Crlf (Join-Path $proj 'lib.ST') ((Get-Content -Raw (Join-Path $out 'Export.iec.st')) + "`n" + (Get-Content -Raw (Join-Path $out 'Export_user.st')))
  Copy-Item (Join-Path $out 'Export.mos') (Join-Path $proj 'app.mos') -Force
  $makPath = Join-Path $proj 'K_D2_TON.mak'
  $mak = (Get-Content -Raw $makPath) -replace '#usefile "app.mos"', "#usefile `"decl.mos`"`r`n#usefile `"lib.ST`"`r`n#usefile `"app.mos`""
  Write-Crlf $makPath $mak
  # X9 is a hand-written probe: ST block (lib.ST) + xPRO (app.mos) in K_C1_MIX.
  $x9 = Join-Path $repo 'tests\Integration\probes\X9-link-call-storage'
  Write-Crlf (Join-Path $dst 'K_C1_MIX\lib.ST') (Get-Content -Raw (Join-Path $x9 'bridge.st'))
  Write-Crlf (Join-Path $dst 'K_C1_MIX\app.mos') (Get-Content -Raw (Join-Path $x9 'abi.mos'))
} elseif ($Set -eq 'H') {
  # X8 is hand-written xPRO: it replaces the .mos that K_E1_CAI includes (oo.mos).
  Copy-Item (Join-Path $repo 'tests\Integration\probes\X8-frame-contents\frame.mos') (Join-Path $dst 'K_E1_CAI\oo.mos') -Force
} elseif ($Set -eq 'F') {
  # Public: the PUBLIC mirror (ST) takes the place of lib.ST, which the template project includes before app.mos.
  $out = Join-Path $tmp 'Public'
  & $Takt build (Join-Path $repo 'tests\verify\Public.taktproj') --target K -o $out
  if ($LASTEXITCODE -ne 0) { throw 'takt build Public failed' }
  $proj = Join-Path $dst 'K_C1_MIX'
  Write-Crlf (Join-Path $proj 'lib.ST') (Get-Content -Raw (Join-Path $out 'Public.public.st'))
  Copy-Item (Join-Path $out 'Public.mos') (Join-Path $proj 'app.mos') -Force
  Copy-Item (Join-Path $out 'entities.json') (Join-Path $proj 'entities.json') -Force
} elseif ($Set -eq 'C') {
  $x5 = Join-Path $repo 'tests\Integration\probes\X5-st-calls-xpro'
  Write-Crlf (Join-Path $dst 'K_C1_MIX\lib.ST') ((Get-Content -Raw (Join-Path $x5 'adapter.st')) + "`n" + (Get-Content -Raw (Join-Path $x5 'user.st')))
  Write-Crlf (Join-Path $dst 'K_C1_MIX\app.mos') (Get-Content -Raw (Join-Path $x5 'takt.mos'))
} else {
  # K_C1_MIX also includes lib.ST: keep it, but without the ST code of the template (Features is pure xPRO).
  Write-Crlf (Join-Path $dst 'K_C1_MIX\lib.ST') '(* no ST code in this test *)'
}
# Stale maps of the template would point the tests at old addresses; the GUI build recreates them.
Get-ChildItem $dst -Recurse -Filter *.map | Remove-Item
Write-Host "Prepared $dst, set $Set (open integration-work\$group.mpr in Mosaic)"
