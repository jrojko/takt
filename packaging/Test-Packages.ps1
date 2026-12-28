# Checks the packages in out\packages: contents, licences, private paths and an installation into a temporary folder.
# Does not touch an installed Mosaic, VS Code profile, TaktAutomation settings, a PLC or Home Assistant.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File packaging\Test-Packages.ps1 [-AllowMissing]
#
# -AllowMissing: test only the packages that were built. Otherwise a missing package is an error.
# A line starting with SKIP is a check that did not run, not a success.
[CmdletBinding()]
param([switch]$AllowMissing)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$packages = Join-Path $root 'out\packages'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$script:failures = @()
function Check([string]$Text, [bool]$Ok, [string]$Detail = '') {
  if ($Ok) { Write-Host "OK    $Text" } else { Write-Host "FAIL  $Text $Detail" -ForegroundColor Red; $script:failures += $Text }
}
function Skip([string]$Text) { Write-Host "SKIP  $Text" -ForegroundColor Yellow }

function Invoke-Tool([string]$Exe, [string[]]$Arguments) {
  $ErrorActionPreference = 'Continue'
  $text = (& $Exe @Arguments 2>&1 | ForEach-Object { "$_" }) -join "`n"
  [pscustomobject]@{ Code = $LASTEXITCODE; Text = $text }
}

# Text that must not be in a released file: folders of this computer and the name of its user, in UTF-8 and UTF-16.
$private = @($root, ($root -replace '\\', '/'), $env:USERPROFILE, ($env:USERPROFILE -replace '\\', '/'), "Users\$env:USERNAME", "Users/$env:USERNAME") |
  Select-Object -Unique
$forbidden = '\.(mlb|prg|pdb|ilk|obj|lib|log|bak|tmp|env|pfx|snk|key)$|(^|/)(Mosaic|MosaicL|Tecomat)\.exe$|(^|/)settings\.local\.json$|(^|/)\.git'

function Expand-Checked([string]$Name, [string]$File, [string[]]$Required) {
  $folder = (New-Item -ItemType Directory -Path (Join-Path $work $Name)).FullName
  $zip = [IO.Compression.ZipFile]::OpenRead($File)
  try { $names = @($zip.Entries | ForEach-Object { $_.FullName }) } finally { $zip.Dispose() }
  $slashes = @($names | ForEach-Object { $_ -replace '\\', '/' })
  Check "${Name}: no unsafe path" (!($slashes | Where-Object { $_ -match '^/|^[A-Za-z]:|(^|/)\.\.(/|$)' }))
  $bad = @($slashes | Where-Object { $_ -match $forbidden })
  Check "${Name}: no forbidden file" ($bad.Count -eq 0) ($bad -join ', ')
  foreach ($path in $Required) { Check "${Name}: contains $path" (@($slashes | Where-Object { $_ -like $path }).Count -gt 0) }
  [IO.Compression.ZipFile]::ExtractToDirectory($File, $folder)
  $leaks = @()
  foreach ($item in Get-ChildItem -LiteralPath $folder -Recurse -File -Force) {
    $bytes = [IO.File]::ReadAllBytes($item.FullName)
    $texts = @([Text.Encoding]::GetEncoding(28591).GetString($bytes))
    if ($item.Extension -in '.exe', '.dll') { $texts += ($texts[0] -replace "`0", '') }
    foreach ($text in $texts) {
      foreach ($needle in $private) { if ($text.IndexOf($needle, [StringComparison]::OrdinalIgnoreCase) -ge 0) { $leaks += "$($item.Name): $needle" } }
    }
  }
  Check "${Name}: no path of this computer" ($leaks.Count -eq 0) (($leaks | Select-Object -Unique) -join '; ')
  # The licence of Takt must be the same as in the repository. vsce renames LICENSE to LICENSE.txt.
  foreach ($file in 'LICENSE', 'LICENSE-EXCEPTION.md', 'NOTICE') {
    $expected = (Get-FileHash -LiteralPath (Join-Path $root $file)).Hash
    $copies = @(Get-ChildItem -LiteralPath $folder -File) + @(Get-ChildItem -LiteralPath $folder -Directory | Get-ChildItem -File) |
      Where-Object { $_.Name -eq $file -or $_.Name -eq "$file.txt" }
    Check "${Name}: $file of Takt" (@($copies | Where-Object { (Get-FileHash -LiteralPath $_.FullName).Hash -eq $expected }).Count -eq 1)
  }
  $folder
}

