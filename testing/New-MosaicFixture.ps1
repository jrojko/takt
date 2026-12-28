#Requires -Version 7.0
<#
.SYNOPSIS
  Creates a new working copy of the test fixture of the K series (K_group.mpr + K_group\) for an isolated Mosaic.

.DESCRIPTION
  Copies <Source>\K_group.mpr and <Source>\K_group\ to a new unique folder
  <WorkRoot>\<Name>-<8 hex>. The source is only read.

  Safety check: every *.PLC in the copy must have connection=3 (simulated connection) and
  mosaicplc=1 in the section [plcselection]. Otherwise the copy is deleted and the script ends
  with the code 2. Projects with a real PLC therefore do not get into the tests.

  A marker file .mosaic-fixture is written to every copy. By it -RemoveOlderThanDays recognizes
  folders created by this script; it deletes nothing else.

.PARAMETER Name
  Prefix of the folder of the copy (default "fixture"). Allowed characters: A-Z a-z 0-9 . _ -

.PARAMETER WorkRoot
  Root of the working copies. Default env MOSAIC_TEST_WORK, otherwise C:\Work.

.PARAMETER Source
  Folder with K_group.mpr and K_group\. Default env MOSAIC_TEST_FIXTURE, otherwise
  C:\Work\templates.

.PARAMETER Json
  Writes to stdout only one JSON object {workDir, groupPath, projects:[{name, dir, plcFile}]}.

.PARAMETER RemoveOlderThanDays
  Before a copy is created, deletes the direct subfolders of WorkRoot with the marker
  .mosaic-fixture older than n days (by the creation time in the marker).

.PARAMETER CleanupOnly
  With -RemoveOlderThanDays: only the cleanup, creates no new copy. With -Json writes {removed:[...]}.

.NOTES
  Return codes: 0 = OK, 1 = error (source, copying, parameters), 2 = the safety check of the PLC failed.
#>
[CmdletBinding()]
param(
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$')]
    [string]$Name = 'fixture',
    [string]$WorkRoot = $(if ($env:MOSAIC_TEST_WORK) { $env:MOSAIC_TEST_WORK } else { 'C:\Work' }),
    [string]$Source = $(if ($env:MOSAIC_TEST_FIXTURE) { $env:MOSAIC_TEST_FIXTURE } else { 'C:\Work\templates' }),
    [switch]$Json,
    [ValidateRange(0, 36500)]
    [Nullable[int]]$RemoveOlderThanDays,
    [switch]$CleanupOnly
)

Set-StrictMode -Version 3.0
$ErrorActionPreference = 'Stop'

$MarkerName = '.mosaic-fixture'
$MarkerTool = 'New-MosaicFixture'
$GroupName = 'K_group'

class SafetyException : System.Exception {
    SafetyException([string]$message) : base($message) {}
}

function Write-Info([string]$Text) {
    # With -Json stdout belongs only to the JSON; the progress goes to stderr.
    if ($Json) { [Console]::Error.WriteLine($Text) } else { Write-Host $Text }
}

