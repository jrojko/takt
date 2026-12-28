param([Parameter(Mandatory)][string]$ProjectDir, [string]$Plc = '127.0.0.1:41682', [ValidateSet('cold','warm','hot')][string]$Restart = 'cold')
# Uploads the newest .TTR package of a project into a (simulated) PLC and restarts it.
# Requires that Mosaic IDE is NOT connected to that PLC (it holds the programming channel).
# SAFETY: refuses any address other than localhost (no physical PLC in this research).
if ($Plc -notmatch '^(127\.0\.0\.1|localhost):\d+$') { throw "Refusing non-local PLC address '$Plc'" }
$ttr = Get-ChildItem $ProjectDir -Filter *.TTR | Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $ttr) { throw "No .TTR in $ProjectDir (compile with MosaicL -ttr)" }
$vsc = 'C:\Program Files (x86)\Teco\Mosaic 2026.1\Application\VSC2M.exe'
Push-Location $ProjectDir
try {
  $out = & $vsc $Plc upload-ttr --restart $Restart 2>&1 | Out-String
  $code = $LASTEXITCODE
} finally { Pop-Location }
Write-Host $out
if ($out -match 'Error|refused') { Write-Host "DEPLOY FAILED"; exit 1 }
$sw = & $vsc $Plc getsw 2>&1 | Out-String
if ($sw -notmatch 'PLC mode is RUN') { Write-Host $sw; Write-Host "PLC NOT IN RUN"; exit 2 }
Write-Host "DEPLOYED $($ttr.Name) -> $Plc (RUN)"
exit 0
