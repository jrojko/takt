---
title: References and reference arrays
slug: reference
description: Binding to existing storage, exact type match and arrays of addresses.
sidebar: { order: 17 }
grammars: [localReference, referenceTarget, referencePort, referenceElementType, referenceStringElement, referenceArrayShape, referenceList, referenceListItem]
diagnostics: [TK2009, TK3001, TK3002, TK3003, TK3004, TK3009, TK3010, TK3011, TK3013, TK3014, TK2106]
related: [pole, struktury, deklarace-a-inicializace, vycty-a-aliasy, rozhrani]
implementation: [pamet-a-platformy]
sources: [TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs, TaktCompiler/tests/Takt.Tests/Semantics/SemanticPositiveTests.cs]
---

A reference denotes existing storage, not a copy of its value. In the example, `selected` is bound to `samples[1]` at the declaration; a later change of `i` does not change the binding.

```takt verify=body
int[3] samples = [10, 20, 30];
int i = 1;
ref int selected = &samples[i];
i = 2;                     // The binding is not switched.
selected = 42;             // Changes samples[1].
```

Reading or writing through a reference works directly with the target storage. `selected = 42` writes to the target; an assignment cannot redirect a reference. `&` denotes a target in a binding. It does not create a general pointer that could be computed with. The notation `ref bool` refers to a bit, not necessarily to a whole byte.

## Syntax

![Local reference ref](/generated/syntax/localReference.svg "Local reference ref")

![Binding to an addressable place](/generated/syntax/referenceTarget.svg "Binding to an addressable place")

![A ref port or a reference member of a program](/generated/syntax/referencePort.svg "Port ref or reference member of a program")

![Element type of a reference array](/generated/syntax/referenceElementType.svg "Element type of a reference array")

![String capacity](/generated/syntax/referenceStringElement.svg "String element type of a reference array")

![Shape of an array of references](/generated/syntax/referenceArrayShape.svg "Shape of an array of references")

![List of bindings of an array of references](/generated/syntax/referenceList.svg "List of bindings of an array of references")

![The mandatory & character and the target place](/generated/syntax/referenceListItem.svg "One item of a list of bindings")

## What is a valid target

The target must be addressable: a variable, a member, an array element, a suitable I/O symbol or an instance. For a writable reference, the whole path must be writable. The capacity of `string[N]` is part of the type match: a value conversion on copying does not mean a compatible reference. An interface is usable only through `ref`; the target can be an instance that implements the interface, or a whole array of such instances or references (see [group reference](#one-reference-to-an-interface-and-an-array-of-references)).

### Local declaration: `ref`

A local reference comes into being every time the declaration is executed; its initializer is mandatory. A run-time index can be used, because the address is determined only when the declaration is executed. References to values or through interfaces are supported, but not a local array of references or a local `ref` to a concrete component type.
### Bindings of ports: `in`, `out`, `ref`

Ports are set in the initializer of an instance. `in` can take the address of a place with exactly the same type, or an ordinary expression, for example `motor = { command = switchOn && enabled }`; the expression is evaluated at every read of the port inside the instance and uses the usual implicit conversions. `out` and `ref` remain static bindings to an addressable target; for them, `&` is optional in a simple binding and mandatory in an array of references. The port of a sibling can be referred to only after the declaration of the sibling. An `in` port allows only reading; `out` and `ref` also allow writing. `ref` is used for components and interfaces.
### A reference member of `program`

The root `program` has no ordinary input or output ports. The exception is a `ref` member of an interface type whose target or list of targets is directly in the declaration. For example `ref ISwitchable selected = &hall;`, if `hall` is a previously declared instance of a suitable type.

## Arrays of references

| Port declaration | What determines the number of targets |
| --- | --- |
| `ref ICounter[2] counters;` | The declaration requires exactly two targets, e.g. `{ counters = [&first, &second] }`. |
| `ref ICounter[] counters;` | The length is inferred from the initializer of each instance. The list can be empty. |

The elements are references, not new instances. An inferred length does not mean that elements can be added at run time. The actual number of targets decides when indexing. For an array with an inferred length, the number is read from the array descriptor.

An element of a fixed or inferred array can also be a reference to a value (according to the port rules), for example `ref int[2] watched;`. Each element is a reference to a separately selected target; different lists can deliberately refer to the same thing. For an array of component instances, xPRO does not allow elements that themselves have a port with a reference array of inferred length.

A writable reference requires a writable place (error [TK3003](/diagnostika-taktu/#tk3003)) and an identical type (error [TK3004](/diagnostika-taktu/#tk3004)). A local reference requires a binding to existing storage already in the declaration (error [TK3013](/diagnostika-taktu/#tk3013)). In a list of bindings, `&` is mandatory before every target (error [TK3010](/diagnostika-taktu/#tk3010)).

A local reference cannot be left without a target:

```takt verify=body expect=TK3013
ref int selected;
```

## One reference to an interface and an array of references

The following three declarations in the root program assume previously declared instances `lamp` and `led` that implement `ILight`.

```takt verify=fragment
ref ILight single = &lamp;
ref ILight[] members = [&lamp, &led];
ref ILight group = &members;
```

| Name | Type | Meaning |
| --- | --- | --- |
| `single` | `ref ILight` | One reference to an individual component. |
| `members` | `ref ILight[]` | An array of two references; `members[0]` stands for the first light. |
| `group` | `ref ILight` | One reference that stands for the whole array. |

`single` and `group` have the same type. For the binding `group = &members`, the compiler creates a [group adapter](/rozhrani/#group-adapter). `group.Off()`, for example, calls the `Off()` method of all members. The result of methods that return a value is determined by the attribute [`Aggregate`](/rozhrani/#an-array-as-a-single-component) in the declaration of the interface. It is neither another array nor a new data type.

The address representation is elaborated in [Memory and platforms](/pamet-a-platformy/).
