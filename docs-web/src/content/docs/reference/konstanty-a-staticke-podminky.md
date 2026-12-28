---
title: Constants and static checks
slug: konstanty-a-staticke-podminky
description: Computing at compile time, constant tables, static assert and static if.
sidebar: { order: 19 }
grammars: [constantDecl, staticAssert, staticIfStatement]
diagnostics: [TK2008, TK2033, TK2034, TK2035, TK2036, TK2037, TK2038, TK2039, TK2084, TK2107, TK2108, TK3007]
related: [skalarni-typy, pole, preprocesor, vycty-a-aliasy]
implementation: [vazba-a-typova-kontrola]
sources: [TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs, TaktCompiler/tests/Takt.Tests/Semantics/ArrayBoundTests.cs, TaktCompiler/tests/Takt.Tests/Semantics/SizeofLayoutTests.cs]
---

Constants and static checks are evaluated already at compile time, not while running on the PLC. In the example, the value `Channels` determines the length of an array, the result of a check and the selection of a branch.

```takt verify=body
const int Spare = 1;
const int Channels = 3 + Spare;
bool[Channels] outputs;
static assert(Channels <= 8, "Maximum is one byte");
static if (Channels == 4)
    outputs[3] = true;
```

## Syntax

![Constant const](/generated/syntax/constantDecl.svg "Constant const")

![Checking a condition with static assert](/generated/syntax/staticAssert.svg "Checking a condition with static assert")

![Selecting a branch at compile time with static if](/generated/syntax/staticIfStatement.svg "Selecting a branch at compile time with static if")

## Declaring and evaluating `const`

`const` can be used in a file, in a namespace, in allowed member declarations and inside a block. A constant of a type is shared by all instances; access from the outside has the form `Light.LongPress`, not `lamp.LongPress` (error [TK2038](/diagnostika-taktu/#tk2038)). A constant expression can use a literal, other constants, enumeration values or an operator or conversion that can be evaluated. A comparison of two constant strings is constant too, so `static assert(nameof(x) == "x");` can be written. An ordinary variable does not become a constant even if it is initialized once with a literal. The compiler can determine the value of a declaration referred to later in the file, but not in a cycle of dependencies (error [TK2036](/diagnostika-taktu/#tk2036)).

```takt verify=full
type Light
{
    const time LongPress = 1s;
    time timeout = 60s;
}

program
{
    Light hall = { timeout = 90s };
    Light stairs = { timeout = 45s };
    time longPress;

    void Takt() { longPress = Light.LongPress; }
}
```

`Light.LongPress` is a compile-time constant of the type, shared by all instances. `timeout` is a data member of each instance whose initial value can be overridden by the initializer. It is not a compile-time constant, even though it was set by a constant expression.

## Constant tables

A constant table is a one-dimensional array from zero stored in code memory. A table declared in a type is shared by all its instances; its values do not take up the data memory of the individual instances.

```takt verify=full
const byte[10] Segments = [
    0x3F, 0x06, 0x5B, 0x4F, 0x66,
    0x6D, 0x7D, 0x07, 0x7F, 0x6F,
];

program
{
    int digit;
    byte segments;
    void Takt()
    {
        if (digit >= 0 && digit < 10)
            segments = Segments[digit];
    }
}
```

The table `Segments` contains the bit masks of a seven-segment display for the digits 0 to 9 (bits 0 to 6 correspond to the segments a to g). The supported elements are `byte`, `sbyte`, `short`, `ushort`, `int`, `uint` and `float`. A table of another type cannot be declared (error [TK2008](/diagnostika-taktu/#tk2008)). The expression `Segments[digit]` returns a value, not a writable element or an address for `ref` or `out`. The table as a whole is not an ordinary variable for passing or copying (error [TK2108](/diagnostika-taktu/#tk2108)).

The number of constant items must correspond to the declared length of the table (error [TK2107](/diagnostika-taktu/#tk2107)):

```takt verify=fragment
const byte[3] Gain = [1, 2, 3];  // OK
const byte[3] Gain = [1, 2];     // Error TK2107
```

## Information known at compile time

| Notation | Result at compile time |
| --- | --- |
| `nameof(symbol)` | The name of a supported symbol, not its value. |
| `countof(array)` | The number of all elements of a fixed array, even a multidimensional one. The length of a reference array determined only at run time is given by `array.Length`. |
| `sizeof(Type)` | The number of bytes of a supported type according to the layout in the target. The compiler does not have to know an arbitrary IEC layout. |
| `value implements IInterface` | Whether the static type implements an interface. It is not a dynamic cast. |

The supported forms and limitations are listed in [Compile-time queries](/vestavene-funkce/#compile-time-queries).

## Checks and selection at compile time

### Verifying a condition: `static assert`

`static assert(condition[, "message"]);` verifies a constant `bool`. The result `false` stops compilation (error [TK2034](/diagnostika-taktu/#tk2034)). A run-time variable or an expression of a type other than `bool` is not a valid condition (error [TK2033](/diagnostika-taktu/#tk2033)). For example, it is possible to verify at compile time that a time limit is longer than a start delay:

```takt verify=body
const time StartDelay = 3s;
const time Timeout = 5s;
static assert(Timeout > StartDelay, "Timeout must exceed StartDelay");
```

If these values are swapped, the check fails.

### Selecting a branch: `static if`

`static if (condition) … else …` in a method or function selects a branch at compile time. Both branches must be syntactically valid, but only the selected branch goes through type analysis and generation. A condition that depends on run time is rejected (error [TK2039](/diagnostika-taktu/#tk2039)). An ordinary `if` type-checks both branches, whereas [`#if`](/preprocesor/) works even before the parser and can also hide syntactically invalid source.

### Comparison of `#if`, `static if` and `if`

| Property | `#if` | `static if` | `if` |
| --- | --- | --- | --- |
| When the branch is selected | Before parsing | At compile time | When the statement is executed |
| Condition | Symbols and logical expressions of the preprocessor | A constant expression of type `bool` | An expression of type `bool`, even a run-time one |
| Syntax check of the branch not selected | No (directives yes) | Yes | Yes |
| Type check of the branch not selected | No | No | Yes |

`#if` selects source lines, `static if` selects a syntactically valid statement at compile time, and `if` determines how the program is executed.

Details about compile-time evaluation are in the [implementation documentation](/vazba-a-typova-kontrola/).
