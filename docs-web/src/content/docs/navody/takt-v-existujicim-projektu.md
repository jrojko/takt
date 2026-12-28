---
title: Takt in an existing Mosaic project
slug: takt-v-existujicim-projektu
description: How to add Takt to a finished ST program and convert it piece by piece without breaking it.
sidebar: { order: 70 }
related: [spoluprace-s-iec, symboly-a-io, nastroje-a-mosaic, nasazeni-na-plc, platformy-plc]
diagnostics: [TK0100, TK2041, TK4010, TK4018, TK5012, TK9001]
sources: [examples/07-mixed-takt-st/Export.takt, examples/09-library-for-st/Library.takt, examples/09-library-for-st/Library_user.st, examples/CP1001Projects/Project1TaktLib/README.md]
---

You do not have to rewrite a working ST program all at once. Takt and ST can run side by side in one project, and you can convert, say, a single function block. There is no automatic conversion from ST to Takt; you rewrite each part yourself.

## Choose an approach

Decide according to who controls the cycle.

| Approach | The cycle is controlled by | Suitable when |
| --- | --- | --- |
| **A. Library:** ST calls Takt components | the existing ST program | You are starting. The change is small and easy to revert. |
| **B. Application:** Takt calls the existing ST programs | Takt | Most of the logic is already in Takt and the rest is to stay in ST. |
| **C. Takt only** | Takt | ST is no longer needed. |

The usual path is A → B → C. You can back out of approach A at any time by making ST call the original block again.

In both mixed modes, Takt can use [IEC library blocks](/spoluprace-s-iec/), such as `TON`, and global variables from ST.

## Prerequisites

- A backup of the whole project and a program that builds without errors in its present form.
- A list of the inputs, outputs and behavior of the part you are converting. Without it you cannot tell whether the new version does the same thing.
- The [tools from the installation](/instalace-nastroju/), preferably including TaktBridge.

## A. A Takt component called from ST

This type counts rising edges in steps of two and stops at ten. The `[IecExport]` attribute turns it into a function block for ST:

```takt verify=full
[IecExport]
type EdgeCounter
{
    in bool pulse;
    out int count;
    int step = 2;
    bool last;

    void Takt()
    {
        if (pulse && !last && count < 10)
            count += step;
        last = pulse;
    }
}
```

In ST you use it like any other block:

```text
PROGRAM prgUser
  VAR
    fbCounter : EdgeCounter;
  END_VAR
  fbCounter(pulse := gPulse);
  gCount := fbCounter.count;
END_PROGRAM
```

Procedure:

1. Create a `.taktproj` without any `program`. Such a project is a library, and Takt does not create a cycle in it.
2. Run `takt build`. It creates `<name>.decl.mos` and `<name>.iec.st` with the declaration of the block.
3. Add them to the Mosaic project **before** the ST files that use the block. `<name>.mos` or the `.takt` sources belong after them.
4. In ST, replace the call of one original block with the new one. Do not change the `.mcf` task configuration.
5. Build, try it in the simulator and compare it with the original behavior.

**Expected result:** the program runs in its original task and the rest of the ST has not changed. Complete examples are in the repository in `examples/09-library-for-st` and `examples/CP1001Projects/Project1TaktLib`.

| Limitation | Consequence |
| --- | --- |
| Only `in` and `out` ports of built-in types. | Pass a structure member by member. |
| An exported type must not contain another Takt component or a method with a local array. | The compiler rejects it (error [TK9001](/diagnostika-taktu/#tk9001)). You may call helper functions. |
| Call an exported type from a single task only. | Two tasks would overwrite the shared memory for parameters. The compiler does not detect this. |
| ST also counts toward the call depth. | Takt adds one level. Just below the limit it warns (warning [TK4018](/diagnostika-taktu/#tk4018)), above it the build is rejected (error [TK4010](/diagnostika-taktu/#tk4010)). |
| The project has no `program`. | You cannot use `iecPrograms` (error [TK0100](/diagnostika-taktu/#tk0100)) or `webViews` (error [TK5012](/diagnostika-taktu/#tk5012)). |
| `rising` and other detectors of changes and time cannot be used in an exported type. | The compiler rejects them (error [TK2041](/diagnostika-taktu/#tk2041)). Remember the previous state yourself, as `last` does here, and use `TON` for time. |

## B. Takt controls the cycle and calls ST

When the `.taktproj` contains a `program`, Takt creates the main process `P 0`. List the remaining ST programs in the project:

```json
"iecSources": ["Old.st"],
"iecPrograms": ["prgOld"]
```

1. In the `.mcf` task configuration, remove the programs that Takt now calls. Otherwise the main cycle would be created twice or a program would run twice per cycle.
2. Every program in `iecPrograms` must be declared in one of the files in `iecSources`.
3. Build and check the order: in each cycle the Takt program runs first, followed by the ST programs in the given order.

From `iecSources`, Takt also knows the global variables, structures and function blocks of ST. You can read and change the variables directly by name and create an instance of a block in the same way as of a library block. ST, on the other hand, does not see Takt variables; pass them through a global variable declared in ST.

An example is in `examples/07-mixed-takt-st`.

## Gradual conversion

1. **Start at the edge.** Choose a block with clear inputs and outputs and no ties to the rest of the program.
2. **Rewrite it as a component** and wire it using approach A. For now, leave inputs and outputs to ST.
3. **Compare both versions.** In the simulator, let the old and the new block run on the same inputs and watch whether the outputs differ. Only one of them may write to a PLC output.
4. **Delete the old block** only after verification on the PLC.
5. **Repeat** until only calls of components remain in ST. Then move on to approach B: move the wiring to `program` and leave in ST only what you do not want to convert.
6. **Inputs and outputs:** replace them with names from the [IOConfigurator](/symboly-a-io/). The compiler then checks the wiring.

What to watch for when rewriting:

- ST converts between numeric types more freely. In Takt, write a narrowing or a change of sign [explicitly](/typove-konverze/).
- Positions in strings start at one in ST and [at zero](/retezce-kodovani/#rewriting-from-st) in Takt.
- Do not move `retain` variables between ST and Takt during operation. A change of declarations can destroy the stored values.
- Do not count time in cycles. Use the [time functions](/casovani-v-praxi/).

## How to check that the conversion broke nothing

Compare the behavior on the same list of situations as at the beginning and add those that people forget: a start with the button held, a warm restart and a sensor failure. Then follow the [upload guide](/nasazeni-na-plc/) and keep the backup of the original project.
