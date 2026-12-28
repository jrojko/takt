# Builds the distribution package of the Takt compiler:
#   dist\takt-<Version>\   (bin\takt.exe, docs, examples, README, CHANGELOG, third-party notices)
#   dist\takt-<Version>-win-x64.zip
#
# takt.exe is a self-contained single-file executable (no .NET installation needed on the target PC).
# After assembling, the script copies the package to a temporary folder OUTSIDE the repository and runs the packaged
# takt.exe on every example (check + build). Any failure stops the script; the package is then incomplete.
#
# Requirements: .NET SDK 10 (global.json), Java 11+ (ANTLR parser generation during the build), Mosaic 2026.1 installed
# Node.js >=22.23.4, npm >=9.6.5 (run npm ci in docs-web before packaging).
# (examples with IEC libraries find StdLib_V23_20261021.mlb in C:\Program Files (x86)\Teco\Mosaic*\LIB).
#
# Usage (from the TaktCompiler folder):
#   powershell -ExecutionPolicy Bypass -File tools\Make-Dist.ps1                 # development version
#   powershell -ExecutionPolicy Bypass -File tools\Make-Dist.ps1 -Version 0.4.0 -NoZip
param(
  [ValidatePattern('^[0-9]+(?:\.[0-9]+){1,3}(?:-[a-zA-Z0-9-]+(?:\.[a-zA-Z0-9-]+)*)?\z')]
  [string]$Version = '0.4.0-dev',   # 0.3.1 is closed; the owner passes the final number when releasing
  [ValidatePattern('^[a-zA-Z0-9]+(?:-[a-zA-Z0-9]+)*\z')]
  [string]$Runtime = 'win-x64',
  [switch]$NoZip
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath
$root = Split-Path -Parent $repo          # the whole repository (examples, docs-web)
$distRoot = Join-Path $repo 'dist'
$name = "takt-$Version"
$pkg = Join-Path $distRoot $name
$work = Join-Path $distRoot "_work-$name"

function Step([string]$text) { Write-Host "== $text" -ForegroundColor Cyan }
function Invoke-Native([string]$exe, [string[]]$arguments) {
  # Windows PowerShell 5.1 turns stderr lines of native commands into errors when output is redirected; with 'Stop'
  # that would abort on takt's normal "check: OK" (stderr). The exit code decides instead.
  $ErrorActionPreference = 'Continue'
  & $exe @arguments
  if ($LASTEXITCODE -ne 0) { throw "$exe $($arguments -join ' ') failed with exit code $LASTEXITCODE" }
}

# ---------------------------------------------------------------------------------------------------------------
$manualSource = Join-Path $root 'docs-web'
if (-not (Test-Path -LiteralPath (Join-Path $manualSource 'node_modules\unified\package.json'))) {
  throw 'Install documentation dependencies first: cd docs-web; npm ci'
}
# Never follow a junction, including one embedded in an old package (PowerShell 5.1).
function Assert-PlainTree([System.IO.FileSystemInfo]$Item) {
  if ($Item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Refusing link: $($Item.FullName)" }
  if ($Item -is [IO.DirectoryInfo]) {
    foreach ($child in $Item.EnumerateFileSystemInfos()) { Assert-PlainTree $child }
  }
}

function Remove-OutputTree([string]$ParentDir, [string]$Leaf, [string]$Target) {
  $parentItem = Get-Item -Force -LiteralPath $ParentDir -ErrorAction Stop
  if (!$parentItem.PSIsContainer -or ($parentItem.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw "Not a plain output directory: $ParentDir"
  }
  $absolute = [IO.Path]::GetFullPath($Target)
  if ([IO.Path]::GetDirectoryName($absolute) -ne $parentItem.FullName -or
      [IO.Path]::GetFileName($absolute) -ne $Leaf) { throw "Unexpected output path: $Target" }
  if (!(Test-Path -LiteralPath $absolute)) { return }
  $item = Get-Item -LiteralPath $absolute -Force -ErrorAction Stop
  if (!$item.PSIsContainer -or $item.FullName -ne $absolute) { throw "Unexpected output item: $Target" }
  Assert-PlainTree $item
  Remove-Item -LiteralPath $absolute -Recurse -Force -ErrorAction Stop
}

# Copy only source data; never copy and subsequently delete an example's local out/ tree.
function Copy-Example([IO.DirectoryInfo]$Source, [string]$Destination) {
  if ($Source.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Refusing link: $Source" }
  [IO.Directory]::CreateDirectory($Destination) | Out-Null
  foreach ($child in $Source.EnumerateFileSystemInfos()) {
    if ($child.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Refusing link: $child" }
    if ($child -is [IO.DirectoryInfo]) {
      if ($child.Name -ne 'out') { Copy-Example $child (Join-Path $Destination $child.Name) }
    } else {
      Copy-Item -LiteralPath $child.FullName -Destination $Destination
    }
  }
}

Step "clean $pkg"
[IO.Directory]::CreateDirectory($distRoot) | Out-Null
Remove-OutputTree $distRoot $name $pkg
Remove-OutputTree $distRoot "_work-$name" $work
New-Item -ItemType Directory -Force $pkg, $work | Out-Null

$commit = (git -C $repo rev-parse --short HEAD).Trim()
# Only changes of tracked files that can get into the package make the build "dirty": untracked files and folders that
# never do (tests, testing, TaktFuzz) are not considered.
$dirty = [bool](git -C $repo status --porcelain --untracked-files=no -- $root ':(exclude,top)*/tests/*' ':(exclude,top)testing/*' ':(exclude,top)TaktFuzz/*')
$informational = if ($dirty) { "$Version+$commit.dirty" } else { "$Version+$commit" }

# ---------------------------------------------------------------------------------------------------------------
Step "dotnet publish src\Takt.Cli ($Runtime, self-contained single file, $informational)"
# --artifacts-path keeps the Release/RID build out of the bin/obj folders that development builds and tests use.
$publish = Join-Path $work 'publish'
Push-Location -LiteralPath $repo   # global.json selects the SDK by the current folder
Invoke-Native 'dotnet' @(
  'publish', (Join-Path $repo 'src\Takt.Cli\Takt.Cli.csproj'),
  '-c', 'Release', '-r', $Runtime, '--self-contained', 'true',
  '--artifacts-path', (Join-Path $work 'artifacts'),
  '-o', $publish,
  '-p:PublishSingleFile=true',
  '-p:EnableCompressionInSingleFile=true',
  '-p:IncludeNativeLibrariesForSelfExtract=true',
  '-p:DebugType=none',
  "-p:Version=$Version",
  "-p:InformationalVersion=$informational",
  '-p:IncludeSourceRevisionInInformationalVersion=false',   # the commit is already in it
  '-nologo')
$sdk = (dotnet --version).Trim()
Pop-Location
$exe = Join-Path $publish 'takt.exe'
if (-not (Test-Path $exe)) { throw "publish did not produce $exe" }

# ---------------------------------------------------------------------------------------------------------------
Step 'assemble the package'
$bin = Join-Path $pkg 'bin'
New-Item -ItemType Directory -Force $bin, (Join-Path $pkg 'docs'), (Join-Path $pkg 'examples'), (Join-Path $pkg 'licenses') | Out-Null
Copy-Item $exe $bin

# Top-level files of the package (README, CHANGELOG, notices) live in tools\dist.
Copy-Item (Join-Path $repo 'tools\dist\README.md'), (Join-Path $repo 'tools\dist\README.cs.md') $pkg
Copy-Item (Join-Path $repo 'tools\dist\CHANGELOG.md') $pkg
Copy-Item (Join-Path $repo 'tools\dist\THIRD-PARTY-NOTICES.md') $pkg
# The licence of Takt, the exception for generated programs and examples and the notice about .NET in takt.exe.
Copy-Item (Join-Path $root 'LICENSE'), (Join-Path $root 'LICENSE-EXCEPTION.md'), (Join-Path $root 'NOTICE') $pkg
# The grammar of the language.
Copy-Item (Join-Path $repo 'Takt.g4') $pkg
Copy-Item (Join-Path $repo 'Takt.ebnf') $pkg

foreach ($doc in @('xpro-backend-plan.md', 'design-decisions.md', 'diagnostics.md',
                   'io-import.md', 'web-view-design.md', 'mosaicl-and-simulator.md', 'export-catalog.md')) {
  Copy-Item (Join-Path $repo "docs\$doc") (Join-Path $pkg 'docs')
}

Step 'build the offline manuals from the current checkout (no browser or IIS required)'
$oldRepo = $env:TAKT_REPO_ROOT
$oldPublic = $env:TAKT_DOCS_PUBLIC
Push-Location -LiteralPath $manualSource
try {
  $env:TAKT_REPO_ROOT = $root
  $env:TAKT_DOCS_PUBLIC = '0'
  foreach ($edition in @(@('prirucka', 'cs'), @('handbook', 'en'))) {
    $manual = Join-Path $pkg $edition[0]
    Invoke-Native 'node' @('scripts/prepare.mjs', '--offline', $manual, $edition[1])
    $index = Get-Content -LiteralPath (Join-Path $manual 'temata.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if (!$index.revision -or !$index.revision.StartsWith($commit) -or !$index.topics.Count -or
        !(Test-Path -LiteralPath (Join-Path $manual 'README.md'))) {
      throw "Offline manual $($edition[0]) is incomplete or comes from a different revision"
    }
  }
}
finally {
  $env:TAKT_REPO_ROOT = $oldRepo
  $env:TAKT_DOCS_PUBLIC = $oldPublic
  Pop-Location
}

# Examples of the package: examples\NN-name (the other folders belong to the repository).
$examples = Get-ChildItem (Join-Path $root 'examples') -Directory | Where-Object { $_.Name -match '^\d\d-' } | Sort-Object Name
if ($examples.Count -eq 0) { throw 'no examples\NN-* folders found' }
foreach ($ex in $examples) {
  $dst = Join-Path $pkg "examples\$($ex.Name)"
  Copy-Example $ex $dst
}

# Licences of the bundled third-party components: .NET runtime (self-contained) and ANTLR runtime.
# On Windows the runtime inside a single-file program (coreclr) is under the .NET Library License, which the .NET
# installation carries. The rest is MIT; its licence and notices come from the runtime pack that was really used.
$licenses = Join-Path $pkg 'licenses'
$libraryLicense = Join-Path (Split-Path (Get-Command dotnet).Source) 'LICENSE.txt'
if (!(Select-String -LiteralPath $libraryLicense -SimpleMatch 'MICROSOFT .NET LIBRARY' -Quiet)) { throw "Not the .NET Library License: $libraryLicense" }
Copy-Item -LiteralPath $libraryLicense -Destination (Join-Path $licenses 'dotnet-library-LICENSE.txt')
$assetsFile = @(Get-ChildItem -LiteralPath (Join-Path $work 'artifacts') -Recurse -Filter project.assets.json | Where-Object { $_.Directory.Name -eq 'Takt.Cli' })
if ($assetsFile.Count -ne 1) { throw 'project.assets.json of Takt.Cli not found' }
$assets = Get-Content -LiteralPath $assetsFile[0].FullName -Raw -Encoding UTF8 | ConvertFrom-Json
$runtimePack = @($assets.project.frameworks.PSObject.Properties.Value.downloadDependencies | Where-Object { $_.name -eq "Microsoft.NETCore.App.Runtime.$Runtime" })
if ($runtimePack.Count -ne 1) { throw 'The .NET runtime pack was not found in project.assets.json' }
$runtimeVersion = $runtimePack[0].version.Trim('[', ']').Split(',')[0].Trim()
$packFolder = @($assets.packageFolders.PSObject.Properties.Name) | ForEach-Object { Join-Path $_ "$($runtimePack[0].name.ToLowerInvariant())\$runtimeVersion" } |
  Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (!$packFolder) { throw "Runtime pack $runtimeVersion not found in the NuGet cache" }
Copy-Item -LiteralPath (Join-Path $packFolder 'LICENSE.TXT') -Destination (Join-Path $licenses 'dotnet-runtime-LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $packFolder 'THIRD-PARTY-NOTICES.TXT') -Destination (Join-Path $licenses 'dotnet-runtime-THIRD-PARTY-NOTICES.txt')
Copy-Item (Join-Path $repo 'tools\dist\licenses\ANTLR-LICENSE.txt') (Join-Path $pkg 'licenses')

$sha = (Get-FileHash (Join-Path $bin 'takt.exe') -Algorithm SHA256).Hash
@"
Takt $Version ($informational)
built:   $((Get-Date).ToString('yyyy-MM-dd HH:mm'))
commit:  $commit$(if ($dirty) { ' (uncommitted changes in the working tree)' })
runtime: $Runtime, self-contained single file, .NET runtime $runtimeVersion, .NET SDK $sdk
bin\takt.exe SHA-256: $sha
"@ | Set-Content -Encoding ascii (Join-Path $pkg 'BUILDINFO.txt')

# ---------------------------------------------------------------------------------------------------------------
Step 'smoke test: packaged takt.exe on every example, outside the repository'
$tempRoot = (Get-Item -LiteralPath ([IO.Path]::GetTempPath())).FullName.TrimEnd('\')
$checkName = 'takt-dist-check-' + [Guid]::NewGuid().ToString('N')
$check = Join-Path $tempRoot $checkName
if (Test-Path -LiteralPath $check) { throw "Already exists: $check" }
Copy-Item -Recurse -LiteralPath $pkg -Destination $check
try {
  $takt = Join-Path $check 'bin\takt.exe'
  Invoke-Native $takt @('--version')
  $ErrorActionPreference = 'Continue'   # takt reports on stderr; exit codes are checked below
  $failed = @()
  foreach ($proj in Get-ChildItem (Join-Path $check 'examples') -Recurse -Filter *.taktproj | Sort-Object FullName) {
    Write-Host "-- $($proj.Directory.Name)\$($proj.Name)"
    & $takt check $proj.FullName
    if ($LASTEXITCODE -ne 0) { $failed += "check $($proj.Name)"; continue }
    & $takt build $proj.FullName
    if ($LASTEXITCODE -ne 0) { $failed += "build $($proj.Name)" }
  }
  if ($failed.Count -gt 0) { throw "smoke test failed: $($failed -join ', ')" }
}
finally {
  $ErrorActionPreference = 'Stop'
  Remove-OutputTree $tempRoot $checkName $check
}

# ---------------------------------------------------------------------------------------------------------------
if (-not $NoZip) {
  $zip = Join-Path $distRoot "$name-$Runtime.zip"
  Step "zip $zip"
  if (Test-Path -LiteralPath $zip) {
    $oldZip = Get-Item -LiteralPath $zip -Force
    if ($oldZip.PSIsContainer -or $oldZip.DirectoryName -ne $distRoot -or
        ($oldZip.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Unexpected archive: $zip" }
    Remove-Item -LiteralPath $zip -Force
  }
  Compress-Archive -LiteralPath $pkg -DestinationPath $zip
}
Remove-OutputTree $distRoot "_work-$name" $work
Step "done: $pkg"
