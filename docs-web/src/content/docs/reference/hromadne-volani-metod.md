---
title: Calling methods on groups
slug: hromadne-volani-metod
description: One statement for several components, shared arguments and groups of different types.
implementation: [generovani-xpro]
sidebar: { order: 189 }
grammars: [postfix, arguments]
diagnostics: [TK2008, TK2019, TK2046, TK2047, TK2104]
related: [skupiny-zarizeni, pole, cyklus-for, metody-a-volani, agregace-a-hromadne-operace, rozhrani, typovane-porty-a-io, atributy-taktu]
sources: [TaktCompiler/docs/language-constructs/group-operations-and-aggregation.md, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs, TaktCompiler/src/Takt.Compiler/IR/FunctionLowering.cs, TaktCompiler/tests/Takt.Tests/CodeGen/CodeGenTests.cs]
---

Calling a method on a one-dimensional array executes the same method on every original element, not on a copy. In the example, the receiver `lights` is an array of lights and the value `level` is passed to every light. The statement does not return a summary result.

~~~takt verify=fragment
lights.SetBrightness(level);
~~~

## Syntax

![Member access, indexing and calls](/generated/syntax/postfix.svg "Member access, indexing and calls")

![Call arguments](/generated/syntax/arguments.svg "Call arguments")

A group call uses the same notation `receiver.Method(arguments);` as an ordinary [call statement](/metody-a-volani/); the meaning differs by the type of the receiver. The method of the element must return `void` and must not have `ref` or `out` parameters (error [TK2046](/diagnostika-taktu/#tk2046)). The receiver can be an array of instances or an array of references, including references to an interface.

## Order and shared arguments

1. The compiler captures the array. In a statement such as `rooms[NextRoom()].lights.SetBrightness(GetLevel())`, `NextRoom()` is called at most once, in this direct notation before `GetLevel()`.
2. It evaluates value arguments once, in the order **in which they are written**. This also applies to named arguments; their order in the signature determines which parameters the values go to, not the order in which they are computed.
3. It calls the method on the original elements in ascending order of indexes. It uses the same captured values in every call. A repeated reference means a repeated call, not the removal of a duplicate.

:::caution[An empty array does not skip the computation of arguments]
For an empty array of inferred length, no element method is called, **but the value arguments are evaluated anyway**. This holds even if computing an argument changes state.
:::

## One group, different types

`devices.Stop();` on `ref IStoppable[] devices` uses the interface implementation of the individual elements. The pass is sequential, not parallel. All methods are executed in the calling process and take up its time.

## Statement, aggregation or adapter?

| Notation | Meaning |
| --- | --- |
| `lights.SetBrightness(30);` | A direct group statement. |
| [`foreach (Light light in lights) …`](/cyklus-foreach/) | Your own computation and decisions for every element. |
| `lights[0].IsOn()` | A value method of a single element. |
| `lights.IsOn()` | A direct value call on an array, which is not allowed (error [TK2046](/diagnostika-taktu/#tk2046)). |
| `any(lights.IsOn())` | An [aggregation](/agregace-a-hromadne-operace/), which can end at the first `true`. |
| `room.IsOn()` | If `room` is a single reference to an interface bound to a whole array, the [reduction of the interface](/rozhrani/#an-array-as-a-single-component) is used. |

Guide: [one command for a room and the choice between an array and an adapter](/skupiny-zarizeni/).
