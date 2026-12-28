# Windows, previously installed dependencies: npm ci in the root and docs-web, TaktHA/.venv with Home Assistant.
# Visual Studio Community 18 or 2022 with x86 C++ tools and Windows SDK for m1tool and TaktBridge.
# No install, upload, simulator, real PLC or HA instance. The optional browser uses localhost.
# powershell -NoProfile -ExecutionPolicy Bypass -File .\verify.ps1 [-Browser]
[CmdletBinding()]
param([switch]$Browser)

$ErrorActionPreference = 'Stop'
function Invoke-Check([string]$Label, [string]$Command, [string[]]$Arguments) {
    Write-Host "`n== $Label =="
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Label failed (exit $LASTEXITCODE)." }
}

# Without restored packages "dotnet test --no-restore" runs nothing and still succeeds, so they are restored first
# (a download only when they are missing) and the report of the run says how many tests really ran.
function Invoke-DotnetTest([string]$Label, [string]$Project, [string]$Configuration) {
    Invoke-Check "${Label}: restore packages" dotnet @('restore', $Project)
    $results = Join-Path ([IO.Path]::GetTempPath()) ('takt-verify-results-' + [guid]::NewGuid().ToString('N'))
    $report = Join-Path $results 'tests.trx'
    try {
        Invoke-Check $Label dotnet @('test', $Project, '-c', $Configuration, '--no-restore', '-m:1', '--results-directory', $results, '--logger', 'trx;LogFileName=tests.trx')
        $executed = 0
        if (Test-Path -LiteralPath $report -PathType Leaf) {
            $executed = [int]([xml][IO.File]::ReadAllText($report)).TestRun.ResultSummary.Counters.executed
        }
        if ($executed -le 0) { throw "$Label ran no test." }
    } finally {
        if (Test-Path -LiteralPath $report -PathType Leaf) { [IO.File]::Delete($report) }
        if (Test-Path -LiteralPath $results) { [IO.Directory]::Delete($results) } # empty directory only
    }
}

