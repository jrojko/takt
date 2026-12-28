---
title: Glossary of Takt and PLC terms
slug: slovnik
description: A practical glossary of terms from Takt, Foxtrot and Mosaic.
sidebar:
  order: 90
related: [zkratky-taktu, komponenty-a-porty, procesni-atributy, spoluprace-s-iec, deklarace-a-inicializace, cyklus-a-reaktivita]
implementation: [generovani-xpro]
---

Looking for the meaning of **IR**, **I/O** or **xPRO**? Open the separate [list of abbreviations and formats](/zkratky-taktu/). In the web handbook, every known abbreviation in running text has a short tooltip: hover over it, or open it with a click or a tap.

## Running the controller

| Term | What it means in practice |
| --- | --- |
| PLC and Tecomat Foxtrot | A PLC is a programmable logic controller. **Tecomat Foxtrot** is the family of controllers for which Takt generates output. |
| Mosaic | The Teco development environment. It compiles the resulting project, simulates it and uploads it to the controller. |
| Compilation target | A Takt profile (`F2`, `K`, `L`) that selects the supported instructions and limits. It is not a command to upload the program. See [target platforms](/platformy-plc/). |
| Simulator | A simulated Mosaic target. It lets you check the logic without physical inputs and outputs, but does not replace a test on the actual PLC. |
| PLC cycle | A regular pass through the main process. Its length can vary. A `for` loop inside a method does not by itself move on to the next cycle. |
| PLC process | A Foxtrot unit of execution, such as the main cycle P0 or a restart process. A process attribute assigns a method to a chosen process. See [process attributes](/procesni-atributy/). |
| Program hook | A place called by the generated Takt program, such as `[Startup]` after initialization or `[CycleStart]` in the wrapper of the main cycle. It is not the same as a separate native process. |
| I/O image | The values of inputs and output commands that the ordinary cyclic program works with. An overwritten output image is no proof that the physical device has changed. See [wiring a component](/zapojeni-komponenty/). |
| Watchdog | Supervision of the run time; a cycle that takes too long, for example because of waiting in a loop, can stop the program. See [PLC limits](/platformy-plc/). |

## Restarts and keeping state

### Warm restart

The program starts again, but **retentive values are deliberately not initialized again**. Ordinary state is initialized, so a warm restart neither continues from an unfinished statement nor preserves all variables. In Takt it corresponds to process P62 and the `[WarmRestart]` attribute. For example, a stored piece count can survive, but an ordinary "waiting for the sensor" flag has to be established again. See [retentive declarations and their verification in the simulator](/deklarace-a-inicializace/) and [Takt processes](/procesni-atributy/).

### Cold restart

The program starts with a new initialization which, unlike a warm restart, also covers retentive data. In Takt it corresponds to process P63 and the `[ColdRestart]` attribute. Do not confuse it with the first ordinary cycle after initialization, nor with the `[Startup]` hook.

### Retentive data

Selected values are meant to survive a warm restart. Supported declarations use `retain` for this purpose. What survives a power failure or the upload of a changed program is a different question: it depends, among other things, on the target and on how values are restored.

:::caution[A warm restart is not a backup]
When you change a program, especially on a Foxtrot CP‑10xx, check that the layout of the retentive variables has not shifted. After recompilation, the value preserved at the same address may belong to a different variable. Foxtrot 2 uses a different mechanism that restores values by name. Details (in Czech): [Teco on preserving data when the program changes](https://support.tecomat.cz/dotaz/lze-prehrat-program-tak-aby-nedoslo-k-poskozeni-dat) and [Teco on RETAIN in the first-generation Foxtrot](https://support.tecomat.cz/dotaz/zalohovani-retain-ve-foxtrot-v1).
:::

## Parts of a program

| Term | What it means in practice |
| --- | --- |
| Component / instance | A `type` describes state, methods and ports. An instance is one particular use of the type, with its own data and wiring. |
| Root program | The optional single `program` declaration in a project. It composes instances and defines the entry points into processes. |
| Port / binding | A port is a named, typed place through which a component communicates. A binding says which stored value or instance the port uses. A port is not necessarily a physical terminal. |
| Interface | A set of method and event signatures with no stored state of its own. The caller does not need to know the concrete type of the device. |
| Reference | A link to the original stored value or instance, not a new copy. The rules differ for a local reference, a port and an array of references. See [references in the language](/reference/). |
| Aggregation | One value computed from several elements. For example, `any(lamps.IsOn())` finds out whether at least one lamp is on. |
| Group adapter | A connection created by the compiler that lets you pass a whole array as a single interface. Distinguish it from a direct statement on an array. |
| Edge / level | A level lasts, for example a pressed button. An edge is a transition between observed samples; not every physical change has to be captured. |
| Synchronous event | `emit` runs the connected handlers during the same call. It does not send a message to a queue for the next cycle. |
| Implicit state | Memory added by the compiler, for example for `rising`, so that there is something to compare the new sample with. It belongs to one particular place in the source and one instance. |

## Compilation and output

| Term | What it means in practice |
| --- | --- |
| Diagnostic | A compiler message with a `TK…` code, such as an error or a warning. The original wording and an explanation are in the [catalog](/diagnostika-taktu/). |
| Parser | The part of the compiler that turns the source text into a tree of the program. It does not yet decide whether a combination of types makes sense. |
| Binding (compiler) | Looking up names, determining types and checking the rules of the language. It is not the same as a port binding in a program. |
| Lowering | The conversion of a type-checked program into simpler steps. For example, `foreach` becomes a pass with a counter and jumps. |
| Backend | The part of the compiler that creates code for a particular target from the intermediate steps. In Takt its target notation is xPRO. |
| xPRO | A low-level source for Mosaic. Between Takt and the program uploaded to the PLC there is still compilation and linking in Mosaic. See [generating xPRO](/generovani-xpro/). |
