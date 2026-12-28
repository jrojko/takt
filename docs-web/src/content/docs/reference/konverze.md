---
title: Type conversions
slug: typove-konverze
description: Casting with the notation (Type)value, including conversions to text.
sidebar: { order: 20 }
grammars: [explicitCast, castTarget, builtinType, qualifiedName]
diagnostics: [TK2001, TK2002, TK2004, TK2023, TK2024]
related: [retezce-kodovani, datum-a-cas, skalarni-typy, vycty-a-aliasy]
implementation: [vazba-a-typova-kontrola]
sources: [TaktCompiler/Takt.g4, TaktCompiler/Takt.ebnf, TaktCompiler/tests/Takt.Tests/Semantics/CastTests.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs]
---

A type conversion converts a value to another type. The compiler selects an implicit conversion, for example in an assignment to a wider numeric type. In an explicit conversion, the target type is given by the notation `(Type)expression`. In the example, `(int)measured` converts 21.75 to 21.

```takt verify=body
float measured = 21.75;
int whole = (int)measured;
string label = (string)whole;
int sample = (int)label;
int scaled = (int)(measured * 10);
```

## Syntax and binding

![Explicit type conversion](/generated/syntax/explicitCast.svg "Explicit type conversion")

![Target type of a conversion](/generated/syntax/castTarget.svg "Target type of a conversion")

`(int)x + y` converts only `x`. The conversion of a sum is written `(int)(x + y)`. For a named type, the parser distinguishes a cast from grouping by the following operand; for example, `(a) - b` remains a subtraction.

## What happens in a conversion

- The conversion of a real number to an integer truncates toward zero: `(int)2.9` gives `2`.
- The checked constant `(byte)300` is out of range. Narrowing a non-constant integer operand in this example keeps the lower eight bits: for the input 300, the result is 44.
- `bool` is not converted to a number by a numeric cast, nor the other way round. A numeric or logical result can be written, for example, as `value != 0` or `flag ? 1 : 0`.
- Supported scalar types can also be converted to `string` and back. A conversion to text does not re-encode existing bytes.

```takt verify=body
int sample = 300;
byte low = (byte)sample; // 44
```

In contrast, the compiler rejects `(byte)300`, because the operand is constant.

A constant result must fit in the target type (error [TK2004](/diagnostika-taktu/#tk2004)). Even the notation with parentheses does not allow a conversion between incompatible types (error [TK2023](/diagnostika-taktu/#tk2023)).

## Implicit conversions

The compiler implicitly widens numeric values without losing needed information. In addition, it accepts integer constants in a narrower type or in a type of different signedness if they fit in it, and in `float` only if they can be represented exactly.

| From | Implicitly to |
| --- | --- |
| `byte` | `ushort`, `short`, `uint`, `int`, `float`, `double`, `word`, `dword` |
| `sbyte` | `short`, `int`, `float`, `double` |
| `short` | `int`, `float`, `double` |
| `ushort` | `uint`, `int`, `float`, `double`, `word`, `dword` |
| `int` | `double` |
| `uint` | `double`, `dword` |
| `float` | `double` |
| `word` | `dword` |
| `date` | `dt` (midnight of the given day) |
| `string[N]` | `string[M]` by copying the value with truncation; for a reference the type must match |

Two operands have a common type only if one of them is implicitly converted to the other. The pairs `byte` and `sbyte`, `sbyte` and `ushort`, `short` and `ushort`, or `short` and `uint` have none (error [TK2002](/diagnostika-taktu/#tk2002)); convert one operand explicitly, for example `(int)b + sb`.

For two integer constants that fit in each other's type, the common type is the wider one, or the signed one if the widths are equal. `(int)1 - (uint)2` is therefore an `int` with the value −1.

Between run-time `int` and `uint`, no implicit common type is sought through a third type. An explicit conversion of both operands to `double` preserves all 32-bit integer values. The compiler rejects an assignment with an implicit conversion that is not allowed (error [TK2001](/diagnostika-taktu/#tk2001)).

## Overview of other explicit conversions

- **Integer and bit types:** a change of width means the lower bits of the target for a run-time value; between the 32-bit `int` and `uint`, the bits are preserved with a different interpretation. For constants, the range is checked instead of silent wrapping.
- **Floating-point numbers:** a conversion to an integer type truncates toward zero. If the run-time value cannot be represented, the particular result is not guaranteed. A conversion to `float` rounds to the REAL format.
- **Time:** `time` and `tod` use milliseconds in a conversion to an integer, `date` and `dt` seconds (`dt` rounds to whole seconds). A conversion to `date` keeps the day at midnight. `date` or `tod` can be obtained from `dt`; direct conversions between a date alone and a time of day are not supported.
- **Enumerations and nominal scalar types:** a conversion between an enumeration and an integer uses the underlying value. A nominal scalar can be converted between its built-in underlying type and the corresponding numeric/bit types according to the rules of the underlying type. Two different enumerations or two different nominal types require an intermediate step.
- **Text:** `(string)x` creates a `string[80]` result from a supported scalar value or enumeration. The opposite conversion interprets text as a scalar or as the underlying value of an enumeration. There is no automatic change of encoding; formatting with a given precision is described in [string templates](/retezce-kodovani/#interpolated-literals--and-). A text conversion is neither a general validation of a message nor a protocol parser.

```takt verify=body expect=TK2004
byte small = (byte)300;
```

The implementation of conversions is described in [binding and type checking](/vazba-a-typova-kontrola/).
