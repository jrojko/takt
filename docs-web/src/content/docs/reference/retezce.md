---
title: Strings and encoding
slug: retezce-kodovani
description: Capacity in bytes, literal prefixes and safe work with UTF-8.
sidebar: { order: 50 }
grammars: [stringLiteral]
diagnostics: [TK0012, TK2029, TK2030, TK2037, TK2071, TK2072, TK2073, TK4004]
related: [typove-konverze, diagnostika-taktu, pole, json-funkce]
implementation: [pamet-a-platformy]
sources: [TaktCompiler/Takt.ebnf, TaktCompiler/src/Takt.Compiler/Symbols/StringSupport.cs, TaktCompiler/src/Takt.Compiler/IR/FunctionLowering.StringMethods.cs, TaktCompiler/tests/Takt.Tests/CodeGen/StringMethodTests.cs, TaktCompiler/docs/language-constructs/strings.md]
---

The type `string` holds text as a sequence of bytes with a fixed capacity; for example, `string[2]` has room for two bytes of text.

```takt verify=body
string[12] message = "Ready";
```

## Notation of string literals

![A string literal: an optional prefix, then an ordinary, raw or interpolated string.](/generated/syntax/stringLiteral.svg "String literal")

An ordinary literal is in double quotes on one line. The notations `\n`, `\r`, `\t`, `\\` and `\"` denote a line feed, a carriage return, a tab, a backslash and a quotation mark.

## Capacity of `string[N]` and representation

