---
title: Scalar types and numeric values
slug: skalarni-typy
description: Logical values, integer and real types, their literals and bit strings.
sidebar: { order: 12 }
grammars: [integerLiteralDoc, Real]
diagnostics: [TK0003, TK0006, TK2001, TK2002, TK2004]
related: [vyrazy-operatori, typove-konverze, datum-a-cas, vycty-a-aliasy, retezce-kodovani]
implementation: [pamet-a-platformy]
sources: [TaktCompiler/Takt.ebnf, TaktCompiler/Takt.g4, TaktCompiler/src/Takt.Compiler/Symbols/Symbols.cs, TaktCompiler/src/Takt.Compiler/Binding/TypeRules.cs, TaktCompiler/src/Takt.Syntax/Parsing/AstBuilder.cs]
---

A scalar value represents a single piece of data, such as a measured number, the state of a switch or a bit mask. An assignment copies the value; access to the original storage is provided by a `ref` reference. This chapter describes logical, numeric and bit types. [Date and time](/datum-a-cas/) and [strings](/retezce-kodovani/) have separate chapters.

```takt verify=body
bool heating = false;
short measuredTenths = -125;
float measured = measuredTenths / 10.0;
word alarmMask = 0b0000_1111;
bool alarm = (alarmMask & 0x0001) != 0;
```

## Logical values: `bool`

| Takt | Corresponding IEC type | Representation | Values or range | Examples of literals |
| --- | --- | --- | --- | --- |
| `bool` | `BOOL` | 1 bit in an array or structure | true, false | `true`, `false` |

The default value is `false`. A number is not a logical value: a condition is expressed, for example, as `count != 0`, not as `count` alone.

## Integers: `sbyte`, `byte`, `short`, `ushort`, `int`, `uint`

Integer types hold whole values in a fixed range. They differ in width and in whether they allow negative values. The default value of all of them is zero.

| Takt | Corresponding IEC type | Representation | Values or range | Examples of literals |
| --- | --- | --- | --- | --- |
| `sbyte` | `SINT` | 1 B, signed | −128 to 127 | `127` |
| `byte` | `USINT` (on import also `BYTE`) | 1 B, unsigned | 0 to 255 | `0xFF` |
| `short` | `INT` | 2 B, signed | −32,768 to 32,767 | `32_767` |
| `ushort` | `UINT` | 2 B, unsigned | 0 to 65,535 | `0xFFFF` |
| `int` | `DINT` | 4 B, signed | −2,147,483,648 to 2,147,483,647 | `1_000_000` |
| `uint` | `UDINT` | 4 B, unsigned | 0 to 4,294,967,295 | `4_294_967_295` |

The examples in the column are usable in the given target type; the notation of a literal does not by itself determine that type.

### Integer literals

The same integer value can be written in decimal, hexadecimal, binary or octal notation. All four declarations have the value 165.

```takt verify=body
int decimalValue = 165;
int hexadecimal = 0xA5;
int binary = 0b1010_0101;
int octal = 0o245;
```

![An integer literal without a prefix or with the prefix 0x, 0b or 0o.](/generated/syntax/integerLiteralDoc.svg "Integer literals")

| Base | Prefix | Digits | Example |
| --- | --- | --- | --- |
| Decimal | none | `0` to `9` | `1_000` |
| Hexadecimal | `0x` or `0X` | `0` to `9`, `a` to `f`, `A` to `F` | `0xFF_FF` |
| Binary | `0b` or `0B` | `0`, `1` | `0b1010_0101` |
| Octal | `0o` or `0O` | `0` to `7` | `0o7_55` |

An underscore separates two digits; it belongs neither right after the prefix nor at the end, nor twice in a row. The minus sign in `-125` is a unary operator, not part of the literal.

If a declaration has a known integer target type, a literal can be used in it if it fits in its range. Without such a context, a value up to `2_147_483_647` has the type `int` and a higher value up to `4_294_967_295` the type `uint`. Takt has no 64-bit integer type. The parser nevertheless reads decimal notation up to `9_223_372_036_854_775_807`, whereas notation with a prefix is limited to the value `0xFFFF_FFFF` already on reading.

