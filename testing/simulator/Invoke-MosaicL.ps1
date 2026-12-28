param([Parameter(Mandatory)][string]$ProjectDir, [string[]]$Opts=@('-v','-sl'), [string]$Mosaic="C:\Program Files (x86)\Teco\Mosaic 2026.1\Application\MosaicL.exe", [int]$TimeoutSec=300)
# Compiles a Mosaic project with the command line compiler. Writes mosaicl.out.txt into the project dir. Returns MosaicL exit code.
$ProjectDir = (Resolve-Path $ProjectDir).Path
$mak = Get-ChildItem $ProjectDir -Filter *.mak | Select-Object -First 1
if (-not $mak) { throw "No .mak in $ProjectDir" }
$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $Mosaic
$psi.Arguments = (($Opts + $mak.Name) | ForEach-Object { if ($_ -match '\s') { "`"$_`"" } else { $_ } }) -join ' '
$psi.WorkingDirectory = $ProjectDir
$psi.UseShellExecute = $false
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
$p = [System.Diagnostics.Process]::Start($psi)
$outTask = $p.StandardOutput.ReadToEndAsync(); $errTask = $p.StandardError.ReadToEndAsync()
if (-not $p.WaitForExit($TimeoutSec*1000)) { $p.Kill(); Write-Host "TIMEOUT"; exit 124 }
$p.WaitForExit()
$out = $outTask.Result + $errTask.Result
$log = Join-Path $ProjectDir 'mosaicl.out.txt'
"> MosaicL $($psi.Arguments)`r`n$out`r`nEXITCODE=$($p.ExitCode)" | Set-Content -Encoding utf8 $log
Write-Host $out
Write-Host "EXITCODE=$($p.ExitCode)"
exit $p.ExitCode
