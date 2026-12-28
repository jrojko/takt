# Strings, formatting and making messages

[← Overview of language constructs and proposals](README.md)

## Current implementation

| ID | Construct | State | Implemented | Remaining |
|---|---|---|---|---|
| [X01](#x01) | Multiline string literals | Implemented |  | — |
| [X02](#x02) | Automatic removal of common indentation | Implemented |  | — |
| [X03](#x03) | Raw string literals – `"""` | Implemented |  | — |
| [X04](#x04) | Interpolation – `$"..."` | Implemented |  | A run in the F2 and F1 simulators and on a PLC. |
| [X05](#x05) | Multiline interpolation – `$$"""` | Implemented |  | A run in the F2 and F1 simulators and on a PLC. |
| [X06](#x06) | Format specifications of interpolation | Implemented |  | A run in the F2 and F1 simulators and on a PLC. |
| [X07](#x07) | `compact` – normalization of whitespace | Implemented |  | — |
| [X08](#x08) | `json` – compact typed JSON template | Implemented |  | A run in the F2 and F1 simulators and on a PLC. |
| [X09](#x09) | Compile-time check of a JSON template | Implemented |  | — |
| [X10](#x10) | Writing an interpolation directly to the target buffer | Implemented |  | A run in the F2 and F1 simulators and on a PLC. |
| [X11](#x11) | Optimization of the concatenation `+=` | Implemented |  | A run in the F2 and F1 simulators and on a PLC. |
| [X12](#x12) | A separate type `StringBuilder` | Rejected |  | Not planned; `string[N]` and `+=` do the job. |
| [X13](#x13) | Static analysis of the maximum string length | Implemented |  | — |
| [X14](#x14) | Ordinary string literal and escape sequences | Implemented |  | — |
| [X15](#x15) | `string[N]` – capacity, copying and references | Implemented |  | — |
| [X16](#x16) | Arrays of strings `string[N][…]` | Implemented |  | — |
| [X17](#x17) | String concatenation `+` | Implemented |  | — |
| [X18](#x18) | String comparison | Implemented |  | — |
| [X19](#x19) | `Length` – string length (`LEN`) | Implemented |  | A run in the F2 and F1 simulators and on a PLC; a build of the xPRO in Mosaic. |
| [X20](#x20) | `IndexOf` – search in a string (`FIND`) | Implemented |  | A run in the F2 and F1 simulators and on a PLC; a build of the xPRO in Mosaic. |
| [X21](#x21) | `Left`, `Right` – edge of a string | Implemented |  | A run in the F2 and F1 simulators and on a PLC; a build of the xPRO in Mosaic. |
| [X22](#x22) | `Substring` – part of a string (`MID`) | Implemented |  | A run in the F2 and F1 simulators and on a PLC; a build of the xPRO in Mosaic. |
| [X23](#x23) | Joining several strings `a + b + c` (`CONCAT`) | Implemented |  | — |
| [X24](#x24) | `Insert` – insertion into a string (`INSERT`) | Implemented |  | A run in the F2 and F1 simulators and on a PLC; a build of the xPRO in Mosaic. |
| [X25](#x25) | `Remove` – removing part of a string (`DELETE`) | Implemented |  | A run in the F2 and F1 simulators and on a PLC; a build of the xPRO in Mosaic. |
| [X26](#x26) | `Replace` – replacing part of a string (`REPLACE`) | Implemented |  | A run in the F2 and F1 simulators and on a PLC; a build of the xPRO in Mosaic. |
| [X27](#x27) | Explicit conversions from and to a string | Implemented |  | — |
| [X28](#x28) | String assignment `+=` | Implemented |  | — |
| [X29](#x29) | Built-in properties of strings | Implemented |  | — |
| [X30](#x30) | `string[N tracked]` – tracking truncation (`Truncated`) | Implemented |  | A run in the F2 and F1 simulators and on a PLC. |
| [X31](#x31) | `Contains` – substring test | Implemented |  | A run in the F2 and F1 simulators and on a PLC; a build of the xPRO in Mosaic. |
| [X32](#x32) | `StartsWith` – test of the beginning of a string | Implemented |  | A run in the F2 and F1 simulators and on a PLC; a build of the xPRO in Mosaic. |
| [X33](#x33) | `EndsWith` – test of the end of a string | Implemented |  | A run in the F2 and F1 simulators and on a PLC; a build of the xPRO in Mosaic. |

```csharp
global string[16] prefix = "Zone";
global string[16][2] labels = ["Kitchen", "Garage"];
global string path = """C:\Data\log.txt""";
global string text = """
    first line
      indented line
    """;
global string command = compact """
    channel   living-room
    enabled   true
    """;

void UpdateLabel()
{
    labels[0] = prefix + " 1";
}
```

Sources: [grammar of string literals](../../Takt.g4), [string support](../../src/Takt.Compiler/Symbols/StringSupport.cs), [conversion to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs) and the [integration scenario of strings](../../tests/Integration/test_strings.py).

<a id="metody-retezcu"></a>

## Built-in methods and properties of strings

The preferred way of working with strings in Takt is the built-in methods, [properties](#x29) and the operators `+`, `+=`. The global functions `LEN`, `FIND`, `LEFT`, `RIGHT`, `MID`, `CONCAT`, `INSERT`, `DELETE` and `REPLACE` stay unchanged for compatibility with IEC: the same signatures, positions from 1 and lookup of their names regardless of letter case. The new names are case-sensitive (`s.indexOf` is the error TK1007). The methods need no object, boxing, dynamic allocation or runtime.

| Method | Result | Meaning |
|---|---|---|
| `IndexOf(text)` | `int` | The position of the first occurrence from 0, otherwise −1. |
| `Contains(text)`, `StartsWith(text)`, `EndsWith(text)` | `bool` | Test of a substring, the beginning and the end. |
| `Left(count)`, `Right(count)` | string | The first or last `count` bytes. |
| `Substring(start, count)` | string | `count` bytes from the position `start`. |
| `Insert(index, text)` | string | A copy with the text inserted before `index`. |
| `Remove(index, count)` | string | A copy without `count` bytes from `index`. |
| `Replace(index, count, text)` | string | A copy in which `text` replaces `count` bytes from `index`. |

```csharp
string[20] text = "ABCDE";

text.IndexOf("C");                  // 2
text.IndexOf("X");                  // -1
text.Substring(1, 3);               // "BCD"
text = text.Replace(0, 2, "xy");    // "xyCDE"
result = text.Left(10).Insert(0, "ID:");
```

**Units and comparison.** Positions and counts are bytes regardless of the encoding; a cut can split a UTF-8 character. Comparison is by bytes, that is case-sensitive, without cultural and Unicode transformations.

**Arguments.** The methods accept only positional arguments. Positions and counts are any integer type.

| Situation | Behaviour |
|---|---|
| A negative **constant** index or count | Compilation error TK2071. |
| A negative **dynamic** value | 0 is used. |
| `index` or `start` greater than `Length` | `Length` is used: `Insert` and `Replace` append at the end, `Substring` returns an empty text, `Remove` removes nothing. |
| `count` greater than the rest of the text | It is limited to `Length - index`, for `Left` and `Right` to `Length`. |
| `uint` above the range of `int` | Compared as unsigned, it is a large value. |
| An empty searched text | `IndexOf` returns 0; `Contains`, `StartsWith` and `EndsWith` return `true`, over an empty string too. |
| A result longer than the capacity | It is truncated to the capacity of the target, an intermediate result to at most 255 bytes ([X30](#x30)). |

The methods raise no exceptions and do not stop the PLC. The compiler limits the values in the IR, so the Mosaic instructions get only valid positions. The behaviour of IEC functions out of range is not carried over to the methods.

**Evaluation.** The receiver and the arguments are evaluated once, from left to right. If a later argument runs statements (for example a call of a method that changes the receiver), the text of the receiver and of the earlier arguments is captured to a temporary buffer first. The methods do not change the source. Discarding the result (`text.Insert(0, "x");`) is the error TK4004. A method cannot be used as a value without parentheses (TK1006).

**Constants.** With a constant receiver and arguments the method is evaluated at compile time by the same rules and can be used in `static assert`. A result longer than 255 bytes is not folded and is processed at run time. The comparison of two constant strings with the operator `==` is folded too ([X18](#x18)).

**Type and capacity.** Like every string expression, a string result has the capacity 255, so `var part = text.Left(2);` infers `string[255]`. The helper buffer has only the necessary size derived from the capacities of the operands and a constant count.

**Direct write.** If the target is not a tracked string and no operand can share memory with it (a constant, a temporary value or another directly stored variable), the method writes directly to the target, for example `result = text.Left(2);`. Otherwise, for example in `text = text.Insert(2, "XYZ");`, it is built in a helper buffer and copied. `EndsWith` compares the end of the source in place without a copy.

**Use in expressions.** The methods and properties work in chaining, in the conditions `on rising(message.Contains("ONLINE"))` and `on changed(text.IndexOf("a"))` and in projections of aggregations over an array of strings, for example `any(lines.StartsWith("E"))`.

**xPRO.** The methods share instructions with the IEC functions: `SFND` (`IndexOf`, `Contains`, `StartsWith`), `SCMP` (`EndsWith`), `SLFT`, `SRGT`, `SMID`, `SINS`, `SDEL`, `SREP`. Positions from 0 match the operands of the instructions, no subtraction of 1 is generated for the methods. Two exceptions come from a [measurement on F2](../../../docs/developers/platform.md#string-instructions):

- If the result of `Right` or `Remove` does not have to fit in the target, it is built in a helper buffer for the whole result and copied. `SRGT` would keep the end of the text in a shorter target, and `SDEL` writes a wrong text and can overwrite memory after the target.
- If by the capacities the result of `Insert` or `Replace` can exceed 255 bytes, neither `SINS` nor `SREP` is emitted, because with a long result it [stops the simulator](../../../docs/developers/platform.md#string-instructions). The result is composed from the beginning of the text, the inserted part and the end of the text and truncated to the capacity of the target.

**Target platforms.** The compiler generates the same sequence for Foxtrot 2 and Foxtrot 1 (K) and does not distinguish them. The extreme positions were measured on 30 November 2026 in the F2 simulator; they are not verified on K or on a real PLC.

<a id="iec-okraje"></a>

**Historical comparison with IEC/ST (measured on F2).** The following functions are not built-in syntax of Takt. `L` is a length, `P` a position from 1:

| Function | Position outside the text | Length |
|---|---|---|
| `INSERT(s, t, P)` | `P` less than 1 or greater than the length + 1 appends `t` at the end | — |
| `REPLACE(s, t, L, P)` | the same and nothing is removed | `L` greater than the rest, and also a negative one, removes the rest |
| `DELETE(s, L, P)` | the text does not change | `L` greater than the rest, and also a negative one, removes the rest |
| `MID(s, L, P)` | an empty result | a negative length returns the rest (measured -1 and -32768) |
| `LEFT(s, L)`, `RIGHT(s, L)` | — | a negative length returns the whole text (measured -1 and -32768) |

Takt uses its own procedures of limiting positions and lengths, not these historical IEC rules. `SDEL` and `SREP` themselves [stop the simulator at the length -1](../../../docs/developers/platform.md#string-instructions), so the compiler passes them every negative length as -32768.

**Tests.** [Unit tests](../../tests/Takt.Tests/CodeGen/StringMethodTests.cs) cover constant evaluation, diagnostics and the IR. A runnable [program](../../tests/verify/StringMethods.takt) and a [scenario](../../tests/Integration/test_stringmethods.py) compare the results with a reference model and are prepared for F2, F1 and a real PLC.

Source code: [catalog of members](../../src/Takt.Compiler/Builtins/BuiltinMembers.cs), [binding and constants](../../src/Takt.Compiler/Binding/SemanticAnalyzer.BuiltinMembers.cs), [conversion to IR](../../src/Takt.Compiler/IR/FunctionLowering.StringMethods.cs), [xPRO](../../src/Takt.Backend.XPro/XProEmitter.cs).

### Rewriting string operations from IEC/ST

| Earlier notation | Takt |
|---|---|
| `LEN(s)` | `s.Length` |
| `LEFT(s, n)`, `RIGHT(s, n)` | `s.Left(n)`, `s.Right(n)` |
| `MID(s, n, p)` | `s.Substring(p - 1, n)` |
| `FIND(s, t)` | `s.IndexOf(t)` (from 0; −1 when not found) |
| `INSERT(s, t, p)` | `s.Insert(p - 1, t)` |
| `DELETE(s, n, p)` | `s.Remove(p - 1, n)` |
| `REPLACE(s, t, n, p)` | `s.Replace(p - 1, n, t)` |
| `CONCAT(a, b, c)` | `a + b + c` |

The conversion of the position holds for valid indexes. Takt determines the behaviour out of range, not
the historical edge behaviour of IEC. Write scalar conversions from a text and to a text as `(int)s` and `(string)n`. For an ordinary format of a number use interpolation, for example `$"{temperature:F1}"` or `$"{count:D3}"`. It is not a general replacement of a `printf` format string.

Conversion of letter case, extended parsing rules and a change of encoding have no direct built-in counterpart yet. If you need them, import a concrete Mosaic library; its functions are not part of the Takt language.

### Future proposals

`Trim()`, `LastIndexOf(text)` and `Replace(old, new)` can be considered. The current compiler does not implement them and they have no ID of their own. For `Replace(old, new)` it will be necessary to distinguish the overload from `Replace(index, count, text)` and to determine the behaviour for an empty `old`.

## Constructs X implemented earlier

<a id="x14"></a>

### X14 – Ordinary string literal and escape sequences

**Difficulty:** 1 · **Usefulness:** 5

An ordinary literal is in double quotes on one line. It supports escaping of quotes, the backslash, LF, CR and the tab (`\"`, `\\`, `\n`, `\r`, `\t`). For example `"C:\\Data\tlog"` contains one backslash and a tab. The lexer rejects an unterminated literal, the AST decodes the escape sequences. The encoding is chosen by a prefix (such as `utf8` or `cp1251`), by the setting `stringLiteralEncoding`, otherwise Windows-1250. The analysis verifies that the text can be represented, contains no zero byte and keeps the limit of 255 bytes. The backend stores the exact encoded bytes with a hidden zero. [Grammar](../../Takt.g4), [AST](../../src/Takt.Syntax/Parsing/AstBuilder.cs), [encoding](../../src/Takt.Compiler/Symbols/StringSupport.cs), [lexer test](../../tests/Takt.Tests/Syntax/LexerTests.cs), [test of values](../../tests/Takt.Tests/Syntax/AstTests.cs).

<a id="x15"></a>

### X15 – `string[N]` – capacity, copying and references

**Difficulty:** 2–3 · **Usefulness:** 5

`string[12] label;` holds at most 12 bytes of text without information on the encoding, plus a hidden final zero. The capacity is 1–255, the default `string` is `string[80]` and the default value is empty. An assignment and passing by value copy the text and truncate it to the capacity of the target, for example `string[3] code = "ABCD";` contains `ABC`. The parameters `ref` and `out` and ports require an equal capacity. Strings are checked as separate types with a capacity, xPRO uses a limited target buffer. [String type](../../src/Takt.Compiler/Symbols/Symbols.cs), [check of declarations](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [generation of a copy](../../src/Takt.Backend.XPro/XProEmitter.cs), [tests of golden output](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [integration scenario](../../tests/Integration/test_strings.py).

<a id="x16"></a>

### X16 – Arrays of strings `string[N][…]`

**Difficulty:** 2 · **Usefulness:** 4

`string[16][2] names = ["Kitchen", "Garage"];` is an array of two strings, each with the capacity 16. The second pair of brackets expresses the shape of the array, for example `string[16][1..4]`. Indexing and bounds of arrays of strings are the same as for arrays of values, the first brackets with the capacity require one nonnegative length 1–255. The compiler uses the IEC array `STRING[N]` and an element step of `N + 1` bytes. [Grammar](../../Takt.g4), [resolution of types](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Lookup.cs), [reference output](../../tests/Takt.Tests/Golden/StringArrays.mos.txt), [integration scenario](../../tests/Integration/test_stringarrays.py).

<a id="x17"></a>

### X17 – String concatenation `+`

**Difficulty:** 2 · **Usefulness:** 5

`text = prefix + " / " + value;` requires string operands. Constant parts can be folded at compile time if the result fits in 255 bytes. At run time the IR collects the parts and the generator writes them in order to a limited target with the instructions `SCON`. The conversion of other types to a text is explicit by [X27](#x27). [Type check](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [backend](../../src/Takt.Backend.XPro/XProEmitter.cs), [integration scenario](../../tests/Integration/test_strings.py).

<a id="x18"></a>

### X18 – String comparison

**Difficulty:** 2 · **Usefulness:** 5

`label == "Start"` and `label < "Stop"` use the same comparison as `!=`, `<=`, `>` and `>=`. Both operands are strings of any capacities, the result has the type `bool`. The order is lexicographic by the stored bytes and case-sensitive. The backend uses `SCMP`. A comparison of two constant strings is a constant expression (D-113): the compiler compares the encoded bytes and the result can be used in `static assert`, `static if`, `const` and in the bound of an array. The same holds for constant chaining and ranges. [Binding of a comparison](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [xPRO](../../src/Takt.Backend.XPro/XProEmitter.cs), [comparison tests](../../tests/Takt.Tests/CodeGen/ComparisonTests.cs), [integration scenario](../../tests/Integration/test_strings.py).

<a id="x19"></a>

### X19 – `Length` – string length (`LEN`)

**Difficulty:** 1 · **Usefulness:** 5

`int size = text.Length;` returns the current number of bytes of the text without the final zero. For a constant it is evaluated at compile time, otherwise xPRO emits `SLEN`. The length is not stored. `Length` belongs to the [built-in properties](#x29) and this entry is their only specification of the length.

<a id="x20"></a>

### X20 – `IndexOf` – search in a string (`FIND`)

**Difficulty:** 1 · **Usefulness:** 5

`int at = text.IndexOf("OK");` returns the position of the first occurrence from 0, or −1. An empty searched text returns 0. The compilation uses `SFND` and subtracts 1; for a dynamic searched text it first finds out whether it is empty. [Common rules](#metody-retezcu).

<a id="x21"></a>

### X21 – `Left`, `Right` – edge of a string

**Difficulty:** 1 · **Usefulness:** 5

`"abcd".Left(2)` returns `ab`, `"abcd".Right(2)` returns `cd`. The count is limited to 0 to `Length`. [Common rules](#metody-retezcu).

<a id="x22"></a>

### X22 – `Substring` – part of a string (`MID`)

**Difficulty:** 1 · **Usefulness:** 5

`"abcd".Substring(1, 2)` returns `bc`: the first is a position from 0, the second a count. Both arguments are required. [Common rules](#metody-retezcu).

<a id="x23"></a>

### X23 – Joining several strings `a + b + c` (`CONCAT`)

**Implemented scope.** `a + b + c`.

**Difficulty:** 1 · **Usefulness:** 4

`message = "A" + ":" + name;` joins any number of strings in the order they are written. The preferred notation is the operator `+` ([X17](#x17)), for appending to an existing variable `+=` ([X28](#x28)). The language has no separate methods `Concat`, `Append` and `Clear`: `message = "";` clears the contents.

<a id="x24"></a>

### X24 – `Insert` – insertion into a string (`INSERT`)

**Difficulty:** 1 · **Usefulness:** 4

`"abcd".Insert(2, "XY")` returns `abXYcd`; `index` is the position from 0 at which the inserted text starts. An index equal to `Length` or greater appends the text at the end. [Common rules](#metody-retezcu).

<a id="x25"></a>

### X25 – `Remove` – removing part of a string (`DELETE`)

**Difficulty:** 1 · **Usefulness:** 4

`"abcd".Remove(1, 2)` returns `ad`: a position from 0 and a count. Both arguments are required. It is a deliberate cut that does not set `Truncated`. [Common rules](#metody-retezcu).

<a id="x26"></a>

### X26 – `Replace` – replacing part of a string (`REPLACE`)

**Difficulty:** 1 · **Usefulness:** 4

`"abcd".Replace(1, 2, "XY")` returns `aXYd`: a position from 0, the number of replaced bytes and the replacement. It does not search for and replace a text. [Common rules](#metody-retezcu).

<a id="x27"></a>

### X27 – Explicit conversions from and to a string

**Difficulty:** 2–3 · **Usefulness:** 5

`string(value)` converts a scalar or enum to a text with the default capacity 80, `int(text)`, `bool(text)` or `date(text)` do the opposite conversion. `string(text)` returns the existing string value, any truncation is done only by the copy to the target. A JSON template stays a template in `string(…)` too: it is stored in the target whole or not at all. Supported are the built-in `bool`, integers and real numbers, bit and time types and enumerations through the underlying type. A nominal scalar requires an intermediate step through the underlying type. The function notation accepts one positional argument, the `SCNV` of Mosaic does the formatting and parsing at run time.

`string(b)` of a `bool` value is `1` or `0`; [interpolation](#x04) `$"{b}"` gives the text `true`/`false`. The conversion from a text is guaranteed only for an exact decimal notation of a number in the range of the type and for the texts `1` and `0`. Mosaic converts other texts. The F2 simulator gave (not measured on a PLC):

| Conversion | Text → value |
|---|---|
| `int(text)` | `" 5"`, `"5 "`, `"+5"` → 5; `"1x"`, `"1.9"`, `"1e2"`, `"1 2"` → 1; empty, `"x"`, `"-"`, `"0x10"` → 0; `"99999999999"` → 2147483647 |
| `bool(text)` | `"true"`, `"TRUE"` → `true`; empty, `"false"`, `"FALSE"`, `"2"`, `" 1"` → `false` |

 [Semantics of conversions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [codes of types](../../src/Takt.Compiler/Symbols/StringSupport.cs), [xPRO](../../src/Takt.Backend.XPro/XProEmitter.cs), [integration test](../../tests/Integration/test_strings.py).

<a id="x28"></a>

### X28 – String assignment `+=`

**Difficulty:** 2 · **Usefulness:** 5

`labels[i] += NextLabel();` determines the writable string target once and captures its original value before the suffix is computed. The result is truncated to the capacity of the target. This holds for `text += text;` too. The operator is an assignment statement for two strings, it does not accept declared properties. The conversion to the IR captures the address and value and in selected cases allows a direct write from the final zero by [X11](#x11). [Check of the write](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [xPRO](../../src/Takt.Backend.XPro/XProEmitter.cs), [tests of order, capacity and diagnostics](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs).

## Literals, templates and their optimization (X01–X13)

The goal is convenient work with text protocols (MQTT, HTTP, Home Assistant) without dynamic allocation. The language constructs use information known at compile time; dynamic numbers and texts are processed at run time of the PLC. The chapter [JSON](json.md) describes reading JSON and serialization of structures. A separate `StringBuilder` is rejected ([X12](#x12)).

<a id="x01"></a>

### X01 – Multiline string literals

**Supported behaviour.** In the multiline variant of a raw literal the contents are on lines of their own. Line ends inside are converted to LF.

**Difficulty:** 1 · **Usefulness:** 4

**Reason:** To allow messages, JSON, XML or HTML to be written readably directly in the source code.

```csharp
string text = """
    First line
    Second line
    """;
```

The lexer recognizes one token. The AST normalizes line ends to LF and in the multiline notation requires separate lines for the delimiters. The first and last separating newline do not count toward the value. [Grammar](../../Takt.g4) · [Decoding to the AST](../../src/Takt.Syntax/Parsing/AstBuilder.cs#L965) · [Parser tests](../../tests/Takt.Tests/Syntax/ParserTests.cs)

<a id="x02"></a>

### X02 – Automatic removal of common indentation

**Supported behaviour.** The closing quotes determine the exact prefix of spaces and tabs that is removed from every nonempty line. Empty lines stay without indentation.

**Difficulty:** 1 · **Usefulness:** 4

**Reason:** Formatting of the source code should not increase the length of the resulting data.

```csharp
string text = """
    first
      second
    """;
```

The AST removes the exact prefix taken from the line of the closing quotes. A nonempty line with a different prefix reports TK0012. A line made only of spaces and tabs is stored without these characters. The result of the example is `first` and a second line with two spaces. [Decoding to the AST](../../src/Takt.Syntax/Parsing/AstBuilder.cs#L965) · [Indentation test](../../tests/Takt.Tests/Syntax/ParserTests.cs#L187)

<a id="x03"></a>

### X03 – Raw string literals – `"""`

**Supported behaviour.** Triple quotes `"""` delimit a raw literal. Backslashes are kept literally.

**Difficulty:** 1 · **Usefulness:** 4

**Reason:** Quotes and backslashes in JSON, paths or regular expressions should not need double escaping.

```csharp
string path = """C:\Data\weather.json""";
string jsonText = """{"name":"office"}""";
```

The lexer uses a fixed delimiter of three quotes, which also limits the contents. The AST copies the contents without interpreting escape sequences. Longer custom delimiters remain a possible extension. [Grammar](../../Takt.g4#L403) · [Decoding to the AST](../../src/Takt.Syntax/Parsing/AstBuilder.cs#L965) · [Lexer test](../../tests/Takt.Tests/Syntax/LexerTests.cs#L103)

<a id="x04"></a>

### X04 – Interpolation – `$"..."`

**Implemented scope.** `$"T={x}"`: typed holes, evaluated once from left to right, constants at compile time.

**Difficulty:** 2 · **Usefulness:** 5

```csharp
message = $"Temperature: {temperature:F1} C, zone {name}, heating {heating}";
```

A template consists of static text and holes `{expression}`. A double brace `{{` or `}}` is a brace character; a single `}` is the error TK0016. The static text uses the escape sequences of an ordinary literal ([X14](#x14)). The ordinary Takt parser analyzes a hole at its original position, so diagnostics point to the source. A hole may contain a string literal and one level of nested braces, for example a `switch` expression. The text inside a template nested in a hole must not contain a quote or a brace (TK0016); store such a text in a variable first. The first `:` outside parentheses starts the [format](#x06), so a conditional expression and the literal `@12:30` are written in parentheses.

| Type of a value without a format | Text |
|---|---|
| string | the contents unchanged |
| `bool` | `true` or `false` |
| integers | decimal notation |
| `enum` | the numeric value (as `string(value)`) |
| `float`, `double`, bit and time types | the conversion `SCNV` as [`string(value)`](#x27); Mosaic determines its exact form |

Arrays, structures, instances and nominal types cannot be interpolated (TK2072); a nominal value is first converted to the underlying type. The values are evaluated once from left to right. If a later value can change something, for example by a call, the texts read earlier are captured. The result is a string expression (`string[255]`) and is truncated in the target like any string. If all values are constant strings, `bool` or integers, the template is composed at compile time and can be used in `static assert`. Real values are always formatted at run time.

[Parser of templates](../../src/Takt.Syntax/Parsing/AstBuilder.Interpolation.cs) · [binding](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Interpolation.cs) · [conversion to IR](../../src/Takt.Compiler/IR/FunctionLowering.Interpolation.cs) · [tests](../../tests/Takt.Tests/CodeGen/InterpolationTests.cs) · [run-time program](../../tests/verify/Interpolation.takt) and [scenario](../../tests/Integration/test_interpolation.py), not yet run.

<a id="x05"></a>

### X05 – Multiline interpolation – `$$"""`

**Implemented scope.** `$$"""…"""` with holes `{{expression}}` and common indentation.

**Difficulty:** 2 · **Usefulness:** 5

```csharp
message = $$"""
    { "temperature": {{temperature}} }
    """;
```

Holes are written with a pair of braces `{{expression}}`. Single braces are text; of a longer row of opening braces the last two open the hole. The contents are raw: a backslash escapes nothing. The multiline notation follows the rules [X01–X02](#x01): the delimiters are on lines of their own and the indentation of the closing quotes is removed. The contents of values are not changed. The language has neither the notation `$"""` nor more than two `$` characters.

<a id="x06"></a>

### X06 – Format specifications of interpolation

**Implemented scope.** `F0`–`F9` for `float`/`double`, `D1`–`D9` for integers.

**Difficulty:** 3 · **Usefulness:** 5

```csharp
message = $"{temperature:F1};{humidity:F0};{count:D4}";
```

| Format | Type | Rules |
|---|---|---|
| `F0`–`F9` | `float`, `double` | A fixed number of decimal places, the separator is a point. Rounding is away from zero by the binary value. A negative value rounded to zero has no minus. |
| `D1`–`D9` | integers | At least that many digits padded with zeros; the minus is before them and does not count. |

Another format, another type or another letter case is the error TK2073. `bool` has no format. `D` cannot be used for `enum` or in JSON, because leading zeros are not a valid number.

**Limits of `F`.** The format is defined for an absolute value less than 4,294,967,295. For greater values, NaN and infinities a text template writes the default conversion `SCNV` (at most 32 bytes) and a JSON template the value `null`. For `float` its actual binary value is formatted; `F7` and higher can therefore show digits below the precision of the type.

**Compilation.** The integer and decimal part are separated in `double` (`FLOD`), converted to integers and joined. The product of the decimal part and a power of ten is rounded in `double`, so a value just under a half could fall exactly on it (`0.045 * 100` is `4.5`). The compilation therefore also computes the error of the product (Dekker's product) and in such a case lowers the result by one. Padding with zeros uses a sum with a power of ten and `SRGT`. No universal formatting runtime or library is needed.

<a id="x07"></a>

### X07 – `compact` – normalization of whitespace

**Implemented scope.** A raw literal and `compact $$"""…"""`; the values of holes do not change.

`string text = compact """  A    B  """;` makes the constant `"A B"`. The parser first processes the raw literal including the indentation and then merges sequences of ASCII spaces, tabs and line ends to one space and removes them at the edges. The same holds for a template:

```csharp
message = compact $$"""
    Temperature:   {{temperature:F1}}
    Humidity:      {{humidity}}
    """;
```

Holes form a boundary: whitespace next to them is merged, their values do not change. The processing is textual and also affects spaces between quotes of static text; if they are to stay, use [`json`](#x08). The modifier is not attached to `$"..."`.

**Difficulty:** 1–2 · **Usefulness:** 5 · [Normalization in the parser](../../src/Takt.Syntax/Parsing/AstBuilder.cs) · [tests](../../tests/Takt.Tests/CodeGen/InterpolationTests.cs)

<a id="x08"></a>

### X08 – `json` – compact typed JSON template

**Implemented scope.** `json $$"""…"""`: typed values, escaping, minification; an incomplete message is replaced with an empty one.

**Difficulty:** 3 · **Usefulness:** 5

```csharp
string[255 tracked] message;
message = json $$"""
    {
        "device": {{deviceName}},
        "temperature": {{temperature:F1}},
        "online": {{online}}
    }
    """;
if (!message.Truncated)
    Publish(message);
```

The modifier `json` is written before `$$"""…"""` or before a raw literal without holes. Whitespace outside JSON strings is removed at compile time. A hole always stands in the place of a whole value:

| Type of the hole | JSON |
|---|---|
| string | a string in quotes with escaping `\"`, `\\`, `\n`, `\r`, `\t` and `\u00XX` (in upper case, for example `\u001F`) for other control characters |
| `bool` | `true`, `false` |
| integers, `enum` | a number |
| `float`, `double` with `F0`–`F9` | a number with a point; outside the [limits of the format](#x06) `null` |

A real value **without a format** is the error TK2074: the form of the default conversion of Mosaic is not guaranteed to be a valid JSON number. Time and bit types must be converted first, for example through `string(value)` to a JSON string.

**No incomplete message arises.** If the text does not fit in 255 bytes or in the capacity of the target to which it is directly assigned, passed or appended, it is replaced with an empty string, and for a tracked target `Truncated` is set. A by-value parameter, a return value and a branch of a conditional or `switch` expression are targets too. With `+=` a fragment is appended whole or not at all. The rule applies to the template itself: if the program composes it with other text by the operator `+` or from several fragments, `Truncated` is responsible for the whole. If the source string was already truncated, a valid JSON with truncated contents and the flag `Truncated` arises.

**Encoding.** The static text of a `json` template stays in CP1250. Reading JSON has a separate [UTF-8 option](json.md#encoding-how-to-read-a-message-from-mqtt-or-http). String values of holes are not recoded automatically and characters outside ASCII are not escaped. The caller must ensure the encoding of the result for network use.

**Cost at run time.** A dynamic string is escaped byte by byte with the instructions `SMID`, `SCMP`, `SFND` and `SCON`, at most 255 passes per hole. It uses temporary buffers of tens to hundreds of bytes on the stack. The effect on the cycle time and stack of the series K was not measured yet. Constant strings are escaped at compile time.

<a id="x09"></a>

### X09 – Compile-time check of a JSON template

**Implemented scope.** A check of the grammar and of the places of holes with the position of the error in the template.

**Difficulty:** 3 · **Usefulness:** 4

```csharp
// TK0017: ',' or '}' is expected
message = json $$"""
    { "a": {{a}} "b": {{b}} }
    """;
```

The parser verifies that the template is exactly one JSON value by RFC 8259: brackets, commas, keys, the form of numbers, escape sequences and control characters in strings. A hole may stand only for a whole value, not for a key, a part of a string or a part of a number. Nesting is limited to 32 levels. The error TK0017 points to a character of the template. The binder checks the types of holes (TK2074). The uniqueness of keys is not verified. A fragment that is not itself a JSON value (for example starts with a comma) cannot be written through `json`; append the separator with a separate `+= ","`.

<a id="x10"></a>

### X10 – Writing an interpolation directly to the target buffer

**Implemented scope.** Constants, texts and conversions are written directly to an untracked target that the template does not read.

**Difficulty:** 3 · **Usefulness:** 5

```csharp
message = $"T={temperature:F1}; H={humidity}";
```

A template compiles to a single concatenation. Static text and strings are appended with `SCON`. An integer or default conversion is written by `SCNV` directly to the open target only as the first part; after other text it would [overwrite its beginning](../../../docs/developers/platform.md#string-instructions), so it is converted to a helper buffer and appended with `SCON`. The formats `F` and `D` and `bool` need a small helper text. It is written directly to the target only when the target is not tracked and no part can share memory with it. Otherwise, for example `text = $"{text}!";`, the result arises in a helper buffer and is copied.

The helper buffer stays for tracked targets (the flag is computed from the lengths of the finished parts) and for JSON (the message must first be built whole).

<a id="x11"></a>

### X11 – Optimization of the concatenation `+=`

**Implemented scope.** A wider analysis of overlap; all parts of one `+=` are appended after a single search for the end.

**Difficulty:** 2 · **Usefulness:** 5

`message += ", " + name + $"[{index}]";` finds the end of the target once and appends all parts to one open target with the remaining capacity. A full target is skipped. The syntax is described in [X28](#x28).

The absence of overlap is proven for places reachable without a reference: locals, globals, members of `this`, fields of structures and elements with a constant index. Different locals and globals are separate; paths with the same root differ in the field or index. Temporary values, for example the result of the method `name.Left(3)`, do not concern the target. Ref and by-value parameters, variable indexes and published variables are considered a possible overlap.

If some part reads the target (`message += message;`), the whole result is built beside the target and copied. If the right operand contains a call or a run-time check, the original contents of the target are captured in advance as before.

**The position is not kept between statements.** Every statement stays separate because of debugging by lines, and `SLEN` is a single instruction. For several parts at once use one statement with `+`.

[Conversion to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs) · [tests](../../tests/Takt.Tests/CodeGen/InterpolationTests.cs)

<a id="x12"></a>

### X12 – A separate type `StringBuilder`

**State:** Rejected.

**Reason:** Every `string[N]` has a statically allocated buffer with a fixed capacity and `+=` appends to it. A separate type would double the storage, the rules of capacity and the tracking of truncation and would bring no new ability.

```csharp
string[255 tracked] message;

message = "";
message += header;
message += body;
message += footer;

if (!message.Truncated)
    Publish(message);
```

The language does not add the methods `Append`, `Concat` and `Clear`; `+`, `+=` and an assignment of an empty string are enough. Interpolation, variadic concatenation and generation of JSON may keep a temporary write cursor inside the compiler. It is not a language type. [X11](#x11) follows the optimization of repeated appending.

<a id="x13"></a>

### X13 – Static analysis of the maximum string length

**Implemented scope.** Limits of the length of templates including JSON escaping; TK2075–TK2077.

**Difficulty:** 3 · **Usefulness:** 4

**Helper buffers.** The conversion to the IR derives their capacity from the known capacities of the operands and from the limit of the target. For `Left`, `Right` and `Substring` with a positive constant count it uses the smaller of the count and the length of the input, for `Remove` the capacity of the source and for `Insert` and `Replace` the sum of the capacities of the source and the text, always at most 255. Numbers in a template reserve the longest notation of their type.

**Templates.** The binder adds the encoded bytes of static text and the limits of holes: `bool` 4–5, integers by the range of the type or `D`, a string at most its capacity. In JSON it adds the quotes and the worst escaping of six bytes per byte; `F` has at most 11 bytes and the decimal part. The terminator does not count toward the capacity.

| Diagnostic | When |
|---|---|
| warning TK2075 | The JSON can be longer than an untracked target; at run time it would be replaced with an empty text. |
| warning TK2076 | A text template has more bytes than an untracked target even with the shortest values; it is always truncated. |
| error TK2077 | A constant JSON is longer than the target or 255 bytes. This holds for `+=` too: such a text would not be appended even to an empty target. |

A tracked target causes no warning, it finds the loss at run time. The compiler truncates a constant text template longer than the target like an ordinary literal ([X15](#x15)). The default conversion of real and time values has no known upper limit. A general analysis of the flow of values between statements is not included.

```csharp
string[32] deviceName;
string[128] message;
message = json $$"""{"device":{{deviceName}},"value":{{value}}}""";   // TK2075: escaping up to 194 B for the name
```

[Analysis](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Interpolation.cs) · [tests](../../tests/Takt.Tests/CodeGen/InterpolationTests.cs)

The common architecture of writing and reading is described in the chapter [JSON](json.md).

<a id="x29"></a>

### X29 – Built-in properties of strings

**Implemented scope.** `Length` ([X19](#x19)), `Capacity`, `FreeSpace`, `IsEmpty`, `IsFull`.

**Difficulty:** 1–2 · **Usefulness:** 5 · **Priority:** P1

**Reason:** Direct reading of the length and capacity of a static string without manual computations.

```csharp
string[200] message;
if (message.FreeSpace >= fragment.Length)
    message += fragment;

on changed(message.Length)
    UpdateDisplay();
```

| Property | Result | Implementation |
|---|---|---|
| `Length` | The current number of bytes of the text | Specified in [X19](#x19). |
| `Capacity` | The maximum number of bytes of the text | A constant from the type, without the final zero. |
| `FreeSpace` | `Capacity - Length` | The nonnegative remaining capacity. |
| `IsEmpty` | `Length == 0` | The first byte can be checked. |
| `IsFull` | `Length == Capacity` | Do not confuse with truncation of a result. |

The first three properties return an `int`, the last two a `bool`. All are read-only and work for `string[N tracked]` too ([X30](#x30)). String results of expressions and methods have the same properties. The binder folds `Capacity` from the type without evaluating the expression. For the other properties the receiver is evaluated once and the same instruction as for `LEN` reads the length at run time. The length in bytes does not count the final zero.

A targeted test covers CP1250 constants, properties of array elements, a single evaluation of the index and a constant capacity without access to the array. [Tests](../../tests/Takt.Tests/CodeGen/TrackedStringTests.cs).

<a id="x30"></a>

### X30 – `string[N tracked]` – tracking truncation (`Truncated`)

**Implemented scope.** Copies, composition, `+=`, methods, interpolation, JSON and the IEC `INSERT`/`REPLACE` above 255 bytes.

**Difficulty:** 2–3 · **Usefulness:** 5 · **Priority:** P1

**Reason:** To detect a loss of contents during copying, concatenation, interpolation and generation of JSON, without exceptions and without overhead for ordinary strings.

```csharp
string[5 tracked] a;
string[20 tracked] b;
a = "123456789";  // "12345", Truncated == true
b = a;            // "12345", Truncated == true
b += "ABC";       // "12345ABC", Truncated == true
b = "Hello";      // Truncated == false

on rising(b.Truncated)
    ReportError();
```

The modifier `tracked` is written after a capacity of 1–255 inside the brackets. For example `alias Message = string[200 tracked];` allows an array `Message[10] messages;` to be declared. `Truncated` is a read-only `bool` of a tracked string. An access to it on an ordinary string causes a diagnostic.

The default empty value has the flag `false`. With `=` the flag arises from a loss on the right side or in the current write. With `+=` the existing flag of the target is added to them. A truncated text keeps it also when copied to a larger tracked buffer. `+` propagates the flags of the operands. The methods `Left`, `Right`, `Substring` and `Remove` propagate the flag of the input; the deliberate cut itself does not set the flag. `Insert` and `Replace` propagate the flag of the source and of the inserted text, even when the replaced part removes the whole original contents. `IndexOf`, `Contains`, `StartsWith`, `EndsWith` and the other properties neither change nor return the flag. A copy to an ordinary string drops the flag. The conversion `string(text)` does not drop it by itself: the tracked target `b = string(a)` learns of the loss in `a`. Exact filling is not by itself a truncation. Comparison operators work with the text.

Bit 0 of an additional byte before the first character contains `Truncated`. The whole object has `N + 2` bytes including the final zero, which is also its `sizeof` and the step of elements in an array. Instructions for text work from the first character. An untracked `string[N]` has `N + 1` bytes.

`ref`/`out` and ports require the same capacity and mode. `extern` and a direct IEC export reject the tracked representation, also nested in a structure or array. To publish the text use a separate ordinary copy. The flag can be copied to a separate `bool` variable.

`+=` writes from the existing final zero directly to the target. The flag is updated with a full buffer too. When an overlap is possible, the suffix is captured. If its evaluation can change the target, the original contents are captured in advance as well and restored before appending.

If the source and the text in `Insert`, `Replace`, `INSERT` or `REPLACE` can together exceed 255 bytes, the compiler [composes the result](#metody-retezcu) as a tracked concatenation that computes the flag from the lengths of the parts; its beginning carries the flag of a tracked source. For the IEC functions [their edge rules](#iec-okraje) are used. The direct write of a method to the target is not used for a tracked target: the result arises in a temporary tracked buffer, so the optimization does not lose the flag.

[Interpolation](#x04) and [JSON](#x08) propagate the flag of tracked values and catch their own exceeding of 255 bytes and of the capacity of the target. If some hole is tracked, the result of the template is tracked too. Tests verify the compilation, the step of an array, copies, appending in place, methods, templates and the generated flag. Verification of addressing and instructions in a run in simulators and on a PLC remains. [Tests](../../tests/Takt.Tests/CodeGen/TrackedStringTests.cs), [tests of methods](../../tests/Takt.Tests/CodeGen/StringMethodTests.cs).

<a id="x31"></a>

### X31 – `Contains` – substring test

**Difficulty:** 1 · **Usefulness:** 5

`if (message.Contains("ONLINE"))` is `true` when the text contains the substring; an empty searched text is always contained. The compilation tests whether `SFND` returns a nonzero position. [Common rules](#metody-retezcu).

<a id="x32"></a>

### X32 – `StartsWith` – test of the beginning of a string

**Difficulty:** 1 · **Usefulness:** 5

`if (message.StartsWith("ERROR:"))` is `true` when the text starts with the given text. The compilation tests whether `SFND` returns position 1; when the beginning does not match, the search goes through the rest of the text. [Common rules](#metody-retezcu).

<a id="x33"></a>

### X33 – `EndsWith` – test of the end of a string

**Difficulty:** 1 · **Usefulness:** 5

`if (message.EndsWith("\r\n"))` is `true` when the text ends with the given text. The compilation compares the lengths and with `SCMP` compares the end of the source in place, without a helper string. [Common rules](#metody-retezcu).
