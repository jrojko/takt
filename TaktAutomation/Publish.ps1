[CmdletBinding()]
param([switch]$IncludeBridge)

$publishArgs = @()
if ($IncludeBridge) { $publishArgs += '-IncludeBridge' }
& (Join-Path $PSScriptRoot 'publish.bat') @publishArgs
exit $LASTEXITCODE
