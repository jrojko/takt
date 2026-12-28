---
title: Built-in functions and properties
slug: vestavene-funkce
description: Mathematics, compile-time queries and an overview of the built-in interfaces of Takt.
implementation: [behove-pomocne-rutiny]
sidebar: { order: 210 }
grammars: [numericIntrinsics, compileTimeQueries]
diagnostics: [TK2035, TK2067, TK2069, TK4004, TK4006, TK4007]
related: [vyrazy-operatori, datum-a-cas, retezce-kodovani, cyklus-a-reaktivita, json-funkce, spoluprace-s-iec]
sources: [TaktCompiler/src/Takt.Compiler/Builtins/BuiltinMembers.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs, TaktCompiler/src/Takt.Compiler/Math/TangentRuntime.takt.in]
---

Built-in functions are part of the Takt language and do not require a Mosaic library. Mathematical calls compute with values; compile-time queries such as `sizeof` or `nameof` return a constant derived from a declaration. A visible user declaration or an available IEC function can hide a built-in name.

```takt verify=body
float measured = 18.0;
float limited = clamp(measured, 0.0, 15.0);
float radians = rad(limited);
float slope = tan(radians);
```

## Syntax

![Mathematical functions with one and more arguments](/generated/syntax/numericIntrinsics.svg "Mathematical functions")

![The compile-time queries nameof, countof, sizeof and implements](/generated/syntax/compileTimeQueries.svg "Compile-time queries")

## Mathematical functions

| Notation | Meaning |
| --- | --- |
| `sin(x)`, `cos(x)`, `tan(x)` | Trigonometric functions, angle in radians |
| `asin(x)`, `acos(x)`, `atan(x)` | Inverse functions; result in radians |
| `sqrt(x)`, `exp(x)` | Square root, exponential with base e |
| `ln(x)`, `log(x)` | Natural and decimal logarithm |
| `deg(x)`, `rad(x)` | From radians to degrees and back, without wrapping the interval |
| `pow(x, y)` | Power, mixed real types become `double` |
| `abs(x)` | Absolute value |
| `clamp(x, lo, hi)` | An integer or real result of the type of `x`, limited by the bounds |
| `saturatingAdd(x, y)`, `saturatingSub(x, y)` | Sum and difference of integer values or `time` intervals, limited by the range of the type of `x` |

Real mathematical functions accept positional arguments of type `float` or `double` and return a value of a real type. The limitations for `clamp` and the saturating operations are different. Smaller integers and exactly representable constants can be converted according to the rules of the particular function; neither a run-time `int` nor `uint` adapts automatically to a real overload as in C#. In addition, `abs` accepts signed integers: `sbyte` and `short` return `int`; the smallest `int` stays the same, because it has no positive counterpart in this type. Unsigned integer types are not an argument of `abs` (error [TK2067](/diagnostika-taktu/#tk2067)).

| Notation | Result |
| --- | --- |
| An integer variable `int` or `uint` as an argument of a real function | The compiler rejects it (error [TK2067](/diagnostika-taktu/#tk2067)). Convert it: `sin((double)angle)`. |
| A named argument | Cannot be used (error [TK4007](/diagnostika-taktu/#tk4007)). |
| A different number of arguments | The compiler rejects it (error [TK4006](/diagnostika-taktu/#tk4006)). |
| A call as a separate statement | The result cannot be discarded (error [TK4004](/diagnostika-taktu/#tk4004)). |
| An IEC function of the same name in the project, for example `DEG` from the OSCAT library | Takes precedence over the built-in one and can behave differently. |
| An input outside the domain: `asin(2.0)`, `sqrt` or `ln` of a negative number | NaN. Check it with `IsFinite`. |

### Bounds and overflow: `clamp`, `saturatingAdd`, `saturatingSub`

The arguments `lo` and `hi` in the call `clamp(x, lo, hi)` are implicitly converted to the type of `x`. The compiler rejects reversed constant bounds (error [TK2069](/diagnostika-taktu/#tk2069)). Reversed run-time bounds return the upper bound (`min(max(x, lo), hi)`). NaN in any real argument gives NaN. The same evaluation of the arguments exactly once and in the order in which they are written applies to the saturating operations.

### Computing at compile time and at run time

The compiler computes ordinary finite constant results. The run-time results of the PLC instructions, especially outside the domain, are generally not identical to the last bit with constant folding. For small arguments, `tan` uses the native instruction; for other finite values it reduces the angle in a helper function (in LREAL, for very large arguments with a table of 2/π). Every type used shares one helper code; a run-time call adds one level to the [call budget](/platformy-plc/). Infinity and NaN return NaN, the sign of zero does not change. A finite result near a singularity is not guaranteed. The property `slope.IsFinite` distinguishes a finite result from an infinite or undefined one. The instruction used directly in ST does not change.

## Compile-time queries

| Notation | Result without a run-time read |
| --- | --- |
| `nameof(x.member)` | The last identifier in the source notation |
| `countof(array)` | The number of all elements of a fixed array, including a multidimensional one |
| `sizeof(T)`, `sizeof(x.member)` | The size in bytes of a supported type according to storage in the target |
| `x implements IFoo`, `implements(x, IFoo)` | A static test of a type without executing the expression |

`sizeof` accepts types and value members, not interfaces, components, an arbitrary reference, an IEC structure or a direct type argument with a square bracket. An array is given in `sizeof` by the name of the variable.

| Type | `sizeof` |
| --- | --- |
| `bool`, `byte`, `sbyte` | 1 |
| `short`, `ushort`, `word` | 2 |
| `int`, `uint`, `dword`, `float`, `time`, `tod` | 4 |
| `double`, `date`, `dt` | 8 |
| `string[N]`, `string[N tracked]` | N + 1, N + 2 |
| a `bool` array of `n` elements | `n / 8` rounded up |
| `struct` | The sum of the members without alignment. Neighboring `bool` members share a byte, every other member starts on a new one. An empty structure has 1. |

The compiler rejects an unsupported argument of `sizeof` (error [TK2035](/diagnostika-taktu/#tk2035)).

## Specialized interfaces

- For constants of a type such as `byte.MaxValue` and `float.NaN` and tests of a particular value such as `slope.IsFinite`, see [scalar types](/skalarni-typy/).
- For `date`, `tod`, `dt` from parts and their calendar properties, see [date and time](/datum-a-cas/). The PLC clock is provided by the library function `GetDateTime()` according to [IEC interoperability](/spoluprace-s-iec/).
- For `message.Length`, `message.Capacity`, `message.Substring(0, 2)` and other byte operations, see [strings](/retezce-kodovani/); for dimensions and bounds, see [arrays](/pole/).
- For the reduction of groups, see [aggregation](/agregace-a-hromadne-operace/); for `Cycle`, `elapsed`, edges and timers, see [reactivity](/cyklus-a-reaktivita/).
- For `Tasks.<method>.Enable()`, `Disable()` and `Enabled`, see [process attributes](/procesni-atributy/).
- For `json.parse`, `serialize` and other typed operations, see [JSON](/json-funkce/).
