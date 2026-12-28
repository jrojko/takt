---
title: Takt
description: A practical handbook of the programming language for the Tecomat Foxtrot PLC.
template: splash
hero:
  title: Takt
  tagline: A programming language for the Tecomat Foxtrot
---

## What Takt offers

To control a machine, it is not enough to write a condition that turns on an output. You also need to know where the condition gets its inputs, who may change the output and **when** the logic in the PLC is executed. As soon as you use the same part of the control a second time, you want to change its wiring, not copy code and rename global variables.

Takt combines a notation close to C# with a component model made for a PLC. A component keeps its state, has methods and exposes **typed ports**. The root program puts instances together, connects their ports declaratively and determines where the logic runs. In doing so, you use the actual Foxtrot processes, not a parallel scheduler of its own inside the language.

### Logic separately, wiring separately

The level monitor knows neither a particular input nor output of the device. The compiler checks the types and direction of the bindings; the place of connection is visible in the declaration of the instance. The example uses global variables, so it can be compiled even without physical I/O.

```takt source=examples/handbook/LevelAlarm.takt
```

[Components](/komponenty-a-porty/) · [Typed ports and bindings to I/O](/typovane-porty-a-io/) · [The practical example Toggle](/komponenta-toggle/)

**[Controlling the lighting of a house](/rizeni-osvetleni-domu/)** shows the same principle in a larger application: buttons, relays, timing and the relations of the lights are set in declarations. It compares a complete solution in classic ST and in Takt, and shows why the main loop does not have to be rewritten when the wiring changes.

### Restart and the ordinary cycle have different roles

Here the counter is reset on a cold restart and then increases once per cycle. The attribute belongs to a method of the root program. It does not mean that time in seconds can be obtained by counting passes.

```takt source=examples/handbook/RestartCounter.takt
```

[Process attributes](/procesni-atributy/) · [Time base and reactivity](/cyklus-a-reaktivita/)

### A device described once for both the web and Home Assistant

A component type declares its properties, for example the state of a light or the position of a blind. The selection of an instance determines whether the device appears on the web, in Home Assistant or in both. Takt prepares the common data and commands; the HA integration can download the catalog directly from the PLC and refresh the entities after a change of the program. [Your own web on the PLC](/web-na-plc/) · [Devices in Home Assistant](/home-assistant-v-praxi/) · [Attributes and access to PLC values](/export-web-a-ha/)

### From source code to the PLC

**Takt → xPRO → Mosaic → Foxtrot.** The Takt compiler checks types and wiring and generates source files for Mosaic. The final compilation, simulation and upload to the PLC still belong to Mosaic. Takt does not replace IEC 61131‑3: it can use IEC libraries and symbols, and ST code can keep running next to it. [Interoperability with IEC](/spoluprace-s-iec/)

## How to work with the handbook

The **practical guides** lead you step by step from the installation to a finished application. **Takt in practice** explains when and why to use the individual constructs. The **language reference** and **Tools** serve for looking up exact rules, commands and options; the examples in them are therefore often just excerpts.

Syntax diagrams are read from the entry on the left to the exit on the right. White rounded boxes contain literal notation, for example `then` or a comma. Green square boxes name parts that are filled in according to the description or another diagram, for example `source` and `count` in the notation `repeat(source, count)`. Branches show alternatives, a path around a box means leaving it out, and a loop means repetition. Names marked as code in the text correspond to the labels in a diagram or example.

## How to read TKxxxx messages

`TK` and four digits denote a particular message of the Takt compiler. The digits alone do not say whether it is an error or a warning. The compiler prints the severity separately: an **error** stops the build, after a **warning** compilation can continue.

The handbook first describes what causes the message; its severity and a clickable code then follow in parentheses. For example: the number `300` does not fit in a variable of type `byte` (error [TK2004](/diagnostika-taktu/#tk2004)). After clicking, you will find the original wording, an explanation and, if needed, a suggested correction. You can also enter a code from the compiler output in the search or find it in the [catalog of diagnostics](/diagnostika-taktu/).

## Where to go next

The guides keep using the same small program, so you can go through them in order.

| I want to | Chapter |
| --- | --- |
| Find out whether it will work with my PLC and Mosaic | [Compatibility](/kompatibilita/) |
| Prepare the computer | [Installing the tools](/instalace-nastroju/) |
| Write and compile a first program | [First project and compilation](/prvni-projekt/) |
| Run it without a PLC and find an error | [Simulator and debugging](/simulator-a-hledani-chyb/) |
| Upload a program to a PLC | [Preparing and deploying to a PLC](/nasazeni-na-plc/) |
| Control devices from a browser | [Your own web on the PLC](/web-na-plc/) |
| Have devices in Home Assistant | [Devices in Home Assistant](/home-assistant-v-praxi/) |
| Add Takt to a finished ST program | [Takt in an existing project](/takt-v-existujicim-projektu/) |
| Learn the language | [Takt in practice](/takt-v-praxi/), for those who know C# [the main differences](/rozdily-od-csharp/) |
| Look up a rule of the language | [Language reference](/lexikalni-stavba/), [what the language does not have](/omezeni-jazyka/) |
| Look up a command, option or setting | [Tools](/nastroje-a-mosaic/) |
| Solve an error | [Troubleshooting](/reseni-problemu/), [catalog of diagnostics](/diagnostika-taktu/) |
| Understand how the compiler works | [Implementation](/architektura-prekladace/) |

[Glossary](/slovnik/) · [Abbreviations](/zkratky-taktu/) · [Formal grammar](/formalni-gramatika/) · [Machine-readable index of topics](/generated/temata.json)
