---
title: "Takt for C# programmers"
slug: rozdily-od-csharp
description: Similar notation, but a different execution model, types and memory handling.
sidebar:
  order: 91
related: [komponenty-a-porty, retezce-kodovani, typove-konverze, procesni-atributy, spoluprace-s-iec]
implementation: [pamet-a-platformy]
---

Simple Takt is easy to read if you know C#. Carrying over its execution model, however, is not a good idea. Takt runs on a PLC, and your methods are called by the PLC process scheduler.

| What you expect in C# | What to check in Takt |
| --- | --- |
| A `Main` entry point or top-level statements | The root `program`, typically with a cyclic `Takt()` method or an explicit [process attribute](/procesni-atributy/). |
| An object created with `new`, a managed heap | [Components](/komponenty-a-porty/) and their instances with typed, declaratively wired ports. Do not picture an object on the CLR heap. |
| `string` as a sequence of UTF-16 units | [`string[N]`](/retezce-kodovani/) with a capacity in bytes. The encoding of a literal does not mean continuous transcoding of text at run time. |
| Data structures of the .NET standard library | The types and [arrays](/pole/) available in Takt. The limits also depend on the PLC target. |
| Assignment inside an expression | Assignment is a statement. Prefix and postfix [increment and decrement](/inkrementace-dekrementace/), on the other hand, can be used in an expression where their operand allows it. |
| Calls to shared .NET libraries | [Interoperation with IEC](/spoluprace-s-iec/) is governed by symbols and the Mosaic project, not by the CLR. |
| Names that are always case-sensitive | Takt names are; imported IEC names are looked up without regard to case. |
| Type ranges and cast results according to C# | Takt uses the notation [`(T)x`](/typove-konverze/), but the allowed combinations and rules are determined by the Takt compiler. |
| All attributes are ordinary metadata | For example, `[Cycle]` or `[ColdRestart]` on a root method directly affects the generated PLC process. |

When porting, start by deciding **what the state of an instance is**, where the **I/O** comes from and **when** the method runs. Only then deal with the shape of a loop or an expression.
