---
title: The foreach loop
slug: cyklus-foreach
description: Going through an array of values, instances or references without your own counter.
sidebar: { order: 141 }
grammars: [foreachStmt]
diagnostics: [TK1003, TK2019, TK2098, TK2108, TK3014, TK4003]
related: [cyklus-for, prikazy-rizeni, pole, reference, hromadne-volani-metod, skupiny-zarizeni]
implementation: [generovani-xpro]
sources: [TaktCompiler/Takt.ebnf, TaktCompiler/docs/language-constructs/group-operations-and-aggregation.md, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs, TaktCompiler/src/Takt.Compiler/IR/FunctionLowering.cs, TaktCompiler/tests/Takt.Tests/Semantics/SemanticErrorTests.cs]
---

A `foreach` loop makes the elements of an array available one after another. The header gives a type and a name for the current element, and `in` is followed by the source array. The index is managed by the loop, and its body has no separate access to it.

~~~takt verify=body
int[3] samples = [4, 8, 15];
int total = 0;
foreach (int sample in samples)
    total += sample;
~~~

In the example, `sample` has the values 4, 8 and 15 in turn; in the end, `total` contains 27.

## Syntax

![Foreach with an optional ref, the type and name of the element, the source array and the body](/generated/syntax/foreachStmt.svg "foreach loop · Going through an array")

## What the variable means in the body

| Source | Notation | Access to the element |
| --- | --- | --- |
| An array of ordinary values including strings and structures | `foreach (int sample in samples)` | Reading the current element and its members. Writing through the loop variable is not allowed. |
| An array of owned components | `foreach (Lamp lamp in lamps)` | Calling methods of the original instance and access to its members according to the usual rules. The instance is not copied. |
| An array of already bound references | `foreach (ref int value in values)`, `foreach (ref ILamp lamp in group)` | Access to the original target. An assignment to a writable target changes its value, not the binding of the reference. |

The type must correspond exactly to the type of the element, including the capacity of a string. The compiler does not infer a type from `var` like C#: it looks for a declared type of that name, which normally does not exist (error [TK1003](/diagnostika-taktu/#tk1003)). Implicit widening does not apply either, so `foreach (int item in …)` is not a valid notation for an array of `short`. The compiler rejects a type that does not match, a source other than an array or an incorrect use of `ref` (error [TK2019](/diagnostika-taktu/#tk2019)).

:::caution[Read-only does not mean a frozen copy]
When going through an array of values, the name `sample` makes the current element available for reading. The same applies to reading the members of a structure. If the element being visited is changed in the body in another way, a further read through the loop variable can return the new value. A separate local copy, in contrast, keeps the original sample. The compiler rejects a direct write through the loop variable (error [TK3014](/diagnostika-taktu/#tk3014)).
:::

## Order and exit

- The array is selected once on entering the loop. For a source such as `zones[GetZone()].readings`, `GetZone()` is not called for every element.
- A one-dimensional array is visited from **its lower bound** upward. An array with its own bounds thus does not necessarily start at index zero. In a multidimensional array, the last index changes fastest: for example, the array `int[2, 1..3]` has the order `[0, 1]`, `[0, 2]`, `[0, 3]`, `[1, 1]`, `[1, 2]`, `[1, 3]`.
- An empty array of references of inferred length does not run the body at all. If the same reference is in the array twice, the same target is visited twice.
- `continue;` skips the rest of the body and moves on to the next element. `break;` ends the nearest loop or nested `switch`, `return` the whole method or function.
- The compiler does not accept a constant table declared as `const T[N]` in a `foreach` (error [TK2108](/diagnostika-taktu/#tk2108)). The elements of a constant table are available through an index, for example in a [`for` loop](/cyklus-for/).

## Going through an array of references

~~~takt verify=full
type ResetGroup
{
    ref int[] counters;

    void Clear()
    {
        foreach (ref int counter in counters)
            counter = 0;
    }
}

program
{
    int north;
    int south;
    ResetGroup group = { counters = [&north, &south] };

    void Takt() { group.Clear(); }
}
~~~

`counter = 0;` resets `north` and `south` in turn. Here `ref` does not mean "make an ordinary array element writable", but "go through an existing array of references". In an array of references to an interface, the method of the actual instance is called through the loop variable, for example `foreach (ref ILamp lamp in group) lamp.SwitchOff();`.

## When to prefer another notation

| Notation | What it makes possible |
| --- | --- |
| `foreach` | Your own computation, condition or exit for every element. An expression in the body is evaluated in every iteration that reaches it. |
| [`for`](/cyklus-for/) | Access to the index, your own order or step and writing to an array of values through an index, for example `samples[i]`. |
| [`lamps.SetBrightness(level);`](/hromadne-volani-metod/) | The same statement for all instances; value arguments are evaluated once before the pass. |
| [`any(lamps.IsOn())`](/agregace-a-hromadne-operace/) | A single summary result, without your own loop body. |

Like `for`, the whole pass runs inside one method call. It does not move one element into each further PLC cycle. In the body of a loop, one occurrence of a stateful construct, such as `rising(...)`, has a common history across iterations; a separate history of each device can be kept in its instance. For reactive expressions such as `pulse(...)`, the compiler warns about state shared in a loop (warning [TK2098](/diagnostika-taktu/#tk2098)). Examples of controlling several devices are in [Takt in practice](/skupiny-zarizeni/).
