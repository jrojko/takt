---
title: Built-in operations and helper run-time code
slug: behove-pomocne-rutiny
description: The catalog of typed members, lowering of strings and reactivity, and shared routines in Takt.
sidebar: { order: 66 }
related: [architektura-prekladace, vazba-a-typova-kontrola, pamet-a-platformy, retezce-kodovani, implementace-vscode]
sources: [TaktCompiler/src/Takt.Compiler/Builtins/BuiltinMembers.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Json.cs, TaktCompiler/src/Takt.Compiler/IR/FunctionLowering.Json.cs, TaktCompiler/src/Takt.Compiler/IR/FunctionLowering.Reactive.cs, TaktCompiler/src/Takt.Compiler/IR/FunctionLowering.StringMethods.cs, TaktCompiler/src/Takt.Compiler/Json/JsonRuntime.takt, TaktCompiler/src/Takt.Compiler/Math/TangentRuntime.cs, TaktCompiler/src/Takt.Compiler/Calendar/CalendarRuntime.cs, TaktCompiler/tests/Takt.Tests/CodeGen/JsonTests.cs, TaktCompiler/tests/Takt.Tests/CodeGen/MathFunctionTests.cs]
---

A built-in operation does not have to mean a single PLC instruction. This method has a short notation, but the compiler adds reading of the message, looking up the key, validation and writing to it:

```takt verify=full
global string[80] message;
global int position;
global bool valid;
program
{
    void Takt()
    {
        valid = json.parse(message, { "position": out position });
    }
}
```

## Four ways of implementation

| Mechanism | Example and consequence |
| --- | --- |
| A constant value | `int.MaxValue` does not require reading from an instance. The binder recognizes the built-in member and the type determines the particular value. |
| Lowering a construct to ordinary IR | The string method `Substring` limits the position and length to the current text, keeps the order of evaluation and can use a low-level Mosaic operation inside. An instruction named after IEC does not mean a public IEC function of Takt. |
| Hidden state of an instance | For occurrences of reactive constructs (for example `rising`, `changed`, `prev`), the binder allocates slots of their own. Lowering updates them when the expression is actually reached; an expression not read in a skipped branch is not updated. It is not a global service that would watch all PLC variables by itself. |
| A shared routine from Takt source | When reading JSON, a part of the calendar or the tangent is needed, the compiler adds an internal compilation unit. Calls from it are an ordinary part of analysis and emission, not a new run-time instruction set. |

The single catalog of built-in **members** is `BuiltinMembers.cs` (name, kind, signature, receiver type, availability and text). The same entries are used by the binder and the [editor](/implementace-vscode/). Some language constructs and free functions have an analysis of their own outside this catalog; the listing `takt builtin-members` is therefore not by itself a list of everything Takt can do.

### Two passes of JSON

`SemanticAnalyzer.Json` checks the map, the targets, the types of values and the constant paths. `FunctionLowering.Json` captures the target addresses (including indexes), copies the message to the input of the scanner and, in the first pass, validates the values without writing. Only after success does it repeat the conversions and write; it does not have to keep an intermediate copy of all results. "All or nothing" concerns errors in the data of one reading, not the concurrency of several processes.

The scanner `JsonRuntime.takt` works without a DOM and dynamic allocation. The limit of the input is 255 bytes and that of nesting 32 levels. The buffers of the input, key and text are shared; do not use reading from several processes that can interrupt each other. The supported UTF-8 mode does not create a second re-encoded copy of the message. Time and stack have to be measured separately on the target; a short notation is no proof of a small cost per cycle. The record `docs/language-constructs/json.md` distinguishes the F2 simulator from the run of the new mode on K and on a physical PLC, which has not been verified yet.

Serialization uses another path: a typed JSON template is created from the shape of the value. It does not call the scanner just because there is JSON in the name of the operation. In both reading and writing, it pays off to test the capacity limit in **bytes** and to watch how a tracked string behaves.

### Why the tangent has two internal functions

`TangentRuntime.cs` specializes the same template for `float` and `double`. The computation shares a table for reducing the argument; it does not have to be inserted at every calling place. The ordinary reachability and depth analyses count its call in the same way as a call of a source function. When checking numerical edge cases, it is useful to distinguish a constant computation in the compiler, the Mosaic instructions and these emitted routines. The regressions are in `MathFunctionTests.cs`, for the calendar in `CalendarPartsTests.cs`, for strings in `StringMethodTests.cs` and `TrackedStringTests.cs`.
