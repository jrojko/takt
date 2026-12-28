# Builds the reproductions and their ST references for F2 with MosaicL.
# All generated files are in out. This script only compiles local files.
$ErrorActionPreference = 'Stop'
[Text.Encoding]::RegisterProvider([Text.CodePagesEncodingProvider]::Instance)
$reviewDir = $PSScriptRoot
$taktRoot = Split-Path (Split-Path $reviewDir)
$scripts = Join-Path $taktRoot '..\testing\simulator'
$takt = Join-Path $taktRoot 'src/Takt.Cli/bin/Debug/net10.0/takt.dll'
$fixture = Join-Path $taktRoot 'tests/Takt.Tests/TestData/iec/StdLib_fixture.mlb'
$stdlib = 'StdLib_V23_20261021.mlb'
$out = Join-Path $reviewDir 'out'
$results = @()

function New-AuditDirectory([string]$name) {
    $path = Join-Path $out $name
    New-Item -ItemType Directory -Path $path -Force | Out-Null
    return $path
}

function Build-Mosaic([string]$dir, [string]$name, [string[]]$sources, [string[]]$libraries, [string]$configuration) {
    $project = @{ Dir = $dir; Sources = $sources; Name = $name; Target = 'F2'; Libs = $libraries }
    if ($configuration) { $project.Mcf = $configuration }
    & (Join-Path $scripts 'New-TestProject.ps1') @project | Out-Null
    & (Join-Path $scripts 'Invoke-MosaicL.ps1') -ProjectDir $dir -Opts @('-sl', '-ttr', '-epub', '-pub') -TimeoutSec 45 | Out-Null
    return $LASTEXITCODE
}

foreach ($case in Get-ChildItem -LiteralPath $reviewDir -Filter '*.takt' | Where-Object Name -notlike '15-*' | Sort-Object Name) {
    $name = $case.BaseName -replace '^\d+-', '' -replace '-', '_'
    $dir = New-AuditDirectory $name
    $libraries = @()
    $inputArgs = @($case.FullName, '--name', $name)
    if ($case.Name -match '^(05|10|22)-') {
        $inputArgs += @('--lib', $fixture)
        $libraries = @($stdlib)
    }
    foreach ($command in @('check', 'dump-ir', 'build')) {
        $lines = & dotnet $takt $command @inputArgs -o $dir 2>&1 | ForEach-Object { $_.ToString() }
        $taktExit = $LASTEXITCODE
        $lines | Set-Content -Encoding UTF8 (Join-Path $dir "$command.txt")
    }
    $mosaicExit = '-'
    if ($taktExit -eq 0) {
        $sources = @(Get-Content -LiteralPath (Join-Path $dir "$name.files"))
        $mosaicExit = Build-Mosaic $dir $name $sources $libraries
    }
    $results += [pscustomobject]@{ Case = $case.Name; Takt = $taktExit; MosaicL = $mosaicExit }
}

foreach ($case in Get-ChildItem -LiteralPath $reviewDir -Filter '*.taktproj' | Sort-Object Name) {
    $name = (Get-Content -LiteralPath $case.FullName -Raw | ConvertFrom-Json).name
    $dir = New-AuditDirectory $name
    $lines = & dotnet $takt build $case.FullName -o $dir 2>&1 | ForEach-Object { $_.ToString() }
    $taktExit = $LASTEXITCODE
    $lines | Set-Content -Encoding UTF8 (Join-Path $dir 'build.txt')
    $mosaicExit = '-'
    if ($taktExit -eq 0) {
        $sources = @(Get-Content -LiteralPath (Join-Path $dir "$name.files"))
        $mosaicExit = Build-Mosaic $dir $name $sources @()
    }
    $results += [pscustomobject]@{ Case = $case.Name; Takt = $taktExit; MosaicL = $mosaicExit }
}

foreach ($case in Get-ChildItem -LiteralPath $reviewDir -Filter '*.st' | Where-Object Name -notlike '*-user.st' | Sort-Object Name) {
    $name = 'st_' + ($case.BaseName -replace '^\d+-', '' -replace '-', '_')
    $dir = New-AuditDirectory $name
    Copy-Item -LiteralPath $case.FullName -Destination $dir
    $configuration = @"
CONFIGURATION $name
  RESOURCE CPM
    TASK FreeWheeling(Number := 0);
    PROGRAM Main WITH FreeWheeling : RefMain ();
  END_RESOURCE
END_CONFIGURATION
"@
    $mosaicExit = Build-Mosaic $dir $name @($case.Name) @() $configuration
    $results += [pscustomobject]@{ Case = $case.Name; Takt = '-'; MosaicL = $mosaicExit }
}

$results | Format-Table -AutoSize
