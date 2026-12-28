param(
  [int]$Port = 41700,
  [string]$DataDir = (Join-Path $env:TEMP 'takt-f2-sim'),
  [string]$Tfi = '2000_CP-2000.tfi',      # CPU description from Mosaic\TecoSoft (CP-2000 = Foxtrot 2, series I)
  [ValidateSet('I','J','P','R')][string]$Series = 'I',
  [switch]$Stop
)
# Starts (or stops) a standalone Foxtrot 2 softPLC simulator (tecomat.exe) without Mosaic IDE.
# Command line format observed from Mosaic (2026.1):
#   Tecomat.exe /D-<dir> /E-P<port>:A<addr>:C<series>:I<tfi>:D<dir with \->| and :->?>:1Mosaic$<hex handle>|
# Handle 0 = no Mosaic attached (verified: simulator runs, EPSNET on UDP <port>, starts in HALT with empty program).
$exe = 'C:\Program Files (x86)\Teco\Mosaic 2026.1\Application\Tecomat.exe'
$existing = Get-NetUDPEndpoint -LocalPort $Port -ErrorAction SilentlyContinue
if ($Stop) {
  if ($existing) { Stop-Process -Id $existing.OwningProcess -Force; Write-Host "stopped simulator on $Port" }
  exit 0
}
if ($existing) { Write-Host "simulator already listening on UDP $Port (pid $($existing.OwningProcess))"; exit 0 }
New-Item -ItemType Directory -Force $DataDir | Out-Null
$enc = $DataDir.Replace('\', '|').Replace(':', '?')
$arg = @("/D-$DataDir", "/E-P$($Port):A0:C$($Series):I$($Tfi):D$($enc):1Mosaic`$0|")
$p = Start-Process $exe -ArgumentList $arg -WorkingDirectory (Split-Path $exe) -PassThru
for ($i = 0; $i -lt 30; $i++) {
  Start-Sleep -Milliseconds 500
  if (Get-NetUDPEndpoint -LocalPort $Port -ErrorAction SilentlyContinue) { Write-Host "simulator pid $($p.Id) listening on UDP $Port"; exit 0 }
  if ($p.HasExited) { break }
}
Write-Host "simulator failed to start (exited=$($p.HasExited))"; exit 1
