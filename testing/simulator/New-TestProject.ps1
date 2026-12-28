param(
  [Parameter(Mandatory)][string]$Dir,            # project directory (created)
  [Parameter(Mandatory)][string[]]$Sources,      # files (relative to $Dir) included via #usefile, in order
  [ValidateSet('F2','K')][string]$Target = 'F2', # F2 = Foxtrot 2 CP-2000 (series I), K = Foxtrot CP-1000
  [string[]]$Libs = @('StdLib_V23_20261021.mlb'),
  [string]$Mcf,                                  # optional .mcf content (configuration); omitted = sources provide P0 themselves
  [string]$Name = 'T'
)
# Creates a minimal Mosaic project that compiles with MosaicL (F2) or Mosaic GUI (K).
# All text files are written with CRLF line endings (LF-only ST files are silently ignored by the ST compiler).
$ErrorActionPreference = 'Stop'
$enc = [Text.Encoding]::GetEncoding(1250)
function Write-Crlf([string]$path, [string]$text) {
  # MosaicL hangs (100% CPU, no output) when CONFIG.ST/.plc lack a trailing newline -> always end with CRLF.
  $t = ((($text -replace "`r`n", "`n").TrimEnd("`n")) + "`n") -replace "`n", "`r`n"
  [IO.File]::WriteAllBytes($path, $enc.GetBytes($t))
}
$libSrc = 'C:\Program Files (x86)\Teco\Mosaic 2026.1\LIB'
New-Item -ItemType Directory -Force $Dir, "$Dir\LocalLib", "$Dir\Sysgen", "$Dir\SendRoot" | Out-Null
foreach ($l in $Libs) { Copy-Item (Join-Path $libSrc $l) "$Dir\LocalLib\" -Force }

if ($Target -eq 'F2') {
  $cpm = '#useoption CPM = 11             ; Typ CPM: I (Foxtrot 2, CP-2000)'
  $range = 'Range=18,"FOXTROT2"'
  New-Item -ItemType Directory -Force "$Dir\IOConfigurator" | Out-Null
  Write-Crlf "$Dir\IOConfigurator\CONFIG.ST" @'
VAR_GLOBAL CONSTANT
   CPU_TYPE : USINT := 73;
   CPU_CODE : UINT := 2000;
   CPU_SYSTEM_ID : USINT := 18;
   CPU_CPM_ID : USINT := 11;
   CPU_PROG_MEM_SIZE : UDINT := 1048572;
   CPU_RETAIN_SIZE : UDINT := 49152;
   CPU_NOTE_R_SIZE : UDINT := 327680;
   CPU_MAX_CYCLE_TIME : UINT := 1200;
END_VAR
'@
  $cfg = "#usefile `"IOConfigurator\CONFIG.ST`", 'auto'"
} else {
  $cpm = '#useoption CPM = 9              ; Typ CPM: K (Foxtrot, CP-1000)'
  $range = 'Range=17,"FOXTROT"'
  $cfg = ''
}

$mak = @"
#program $Name , V1.0
$cpm
#useoption RemZone = 0
#useoption AlarmTime = 150
#useoption MaxCycleTime = 250
#useoption PLCstart = 1

$(($Libs | ForEach-Object { "#uselib `"LocalLib\$_`"" }) -join "`n")
#endlibs

$cfg
$(($Sources | ForEach-Object { "#usefile `"$_`"" }) -join "`n")
"@
if ($Mcf) { Write-Crlf "$Dir\$Name.mcf" $Mcf; $mak += "`n#usefile `"$Name.mcf`", 'auto'" }
Write-Crlf "$Dir\$Name.mak" $mak

Write-Crlf "$Dir\$Name.plc" @"
[project]
Version="xPRO","4.3.00"
[/project]

[ioconfig]
iocfg=0
[/ioconfig]

[compiler]
options=2101
remzs=1
dirs=""
[/compiler]

[projectfiles]
initiallibtestpassed=1
[/projectfiles]

[compileropts]
autosavebincode=0
extrainittables=0
abszonesize=0
genbin=0
libdir=1
[/compileropts]

[TypeOfPLC]
$range
NS950="CPM-2B"
RemAllUnits=0
[/TypeOfPLC]
"@
# normalize sources that already exist
& (Join-Path $PSScriptRoot 'ConvertTo-Crlf.ps1') $Dir | Out-Null
