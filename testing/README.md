# Test helpers

| Folder | What it is for | Needs |
| --- | --- | --- |
| `simulator` | a Mosaic project from finished sources, compilation in MosaicL, the standalone Foxtrot 2 simulator, upload and reading over EPSNET | Mosaic 2026.1, PowerShell, Python 3 |
| `mosaic-auto` | control of the Mosaic window for tests of the K and L series in the built-in simulator | Mosaic 2026.1, Python 3 with the packages `pywin32` and `psutil` |
| `m1tool` | a test hook for the TaktAutomation tests, built by `build.cmd` | Visual Studio with C++ for x86 |
| `vscode` | tests of the extension in isolated VS Code profiles (`npm run test:host`) | VS Code, the built compiler |

`New-MosaicFixture.ps1` creates a working copy of a project group, see the [description](README-fixture.md).

## Templates for the K and L series

MosaicL does not compile these series, so the tests use a project group created in Mosaic. The templates are not in the repository because they contain files of a Mosaic installation. The variable `TAKT_MOSAIC_TEMPLATES` gives the folder with them:

- `K_group.mpr` and `K_group/` with the projects `K_D2_TON`, `K_E1_CAI` and `K_C1_MIX` for the CP‑1000. The projects `K_D2_TON` and `K_C1_MIX` include `app.mos`, `K_E1_CAI` includes `oo.mos`, and `K_C1_MIX` also includes `lib.ST` before `app.mos`.
- `L_group.mpr` and `L_group/` with the project `L_APP` for the CP‑1001, which includes `app.mos`.

The projects must be set to the built-in simulator (`connection=3`, `mosaicplc=1`).

The repository must not be in a hidden folder such as `AppData`: the dialog of Mosaic does not show it and the test cannot open the project. Close Mosaic before the test, otherwise `mosaic-auto` connects to the running one.

## VS Code with Mosaic

`npm run test:host` needs no Mosaic. Four more cases of `vscode/vscode-smoke.cjs` drive a real one through the extension; they run only when named, one after another:

| Case | Project | What it does |
| --- | --- | --- |
| `simulator-k` | `examples/vscode/Simulation`, ST only | build, an error in the source and its fix, run, HALT and RUN in the K simulator |
| `foxtrot-2` | `Simulation` switched to Foxtrot 2, without TaktAutomation | build, an error and its fix with MosaicL |
| `simulator-takt` | `examples/vscode/TaktToggle` | the same with Takt |
| `plc` | the template `L_group` with the sources of `TaktToggle` and the address in `TAKT_TEST_PLC` | the same build and error, then a refused and confirmed upload to a dedicated CP-1001 with a cold restart, a refused HALT, HALT and RUN with every restart |

```powershell
$env:TAKT_TEST_MOSAIC = "<Application folder of a Mosaic for tests>"
$env:MOSAIC_TEST_WORK = "<folder in hooks.allowedRoots>"
node testing\vscode\vscode-smoke.cjs foxtrot-2 simulator-k simulator-takt
```

`TAKT_TEST_AUTOMATION` with the path of `TaktAutomation.exe` tries a new build that is not published; without it the tests take the one that the Bridge of the Mosaic uses.

The Mosaic needs an installed Bridge and a local console session. Close it before the test and back up `HKCU\Software\Teco`. TaktAutomation does not control the L simulator, so there is no case for it. The case `plc` needs `TAKT_MOSAIC_TEMPLATES`, replaces the program in the PLC and also needs its address in `plc.allowedTargets`. The copies of the projects stay in `MOSAIC_TEST_WORK`.

## Physical PLC

No test has the address of a PLC filled in. The scripts `pilot_cp1001*.py` and tests with the option `--physical` need the variable `TAKT_TEST_PLC` with the address of a dedicated test PLC.