The compiler distinguishes an invalid notation, such as a binary literal with the digit `2` (error [TK0003](/diagnostika-taktu/#tk0003)), exceeding the limit of the notation itself (error [TK0006](/diagnostika-taktu/#tk0006)) and a valid notation of a value that does not fit in the target type (error [TK2004](/diagnostika-taktu/#tk2004)).

### Integer arithmetic

Integer division truncates the result toward zero. The remainder has the sign of the dividend. A narrow integer result is cut to the width of the target when stored, but not automatically in every intermediate result. In the following example, `zero` is false, but `stored` contains zero.

```takt verify=body
byte a = 255;
byte b = 1;
bool zero = (a + b) == 0;
byte stored = a + b;
```

An intermediate result of narrow types is 32-bit and signed:

| Expression for `byte a = 1; byte b = 2;` | Value | Why |
| --- | --- | --- |
| `a - b` | −1 | The intermediate result is not cut to `byte`. |
| `(a - b) < 0` | `true` | The intermediate result is compared. |
| `byte c = a - b;` | 255 | Storing keeps the lower 8 bits. |
| `~(a - b)`, `(a - b) \| 0`, `(a - b) >> 1` | 0, 255, 127 | Bit operations first convert the operand to its type, that is, to 255. |
| `-17 / 5`, `-17 % 5` | −3, −2 | Division truncates toward zero, the remainder has the sign of the dividend. |

The detectors `prev` and `changed` also work with the intermediate result. If you need a value in the width of the type, convert it explicitly: `(byte)(a - b)`.

Overflow of `int` and `uint` at run time is not checked. The compiler rejects overflow in the computation of a constant (error [TK2004](/diagnostika-taktu/#tk2004)). Intentional narrowing is described in [type conversions](/typove-konverze/).

## Real numbers: `float`, `double`

| Takt | Corresponding IEC type | Representation | Values or range | Examples of literals |
| --- | --- | --- | --- | --- |
| `float` | `REAL` | 4 B, IEEE 754 binary32 | finite values from about −3.4 × 10³⁸ to 3.4 × 10³⁸ | `0.5`, `1e6` |
| `double` | `LREAL` | 8 B, IEEE 754 binary64 | finite values from about −1.8 × 10³⁰⁸ to 1.8 × 10³⁰⁸ | `0.5`, `1.5e40` |

The type `double` has both a larger range and a higher precision than `float`. The default value of both types is zero. Infinity and `NaN` are not literals; the notation of these values is given in [Type limits and other properties](#type-limits-minvalue-maxvalue-and-other-properties).

### Real literals

```takt verify=body
float fraction = 0.5;
double factor = 1.5e40;
```

![A real literal with a fractional part, an exponent or both.](/generated/syntax/Real.svg "Real literal")

The notation has a fractional part (`0.5`), an exponent (`1e6`) or both (`1.5e40`). If there is a decimal point, digits must be on both sides. An underscore separates digits. A literal normally has the type `float`, for a larger magnitude `double`; in a suitable context of a `double` declaration it is read without first being rounded to `float`. The arithmetic of `float` and its constant expressions have the precision of REAL. Real types support neither bit operators nor `%`.

## Bit strings: `word`, `dword`

| Takt | Corresponding IEC type | Representation | Values or range | Examples of literals |
| --- | --- | --- | --- | --- |
| `word` | `WORD` | 2 B (16 bits) | `0x0000` to `0xFFFF` | `0x000F`, `0b0000_1111` |
| `dword` | `DWORD` | 4 B (32 bits) | `0x0000_0000` to `0xFFFF_FFFF` | `0x8000_0000` |

The default value has all bits zero. The types `word` and `dword` have no literal notation of their own: for a mask, an [integer literal](#integer-literals) that fits in the width of the target type is used.

Bit strings support equality, inequality, bit operations and shifts. They support neither arithmetic nor ordering. The expression `alarmMask + 1` is therefore not valid (error [TK2002](/diagnostika-taktu/#tk2002)). A summary of the supported combinations is in the chapter [Expressions and operators](/vyrazy-operatori/).

## Type limits `MinValue`, `MaxValue` and other properties

The notation `byte.MaxValue` denotes the constant `255` of type `byte`: the name of a type precedes the dot and the name of the constant follows it. In contrast, `reading.IsFinite` works with the current value of the variable `reading`. Neither notation uses parentheses.

```takt verify=body
byte full = byte.MaxValue;       // 255
int lowest = int.MinValue;       // -2147483648
int registerBits = word.BitCount; // 16
```

| Name | What precedes the dot | Result |
| --- | --- | --- |
| `MinValue`, `MaxValue` | The name of an integer, bit or real type | The lower and upper limit as a constant of the same type. For real types both limits are finite, and `MinValue` is the most negative finite number. |
| `BitCount` | The name of an integer or bit type | The number of bits of the type as an `int`. |
| `NaN`, `PositiveInfinity`, `NegativeInfinity` | The name `float` or `double` | A special constant of the given real type. |
| `IsNaN`, `IsFinite`, `IsInfinity` | A value of type `float` or `double` | A logical value: whether the operand is not a number, is finite, or is an infinity of either sign. |

The same notations are supported by [aliases and nominal scalar types](/vycty-a-aliasy/) according to their underlying type. If `Register` is a nominal type declared with `typedef`, then `Register.MaxValue` has the type `Register`. Storage on the PLC is described in the chapter [Memory and platforms](/pamet-a-platformy/).
