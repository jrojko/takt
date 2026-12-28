---
title: Arrays of values, structures and instances
slug: pole
description: Static array shapes, bounds, indexing and bit-packed bool values.
sidebar: { order: 16 }
grammars: [valueArrayType, elementType, stringElement, arrayShape, dimension, arrayInit, arraySubscript]
diagnostics: [TK0008, TK2008, TK2012, TK2018, TK2031, TK2084, TK2113, TK3008, TK5004]
related: [struktury, reference, konstanty-a-staticke-podminky, deklarace-a-inicializace, hromadne-volani-metod]
implementation: [pamet-a-platformy]
sources: [TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Lookup.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.ArrayProperties.cs, TaktCompiler/tests/Takt.Tests/Semantics/ArrayBoundTests.cs, TaktCompiler/tests/Takt.Tests/CodeGen/BuiltinPropertyTests.cs]
---

An array combines elements of the same type under one name. An element is selected by an index or a set of indexes; an ordinary array has its shape fixed at compile time. In the example, `readings` has five elements with indexes from −2 to 2 and `table` has two rows with three columns.

```takt verify=body
short[-2..2] readings = [8, 15, 11, 6, 9];
int[2, 1..3] table = [[1, 2, 3], [4, 5, 6]];
bool[40] changed;
changed[8] = readings[-2] != table[1, 3];
```

## Syntax

![valueArrayType · declared type of an ordinary array](/generated/syntax/valueArrayType.svg "Declared type of an ordinary array")

![elementType · type of one element](/generated/syntax/elementType.svg "Type of one element")

![stringElement · type of a string element](/generated/syntax/stringElement.svg "Type of a string element")

![arrayShape · shape of an array](/generated/syntax/arrayShape.svg "Shape of an array")

![dimension · one dimension of an array](/generated/syntax/dimension.svg "One dimension of an array")

![Array initializer](/generated/syntax/arrayInit.svg "Array initializer")

![Selecting an array element](/generated/syntax/arraySubscript.svg "Selecting an array element")

`nonStringBuiltinType` denotes a built-in type other than `string`, that is, [scalar types](/skalarni-typy/) and [date and time](/datum-a-cas/). `qualifiedName` stands for a named type, such as an enumeration, a structure or a component. Strings have their own branch `stringElement` in the diagram, because the first brackets determine the capacity of a string and the second the shape of the array: `string[20][5]`.

`bound` denotes a constant integer expression, `arrayReceiver` an expression denoting an array and `expression` an index expression. An index does not have to be constant. A reference array with the keyword `ref` has [its own rules](/reference/#arrays-of-references).

## Shape and element type

| Shape | Example | Meaning |
| --- | --- | --- |
| Fixed length | `int[4] values` | Indexes 0 to 3. |
| Explicit bounds | `short[-2..2] readings` | Both bounds are included. |
| Multidimensional | `int[2, 1..3] table` | Access `table[i, j]`; stored by rows. |
| Strings | `string[20][5] names` | Five strings with a capacity of 20 bytes each. |
| Components or IEC FBs | `Counter[3] counters` | A separate instance in every element, one dimension from zero. |
| References | `ref ICounter[2] counters` / `ref ICounter[] counters` | Already existing targets, not copies; [their own binding rules](/reference/#arrays-of-references). |

The length, bounds and capacity are constant integer expressions. They also support named constants declared later, but no cycle may arise. `countof` and `sizeof` of another variable can be used in them too, for example `int[countof(readings)] offsets;`. The compiler rejects a type that depends on itself in this way (error [TK2113](/diagnostika-taktu/#tk2113)). The length is positive; an explicit upper bound must not be less than the lower one. Several dimensions and explicit bounds are used with values and structures, not with references, component instances or ports, and the `[IecExport]` adapter does not support a non-standard shape. The number of elements in a list must correspond exactly to the length. With several dimensions, the individual rows form nested lists. Elements of a data array initializer are constant; for an array of structures, an element can have an object initializer. A whole array can neither be copied by assignment nor passed as an ordinary value parameter.

## Indexes and bounds

There must be as many indexes as dimensions (error [TK2031](/diagnostika-taktu/#tk2031)). A constant index must lie within the known bounds (error [TK2018](/diagnostika-taktu/#tk2018)).

:::caution[An index out of bounds can stop the PLC]
xPRO verifies a run-time index given in the program with the `RCHK` instruction (in a multidimensional array for every dimension). An index out of bounds is not clamped and does not return a safe default value; it can stop the PLC.
:::

For the internal index of a loop over a fixed array, the compiler can leave the check out if the loop bound already guarantees that the index is valid. This does not change the rules for indexes given in the program.

In paths through several indexed places, xPRO can limit the number of dynamic indexes. This limit is independent of the number of dimensions of a single array.

Properties and methods for finding out the shape belong to an array expression, not to the name of its type. Properties have no parentheses; the argument of a method selects a dimension counted from zero:

~~~takt verify=body
short[-2..2] readings;
int[2, 1..3] table;
int firstIndex = readings.LowerBound; // -2
int cellCount = table.Length;         // 6, not the number of rows
int columns = table.GetLength(1);     // 3
~~~

| Notation | Result of type `int` |
| --- | --- |
| `table.Length` | The total number of elements in all dimensions. |
| `table.Rank` | The number of dimensions (two for `table`). |
| `readings.LowerBound`, `readings.UpperBound` | The lower and upper bound of a one-dimensional array. |
| `table.GetLength(d)` | The number of elements in dimension `d`. |
| `table.GetLowerBound(d)`, `table.GetUpperBound(d)` | The lower or upper bound of dimension `d`. |

The parameter `d` is positional and must be constant. If the value is known at compile time, reading does not evaluate the array expression itself. For a reference array with an inferred length, an empty array has the length 0 and the upper bound −1.

The compiler rejects an invalid bound or length (error [TK0008](/diagnostika-taktu/#tk0008)) as well as a bound or length determined only at run time (error [TK2084](/diagnostika-taktu/#tk2084)). The list in an initializer must correspond to the length of the array (error [TK3008](/diagnostika-taktu/#tk3008)).

## Storage of a bool array

`bool[N]` stores one bit per element, from the lowest bit of the first byte. The array itself takes `N/8` rounded up: `bool[40]` needs 5 bytes. In an array from zero, `b[7]` is the highest bit of the first byte and `b[8]` the lowest bit of the second. This is neither the size of a whole surrounding structure nor the layout of an array of references to bits.

An index below an explicit lower bound is detected already at compile time:

```takt verify=body expect=TK2018
byte[1..3] readings = [1, 2, 3];
byte invalid = readings[0];
```

For reading all elements in sequence, see the [`foreach` loop](/cyklus-foreach/).

The implementation context is described in the [memory model](/pamet-a-platformy/).

A method of type `void` can be called on every element of an array of instances or references in turn. See [calling methods on groups](/hromadne-volani-metod/).