`string[N]` stores at most **N bytes** of text and a hidden terminating zero; `N` is from 1 to 255. `string` alone means `string[80]`. The compiler rejects a capacity outside the allowed range (error [TK2029](/diagnostika-taktu/#tk2029)). When the compiler knows the length of an explicitly encoded constant in advance, [it rejects a target that is too small](#encoding-of-literals). A copy of a value at run time can be cut to the capacity of the target.

A string variable carries no information about encoding. `Substring(start, count)`, comparisons and the other string operations work on bytes; positions in methods start at zero.

:::caution[A slice can split a UTF-8 character]
`utf8"č"` takes two bytes. The call `Left(1)` on this value returns the first byte; that is not the whole character `č` in UTF-8.
:::

## Encoding of literals

A `.takt` source file is always in UTF-8. This determines how the compiler reads characters in the source, not which bytes it stores for them in the PLC. The encoding of a literal is chosen at compile time:

| Notation or setting | Encoding used |
| --- | --- |
| `utf8"č"`, `cp1250"č"`, `ascii"OK"` | The encoding is determined by the prefix of the particular literal. It takes precedence over the project setting. |
| `"č"` in a project with `stringLiteralEncoding` set | The encoding is determined by the setting of the `.taktproj` project, for example `"stringLiteralEncoding": "utf-8"`. |
| `"č"` without a project setting | Windows-1250 regardless of the default encoding of the operating system. |

The prefix is placed without a space right before the quotation marks, or before the `$` or `$$` character of a template. It also applies to raw literals, for example `utf8"""č"""`. The compiler supports UTF-8 and the available single-byte encodings compatible with ASCII, such as `cp1250`, `cp1251` and `ascii`; it does not support UTF-16. It does not replace a character that has no representation in the chosen encoding with a question mark. An unknown or unsupported encoding, a character that cannot be converted, a zero byte in the text or more than 255 bytes are an error (error [TK2030](/diagnostika-taktu/#tk2030)).

The same character `č` has one byte in Windows-1250 (`E8`) and two in UTF-8 (`C4 8D`). Both notations therefore fit into `string[2]`, but their lengths differ:

```takt verify=body
string[2] display = cp1250"č";
string[2] network = utf8"č";
int displayBytes = display.Length; // 1
int networkBytes = network.Length; // 2
```

Capacity is judged by the encoded bytes. For example, `utf8"AČČ"` needs five bytes. For the target `string[3]`, the compiler rejects such an explicitly encoded literal (error [TK2030](/diagnostika-taktu/#tk2030)).

```takt verify=body expect=TK2030
string[3] tooSmall = utf8"AČČ";
```

At run time, a string does not remember the encoding used. Neither an assignment nor ordinary operations re-encode bytes. A prefix of an interpolated template encodes its fixed text but does not re-encode the already stored bytes of a string inserted from a variable. It is therefore possible to mix different encodings unintentionally even within one value.

## Raw literals: `"""…"""`

A raw literal preserves backslashes. The one-line notation encloses the content directly between triple quotes:

```takt verify=body
string path = """C:\Data\log.txt""";
```

In the multi-line notation, the delimiters are on separate lines. The indentation of the closing triple quotes determines the exact prefix of spaces and tabs that is removed from every non-empty line. In the example, the result is `"first\nsecond"`: the delimiter lines create no LF at the edges, and inner line ends are unified to LF.

```takt verify=body
string notes = """
    first
    second
    """;
```

The compiler rejects an incorrect form of the quotes or of the indentation (error [TK0012](/diagnostika-taktu/#tk0012)).

## Normalizing white space: `compact`

The modifier `compact` can precede a raw literal `"""…"""` or a raw template `$$"""…"""`. After the indentation has been processed, it joins every inner sequence of ASCII spaces, tabs and line ends into one space and removes those at the edges. In the first example, this gives `"A B"`.

```takt verify=body
string words = compact """
    A
       B
    """;
```

In a raw template, only the fixed text changes, not the bytes of the inserted value. In the example, the spaces after `text:` are merged into one, but the three spaces inside the variable `label` remain.

```takt verify=body
string label = "A   B";
string message = compact $$"""  text:   {{label}}  """;
// Result: "text: A   B"
```

`compact` does not distinguish whether a space is inside quotes in the fixed text. For structured JSON, [JSON templates](/json-funkce/) are used, not `compact`. The modifier does not belong before an ordinary `"…"` or `$"…"`.

## Interpolated literals: `$"…"` and `$$"""…"""`

```takt verify=body
float temp = 23.45;
int room = 3;
string[40] status = $"Room {room:D3}: {temp:F1}";
string[40] text = $$"""Room {{room:D3}}""";
```

An ordinary template `$"…{expression}…"` inserts the value of an expression; a doubled brace in the text writes a literal brace. A raw template `$$"""…{{expression}}…"""` delimits the holes with double braces and allows several lines. For `float` and `double`, `F0` to `F9` select the number of decimal places; for an integer, `D1` to `D9` select the minimum number of digits. Any other format is invalid (error [TK2073](/diagnostika-taktu/#tk2073)). [JSON templates](/json-funkce/) add syntax validation and their own rules for types, escaping and overflow.

## Properties and methods

Properties and methods are available after a dot following a string value. The notation `message.Length` reads a property without parentheses, whereas `message.Left(2)` calls a method with an argument in parentheses.

~~~takt verify=body
string[12] message = "Ready";
int used = message.Length;         // 5 bytes
int space = message.FreeSpace;     // 7 bytes
string[2] prefix = message.Left(2); // "Re"; message stays "Ready"
~~~

| Notation after a string value | Meaning |
| --- | --- |
| `Length`, `Capacity`, `FreeSpace` | The length, the capacity and the free space in bytes without the terminating zero (`int`). The capacity is known from the type. |
| `IsEmpty`, `IsFull` | A test for zero length or a full buffer (`bool`). |
| `IndexOf(text)` | The first occurrence counted from 0, or −1. |
| `Contains(text)`, `StartsWith(text)`, `EndsWith(text)` | A test of occurrence, beginning and end (`bool`). |
| `Left(count)`, `Right(count)` | The given number of bytes from the edge. |
| `Substring(start, count)` | A slice of a number of bytes from the given position. |
| `Insert(index, text)` | A copy with an insertion before the given position. |
| `Remove(index, count)` | A copy without the given section. |
| `Replace(index, count, text)` | A replacement of a section, not a search and replacement of text. |

A method does not change the source: `text = text.Remove(0, 1);` stores the changed result; `text.Remove(0, 1);` alone, with a discarded result, is not accepted (error [TK4004](/diagnostika-taktu/#tk4004)). Methods take positional arguments. The compiler rejects a negative **constant** for a position or count (error [TK2071](/diagnostika-taktu/#tk2071)). A negative run-time value is limited to zero. Reaching past the end is limited to the remaining length: an insertion past the end appends, a slice returns empty text. A search for empty text succeeds; `IndexOf` returns 0. Comparison is by bytes, not by national sorting or Unicode rules.

A string intermediate result of methods can have a capacity of up to 255, so `var part = s.Left(2);` does not have to mean a small buffer. An explicit declaration of the result determines the capacity of its storage. Takt does not yet have a general built-in interface for a member that converts letter case or encoding at run time; such functions can be part of a particular IEC library.

### Rewriting from ST

ST string functions are not used in Takt. Positions start at one in ST and at zero in Takt:

| ST | Takt |
| --- | --- |
| `LEN(s)` | `s.Length` |
| `LEFT(s, L)`, `RIGHT(s, L)` | `s.Left(L)`, `s.Right(L)` |
| `MID(s, L, P)` | `s.Substring(P - 1, L)` |
| `CONCAT(a, b)` | `a + b` |
| `INSERT(a, b, P)` | `a.Insert(P - 1, b)`; Mosaic inserts before position `P` |
| `DELETE(s, L, P)` | `s.Remove(P - 1, L)` |
| `REPLACE(a, b, L, P)` | `a.Replace(P - 1, L, b)` |
| `FIND(a, b)` | `a.IndexOf(b) + 1`; text that is not found gives 0 in both cases |

### Assignment `=`, appending `+=` and the `Truncated` flag

`a + b` joins values. `a += b;` captures the target and its original value before evaluating the right-hand side, and appends the text. When copying or joining, the capacity of the target applies; a variable with a tight capacity is therefore not safe for data whose completeness has to be verified.

```takt verify=body
string[5 tracked] buffer;
string[12] reading = "123456789";
buffer = reading;
bool incomplete = buffer.Truncated;
buffer += "!";
```

`string[N tracked]` adds the readable flag `Truncated`. An ordinary string takes `N + 1` bytes including the terminating zero; a tracked one `N + 2`. With `=`, the flag corresponds to a loss during the write or to an earlier truncation of the source; with `+=`, the previous flag of the target is added too. Filling the capacity exactly is not truncation. An intentional slice does not set the flag by itself, but keeps an existing truncation. A copy to an ordinary string discards the flag. A direct reference binding must match in both capacity and mode. An `in` input port can also be bound to an expression with a value conversion according to the rules of [ports](/typovane-porty-a-io/#direct-and-computed-bindings). A direct export to IEC does not use the tracked representation.

The second pair of brackets in `string[20][5]` denotes an array of five strings: the capacity of each is 20 bytes. See [arrays](/pole/).

Unlike a run-time input, a negative constant start of a slice is rejected:

```takt verify=body expect=TK2071
string[8] data = "Ready";
string[8] invalid = data.Substring(-1, 2);
```

For the context of temporary buffers, see the [memory model](/pamet-a-platformy/).
