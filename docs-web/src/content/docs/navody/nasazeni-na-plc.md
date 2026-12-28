---
title: Preparing and uploading to a PLC
slug: nasazeni-na-plc
description: From the simulator to a real Foxtrot step by step, with what each step changes in the PLC.
sidebar: { order: 40 }
related: [simulator-a-hledani-chyb, symboly-a-io, takt-v-existujicim-projektu, platformy-plc, takt-automation, web-na-plc]
diagnostics: [TK0100, TK5021]
sources: [docs/developers/takt-automation.md, TaktCompiler/docs/io-import.md, docs/developers/platform.md, examples/CP1001Projects/Project1Takt/Project1Takt.takt]
---

The program from the [first project](/prvni-projekt/) toggles a variable. Now you will connect it to a real button and output and upload it to a PLC. We assume a test PLC whose wiring you know, in a place where a sudden change of an output endangers nobody.

:::caution[Uploading stops the running program]
While the upload is in progress, the PLC does not control anything. Outputs may change state and the restart may reset all variables. For equipment in operation, first work out what will happen to every output, and have it watched by a person who can switch the equipment off safely.
:::

## Prerequisites

- A program verified [in the simulator](/simulator-a-hledani-chyb/).
- A Mosaic project for the exact type of central unit, with its hardware set up.
- A backup of the project currently running in the PLC. It is your way back; do not rely on getting the sources out of the PLC.

## 1. Choose the target

In `.taktproj`, set `target` according to the PLC series: `F2` for Foxtrot 2, `K` for CP-1000, `L` for CP-1001. The type of central unit in the Mosaic project must match; Takt does not change it. The differences between the series are described in [Target platforms](/platformy-plc/).

**Nothing changes in the PLC.**

## 2. Connect an input and an output

In the Mosaic IOConfigurator, name the input and the output you use, for example `Button` and `Lamp`. In `.taktproj`, give the folder of its configuration:

```json
"ioConfig": "../MyProject/IOConfigurator"
```

Check that Takt sees the same names and the correct direction. In the listing, an input has `in` and an output has `out`:

```powershell
takt io FirstCycle.taktproj
```

In the program, then use the names under `IO` instead of the test variables:

```takt verify=fragment
if (rising(IO.Button))
    IO.Lamp = !IO.Lamp;
```

A name that does not exist, a write to an input and a duplicate name are all found by `takt check`. Details are in [Symbols and I/O](/symboly-a-io/).

**Nothing changes in the PLC.** The compiler does not check the wiring of the terminals, though; the name `Lamp` on the terminal of a pump is fine as far as it knows.

## 3. Build

1. Run `takt check` and `takt build`, or build the project directly in Mosaic with [TaktBridge](/nastroje-a-mosaic/#direct-builds-with-taktbridge).
2. In Mosaic, use **Build all**. The build must finish without errors.
3. If the project has a web, an export for Home Assistant or a `<name>.layout.json` file, `takt mosaic-verify` must pass as well. With TaktBridge it runs by itself. If the layout does not match, do not upload the program (error [TK5021](/diagnostika-taktu/#tk5021)).

**Nothing changes in the PLC.**

## 4. Decide on the restart

| Restart | What happens to variables | When to choose it |
| --- | --- | --- |
| Cold | All return to their initial values, including `retain`. | The first upload and a change of `retain` declarations. |
| Warm | `retain` stays, the others are set again. | An ordinary update when `retain` does not change. |
| No restart | Nothing is set, and the values of the old program stay in memory at the addresses of the new one. | Do not use it for a new Takt program. |

After a change of `retain` declarations, do not rely on values being preserved, not even for variables that stayed the same. Write down important values beforehand. Do not use an **online program change** for Takt; its effect on the state of components has not been verified.

## 5. Upload

### From Mosaic

Connect to the PLC, check the address and the unit type, and upload the program in the usual way. If the project has automatic sending of files to the PLC turned on, Mosaic also transfers the contents of `SendRoot`, that is, the web and the catalog.

### With TaktAutomation

For the CP-1001, the command line can upload as well. It refuses any other series.

1. In `%LOCALAPPDATA%\TaktAutomation\settings.json`, add by hand the address of the PLC to which the tool may upload. The address in the example is made up:

```json
{ "schemaVersion": 1, "plc": { "allowedTargets": ["192.0.2.22:61682"] } }
```

2. Open the project in Mosaic, turn on communication with the PLC in it and check the target. The command only reads:

```powershell
TaktAutomation plc status
```

3. Build and take the `buildId` from the output:

```powershell
TaktAutomation build --all
```

4. Upload exactly this build:

```powershell
TaktAutomation plc deploy <buildId> --target-address 192.0.2.22 --restart cold --method standard
```

The tool refuses any build other than the last successful one, an address outside the list, a PLC of a different type and a project with online changes enabled. The full description is in [TaktAutomation](/takt-automation/#physical-plc).

**What changes in the PLC:**

| What | Change |
| --- | --- |
| Program | Replaced as a whole. The original does not stay in the PLC. |
| Control | Stopped during the upload, then the chosen restart takes place. |
| Variables | According to the restart table. |
| Files from `SendRoot` | Files of the same name in the PLC are overwritten. The others stay. |

## 6. Verify

1. The PLC is in **RUN** mode and reports no error.
2. The cycle time has a sufficient margin below the limit set in the project. The PLC stops a program that exceeds the limit.
3. Pressing the button toggles the output; holding or releasing it does not change it.
4. After the power is turned off and on, the PLC returns to the state you expect. Try this before you leave the equipment.

Neither a real Foxtrot 2 nor a CP-1000 has been tried yet, see [Compatibility](/kompatibilita/). Test all the more carefully on them.

## How to go back

Open the backup of the previous project, build it and upload it in the same way with a cold restart. If a web or Home Assistant belongs to the program, upload the files from its `SendRoot` too; otherwise the clients report a different revision and write nothing.

The next step is [your own web on the PLC](/web-na-plc/).
