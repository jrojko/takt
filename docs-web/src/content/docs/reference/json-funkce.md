---
title: Reading and writing JSON
slug: json-funkce
description: Typed mapping, validation, encoding and serialization without a dynamic object tree.
implementation: [behove-pomocne-rutiny]
sidebar: { order: 230 }
grammars: [jsonCalls, jsonEncodingOption, jsonObjectMap, jsonMapEntry]
diagnostics: [TK2075, TK2078, TK2080, TK2081, TK2082, TK2083]
related: [retezce-kodovani, struktury, pole, metody-a-volani, platformy-plc]
sources: [TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Json.cs, TaktCompiler/src/Takt.Compiler/Json/JsonRuntime.takt, TaktCompiler/src/Takt.Compiler/IR/FunctionLowering.Json.cs, TaktCompiler/tests/Takt.Tests/CodeGen/JsonTests.cs]
---

The `json` functions read text directly into declared variables, or write a structure or an array as text. They do not create a dynamic object tree. `json.parse` selects values according to a mapping; the following notation reads a single key into the variable `temperature`.

```takt verify=body
string[80] packet = utf8"{\"temperature\":21}";
int temperature;
bool received = json.parse(packet, { "temperature": out temperature }, encoding: "utf8");
```

The value is written only after the whole message has been validated. If `json.parse` returns `false`, the variable `temperature` stays unchanged. Targets must be declared before the call; the notation `out int x` is not allowed here (error [TK2078](/diagnostika-taktu/#tk2078)).

## Syntax

![The calls parse, tryGet, deserialize and serialize](/generated/syntax/jsonCalls.svg "Calls of the built-in JSON functions")

![Optional last argument of a reader](/generated/syntax/jsonEncodingOption.svg "Encoding of the input")

![Mapping: an object with at least one entry and an optional trailing comma](/generated/syntax/jsonObjectMap.svg "Selecting the entries of an object")

![A required and an optional key, nested mapping and targets with out](/generated/syntax/jsonMapEntry.svg "Key, target and default value")

## Reading and writing

| Notation | What it processes | Result |
| --- | --- | --- |
| `json.parse(source, { "key": out x, … })` | An object selected by a mapping | `bool` |
| `json.tryGet(source, "a.b[2]", out x)` | A single value at a constant path | `bool` |
| `json.deserialize(source, out value)` | A structure or a one-dimensional array according to the type of the target | `bool` |
| `json.serialize(value)` | An addressable structure or array | `string` |

The readers return `true` after successful validation and writing; `false` means a reading error. A call outside run-time code is not allowed (error [TK2078](/diagnostika-taktu/#tk2078)). `json` is a contextual name; your own symbol of the same name takes precedence. A path is a key separated by a dot or an index from zero, e.g. `[0].x`; a key with a dot can be written as `["a.b"]`. Negative indexes, wildcards and filters are not supported (error [TK2082](/diagnostika-taktu/#tk2082)).

## Mapping and types: `json.parse` and `json.deserialize`

`"key": out target` requires the key and a compatible type. The notation `"key"?: out target` denotes an optional entry. If the key is missing, the variable `target` stays unchanged. The notation `"key"?: out target = 0` instead sets a scalar target to a constant default value. The value `null` is not a missing entry. A nested mapping can be written directly: `"outer": { "inner": out value }`. A missing optional object does not require the entries inside, but makes their default values possible. Unknown keys are validated and skipped.

Without a further option, an array needs the exact number of elements. `"values": out samples, count: out used` accepts a variable number up to the capacity of the array; unused elements do not change. The variable `used` must have an integer type with a range that holds the capacity of the array. An extra element is an error, not a silent truncation. Deserialization of a structure requires every member that is not ignored. A partial update is expressed by a mapping in `json.parse`. A type without a supported representation in JSON cannot be used (error [TK2080](/diagnostika-taktu/#tk2080)). Nor must a mapping have an invalid or obviously overlapping target or a repeated key (error [TK2081](/diagnostika-taktu/#tk2081)). After decoding escape sequences, keys are compared with regard to letter case.

| Target type | Accepted JSON |
| --- | --- |
| `bool` | `true`, `false` |
| Integer type | Without a fractional part and an exponent, in the range of the type |
| `float`, `double` | A number in range; extreme underflow can give zero |
| `string[N]` | A string, the resulting bytes must fit |
| Enumeration | A declared numeric value, for `[Flags]` a combination of declared bits |
| Nominal scalar | According to the underlying type |
| One-dimensional array and Takt structure | An array and an object with corresponding members |

Time types, IEC bit strings, multidimensional arrays, IEC structures and a structure without serializable members are not accepted. A real conversion does not have to have the same result in the last bit as a parser on a PC.

## Encoding of the input: `encoding`

The default is Windows‑1250, regardless of the project option `stringLiteralEncoding`. All three reading calls accept `encoding: "utf8"` or `encoding: "cp1250"` (or recognized equivalent names) at the end. It is a literal, not a variable argument. The input bytes must be in the given encoding: a string does not carry it. The UTF-8 mode validates sequences, accepts proper surrogate pairs in escape notation and stores the output in UTF-8. The Windows‑1250 mode rejects a character outside its code page. A terminating zero cannot be stored in a string as part of the value. The capacity and the positions of errors are always **bytes**, not characters.

## Reading status: `json.error` and `json.errorPosition`

| `JsonError` | Reason |
| --- | --- |
| `None` | Success |
| `Syntax` | Invalid JSON or the input is not a single value |
| `Type` | Another type, e.g. `null` instead of a number |
| `Range` | Range of a value, enumeration or encoding |
| `Missing` | A required key or element is missing |
| `Capacity` | The target is too small or a `tracked` input was truncated |
| `Depth` | More than 32 nested arrays and objects |
| `Duplicate` | A repeated mapped key |

`json.error` and `json.errorPosition` are read-only properties of the last reading; the position from zero points to a byte, on success and without a particular position it is −1. The syntax of the whole document takes precedence over errors of the target entries. Duplicates are watched for the keys that are looked for, not for all unknown data. `JsonError` is created in a program that uses the reading part of JSON.

## Serialization: `json.serialize`

The result of `serialize` is the text of a structure or an array in the order of declaration. The argument should be repeatedly readable (a variable, a member, an element with a simple index). `json.serialize` has no `encoding:` argument and does not re-encode text stored in variables.

## Attributes of members: `[JsonName]`, `[JsonFormat]` and `[JsonIgnore]`

| Attribute | Effect on a member of a structure |
| --- | --- |
| `[JsonName("key")]` | The member is named `"key"` in JSON. |
| `[JsonFormat("F2")]` | A real member is written with two decimal places. |
| `[JsonIgnore]` | The member is left out in both reading and writing. |

All serialized real members need a format. The compiler rejects an invalid use of the attributes or a collision of keys (error [TK2083](/diagnostika-taktu/#tk2083)).

## JSON template: `json $"""…"""`

A separate value can be inserted into a JSON template `json $$"""{{x}}"""`. The inserted strings are escaped; the surrounding JSON template is validated at compile time. If the whole message does not fit, the result is empty; for a tracked target, `Truncated` can be checked. If the estimated length of the message exceeds the capacity of the target, the compiler points out the possibility of an empty result (warning [TK2075](/diagnostika-taktu/#tk2075)). Serialization does not change the last reading status.

:::caution[Memory and concurrency]
The input is at most 255 bytes and the reader uses shared buffers. Two-pass writing prevents a partial update when the message has an error, not an interruption by another process. The readers are therefore not safe when native processes that can interrupt each other run concurrently.
:::
