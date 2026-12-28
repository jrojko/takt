# Compilation in MosaicL and testing in the simulator

A short guide to compiling the output of `takt build` with the **command-line compiler MosaicL**, running it in the **simulator** and verifying it
over **EPSNET**. It applies to Mosaic 2026.1 (MosaicL 25.1.1.9, `Tecomat.exe` 2.6.082). The procedures are those used by
the integration tests of Takt; the developer procedure is in the [description of development](../../docs/developers/development.md#simulators).

> **Safety:** everything below is only for **local simulators** (`127.0.0.1`). The script `Deploy-Ttr.ps1` rejects another address.
> Upload to a real PLC from Mosaic deliberately, not from test scripts.

## 1. Tools

All of them are in `C:\Program Files (x86)\Teco\Mosaic 2026.1\Application\`:

| Program | What for | Series |
|---|---|---|
| `MosaicL.exe` | command-line compiler of a whole project (ST → xPRO → code, package `.TTR`) | F2 (I/J/P/R); **not K** (`Unknown CPU type: 'K'`) |
| `Tecomat.exe` | standalone softPLC simulator of Foxtrot 2, without the IDE | F2 (I/J/P/R) |
| `VSC2M.exe` | EPSNET from the command line: `upload-ttr`, `getsw`, `geterr`, `restart`, `halt` … | both |
| `Mosaic.exe` (GUI) | compilation for K and the built-in simulator of K (“Mosaic PLC”) | K |

Helper scripts are in this repository in the folder [testing/simulator](../../testing/simulator):
`New-TestProject.ps1` (a minimal Mosaic project), `Invoke-MosaicL.ps1`, `Start-F2Simulator.ps1`, `Deploy-Ttr.ps1`,
`Run-E2E.ps1` (compilation → simulator → upload → test) and the Python client `epsnet_test.py`.

## 2. The fastest way: one command (F2)

From the folder `TaktCompiler` (it needs Python 3 and `dotnet build` or `-Takt <path to takt.exe>`):

```powershell
# only the compilation in MosaicL
powershell -ExecutionPolicy Bypass -File tests\Integration\Run-Integration.ps1 -Project ..\examples\01-toggle\Toggle.taktproj
# compilation + a fresh simulator + upload + RUN + a test over EPSNET
powershell -ExecutionPolicy Bypass -File tests\Integration\Run-Integration.ps1 -Project tests\verify\Toggle.taktproj -Test tests\Integration\test_toggle.py
```

The script does steps 3.1–3.5 below. The working Mosaic project is in `integration-work\<name>` (map, listing,
`.TTR`, `mosaicl.out.txt`, `e2e.log`). The result is the last line, `INTEGRATION PASS` / `INTEGRATION FAIL`.

## 3. By hand, step by step (F2)

### 3.1 Generate the sources

```powershell
takt build Toggle.taktproj -o C:\Work\Toggle
```

### 3.2 The Mosaic project

MosaicL needs in the project folder:

| File | Contents |
|---|---|
| `<name>.mak` | the main file: `#program`, `#useoption`, `#uselib` of libraries, `#endlibs`, `#usefile` of sources |
| `<name>.plc` | INI settings of the project; MosaicL **requires** it (`[TypeOfPLC] Range=18,"FOXTROT2"` for F2) |
| `IOConfigurator\CONFIG.ST` | the constants `CPU_TYPE`, `CPU_CODE` …; MosaicL **requires** it |
| `LocalLib\*.mlb` | the libraries listed in `#uselib` |
| generated files | from `takt build`, in the order of `<name>.files` |

The easiest way is to let a script create the project (sources in the order of `<name>.files`):

```powershell
$dir = 'C:\Work\Toggle'
$src = Get-Content "$dir\Toggle.files"
& C:\path\Takt\testing\simulator\New-TestProject.ps1 -Dir $dir -Sources $src -Target F2 -Name Toggle -Libs @('StdLib_V23_20261021.mlb')
```

Among other files it creates a `.mak` of this form:

```text
#program Toggle , V1.0
#useoption CPM = 11             ; CPM type: I (Foxtrot 2, CP-2000)
#useoption RemZone = 0
#useoption AlarmTime = 150
#useoption MaxCycleTime = 250
#useoption PLCstart = 1

#uselib "LocalLib\StdLib_V23_20261021.mlb"
#endlibs

#usefile "IOConfigurator\CONFIG.ST", 'auto'
#usefile "Toggle.mos"
```

The project has no task configuration of its own (`.mcf`): Takt generates the processes `P 0` and `P 58`. **All text files must
have CRLF line ends and end with CRLF** (see chapter 5).

### 3.3 Compile with MosaicL

In the project folder:

```powershell
& 'C:\Program Files (x86)\Teco\Mosaic 2026.1\Application\MosaicL.exe' -sl -ttr -epub -pub Toggle.mak
$LASTEXITCODE    # 0 = compiled
```

| Option | Output |
|---|---|
| `-ttr` | the program package `*.TTR` (uploaded to the simulator/PLC) |
| `-sl` | the assembler listing `Sysgen\<project>.lst` (addresses, expanded operands) |
| `-epub` | `.pub` – export of `{PUBLIC}` variables (needed for PUBLIC, HA and web overviews) |
| `-pub` | `SendRoot\TecoApi.pub` – export of `{PUBLIC_API}` |
| `-v` | detailed progress of the compilation (order of files) |
| `-sr` | `PlcResources.json` – memory use |
| `-log` | a log file |

Main outputs: `Sysgen\<project folder>.map` (the map of variables – the name comes from the **folder**, not from `#program`),
`Sysgen\*.mapx`/`*.mapy` (I/O inputs/outputs), `Sysgen\*.mas` (xPRO generated from ST), `*.TTR`, `.pub`.
Assembler errors have the form `[Xpro Error] FILE(column, line): …` – **mind that the column comes first**. The script
`Invoke-MosaicL.ps1 -ProjectDir <folder> -Opts @('-sl','-ttr')` saves the output to `mosaicl.out.txt` and watches a time limit.

### 3.4 Start the simulator

```powershell
& C:\path\Takt\testing\simulator\Start-F2Simulator.ps1 -Port 41700          # starts it
& C:\path\Takt\testing\simulator\Start-F2Simulator.ps1 -Port 41700 -Stop    # stops it
```

The script starts `Tecomat.exe` without the IDE (CPU description `2000_CP-2000.tfi`, series I, data in the folder `takt-f2-sim` in `%TEMP%`)
and waits until the simulator listens on the UDP port. By hand it is:

```text
Tecomat.exe /D-<data folder> /E-P<port>:A0:CI:I2000_CP-2000.tfi:D<data folder with \→| and :→?>:1Mosaic$0|
```

The simulator starts in HALT with an empty program. **Begin every upload with a fresh simulator** (stop it,
start it): an upload to a simulator where a program already runs opens the VSC2M dialog “User program update interrupts PLC current
program execution”, which waits for a manual confirmation.

### 3.5 Upload and run

In the project folder (the newest `.TTR` is uploaded):

```powershell
$vsc = 'C:\Program Files (x86)\Teco\Mosaic 2026.1\Application\VSC2M.exe'
& $vsc 127.0.0.1:41700 upload-ttr --restart cold
& $vsc 127.0.0.1:41700 getsw          # "PLC mode is RUN" is expected
& $vsc 127.0.0.1:41700 geterr last    # the last PLC error (for example a stack overflow)
```

Or `Deploy-Ttr.ps1 -ProjectDir <folder> -Plc 127.0.0.1:41700` (it checks RUN and rejects a non-local address).
Mosaic must not be connected to the simulator at the same time (it holds the programming channel).

### 3.6 Verify over EPSNET

Addresses of variables are taken from the map, they are never hard-coded. Names in the map are in upper case and correspond to the internal
names of Takt (handbook, [Names in the generated code](../../docs-web/src/content/docs/nastroje/nastroje-a-mosaic.md#names-in-the-generated-code)): the global `G_BUTTON`, a member of the program `__ROOT~CYCLES`, a nested member
`__ROOT~TOGGLE~COUNT`. The helper library of the tests is `tests/Integration/mosaic_sim.py`:

```python
import sys
sys.path.insert(0, r"C:\path\Takt\TaktCompiler\tests\Integration")
from mosaic_sim import Plc, find_map, settle

p = Plc("127.0.0.1:41700", find_map(r"C:\Work\Toggle"))   # the map from Sysgen (+ .mapx/.mapy)
p.set("G_BUTTON", True); settle()
p.check("the lamp is on", p.get("G_LAMP"))
cycles, count = p.get_many("__ROOT~CYCLES", "__ROOT~TOGGLE~COUNT")   # one query = one PLC cycle
p.finish()                                                           # RESULT: PASS / FAIL, return code
```

Published variables (`[Public]`, HA, web) have in `.pub` the names of Takt paths (`House.rooms[1].temperature`); the PUBLIC tests
take the addresses from there.

### 3.7 Restart tests

In the F2 simulator a `restart` sent in RUN ended with code 0 but did not initialize the variables – send
`halt` first. In addition `VSC2M restart` in RUN opened the dialog “Set PLC RUN”, which waits for a manual confirmation; from the command line
`plc.exe` from the same folder has proved good:

```powershell
$plc = 'C:\Program Files (x86)\Teco\Mosaic 2026.1\Application\plc.exe'
& $plc local 127.0.0.1:41700 halt
& $plc local 127.0.0.1:41700 restart hot    # warm; cold = cold
```

The simulator can reject programming commands sent right after each other (“another connection holds its programming channel”) –
wait a moment and check the result of the command. The simulator rejected the command `reset`. `VSC2M upload-ttr --restart` knows
only `cold` and `hot` (warm). After `plc.exe … halt` an upload with `hot` went through without a dialog;
right after HALT the simulator can reject it because of the occupied programming channel, so repeat it after a
while. [Run-Retention.ps1](../tests/Integration/retention/Run-Retention.ps1) does the whole procedure.

The retention test
`tests\Integration\test_retain.py` (phases `write`, `kept`, `cleared`) does not do the restart itself, and by non-retentive twins
it recognizes that the restart did not take place.

## 4. The series K (CP-1000) and L (CP-1001)

MosaicL does not compile these series and `Tecomat.exe` does not simulate them. The procedure described for K also applies to L (differences at the end
of the chapter):

1. Add the sources from `takt build` to a project in the Mosaic GUI (order `<name>.files`). For the tests of the repository
   `tests\Integration\Prepare-K.ps1 -Set C|D|E|F|G|H|I` prepares a project group (`integration-work\K_takt…\*.mpr`).
2. Compile in the GUI, turn on the option **“Mosaic PLC”** in the project (the built-in simulator; it applies to the project, again after
   switching the project), upload and set RUN.
3. The K simulator answers EPSNET on **UDP 61682** (`ident` → `Sim   K`). Tests: `tests\Integration\Test-K.ps1 -Name
   <Program> -Set <set>`, or `mosaic_sim.Plc("127.0.0.1:61682", …)`.

Differences from F2: the GUI does not make a `.TTR` for K (`upload-ttr` does not work); reading and writing over EPSNET work with Mosaic
connected too; after Mosaic disconnects, the simulator stays in HALT and `run`/`restart` over EPSNET does not help; the EPSNET response is ≈ 105 ms;
there is no cold restart between test runs (compare changes against the initial state). An open project group holds its files
– close it in the GUI before a new preparation. `.pub` is created only with the option that generates the PUBLIC file turned on (`genpub=1`, Czech „Generovat soubor PUBLIC“).

### Automatically (MosaicAuto)

`tests\Integration\Run-Integration.ps1 -Target K` does the manual steps 1–3 with the tool
MosaicAuto (`C:\path\Takt\testing\mosaic-auto`, it controls the Mosaic GUI by Win32 messages):

```powershell
.\tests\Integration\Run-Integration.ps1 -Project tests\verify\Toggle.taktproj -Test tests\Integration\test_toggle.py -Target K
```

1. `takt build --target K` to `integration-work\K_build\<name>`;
2. the group `integration-work\K_<name>.mpr` from the template `K_group` ([where to get it](../../testing/README.md)) – the project `K_D2_TON` gets the files
   in the order of `<name>.files` instead of `app.mos` and the libraries from `.taktproj`, `genpub=1` is turned on in `.plc` (the
   template has it off); if the group is open in Mosaic, MosaicAuto closes it first;
3. MosaicAuto: (starts Mosaic,) opens the group, *Build all*, saves *Messages 1* to
   `K_build\<name>\mosaic_messages.txt`, and with `-Test` Ctrl+F9 (send, *Online changes* → Send, cold restart);
   it does Ctrl+F9 only in the simulator (`connection=3`, `mosaicplc=1`, `ident` → `Sim`), otherwise the test fails;
4. `tests\Integration\prg_iomap.py` makes `Sysgen\<project>.mapx/.mapy` from the symbol table in `<project>.prg`
   (the GUI does not write X/Y maps for K; the layout rules follow the maps of MosaicL, verified by a match with the F2 map of IoImport, BOOL arrays
   and elementary variables by the experiment X10 including a run on both F2 and K) and compares
   them with the X/Y rows in the `.pub` from Mosaic – a difference stops the test. The same, read-only, for any project:
   `python tests\Integration\prg_iomap.py <project folder> --no-write` (a real CP-1000 project: 83/83 match);
5. a python test against `127.0.0.1:61682`.

Without `-Test` it only compiles. `-StartMode console` starts Mosaic by the `tscon` technique (HW key over RDP, a UAC prompt, it disconnects
RDP); the default `nokey` is enough for small projects.
The sets `Prepare-K.ps1`/`Test-K.ps1` (manual xPRO experiments) stay unchanged – without `genpub` and without `prg_iomap`.

### The series L

`Run-Integration.ps1 -Target L` (and `Run-All.ps1 -Target L` and `probes\Run-StNaNProbe.ps1 -Target L`) uses the template
`L_group` ([where to get it](../../testing/README.md)): a CP-1001 project with the central unit only, `CPM = 10`,
addresses `127.0.0.1`. The template of the series K cannot be switched – Mosaic keeps the CPU type of the project and returns `CPM` in `.mak`. The built-in
simulator identifies itself as `Sim   L`. The working folders have the prefix `L_` instead of `K_`.

* After a run-time error of the PLC (stack overflow) the simulator often does not accept another program – close Mosaic and start it again.
* `VSC2M geterr` does not answer on this simulator; Mosaic shows the error stack (*PLC errors...*).
* Arithmetic with infinities and `float` overflow give different results on a real CP-1001 than in this simulator
  ([overview](../../docs/developers/platform.md#real-numbers-nan-and-infinities)).
* A real CP-1001 behaves differently with NaN than this simulator (D-062) and the code of Takt follows the real one. Tests
  in the K and L simulators therefore do not judge checks that depend on a comparison with NaN (`mosaic_sim.py`, lines `SIMDIFF`).
* Between the questions about sending and restart, Mosaic 2026.1 sometimes shows another window for a short time; MosaicAuto can end on it
  with the Windows error “Invalid window handle” (in Czech `Neplatný popisovač okna`). Repeat the test after the dialog closes. MosaicAuto leaves an error window after the start open until
  the time limit of 120 s, even if the PLC failed at once.

## 5. Common problems

| Symptom | Cause / solution |
|---|---|
| MosaicL hangs at 100 % CPU without output | `CONFIG.ST` (or `.plc`) does not end with CRLF |
| An ST file “gets lost”, the error comes only in the MCF (`Keyword PROGRAM expected`) | the ST file has LF line ends – convert it to CRLF (`takt build` does it by itself for `iecSources`) |
| `Forbidden or unknown symbol` at the end of ST | the last line is without CRLF |
| `[Xpro Error] … unknown POU name 'X'` | a library that another library depends on is missing (`{LIBRARY="…"}` in `.mlb`) – add `#uselib` |
| `jump to undefined label …__InstanceInit__` | a call of an FB initialization that does not exist (Takt calls it only by `__DECL`) |
| an unknown symbol / a forward reference between files | the sources are not in the order of `<name>.files` |
| there are old `NAME$n.mas` in `Sysgen` | Mosaic does not clean `Sysgen` – take the newest files, or delete the folder |
| the VSC2M dialog “User program update interrupts…” | the simulator already runs a program – stop it and start a fresh one |
| `getsw` reports HALT right after an upload (K) | wait a moment and check the state again |
| elements of a BOOL array in a structure have a strange address in the map | an error of the Mosaic map (BOOL member arrays); `mosaic_sim.parse_map` corrects it, the code addresses correctly |
| two values read separately “do not match” | each query can catch another cycle – read with `get_many` |
