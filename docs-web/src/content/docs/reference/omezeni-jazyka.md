---
title: What the language does not have
slug: omezeni-jazyka
description: "Constructs known from ST and C# that Takt does not support, and what to replace them with."
sidebar: { order: 225 }
related: [rozdily-od-csharp, platformy-plc, spoluprace-s-iec, skalarni-typy, komponenty-a-porty]
diagnostics: [TK1012, TK4005, TK4009]
sources: [TaktCompiler/Takt.g4, TaktCompiler/docs/design-decisions.md]
---

Takt leaves out constructs that the target PLC cannot do or that make it harder to estimate memory and cycle time. The tables show what to use instead. The limitations that depend on the PLC series are in the chapter [Target platforms](/platformy-plc/).

## Types

| Missing | Use |
| --- | --- |
| 64-bit integers `LINT`, `ULINT`, `LWORD` | `int`, `uint`, `dword`; for a larger range `double`, exact up to 2⁵³ |
| `LTIME`, `LDATE`, `LTOD`, `LDT` | [`time`, `date`, `tod`, `dt`](/datum-a-cas/) |
| The characters `CHAR`, `WCHAR` and `WSTRING` | [`string[N]`](/retezce-kodovani/) with the chosen encoding |

ST in Mosaic does not know these types either. The compiler rejects an IEC variable of an unsupported type when it is used (error [TK1012](/diagnostika-taktu/#tk1012)).

## Expressions and statements

| Missing | Use |
| --- | --- |
| Assignment inside an expression, `if (a = b)` | A separate statement (error [TK4005](/diagnostika-taktu/#tk4005)) |
| Arithmetic right shift | Division; `>>` fills in zeros and accepts only unsigned types |
| `offsetof` | The memory layout is described only by [`sizeof`](/vestavene-funkce/#compile-time-queries) and the Mosaic map |

## Program structure

| Missing | Use |
| --- | --- |
| Classes, inheritance, `new` and dynamic memory | [Components](/komponenty-a-porty/) with fixed instances and [interfaces](/rozhrani/) |
| Recursion | A loop or a [tree of instances](/metody-a-volani/#a-tree-of-instances) (error [TK4009](/diagnostika-taktu/#tk4009)) |
| Method overloading | Different names or [default parameter values](/metody-a-volani/#default-values-and-order) |
| Generic types and lambdas | Interfaces and [group operations](/agregace-a-hromadne-operace/) |
| Exceptions | A `bool` return value with an `out` parameter |
| An `in` parameter | A value parameter or `ref` |

## Working with the PLC

| Missing | Use |
| --- | --- |
| An `Init()` method called automatically | Initializers and [`on startup`](/procesni-atributy/) |
| An `R_EDGE` input | [`rising`](/cyklus-a-reaktivita/) |
| The interrupt processes P41 to P48 | ST in the Mosaic project |
| Export of a free function to ST | [A type with `[IecExport]`](/spoluprace-s-iec/#exporting-a-function-block-iecexport) |
| Multi-level names of inputs and outputs from IOConfigurator | [Flat names `IO.<alias>`](/symboly-a-io/), or an [alias](/vycty-a-aliasy/#place-alias-alias) |
| Stepping through lines of Takt | [Debugging](/simulator-a-hledani-chyb/) by the values of variables |
