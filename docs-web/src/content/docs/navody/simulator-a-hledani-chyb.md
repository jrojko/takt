---
title: Running in the simulator and finding errors
slug: simulator-a-hledani-chyb
description: How to run the first program in the simulator, read compiler messages and find an error that the compiler cannot see.
sidebar: { order: 30 }
related: [prvni-projekt, prvni-cykly-plc, diagnostika-taktu, reseni-problemu, vscode, takt-automation]
diagnostics: [TK1002, TK2001, TK4004]
sources: [examples/handbook/FirstCycle.takt, examples/vscode/TaktToggle/README.md, testing/README.md, TaktCompiler/docs/mosaicl-and-simulator.md]
---

You will now run the program from the [first project](/prvni-projekt/) without a PLC and learn to tell three kinds of errors apart: those that Takt finds, those that Mosaic finds, and those that nobody finds because the program is written correctly but does something other than it should.

## Prerequisites

- Finished `FirstCycle.takt` and `FirstCycle.taktproj`; `takt check` ends with `check: OK`.
- Mosaic 2026.1.
- For running from VS Code, also the tools from steps 4 and 5 of the [installation](/instalace-nastroju/).

## 1. Choose a simulator

Each PLC series has a different simulator. Choose the one that matches the PLC you are writing the program for.

| Series | Simulator | Building in Mosaic |
| --- | --- | --- |
| Foxtrot 2 (`F2`) | the separate program `Tecomat.exe`, part of Mosaic | in the Mosaic window and with the `MosaicL.exe` command |
| CP-1000 (`K`), CP-1001 (`L`) | the **Mosaic PLC** simulator built into Mosaic | in the Mosaic window only |