# Restore the calling shell even when a test fails. Never inherit a request to
# update snapshots, use a real I/O project or send live commands from this job.
$settings = @{
    TAKT_MOSAIC_INTEGRATION = $null; TAKT_IOCONFIG_REAL = $null; TAKT_UPDATE_GOLDEN = $null
    FOXTROT_LIVE_TESTS = $null; FOXTROT_LIVE_PLC = $null; FOXTROT_LIVE_DIR = $null; FOXTROT_LIVE_RESTART = $null
    TAKT_REPO_ROOT = $PSScriptRoot; TAKT_DLL = $null
    TAKT_CLI = $null
    PYTHONDONTWRITEBYTECODE = '1'; npm_config_offline = 'true'
    DOTNET_CLI_TELEMETRY_OPTOUT = '1'; ASTRO_TELEMETRY_DISABLED = '1'
}
$saved = @{}
$cliWork = $null
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$cliPath = Join-Path $tempRoot ('takt-verify-' + [guid]::NewGuid().ToString('N'))
Push-Location $PSScriptRoot
try {
    foreach ($key in $settings.Keys) {
        $saved[$key] = [Environment]::GetEnvironmentVariable($key)
        [Environment]::SetEnvironmentVariable($key, $settings[$key])
    }

    $python = Join-Path $PSScriptRoot 'TaktHA\.venv\Scripts\python.exe'
    if (!(Test-Path $python)) { throw 'Create TaktHA/.venv first (see docs/developers/home-assistant.md).' }
    Invoke-Check 'Home Assistant test runtime' $python @('-B', '-c', 'import homeassistant')
    Invoke-DotnetTest 'Takt: offline xUnit, including integration project inventory' 'TaktCompiler\Takt.slnx' 'Debug'
    # Launching the CLI hundreds of times from a network drive is slow and locks the build.
    # This flat, private copy holds only the apphost, dependencies and runtime configuration.
    $cliSource = Join-Path $PSScriptRoot 'TaktCompiler\src\Takt.Cli\bin\Debug\net10.0'
    $cliFiles = @(Get-ChildItem -LiteralPath $cliSource -File | Where-Object {
        $_.Extension -eq '.dll' -or $_.Name -in @('takt.exe', 'takt.runtimeconfig.json', 'takt.deps.json')
    })
    $cliWork = New-Item -ItemType Directory -Path $cliPath
    foreach ($file in $cliFiles) { Copy-Item -LiteralPath $file.FullName -Destination $cliWork.FullName }
    $env:TAKT_CLI = Join-Path $cliWork.FullName 'takt.exe'
    if (!(Test-Path -LiteralPath $env:TAKT_CLI -PathType Leaf)) { throw "Takt CLI was not built in $cliSource" }

    # HookHostTests starts this x86 tool directly from testing/m1tool/out.
    Invoke-Check 'TaktAutomation: build test hook' '.\testing\m1tool\build.cmd' @()
    Invoke-Check 'TaktAutomation: smoke-test hook' '.\testing\m1tool\out\m1tool.exe' @('exit', '0')
    Invoke-DotnetTest 'TaktAutomation' 'TaktAutomation\tests\TaktAutomation.Tests' 'Release'
    # The build of the plugin reads the COM interfaces from Mosaic.exe (it does not start it).
    $mosaicExe = if ($env:MB_MOSAIC_EXE) { $env:MB_MOSAIC_EXE } else { 'C:\Program Files (x86)\Teco\Mosaic 2026.1\Application\Mosaic.exe' }
    if (Test-Path -LiteralPath $mosaicExe -PathType Leaf) {
        Invoke-Check 'TaktBridge: native tests and build, no installation' '.\TaktBridge\build.cmd' @()
    } else {
        Invoke-Check 'TaktBridge: native tests' '.\TaktBridge\build.cmd' @('tests')
        Write-Host 'SKIP TaktBridge build (needs Mosaic 2026.1 or MB_MOSAIC_EXE).'
    }
    Invoke-Check 'Takt Workbench' npm.cmd @('test')
    Invoke-Check 'TaktWeb: Designer core' node @('TaktWeb/designer/test-core.mjs')
    Invoke-Check 'TaktWeb: Czech and English texts' node @('TaktWeb/designer/test-i18n.mjs')
    Invoke-Check 'TaktWeb: runtime' node @('--test', 'TaktWeb/runtime/plc-provider.test.js')
    if ($Browser) {
        Invoke-Check 'Designer: headless browser' node @('TaktWeb/designer/test-browser.mjs')
    } else {
        Write-Host 'SKIP Designer browser (opt in with -Browser).'
    }

    Push-Location TaktHA
    try {
        Invoke-Check 'TaktHA: local suite; fresh catalog when MosaicL is installed' $python @(
            '-B', '-m', 'unittest', 'discover', '-s', 'tests', '-v'
        )
    } finally { Pop-Location }

    Push-Location docs-web
    try {
        Invoke-Check 'Handbook: code snippets and diagnostics' npm.cmd @('run', 'check:examples')
        # Builds the public variant locally. No upload.
        Invoke-Check 'Handbook: static site and links (dist-public)' npm.cmd @('run', 'build:public')
    } finally { Pop-Location }
    Write-Host 'Offline checks completed. Individual SKIP results above are not passes.'
} finally {
    foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key, $saved[$key]) }
    Pop-Location
    if ($null -ne $cliWork) {
        $folder = Get-Item -LiteralPath $cliWork.FullName -Force
        if ($folder.FullName -ne $cliPath -or ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Unexpected temporary directory. Not removing $($folder.FullName)."
        }
        foreach ($file in $cliFiles) { [IO.File]::Delete((Join-Path $folder.FullName $file.Name)) }
        [IO.Directory]::Delete($folder.FullName) # empty directory only
    }
}