function Remove-TreeSafe([string]$Path) {
    # Deletes a tree without entering reparse points (a junction/symlink is deleted as a link, not its target).
    $dir = [IO.DirectoryInfo]::new($Path)
    if (-not $dir.Exists) { return }
    if ($dir.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { $dir.Delete($false); return }
    foreach ($entry in $dir.EnumerateFileSystemInfos('*', [IO.SearchOption]::TopDirectoryOnly)) {
        if ($entry.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            if ($entry -is [IO.DirectoryInfo]) { [IO.Directory]::Delete($entry.FullName, $false) } else { $entry.Delete() }
        } elseif ($entry -is [IO.DirectoryInfo]) {
            Remove-TreeSafe $entry.FullName
        } else {
            $entry.Attributes = [IO.FileAttributes]::Normal
            $entry.Delete()
        }
    }
    $dir.Attributes = [IO.FileAttributes]::Directory
    $dir.Delete($false)
}

function Read-Marker([string]$Dir) {
    $file = Join-Path $Dir $MarkerName
    if (-not [IO.File]::Exists($file)) { return $null }
    try { $m = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json } catch { return $null }
    if ($null -eq $m -or $m.PSObject.Properties.Name -notcontains 'tool' -or $m.tool -ne $MarkerTool) { return $null }
    return $m
}

function Invoke-Cleanup([string]$Root, [int]$Days) {
    $removed = [Collections.Generic.List[string]]::new()
    if (-not (Test-Path -LiteralPath $Root -PathType Container)) { return , $removed }
    $limit = [DateTimeOffset]::UtcNow.AddDays(-$Days)
    foreach ($d in [IO.DirectoryInfo]::new($Root).EnumerateDirectories()) {
        if ($d.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { continue }
        $m = Read-Marker $d.FullName
        if ($null -eq $m) { continue }
        # ConvertFrom-Json in PS 7 converts ISO strings to DateTime; otherwise parse the string.
        $raw = if ($m.PSObject.Properties.Name -contains 'createdUtc') { $m.createdUtc } else { $null }
        [DateTimeOffset]$created = [DateTimeOffset]::MinValue
        if ($raw -is [DateTime]) {
            $created = [DateTimeOffset]::new($raw.ToUniversalTime())
        } elseif ($raw -is [DateTimeOffset]) {
            $created = $raw
        } elseif (-not [DateTimeOffset]::TryParse([string]$raw, [Globalization.CultureInfo]::InvariantCulture,
                [Globalization.DateTimeStyles]::AssumeUniversal, [ref]$created)) { continue }
        if ($created -ge $limit) { continue }
        try {
            Remove-TreeSafe $d.FullName
            $removed.Add($d.FullName)
            Write-Info "Deleted: $($d.FullName)"
        } catch {
            Write-Info "WARNING: cannot delete $($d.FullName): $($_.Exception.Message)"
        }
    }
    return , $removed
}

function Get-PlcSelection([string]$PlcFile) {
    # Returns a dictionary key -> list of values from the section [plcselection] … [/plcselection].
    $values = @{}
    $inSection = $false; $seen = $false
    foreach ($raw in [IO.File]::ReadAllLines($PlcFile, [Text.Encoding]::Latin1)) {
        $line = $raw.Trim()
        if ($line -ieq '[plcselection]') { $inSection = $true; $seen = $true; continue }
        if ($line -ieq '[/plcselection]') { $inSection = $false; continue }
        if (-not $inSection -or $line -notmatch '^([^=]+)=(.*)$') { continue }
        $key = $Matches[1].Trim().ToLowerInvariant()
        $val = $Matches[2].Trim().Trim('"')
        if (-not $values.ContainsKey($key)) { $values[$key] = [Collections.Generic.List[string]]::new() }
        $values[$key].Add($val)
    }
    return @{ Found = $seen; Values = $values }
}

function Assert-SimulatedPlc([string]$CopyDir) {
    $plcs = @(Get-ChildItem -LiteralPath $CopyDir -Recurse -File -Force | Where-Object { $_.Extension -ieq '.plc' })
    if ($plcs.Count -eq 0) { throw [SafetyException]::new("There is no *.PLC file in the copy.") }
    $required = [ordered]@{ connection = '3'; mosaicplc = '1' }
    foreach ($plc in $plcs) {
        $sel = Get-PlcSelection $plc.FullName
        if (-not $sel.Found) { throw [SafetyException]::new("$($plc.FullName): the section [plcselection] is missing.") }
        foreach ($k in $required.Keys) {
            $vals = $sel.Values[$k]
            if ($null -eq $vals -or $vals.Count -eq 0) {
                throw [SafetyException]::new("$($plc.FullName): $k is missing in [plcselection] (required $k=$($required[$k])).")
            }
            foreach ($v in $vals) {
                if ($v -ne $required[$k]) {
                    throw [SafetyException]::new("$($plc.FullName): $k=$v, required $k=$($required[$k]) (only a simulated connection).")
                }
            }
        }
    }
    return $plcs.Count
}

function Get-GroupProjects([string]$WorkDir) {
    # K_group.mpr: [ProjectGroup], lines "[*]<Project>\<Project>.plc" relative to the folder K_group.
    $mpr = Join-Path $WorkDir "$GroupName.mpr"
    $groupDir = Join-Path $WorkDir $GroupName
    $projects = [Collections.Generic.List[object]]::new()
    foreach ($raw in [IO.File]::ReadAllLines($mpr, [Text.Encoding]::Latin1)) {
        $line = $raw.Trim()
        if ($line -eq '' -or $line.StartsWith('[')) { continue }
        $rel = $line.TrimStart('*')
        $plc = Get-Item -LiteralPath (Join-Path $groupDir $rel) -ErrorAction SilentlyContinue
        if ($null -eq $plc) { throw "A project from $GroupName.mpr does not exist in the copy: $rel" }
        # The real letter case of the file name (mpr writes .plc, the file is .PLC).
        $real = @(Get-ChildItem -LiteralPath $plc.DirectoryName -File | Where-Object { $_.Name -ieq $plc.Name })[0]
        $projects.Add([ordered]@{
                name    = [IO.Path]::GetFileNameWithoutExtension($real.Name)
                dir     = $real.DirectoryName
                plcFile = $real.FullName
            })
    }
    if ($projects.Count -eq 0) { throw "$GroupName.mpr contains no project." }
    return , $projects
}

function Get-TreeSignature([string]$Root) {
    $len = $Root.TrimEnd('\').Length
    return @(Get-ChildItem -LiteralPath $Root -Recurse -File -Force |
            ForEach-Object { $_.FullName.Substring($len) + '|' + $_.Length } | Sort-Object)
}

$workDir = $null
try {
    if ($CleanupOnly -and $null -eq $RemoveOlderThanDays) { throw '-CleanupOnly requires -RemoveOlderThanDays.' }

    $WorkRoot = [IO.Path]::GetFullPath($WorkRoot)
    $removed = $null
    if ($null -ne $RemoveOlderThanDays) {
        $removed = Invoke-Cleanup $WorkRoot $RemoveOlderThanDays
        Write-Info "Cleanup: deleted $($removed.Count) copies older than $RemoveOlderThanDays days."
        if ($CleanupOnly) {
            if ($Json) { [ordered]@{ removed = @($removed) } | ConvertTo-Json -Depth 4 }
            exit 0
        }
    }

    $Source = [IO.Path]::GetFullPath($Source)
    $srcMpr = Join-Path $Source "$GroupName.mpr"
    $srcGroup = Join-Path $Source $GroupName
    if (-not (Test-Path -LiteralPath $srcMpr -PathType Leaf)) { throw "The source has no $GroupName.mpr: $Source" }
    if (-not (Test-Path -LiteralPath $srcGroup -PathType Container)) { throw "The source has no folder ${GroupName}: $Source" }
    if (($WorkRoot.TrimEnd('\') + '\').StartsWith($Source.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw "WorkRoot must not lie inside the source: $WorkRoot"
    }

    [void][IO.Directory]::CreateDirectory($WorkRoot)

    # A new unique folder; New-Item without -Force fails when the folder exists (nothing is overwritten).
    for ($i = 0; $i -lt 20 -and $null -eq $workDir; $i++) {
        $candidate = Join-Path $WorkRoot ("{0}-{1}" -f $Name, [guid]::NewGuid().ToString('N').Substring(0, 8))
        if (Test-Path -LiteralPath $candidate) { continue }
        try { $workDir = (New-Item -ItemType Directory -Path $candidate).FullName } catch { if (Test-Path -LiteralPath $candidate) { continue } else { throw } }
    }
    if ($null -eq $workDir) { throw "Could not create a unique folder in $WorkRoot." }

    # The marker first, so that the cleanup recognizes an unfinished copy too.
    [ordered]@{
        tool       = $MarkerTool
        createdUtc = [DateTimeOffset]::UtcNow.ToString('o')
        name       = $Name
        source     = $Source
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $workDir $MarkerName) -Encoding utf8NoBOM

    Copy-Item -LiteralPath $srcMpr -Destination $workDir
    # /XJ: do not follow junctions from the source; /COPY:DAT + /DCOPY:T keeps the times (like shutil.copytree).
    $null = robocopy $srcGroup (Join-Path $workDir $GroupName) /E /XJ /COPY:DAT /DCOPY:T /R:1 /W:1 /NFL /NDL /NJH /NJS /NP
    if ($LASTEXITCODE -ge 8) { throw "robocopy failed (code $LASTEXITCODE)." }
    $global:LASTEXITCODE = 0
    if ((Compare-Object (Get-TreeSignature $srcGroup) (Get-TreeSignature (Join-Path $workDir $GroupName)) | Measure-Object).Count -ne 0) {
        throw 'The copy does not match the source (list of files or sizes).'
    }

    $plcCount = Assert-SimulatedPlc $workDir
    $projects = Get-GroupProjects $workDir

    $result = [ordered]@{
        workDir   = $workDir
        groupPath = (Join-Path $workDir "$GroupName.mpr")
        projects  = @($projects)
    }
    if ($Json) {
        $result | ConvertTo-Json -Depth 5
    } else {
        Write-Host "Fixture created: $workDir"
        Write-Host "Group:           $($result.groupPath)"
        foreach ($p in $projects) { Write-Host ("  {0,-10} {1}" -f $p.name, $p.plcFile) }
        Write-Host "PLC check:       $plcCount files, all connection=3, mosaicplc=1"
    }
    exit 0
} catch {
    $isSafety = $_.Exception -is [SafetyException]
    if ($null -ne $workDir -and (Test-Path -LiteralPath $workDir)) {
        try { Remove-TreeSafe $workDir } catch { [Console]::Error.WriteLine("WARNING: cannot delete the copy: $workDir ($($_.Exception.Message))") }
    }
    $prefix = if ($isSafety) { 'SAFETY CHECK FAILED' } else { 'ERROR' }
    [Console]::Error.WriteLine("${prefix}: $($_.Exception.Message)")
    if ($null -ne $workDir) { [Console]::Error.WriteLine("Copy deleted: $workDir") }
    exit $(if ($isSafety) { 2 } else { 1 })
}
