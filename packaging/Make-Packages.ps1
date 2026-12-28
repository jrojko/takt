# Builds the user packages into out\packages. Nothing is installed, uploaded or published, and
# TaktAutomation\out\publish (used by an installed Bridge) is not touched.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File packaging\Make-Packages.ps1                      # everything
#   powershell -NoProfile -ExecutionPolicy Bypass -File packaging\Make-Packages.ps1 -Only vscode,designer
#
# Packages: compiler, mosaic, vscode, designer, homeassistant, handbook. Contents, versions and requirements of each one:
# docs\developers\distribution.md. Check the result with packaging\Test-Packages.ps1.
[CmdletBinding()]
param(
  [string[]]$Only = @(),
  [string]$TaktVersion
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root 'out\packages'
$known = @('compiler', 'mosaic', 'vscode', 'designer', 'homeassistant', 'handbook')
# "-Only a,b" arrives as one string when the script is started with powershell -File.
$Only = @($Only | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
foreach ($name in $Only) { if ($known -notcontains $name) { throw "Unknown package '$name'. Known: $($known -join ', ')" } }
if ($Only.Count -eq 0) { $Only = $known }

Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

function Step([string]$Text) { Write-Host "`n== $Text ==" -ForegroundColor Cyan }

function Invoke-Native([string]$Exe, [string[]]$Arguments) {
  $ErrorActionPreference = 'Continue'   # stderr of a native command is not an error in PowerShell 5.1, the exit code is
  & $Exe @Arguments | Out-Host
  if ($LASTEXITCODE -ne 0) { throw "$Exe $($Arguments -join ' ') failed with exit code $LASTEXITCODE" }
}

function Read-Json([string]$Path) { Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json }

function Write-Text([string]$Path, [string]$Text) {
  [IO.File]::WriteAllText($Path, ($Text -replace "`r`n", "`n"), (New-Object Text.UTF8Encoding $false))
}

# Compress-Archive of PowerShell 5.1 stores names with backslashes, which Linux (Home Assistant) unpacks as flat files.
function New-Zip([string]$Folder, [string]$Path) {
  if (Test-Path -LiteralPath $Path) { [IO.File]::Delete($Path) }
  $base = (Get-Item -LiteralPath $Folder).FullName.TrimEnd('\') + '\'
  $names = [string[]]@(Get-ChildItem -LiteralPath $Folder -Recurse -File -Force | ForEach-Object { $_.FullName.Substring($base.Length) })
  [Array]::Sort($names, [StringComparer]::Ordinal)
  $zip = [IO.Compression.ZipFile]::Open($Path, 'Create')
  try {
    foreach ($name in $names) {
      $entry = $zip.CreateEntry(($name -replace '\\', '/'), 'Optimal')
      $entry.LastWriteTime = $script:stamp
      $target = $entry.Open(); $source = [IO.File]::OpenRead($base + $name)
      try { $source.CopyTo($target) } finally { $source.Dispose(); $target.Dispose() }
    }
  } finally { $zip.Dispose() }
  Write-Host "-> $Path"
}

# Copies tracked files only, so local settings and build output cannot get into a package.
function Copy-Tracked([string]$Source, [string]$Target, [string[]]$Exclude = @()) {
  $files = @(git -C $root -c core.quotepath=off ls-files -- $Source)
  if ($LASTEXITCODE -ne 0 -or $files.Count -eq 0) { throw "No tracked files in $Source" }
  foreach ($file in $files) {
    $relative = $file.Substring($Source.Length).TrimStart('/')
    if ($Exclude | Where-Object { $relative -like $_ }) { continue }
    $destination = Join-Path $Target $relative
    [IO.Directory]::CreateDirectory((Split-Path -Parent $destination)) | Out-Null
    Copy-Item -LiteralPath (Join-Path $root $file) -Destination $destination
  }
}

# Every package carries the licence of Takt. The compiler (Make-Dist.ps1) and the extension (build.mjs) copy it themselves.
function New-Stage([string]$Name) {
  $stage = (New-Item -ItemType Directory -Path (Join-Path $work $Name)).FullName
  foreach ($file in 'LICENSE', 'LICENSE-EXCEPTION.md', 'NOTICE') { Copy-Item -LiteralPath (Join-Path $root $file) -Destination $stage }
  $stage
}

# Licences of the NuGet packages whose assemblies are inside a published program. Reads what restore really used, so a new
# or transitive dependency cannot be forgotten. An unknown licence stops the build.
function Add-NuGetNotices([string]$AssetsFile, [string]$Stage) {
  $assets = Read-Json $AssetsFile
  $folders = @($assets.packageFolders.PSObject.Properties.Name)
  $target = @($assets.targets.PSObject.Properties | Where-Object { $_.Name -like '*/win-x64' })
  if ($target.Count -ne 1) { throw "Expected one win-x64 target in $AssetsFile" }
  $licenses = Join-Path $Stage 'licenses'
  [IO.Directory]::CreateDirectory($licenses) | Out-Null
  $rows = @(); $used = @{}
  foreach ($library in $target[0].Value.PSObject.Properties) {
    if ($library.Value.type -ne 'package' -or !$library.Value.runtime) { continue }
    if (!@($library.Value.runtime.PSObject.Properties.Name | Where-Object { $_ -notlike '*_._' }).Count) { continue }
    $id, $version = $library.Name -split '/'
    $path = $assets.libraries.($library.Name).path
    $folder = $folders | ForEach-Object { Join-Path $_ $path } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (!$folder) { throw "NuGet package not found: $path" }
    $meta = ([xml](Get-Content -LiteralPath (Get-ChildItem -LiteralPath $folder -Filter *.nuspec).FullName -Raw -Encoding UTF8)).package.metadata
    $license = $meta.license.'#text'
    if (@('MIT', 'Apache-2.0') -notcontains $license) { throw "$id $version has licence '$license'. Review it and extend Make-Packages.ps1." }
    $used[$license] = $true
    $texts = @(Get-ChildItem -LiteralPath $folder -File | Where-Object { $_.Name -match '^(LICEN[SC]E|NOTICE|THIRD-?PARTY)' })
    $notices = Join-Path $folder 'notices'
    if (Test-Path -LiteralPath $notices) { $texts += Get-Item -LiteralPath $notices }
    if ($texts.Count) {
      $own = (New-Item -ItemType Directory -Path (Join-Path $licenses $id)).FullName
      foreach ($text in $texts) { Copy-Item -LiteralPath $text.FullName -Destination $own -Recurse }
    }
    $copyright = "$($meta.copyright)".Trim()
    $rows += "| $id | $version | $license | $($meta.authors) | $copyright | $($meta.repository.url) |"
  }
  if (!$rows.Count) { throw "No runtime packages in $AssetsFile" }
  foreach ($license in $used.Keys) { Copy-Item (Join-Path $PSScriptRoot "licenses\$license.txt") $licenses }
  "| Component | Version | Licence | Authors | Copyright | Source |`n|---|---|---|---|---|---|`n" + (($rows | Sort-Object) -join "`n")
}

function Build-Compiler {
  $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $root 'TaktCompiler\tools\Make-Dist.ps1'))
  if ($TaktVersion) { $arguments += '-Version', $TaktVersion }
  Invoke-Native 'powershell' $arguments
  $zip = Get-ChildItem (Join-Path $root 'TaktCompiler\dist') -Filter 'takt-*-win-x64.zip' | Sort-Object LastWriteTime | Select-Object -Last 1
  Copy-Item -LiteralPath $zip.FullName -Destination $output -Force
  Write-Host "-> $(Join-Path $output $zip.Name)"
}

function Build-Mosaic {
  Invoke-Native (Join-Path $root 'TaktBridge\build.cmd') @()
  $stage = New-Stage 'mosaic'
  $artifacts = Join-Path $work 'mosaic-artifacts'
  $publish = Join-Path $work 'mosaic-publish'
  # PathMap keeps the build folder out of the embedded debug information.
  Push-Location (Join-Path $root 'TaktCompiler')   # its global.json selects the SDK
  try {
    Invoke-Native 'dotnet' @('publish', (Join-Path $root 'TaktAutomation\src\TaktAutomation\TaktAutomation.csproj'), '-c', 'Release',
      '--artifacts-path', $artifacts, '-o', $publish, "-p:PathMap=$root=/takt", '-nologo')
  } finally { Pop-Location }
  Copy-Item (Join-Path $publish 'TaktAutomation.exe') $stage
  Copy-Item (Join-Path $root 'TaktBridge\out\Release\TaktBridge.dll') $stage
  Copy-Item (Join-Path $PSScriptRoot 'takt-automation\README.md') $stage
  $assets = @(Get-ChildItem $artifacts -Recurse -Filter project.assets.json | Where-Object { $_.Directory.Name -eq 'TaktAutomation' })
  if ($assets.Count -ne 1) { throw 'project.assets.json of TaktAutomation not found' }
  $table = Add-NuGetNotices $assets[0].FullName $stage
  Write-Text (Join-Path $stage 'THIRD-PARTY-NOTICES.md') (@"
# Third-party components

``TaktAutomation.exe`` contains the components below. Texts of the licences and notices supplied by their authors are in ``licenses``.
The .NET 10 Runtime is not included.

$table

``TaktBridge.dll`` contains the static C/C++ runtime of Microsoft Visual C++, distributed under the licence terms of Visual Studio.
"@ + "`n")
  $version = (Get-Item (Join-Path $stage 'TaktAutomation.exe')).VersionInfo.ProductVersion -replace '\+.*$'
  New-Zip $stage (Join-Path $output "takt-automation-$version-win-x64.zip")
}

function Build-VsCode {
  Push-Location $root
  try { Invoke-Native 'npm.cmd' @('run', 'package') } finally { Pop-Location }
  $manifest = Read-Json (Join-Path $root 'TaktWorkbench\package.json')
  $name = "$($manifest.name)-$($manifest.version).vsix"
  Copy-Item -LiteralPath (Join-Path $root "TaktWorkbench\$name") -Destination $output -Force
  Write-Host "-> $(Join-Path $output $name)"
}

function Build-Designer {
  $stage = New-Stage 'designer'
  Copy-Tracked 'TaktWeb/designer' (Join-Path $stage 'designer') @('test-*', '.gitignore', 'README.md')
  Copy-Tracked 'TaktWeb/runtime' (Join-Path $stage 'runtime') @('*.test.js', '*.fixture.mjs', 'verify-*', 'build-runtime.mjs', 'README.md')
  Copy-Tracked 'TaktWeb/demo' (Join-Path $stage 'demo') @('README.md')   # the runtime shows it without a project
  # esbuild packs the web for the PLC. It is a native program, hence win-x64.
  foreach ($package in 'esbuild', '@esbuild/win32-x64') {
    $source = Join-Path $root "node_modules\$package"
    if (!(Test-Path -LiteralPath $source)) { throw 'Run npm ci in the root of the repository first.' }
    $target = Join-Path $stage "node_modules\$package"
    [IO.Directory]::CreateDirectory((Split-Path -Parent $target)) | Out-Null
    Copy-Item -LiteralPath $source -Destination $target -Recurse
  }
  $licenses = (New-Item -ItemType Directory -Path (Join-Path $stage 'licenses')).FullName
  Copy-Item (Join-Path $root 'node_modules\esbuild\LICENSE.md') (Join-Path $licenses 'esbuild-MIT.md')
  Copy-Item (Join-Path $PSScriptRoot 'licenses\Go-BSD-3-Clause.txt') $licenses
  $esbuild = (Read-Json (Join-Path $root 'node_modules\esbuild\package.json')).version
  Write-Text (Join-Path $stage 'THIRD-PARTY-NOTICES.md') (@"
# Third-party components

| Component | Version | Licence | Text | Source |
|---|---|---|---|---|
| esbuild | $esbuild | MIT | ``licenses/esbuild-MIT.md`` | https://github.com/evanw/esbuild |
| Go runtime and libraries inside ``esbuild.exe`` | as built by esbuild | BSD-3-Clause | ``licenses/Go-BSD-3-Clause.txt`` | https://go.dev |

Node.js is not included. The weather widget reads https://open-meteo.com (data CC BY 4.0, free access for non-commercial use only).
"@ + "`n")
  Copy-Item (Join-Path $PSScriptRoot 'web-designer\README.md') $stage
  $version = (Read-Json (Join-Path $root 'TaktWeb\designer\package.json')).version
  New-Zip $stage (Join-Path $output "takt-web-designer-$version-win-x64.zip")
}

function Build-HomeAssistant {
  $stage = New-Stage 'homeassistant'
  Copy-Tracked 'TaktHA/custom_components' (Join-Path $stage 'custom_components')
  Copy-Item (Join-Path $root 'TaktHA\THIRD_PARTY_NOTICES.md') (Join-Path $stage 'THIRD-PARTY-NOTICES.md')
  Copy-Item (Join-Path $PSScriptRoot 'home-assistant\README.md') $stage
  $version = (Read-Json (Join-Path $root 'TaktHA\custom_components\takt\manifest.json')).version
  New-Zip $stage (Join-Path $output "takt-homeassistant-$version.zip")
}

function Build-Handbook {
  $stage = New-Stage 'handbook'
  Push-Location (Join-Path $root 'docs-web')
  try {
    Invoke-Native 'npm.cmd' @('run', 'build')
    Invoke-Native 'node' @('scripts/print-pdf.mjs')
  } finally { Pop-Location }
  $dist = Join-Path $root 'docs-web\dist'
  foreach ($name in 'Takt-prirucka.pdf', 'Takt-handbook.pdf') { Copy-Item -LiteralPath (Join-Path $dist $name) -Destination $stage }
  Copy-Item (Join-Path $dist 'licenses') $stage -Recurse
  New-Zip $stage (Join-Path $output 'takt-handbook-pdf.zip')
}

[IO.Directory]::CreateDirectory($output) | Out-Null
$stamp = [DateTimeOffset]::FromUnixTimeSeconds([long](git -C $root log -1 --format=%ct))
$tempRoot = (Get-Item -LiteralPath ([IO.Path]::GetTempPath())).FullName
$work = (New-Item -ItemType Directory -Path (Join-Path $tempRoot ('takt-packages-' + [guid]::NewGuid().ToString('N')))).FullName
try {
  foreach ($name in $known) {
    if ($Only -notcontains $name) { continue }
    Step $name
    switch ($name) {
      'compiler' { Build-Compiler }
      'mosaic' { Build-Mosaic }
      'vscode' { Build-VsCode }
      'designer' { Build-Designer }
      'homeassistant' { Build-HomeAssistant }
      'handbook' { Build-Handbook }
    }
  }
} finally {
  # Created above under a random name; plain files only.
  Remove-Item -LiteralPath $work -Recurse -Force
}

$dirty = [bool](git -C $root status --porcelain)
$lines = @(Get-ChildItem -LiteralPath $output -File | Where-Object { $_.Extension -in '.zip', '.vsix' } | Sort-Object Name | ForEach-Object {
  "$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)"
})
Write-Text (Join-Path $output 'SHA256SUMS.txt') (($lines -join "`n") + "`n")
Step 'done'
$lines | Out-Host
if ($dirty) { Write-Warning 'The working tree has uncommitted changes. Do not release these packages.' }