A simulator does not verify the wiring, the timing of real inputs or the cycle time. It also behaves differently in a few edge cases, for example when [comparing with NaN](/platformy-plc/#real-comparisons-and-nan).

## 2. Run the program

Choose one of three ways. The result is the same.

### In the Mosaic window

Follow [step 4 of the first project](/prvni-projekt/#4-build-and-try-it-in-mosaic).

### From VS Code

This way is for the K and L series. The repository contains a prepared project `examples/vscode/TaktToggle` for the CP-1000 and the built-in simulator. It contains the [Toggle component](/komponenta-toggle/) and a cycle counter `DemoCycles`.

1. Copy the `TaktToggle` folder among your projects and in `takt.automation.json` set `run` to the absolute path of your `takt.exe`.
2. Allow the folder with `TaktAutomation allow-root`, unless it is allowed already.
3. In VS Code, open `TaktToggle.code-workspace`, confirm that you trust the folder and click **Run in Simulator** in the status bar.

The [Takt Workbench](/vscode/) extension starts Mosaic, builds the project, uploads it to the simulator with a cold restart and confirms the RUN mode. A growing counter tells you that the program is really running:

```powershell
TaktAutomation simulator read G_DemoCycles
```

Run the command twice. The second value must be higher.

### From the command line for Foxtrot 2

The repository contains scripts that create a test project, build it and upload it to a local simulator without the Mosaic window. The upload script refuses any address other than `127.0.0.1`. Run them from the root of the repository in Windows PowerShell. The first command allows scripts, which Windows PowerShell otherwise does not run, and it holds only for the open window:

```powershell
Set-ExecutionPolicy -Scope Process Bypass -Force
takt build examples\handbook\FirstCycle.taktproj -o C:\Work\first-f2
.\testing\simulator\New-TestProject.ps1 -Dir C:\Work\first-f2 -Sources FirstCycle.mos -Name FirstCycle
.\testing\simulator\Invoke-MosaicL.ps1 -ProjectDir C:\Work\first-f2 -Opts '-sl','-ttr'
.\testing\simulator\Start-F2Simulator.ps1
.\testing\simulator\Deploy-Ttr.ps1 -ProjectDir C:\Work\first-f2 -Plc 127.0.0.1:41700
```

The build must end with the line `EXITCODE=0` and the upload with the word `(RUN)`. The addresses of the variables are in the map, here `G_BUTTON` at `R 0.0` and `G_LAMP` at `R 0.1`:

```powershell
Select-String -Path C:\Work\first-f2\Sysgen\*.map -Pattern 'G_BUTTON|G_LAMP'
```

Press the button by writing a one to bit 0, then read byte `R0`. The helper client needs Python 3:

```powershell
python .\testing\simulator\epsnet_test.py 127.0.0.1:41700 writeb R 0 0 1
python .\testing\simulator\epsnet_test.py 127.0.0.1:41700 read R 0 1
```

The output `03` means that the button is pressed and the lamp is on. After release (`writeb R 0 0 0`), `02` remains: the button is up and the lamp stays on. Stop the simulator with `.\testing\simulator\Start-F2Simulator.ps1 -Stop`.

## 3. An error that Takt finds

In a copy of the program, try writing a comparison instead of an assignment:

```takt verify=full expect=TK4004
global bool button;
global bool lamp;

program
{
    [Cycle]
    void Takt()
    {
        if (rising(button))
            lamp == !lamp;
    }
}
```

```text
FirstCycle.takt(10,13): error TK4004: only an assignment, increment, decrement or a call can be used as a statement
```

Read the message from the left: file, line and column, severity, code and description. A comparison by itself changes nothing, so the compiler does not allow it as a separate statement (error [TK4004](/diagnostika-taktu/#tk4004)). Correct `==` to `=`.

Other common errors in this program:

| Code | What the compiler finds |
| --- | --- |
| `Lamp = !lamp;` | Letter case matters; the name `Lamp` does not exist (error [TK1002](/diagnostika-taktu/#tk1002)). |
| `lamp = 1;` | A number is not a logical value; `true` belongs here (error [TK2001](/diagnostika-taktu/#tk2001)). |

Always fix the first error and repeat the check; the others are often only its consequence. With an error, `takt build` creates no file. But `out` may still contain the result of an earlier successful build, so do not carry it over to Mosaic by mistake.

## 4. An error that only Mosaic finds

When `takt build` succeeds and Mosaic still reports an error, the cause is usually in the Mosaic project: a missing source, the wrong order or a different library. Compare the list of project sources with `<name>.files`. Do not edit the generated file; the next build overwrites it. Specific symptoms are covered in [Troubleshooting](/reseni-problemu/).

## 5. An error that nobody finds

This program is written correctly, yet it does not work as it should:

```takt verify=full
global bool button;
global bool lamp;

program
{
    [Cycle]
    void Takt()
    {
        if (button)
            lamp = !lamp;
    }
}
```

In the simulator, the lamp flickers after a press, and after release it stays on or off at random. The way to find the cause is always similar:

1. **Say exactly what you expect.** "One press changes the lamp once."
2. **Find a value that contradicts it.** Add a counter `global int changes;` and increment it next to the change of the lamp. After one press it should be 1, but it keeps growing as long as you hold the button.
3. **Ask how many times the line runs.** `Takt()` runs in every cycle and `button` is `true` the whole time.
4. **Fix the cause and repeat the same experiment.** With `rising(button)`, the counter increases once.

In Mosaic, look for variables under their generated names: `global int changes` is `G_changes`, the program member `toggle.count` is `__root~toggle~count`. The complete list is in [Names in the generated code](/nastroje-a-mosaic/#names-in-the-generated-code). You cannot step through Takt lines; Mosaic steps through the generated xPRO.

## How to tell that you are done

- The program is in RUN mode.
- The sequence press, hold, release and second press gives the values from the [table in the first project](/prvni-projekt/#4-build-and-try-it-in-mosaic).
- You can find `G_lamp` in the map or in the debugger.

The next step is [uploading to a PLC](/nasazeni-na-plc/).