function Find-Package([string]$Pattern) {
  $found = @(Get-ChildItem -LiteralPath $packages -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -like $Pattern })
  if ($found.Count -eq 1) { return $found[0].FullName }
  if ($found.Count -eq 0 -and $AllowMissing) { Skip "$Pattern was not built"; return $null }
  Check "exactly one $Pattern" $false "found $($found.Count)"
}

function Test-Compiler([string]$File) {
  $folder = Expand-Checked 'takt' $File @('*/bin/takt.exe', '*/README.md', '*/README.cs.md', '*/CHANGELOG.md', '*/THIRD-PARTY-NOTICES.md', '*/BUILDINFO.txt',
    '*/licenses/dotnet-library-LICENSE.txt', '*/licenses/dotnet-runtime-LICENSE.txt', '*/licenses/dotnet-runtime-THIRD-PARTY-NOTICES.txt',
    '*/licenses/ANTLR-LICENSE.txt', '*/prirucka/README.md', '*/handbook/README.md', '*/examples/01-toggle/Toggle.taktproj')
  $base = (Get-ChildItem -LiteralPath $folder -Directory | Select-Object -First 1).FullName
  $takt = Join-Path $base 'bin\takt.exe'
  # No installed .NET may be needed.
  $oldRoot = $env:DOTNET_ROOT; $oldPath = $env:PATH
  try {
    $env:DOTNET_ROOT = $folder; $env:PATH = "$env:SystemRoot\System32"
    $version = Invoke-Tool $takt @('--version')
    Check "takt --version: $(($version.Text -split "`n")[0])" ($version.Code -eq 0)
    $project = Join-Path $base 'examples\01-toggle\Toggle.taktproj'
    Check 'takt check of an example' ((Invoke-Tool $takt @('check', $project)).Code -eq 0)
    Check 'takt build of an example' ((Invoke-Tool $takt @('build', $project)).Code -eq 0 -and (Test-Path (Join-Path $base 'examples\01-toggle\out\Toggle.mos')))
    $wrong = Join-Path $folder 'wrong.takt'
    [IO.File]::WriteAllText($wrong, 'program { void Takt() { missing = 1; } }')
    Check 'takt check rejects a wrong program' ((Invoke-Tool $takt @('check', $wrong)).Code -ne 0)
  } finally { $env:DOTNET_ROOT = $oldRoot; $env:PATH = $oldPath }
}

function Test-Mosaic([string]$File) {
  $folder = Expand-Checked 'mosaic' $File @('TaktAutomation.exe', 'TaktBridge.dll', 'README.md', 'THIRD-PARTY-NOTICES.md',
    'licenses/MIT.txt', 'licenses/Apache-2.0.txt', 'licenses/Newtonsoft.Json/*')
  $exe = Join-Path $folder 'TaktAutomation.exe'
  $version = Invoke-Tool $exe @('--version')
  Check "TaktAutomation --version: $(($version.Text -split "`n")[0])" ($version.Code -eq 0)
  # A stand-in for the Mosaic folder; the installer only reads the hash of Mosaic.exe. Nothing is started.
  $fake = (New-Item -ItemType Directory -Path (Join-Path $work 'mosaic-target')).FullName
  [IO.File]::WriteAllText((Join-Path $fake 'Mosaic.exe'), 'not a program')
  $refused = Invoke-Tool $exe @('bridge', 'install', '--mosaic', $fake)
  Check 'bridge install refuses an unknown Mosaic' ($refused.Code -ne 0 -and !(Test-Path (Join-Path $fake 'TaktBridge.dll')))
  $installed = Invoke-Tool $exe @('bridge', 'install', '--mosaic', $fake, '--accept-unknown-mosaic')
  $dll = Join-Path $fake 'TaktBridge.dll'
  Check 'bridge install into a test folder' ($installed.Code -eq 0 -and (Test-Path $dll)) $installed.Text
  if (Test-Path $dll) { Check 'installed DLL is the packaged one' ((Get-FileHash $dll).Hash -eq (Get-FileHash (Join-Path $folder 'TaktBridge.dll')).Hash) }
  $config = Join-Path $fake 'TaktBridge.json'
  if (Test-Path $config) { Check 'Bridge points to the unpacked EXE' ((Get-Content $config -Raw | ConvertFrom-Json).hostPath -eq $exe) }
  $again = Invoke-Tool $exe @('bridge', 'install', '--mosaic', $fake, '--accept-unknown-mosaic')
  Check 'bridge install again (update)' ($again.Code -eq 0) $again.Text
  $removed = Invoke-Tool $exe @('bridge', 'uninstall', '--mosaic', $fake)
  $rest = @(Get-ChildItem $fake -Name)
  Check 'bridge uninstall leaves only Mosaic' ($removed.Code -eq 0 -and $rest.Count -eq 1) "$($removed.Text) $($rest -join ', ')"
}

function Test-VsCode([string]$File) {
  Expand-Checked 'vscode' $File @('extension/package.json', 'extension/package.nls.cs.json', 'extension/l10n/bundle.l10n.cs.json', 'extension/readme.md',
    'extension/changelog.md', 'extension/THIRD-PARTY-NOTICES.md', 'extension/dist/extension.js', 'extension/dist/webview.js', 'extension/dist/elk.bundled.js', 'extension/dist/elk-LICENSE.md') | Out-Null
  $code = (Get-Command code.cmd -ErrorAction SilentlyContinue).Source
  if (!$code) { Skip 'installation into VS Code: code.cmd not found'; return }
  $common = @('--user-data-dir', (Join-Path $work 'vscode-data'), '--extensions-dir', (Join-Path $work 'vscode-ext'))
  $result = Invoke-Tool $code ($common + @('--install-extension', $File, '--force'))
  Check "VS Code installs $(Split-Path -Leaf $File)" ($result.Code -eq 0) $result.Text
  $listed = (Invoke-Tool $code ($common + @('--list-extensions', '--show-versions'))).Text
  $id = 'takt-lang.' + ((Split-Path -Leaf $File) -replace '\.vsix$' -replace '-(\d[\d.]*)$', '@$1')
  Check "VS Code lists $id" ($listed -match "(?m)^$([regex]::Escape($id))\s*$") $listed
}

function Test-Designer([string]$File) {
  $folder = Expand-Checked 'designer' $File @('designer/server.mjs', 'designer/start-designer.bat', 'designer/stop-designer.bat', 'designer/src/texts-cs.js', 'runtime/start.js', 'runtime/texts-cs.js', 'README.md',
    'THIRD-PARTY-NOTICES.md', 'licenses/esbuild-MIT.md', 'licenses/Go-BSD-3-Clause.txt', 'node_modules/@esbuild/win32-x64/esbuild.exe')
  $node = (Get-Command node.exe -ErrorAction SilentlyContinue).Source
  if (!$node) { Skip 'Web Designer: Node.js not found'; return }
  $project = Join-Path $work 'web project'
  Copy-Item (Join-Path $folder 'designer\fixtures\DumDesigner') $project -Recurse
  $shared = Join-Path $folder 'designer\fixtures\shared-widgets'
  $old = $env:LOCALAPPDATA
  $env:LOCALAPPDATA = (New-Item -ItemType Directory -Path (Join-Path $work 'localappdata')).FullName   # settings of the Designer
  $log = Join-Path $work 'designer.log'
  $process = Start-Process $node -ArgumentList @("`"$folder\designer\server.mjs`"", '--port', '0', '--no-window', '--shared-library', "`"$shared`"",
    '--project', "`"$project\DumDesigner.taktproj`"") -WindowStyle Hidden -PassThru -RedirectStandardOutput $log -RedirectStandardError "$log.err"
  try {
    $address = $null
    for ($i = 0; $i -lt 100 -and !$address -and !$process.HasExited; $i++) {
      Start-Sleep -Milliseconds 100
      if ((Get-Content $log -Raw -ErrorAction SilentlyContinue) -match 'http://127\.0\.0\.1:\d+/') { $address = $Matches[0] }
    }
    Check 'Web Designer starts' ([bool]$address) (Get-Content "$log.err" -Raw)
    if ($address) {
      foreach ($path in 'designer/', 'runtime/', 'api/state', 'api/web') {
        $status = try { (Invoke-WebRequest -UseBasicParsing ($address + $path) -TimeoutSec 10).StatusCode } catch { "$_" }
        Check "Web Designer serves /$path" ($status -eq 200) $status
      }
    }
  } finally {
    if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
    $env:LOCALAPPDATA = $old
  }
  $out = Join-Path $work 'packed web'
  $packed = Invoke-Tool $node @((Join-Path $folder 'runtime\pack-foxtrot-l.mjs'), '--index', (Join-Path $project 'web'), $out, $shared)
  Check 'the web is packed for the PLC' ($packed.Code -eq 0 -and (Test-Path (Join-Path $out 'TKLIVE.GZ')) -and (Test-Path (Join-Path $out 'INDEX.HTM'))) $packed.Text
}

function Test-HomeAssistant([string]$File) {
  $folder = Expand-Checked 'homeassistant' $File @('custom_components/takt/manifest.json', 'custom_components/takt/translations/cs.json',
    'README.md', 'THIRD-PARTY-NOTICES.md')
  $python = Join-Path $root 'TaktHA\.venv\Scripts\python.exe'
  if (!(Test-Path -LiteralPath $python)) { Skip 'Home Assistant: create TaktHA\.venv (docs\developers\development.md)'; return }
  $script = Join-Path $work 'load.py'
  # Loads the integration the way Home Assistant does, from an empty configuration folder. No PLC, no network.
  [IO.File]::WriteAllText($script, @'
import asyncio, importlib, pathlib, sys
from homeassistant import loader
from homeassistant.core import HomeAssistant
async def main(config):
    hass = HomeAssistant(config)
    loader.async_setup(hass)
    integration = await loader.async_get_integration(hass, "takt")
    assert pathlib.Path(integration.file_path).is_relative_to(config), integration.file_path
    await integration.async_get_component()
    for file in pathlib.Path(integration.file_path).glob("*.py"):
        importlib.import_module("custom_components.takt" + ("" if file.stem == "__init__" else "." + file.stem))
    print(integration.domain, integration.version)
    await hass.async_stop(force=True)
asyncio.run(main(sys.argv[1]))
'@)
  $loaded = Invoke-Tool $python @('-B', $script, $folder)
  Check "Home Assistant loads the integration: $(($loaded.Text -split "`n")[-1])" ($loaded.Code -eq 0) $loaded.Text
}

function Test-Handbook([string]$File) {
  $folder = Expand-Checked 'handbook' $File @('Takt-prirucka.pdf', 'Takt-handbook.pdf', 'licenses/inter-OFL.txt', 'licenses/jetbrains-mono-OFL.txt')
  foreach ($pdf in Get-ChildItem $folder -Filter *.pdf) {
    $head = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($pdf.FullName), 0, 5)
    Check "$($pdf.Name) is a PDF" ($head -eq '%PDF-' -and $pdf.Length -gt 1MB)
  }
}

$tempRoot = (Get-Item -LiteralPath ([IO.Path]::GetTempPath())).FullName
$work = (New-Item -ItemType Directory -Path (Join-Path $tempRoot ('takt-package-test-' + [guid]::NewGuid().ToString('N')))).FullName
try {
  $file = Find-Package 'takt-[0-9]*-win-x64.zip'; if ($file) { Test-Compiler $file }
  $file = Find-Package 'takt-automation-*-win-x64.zip'; if ($file) { Test-Mosaic $file }
  $file = Find-Package 'takt-workbench-*.vsix'; if ($file) { Test-VsCode $file }
  $file = Find-Package 'takt-web-designer-*-win-x64.zip'; if ($file) { Test-Designer $file }
  $file = Find-Package 'takt-homeassistant-*.zip'; if ($file) { Test-HomeAssistant $file }
  $file = Find-Package 'takt-handbook-pdf.zip'; if ($file) { Test-Handbook $file }
  $sums = Join-Path $packages 'SHA256SUMS.txt'
  Check 'SHA256SUMS.txt exists' (Test-Path $sums)
  if (Test-Path $sums) {
    foreach ($line in Get-Content $sums | Where-Object { $_ }) {
      $hash, $name = $line -split '  ', 2
      $path = Join-Path $packages $name
      Check "checksum of $name" ((Test-Path $path) -and (Get-FileHash $path).Hash -eq $hash)
    }
  }
} finally {
  # Created above under a random name.
  for ($i = 0; $i -lt 5 -and (Test-Path -LiteralPath $work); $i++) {
    try { Remove-Item -LiteralPath $work -Recurse -Force } catch { if ($i -eq 4) { Write-Warning "Left behind: $work ($_)" } else { Start-Sleep 1 } }
  }
}
Write-Host ''
if ($script:failures.Count) { Write-Host "$($script:failures.Count) check(s) failed." -ForegroundColor Red; exit 1 }
Write-Host 'All package checks that ran have passed. Lines with SKIP did not run.'
