---
title: Interoperability with IEC and Mosaic
slug: spoluprace-s-iec
description: Importing IEC functions, function blocks, globals and I/O, exporting Takt to ST.
sidebar: { order: 200 }
grammars: [externDecl, argument, attributes]
diagnostics: [TK1004, TK1009, TK1012, TK2041, TK4007, TK4014, TK4015, TK4016, TK5002, TK5003, TK5004, TK5005, TK9001]
related: [metody-a-volani, procesni-atributy, struktury, datum-a-cas, atributy-a-integrace]
implementation: [implementace-procesu]
sources: [TaktCompiler/docs/io-import.md, examples/07-mixed-takt-st, examples/09-library-for-st]
---

Takt can use IEC functions and function blocks from a Mosaic project, and can also expose its own type as a function block for ST. In the example, `timer` is an instance of the block `TON`. The call sets its named inputs and the following statement reads the output `Q` from the same instance.

```takt verify=fragment
// TON must be described by a library or an ST source of the project.
program
{
    TON timer;
    bool request;
    bool done;

    void Takt()
    {
        timer(IN: request, PT: 300ms);
        done = timer.Q;
    }
}
```

## Syntax

![External declaration of an IEC symbol](/generated/syntax/externDecl.svg "External declaration of an IEC symbol")

An `extern` declaration applies only to a global symbol that already exists in the project. Functions and function blocks are imported from Mosaic declarations; they use the [general syntax of calls](/metody-a-volani/) with rules for the particular kind of IEC symbol.

## What Takt reads

| `.taktproj` item | Input |
| --- | --- |
| `libraries` | Interfaces of IEC POUs from Mosaic libraries `.mlb` |
| `iecSources` | ST declarations `FUNCTION_BLOCK`, `FUNCTION`, `VAR_GLOBAL`, `TYPE … STRUCT` and parts of the configuration |
| `symbols` | An external file `.symbols.json` with further typed IEC globals |
| `ioConfig` | I/O aliases from IOConfigurator, available as `IO.<alias>` |
| `iecPrograms` | ST programs called from P0 in an explicit order |
| `mosaicProject` | The context of an open or explicitly given project, among other things for the occupancy of processes |

The implementation in ST is compiled by Mosaic. From the declarations, Takt knows the inputs, outputs, `VAR_IN_OUT`, types and symbols, not how the body is executed. An ST file can therefore pass the check of Takt and fail only when compiled by Mosaic. If a name refers to several IEC candidates, the compiler rejects the call (error [TK1004](/diagnostika-taktu/#tk1004)). When looking up imported IEC names, letter case is not distinguished. For Takt's own names, it is.

## Calling functions and blocks

### Function block instance

`TON timer;` declares one instance of a function block, `TON[3] timers;` an array of three instances. The declaration belongs among the data members. Inputs are passed only by name; without an argument for a `VAR_INPUT`, the input keeps its previous value. In a call, the instance and the arguments are captured first, and only then are the inputs written. Outputs are available as members and reading them does not perform another call. An initializer `{ … }` is not allowed for an FB.
### Arguments of an IEC function

The inputs of a function are passed either all by position or all by name, and none can be left out. Takt does not take over default values of the arguments of IEC functions and does not allow the two strategies to be mixed (error [TK4015](/diagnostika-taktu/#tk4015)).
### Passing a place: `VAR_IN_OUT`, `ref`

A `VAR_IN_OUT` argument is passed with `ref`, for example `dev(state: ref state, start: request)`. For an FB, the corresponding argument is required in every call and passes an exactly typed writable data place; the block member for the `VAR_IN_OUT` is available neither for reading nor for assignment (error [TK4014](/diagnostika-taktu/#tk4014)). The compiler rejects an argument that is not a writable place (error [TK4016](/diagnostika-taktu/#tk4016)), as well as a missing or superfluous `ref` (error [TK4007](/diagnostika-taktu/#tk4007)). Among other things, this is the way for a structure or an array that cannot be passed to an input by value.
### Types at the IEC boundary

IEC `BOOL`, `SINT`, `USINT`/`BYTE`, `INT`, `UINT`, `DINT`, `UDINT`, `REAL`, `LREAL`, `TIME`, `TIME_OF_DAY`, `DATE`, `DATE_AND_TIME`, `WORD`, `DWORD`, `STRING[n]` and known arrays or structures are supported. An unsupported type, e.g. `CALENDAR`, a block as an input or a way of passing a composite type that is not allowed can show only when it is used (error [TK1012](/diagnostika-taktu/#tk1012)).

The native [string methods](/retezce-kodovani/) use bytes and indexes from zero; an ST expression rewritten by hand does not have to have the same indexing semantics. The date and time from the PLC clock are returned, for example, by an IEC function from SysLib, `dt measured = GetDateTime();`. `Cycle.Now` is a system counter for intervals, not the date from the PLC clock.

### External global symbols: `extern`

An ST `VAR_GLOBAL` can be directly visible; an explicit `extern T x;` only verifies the declaration and refers to an existing symbol, it does not allocate memory. Constant IEC globals and physical I/O inputs are not writable.

## Takt called from ST

### Exporting a function block: `[IecExport]`

`[IecExport] type X { … }` provides ST with a `FUNCTION_BLOCK X`: the `in` and `out` ports become `VAR_INPUT` and `VAR_OUTPUT`, data members become `VAR`, and `void Takt()` becomes the body of the FB. The type must have a parameterless method `void Takt()` (error [TK5003](/diagnostika-taktu/#tk5003)). The declaration must meet the limitations of the export, for example for the types of ports (error [TK5004](/diagnostika-taktu/#tk5004)), and its generated IEC name must not collide (error [TK5005](/diagnostika-taktu/#tk5005)). A free IEC `FUNCTION` cannot be exported.

| In a type with `[IecExport]` | Diagnostic |
| --- | --- |
| The attribute on something other than a `type` | (error [TK5002](/diagnostika-taktu/#tk5002)) |
| A form of the method other than `void Takt()` | (error [TK5003](/diagnostika-taktu/#tk5003)) |
| A `ref` port or a port of a type that is not built in | (error [TK5004](/diagnostika-taktu/#tk5004)) |
| A detector such as `rising` or `elapsed` | (error [TK2041](/diagnostika-taktu/#tk2041)) |
| A nested Takt component or a local array in a method | (error [TK9001](/diagnostika-taktu/#tk9001)) |
| A name with `__`, a member named by an ST keyword, a published member | only during `build` (error [TK9001](/diagnostika-taktu/#tk9001)) |

:::caution[Call an exported type from a single task]
Two Mosaic tasks would share the memory for parameters and could overwrite it for each other. The compiler does not recognize such use.
:::

In a library without a `program`, ST schedules the run, and the call capacity also includes the entry from ST. In an application, the promised order in P0 applies to the explicit list `iecPrograms`, not to another independent entry point in Mosaic. Takt reads the `.mcf` configuration because of collisions, it does not overwrite it. See [processes](/procesni-atributy/) and [publishing variables](/atributy-a-integrace/).
