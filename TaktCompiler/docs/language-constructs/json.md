# JSON and typed conversions

[← Overview of language constructs and proposals](README.md)

## Current implementation

| ID | Construct | State | Implemented | Remaining |
|---|---|---|---|---|
| [J01](#j01) | Declarative extraction of values from JSON | Implemented |  | A run in the F2 and F1 simulators and on a PLC; a build of the xPRO in Mosaic. |
| [J02](#j02) | Access by a constant JSON path | Implemented |  | A run in the F2 and F1 simulators and on a PLC; a build of the xPRO in Mosaic. |
| [J03](#j03) | Optional JSON items | Implemented |  | A run in the F2 and F1 simulators and on a PLC; a build of the xPRO in Mosaic. |
| [J04](#j04) | Default values of missing items | Implemented |  | A run in the F2 and F1 simulators and on a PLC; a build of the xPRO in Mosaic. |
| [J05](#j05) | Deserialization of arrays and arrays of structures | Implemented |  | A run in the F2 and F1 simulators and on a PLC; a build of the xPRO in Mosaic. |
| [J06](#j06) | Generated serialization of structures | Implemented |  | A run in the F2 and F1 simulators and on a PLC; a build of the xPRO in Mosaic. |
| [J07](#j07) | Generated deserialization of structures | Implemented |  | A run in the F2 and F1 simulators and on a PLC; a build of the xPRO in Mosaic. |
| [J08](#j08) | Attributes for JSON serialization/deserialization | Implemented |  | A run in the F2 and F1 simulators and on a PLC; a build of the xPRO in Mosaic. |
| [J09](#j09) | Single-pass JSON scanner/parser | Implemented |  | A run in the F2 and F1 simulators and on a PLC; a build of the xPRO in Mosaic; measurement of the cycle time and stack. |
| [J10](#j10) | Atomic deserialization (validation and commit) | Implemented |  | A run in the F2 and F1 simulators and on a PLC; a build of the xPRO in Mosaic. |

Takt programs read JSON with the calls `json.parse`, `json.tryGet` and `json.deserialize` and make it with a [template `json $$"""…"""`](strings.md#x08) or the call `json.serialize`. The grammar, semantics and backend for F2 and K are finished and covered by [compiler tests](../../tests/Takt.Tests/CodeGen/JsonTests.cs). The [run-time program](../../tests/verify/Json.takt) with a [scenario](../../tests/Integration/test_json.py) for reading in CP1250 and UTF-8 was built in MosaicL and verified in the F2 simulator. A run of the new option on a real PLC and on the series K is not verified here. The logic of the scanner was tried once on the host by a rewrite of `JsonRuntime.takt` to C# (comparison of the validation with `System.Text.Json` on mutated documents, limits of numbers, CP1250, navigation). This trial is not part of the tests in the repository and does not verify the lowering or xPRO.

Sources: [grammar](../../Takt.g4), [semantics](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Json.cs), [lowering](../../src/Takt.Compiler/IR/FunctionLowering.Json.cs), [scanner in Takt](../../src/Takt.Compiler/Json/JsonRuntime.takt).

## Use

```csharp
struct Wind
{
    [JsonName("spd")] [JsonFormat("F2")] float speed;
    string[12] direction;
}

program Blinds
{
    string[255 tracked] payload;
    string[255 tracked] reply;
    int position; int tilt;
    short[8] history; int count;
    Wind wind;
    bool incomplete;

    void Takt()
    {
        if (json.parse(payload, {
            "position": out position,
            "tilt"?: out tilt = 0,
            "wind"?: { "spd": out wind.speed },
            "history"?: out history, count: out count,
        }))
            reply = json.serialize(wind);
        else
            incomplete = json.error == JsonError.Missing;
    }
}
```

### Operations

| Notation | Meaning |
|---|---|
| `json.parse(message, { … })` | Reading by a mapping (J01, J03–J05). Returns a `bool`. It is always atomic (J10): the targets are written only when the whole message is valid and the values fit in them. |
| `json.tryGet(message, "path", out target)` | One value from a constant path (J02). Returns a `bool`. |
| `json.deserialize(message, out target)` | A whole structure or array (J05, J07). Returns a `bool`. |
| `json.serialize(value)` | A string with the JSON of a structure or array (J06). |
| `json.error`, `json.errorPosition` | The state of the last read; read-only. |

The targets must be declared before the call (`out int x` is not allowed here). Reading is allowed only in executed code, not in constant and compile-time expressions or in projections. `json` is a contextual name: if the program declares its own symbol `json`, that takes precedence.

### Mapping

A mapping may only be the second argument of `parse`:

```text
{ "key": out target }                      required item
{ "key"?: out target }                     optional, without a value the target does not change
{ "key"?: out target = constant }          optional with a default value
{ "key": { … } }                           nested object
{ "key": out array, count: out number }    array with a variable number of elements
```

Keys are compared exactly including letter case, after escape sequences are decoded. An empty object in a mapping, a double key and a key longer than 255 bytes in the chosen encoding are the error TK2081.

- **Optionality.** If an optional object is missing, nothing in its subtree is required and the default values inside are used. If the object is present, the single keys inside determine what is required.
- **`null` is not a missing item**, it is always a type error.
- **A default value** requires `?`, must be constant and exists only for a single value (not for an array, structure or object). It is written only after a successful check of the whole document.
- The program cannot find out directly whether an optional item was found; a default value that cannot occur in the message helps.

### Types of values

| Takt | Accepted JSON |
|---|---|
| `bool` | `true`, `false` |
| integers | a number without a decimal part and exponent in the range of the type; `1.0` and `1e2` are a type error |
| `float`, `double` | a number; a value outside the range of the type is a range error, an underflow of `double` gives 0 |
| `string[N]` | a string up to `N` bytes in the chosen encoding |
| `enum` | the number of a declared value; for `[Flags]` any combination of declared bits, also the empty one (0) when the enumeration does not declare it |
| nominal scalar (`typedef`) | as the underlying type |
| `T[N]` (one dimension) | an array |
| Takt structure | an object |

Date and time types, IEC bit types, multidimensional arrays, IEC structures and a structure without a single member for JSON are not supported (TK2080). For `double` the first 17 significant digits are used and the result does not have to match exact rounding to the last bit (in a trial on the host it differed for about 5% of random numbers, the relative deviation was below 1e-14).

### Encoding: how to read a message from MQTT or HTTP

For a call that reads network JSON add the last named argument `encoding: "utf-8"`:

```csharp
string[12] name;
bool ok = json.parse(payload, { "název": out name }, encoding: "utf-8");
```

From the message `{"název":"ČEZ"}` you get four UTF-8 bytes in `name`. The same holds if the sender writes `Č` as `\u010C`; the valid pair `\uD83D\uDE00` gives four bytes for 😀.

`json.tryGet(payload, "název", out name, encoding: "utf-8")` and `json.deserialize(payload, out data, encoding: "utf-8")` have the same option. When reading in UTF‑8 the compiler prepares the keys of the mapping, the paths and the names of members including `[JsonName]` in this encoding. `encoding` must be a string literal; it supports UTF‑8 and Windows-1250. Without this argument Windows-1250 is read, for compatibility. The project setting `stringLiteralEncoding` does not change the reading mode; if you try the message from a literal, use the prefix `utf8` separately. Default values in a mapping are ordinary Takt expressions: write a substitute for a UTF-8 target, for example, as `utf8"Neznámý"`.

The parser **does not recode the message** or the resulting strings automatically. In UTF‑8 mode it verifies that the bytes are correct and decodes only JSON escape sequences. `string[N]` is still a capacity in bytes: `AČČ` takes five bytes in UTF‑8, so it does not fit in `string[3]`. If the message is invalid or some result does not fit, `false` is returned and the targets do not change. A bad UTF‑8 sequence, an unpaired surrogate and a BOM are `Syntax`; `\u0000` in a text value being read is `Range`, because a zero byte ends a PLC string. In Windows-1250 mode an escape of a character that cannot be encoded in this code page, that is also `\u0080`–`\u009F` and surrogates, is `Range` too; a key with such an escape sequence matches no mapped key. Bytes to which Windows-1250 assigns no character (such as 0x81) pass unchanged.

If a display expects CP1250, convert only the selected value before sending it to the display. `json.serialize` and JSON templates do not have the option `encoding` yet: static text is CP1250 and string values are not recoded.

### Arrays and targets

**Arrays.** Without `count` (and always in `deserialize`) the array in the document must have exactly `N` elements: fewer is `Missing`, more `Capacity`. With `count` it may have at most `N` elements; unused elements of the target do not change. If an optional array is missing, the number does not change either. `count` must be an integer in which `N` fits, and is written only after an item of a mapping, not inside a structure.

**Targets (J10).** A target is a writable data variable, member or element. Properties, variables and members of IEC blocks, I/O symbols and `extern` globals cannot be targets. Two targets of one call must not overlap; indexes known only at run time are not compared. Such indexes are evaluated once before the reading, and the write is in the order of the mapping (or of the members of the structure).

**`deserialize`** requires all members of the structure that are not ignored, skips unknown keys and leaves members with `[JsonIgnore]`. A partial update (patch) is written with a `parse` mapping with `?`.

**The path of `tryGet`** is a constant string of keys separated by a dot and of indexes from 0: `a.b[2]`, `[0].x`. A key with the special characters `.`, `[`, `]`, `"`, `*` or `?` is written `["a.b"]`, inside only `\"` and `\\` are valid. Other characters, also a space, a hyphen and `$`, are an ordinary part of a key. The path starts under the root of the document, so a separate `$` at the beginning (`$.a` from JSONPath) is an error; the key `$` is written `["$"]`. There are no wildcards, negative indexes and filters (TK2082).

### Errors

`json.error` has the type `JsonError`. The state of the last read in the program applies; with several errors the first one in the order of the check applies (first the syntax of the whole document, then the items in the order of the mapping).

| Value | Meaning |
|---|---|
| `None` (0) | the reading succeeded |
| `Syntax` (1) | the input is not one valid JSON value |
| `Type` (2) | the value has another type, including `null` |
| `Range` (3) | a number out of range, an undeclared value of an enumeration, a zero character in a text target or a character outside CP1250 in CP1250 mode |
| `Missing` (4) | a required item or array element is missing |
| `Capacity` (5) | a long text, many elements or a truncated input |
| `Depth` (6) | more than 32 nested objects and arrays |
| `Duplicate` (7) | a mapped key is twice in the object |

`json.errorPosition` is a position in bytes from 0; without an error and for a truncated input it is −1.

| Error | Where `json.errorPosition` points |
|---|---|
| `Syntax` | the byte at which the document stopped being valid, or its end; for a wrongly written `true`, `false` or `null` the beginning of the word, in UTF-8 mode for a bad sequence `\uXXXX` and for bad bytes the beginning of the sequence |
| `Type`, `Range`, `Capacity` | the beginning of the value; for excess array elements the first excess one |
| `Missing` | the object or array where the item is missing |
| `Depth` | the bracket that exceeded 32 levels |
| `Duplicate` | the second occurrence of the key |

Duplicates are checked only for mapped keys, and earlier than the value: for a key written twice `Duplicate` applies, even if the value has a wrong type. In a text the first error from the left applies; if the same character causes it, `Range` takes precedence over `Capacity`.

A truncated input is `Capacity` also when an expression in the argument is truncated to 255 bytes, for example `json.parse(a + b, …)`. An incomplete message is thus never read as a complete one.

The type `JsonError` and the state exist only in programs that read JSON (contain a read call, `json.error` or `json.errorPosition`). In such a program the names `JsonError` and `taktJson…` are occupied.

Compilation errors:

| Code | Cause |
|---|---|
| TK2078 | wrong use of an operation: the input is not a text, `serialize` of a single value instead of a structure or array |
| TK2079 | the target or `count` cannot accept the value, for example `count` is not an integer in which the number of elements fits |
| TK2080 | the type has no form in JSON: time, date, bit types; for `serialize` also a real member without `[JsonFormat]` |
| TK2081 | mapping error: an empty object, a double or too long key, a non-constant default value |
| TK2082 | invalid `tryGet` path |

### Serialization

`json.serialize(value)` is a [JSON template](strings.md#x08) built from the type: the same capacity, escaping, warning TK2075 and tracking of `Truncated`. A message that does not fit is **replaced as a whole with an empty string**; the target `string[N tracked]` reports it in `Truncated` as well. Serialization does not change `json.error`. For NaN and values outside the limits of the format `F` the same holds as in templates.

The argument is a structure or array, namely a variable, member or element with a simple index (another expression is first stored in a variable). The order of keys matches the order of members. Every `float` or `double` member needs `[JsonFormat]`. A type with so many members and elements that the message would never fit in 255 bytes is an error.

`[JsonName("key")]` changes the key for reading and writing, `[JsonFormat("F0"…"F9")]` determines the number of decimal places only in the output and `[JsonIgnore]` excludes a member from both directions. The attributes belong on members of structures; a wrong argument, a format of a member that is not real, a combination with `[JsonIgnore]` and equal resulting keys are the error TK2083.

### Run time, memory and limits

The scanner is written in Takt ([JsonRuntime.takt](../../src/Takt.Compiler/Json/JsonRuntime.takt)) and the compiler adds it only to a program that reads JSON. F2 and K share the same source; the backend needed no new operation. The functions of the scanner appear in listings and in the dependency graph and count toward the call depth.

- Global memory: three buffers of 256 bytes (input, key, last text), a stack of 32 bytes, a CP1250 table of 256 bytes and the state (including the choice of mode and at most three waiting bytes from an escape sequence). UTF‑8 needs no further copy of the message.
- **The state and buffers are global.** Only one cyclic process may use reading; use from several processes that can interrupt each other is not safe.
- The input is copied first, so a target may be the same variable as the source of the message.
- The atomic write makes no copies of values: the first pass finds and converts everything without writing, the second repeats the same conversions and writes. It is "all or nothing" behaviour with respect to an error in the data, not protection from an interrupt or simultaneous communication.
- The frames of the scanner functions in the generated xPRO for K contain only scalars and pointers (`taktJsonDouble` has the most variables). In a method with one `json.parse` to two targets the whole frame took 9 bytes. The actual stack use at run time was not measured.
- **Attention on K:** large temporary variables come from the existing string operations, not from reading. A concatenation in the input (`json.parse(a + b, …)`) and a write of a template or `json.serialize` to a `tracked` target take over 256 bytes in the frame of the method. The stack of K is small (a frame of about 5 KB overflowed, about 250 B was fine, the limit between them is not known).
- **The reading time is not measured.** Each mapped key goes through its object again and the reading has two passes, so the time grows with the product of the number of keys and the length of the message. Mainly on K it must be compared with the cycle time.

### Confirmed decisions

Smaller choices:

1. A mapping is only an argument of `parse`; the number of elements is written `count: out n` after the item of the array.
2. `parse` is always atomic; a separate `parseAtomic` is not introduced. A possible mode with partial writes would get a name that states them explicitly.
3. Errors: `bool`, `json.error` (`JsonError`) and `json.errorPosition`; serialization reports a failure with an empty string and `Truncated`.
4. Input up to 255 bytes, at most 32 levels, a truncated `tracked` input is `Capacity`.
5. Duplicates are checked only for mapped keys.
6. Inheritance of optionality and `null` by the section Mapping.
7. Default values are constant and only for single values; without a found flag.
8. The length of an array without `count` is exact, unused elements do not change.
9. `deserialize` has no patch mode; it skips unknown keys.
10. Integers do not accept `1.0`; enumerations only declared values; there are no date and time types.
11. The default is CP1250; optional reading of UTF‑8 without recoding the message.
12. Limits of targets by the paragraph Targets.
13. The syntax of the `tryGet` path.
14. `serialize` only for a value that can be read repeatedly; real numbers only with `[JsonFormat]`.

## Proposals J

The examples and texts in this part keep the original proposal (for example the type `real`). The supported notation, behaviour and deviations from the proposal are described in [Use](#use) above.


<a id="j01"></a>

### J01 – Declarative extraction of values from JSON

**Implemented scope.** `json.parse(message, { "key": out target, … })`: nested objects, typed targets, unknown keys are validated and skipped.

**Difficulty:** 4 · **Usefulness:** 5

**Reason:** To get only the required values without making a complete object tree.

```csharp
bool ok = json.parse(message, {
    "temperature": out temperature,
    "wind": { "speed": out windSpeed },
    "raining": out raining
});
```

**Implementation:** The Takt parser builds a static description of keys, nesting, types and target lvalues. The shared JSON scanner J09 goes through the document without depending on the order of keys; the generated handler compares the known names and converts the corresponding values. Validate and skip unknown items. Track required items with flags. The default mode is proposed as atomic in the sense of J10.

<a id="j02"></a>

### J02 – Access by a constant JSON path

**Implemented scope.** `json.tryGet(message, "a.b[2]", out target)`; the path is parsed at compile time.

**Difficulty:** 2 · **Usefulness:** 4

**Reason:** To get one value conveniently without an extensive mapping.

```csharp
bool ok = json.tryGet(message, "sensors[2].temperature",
                      out temperature);
```

**Implementation:** Parse the constant path at compile time to keys and nonnegative indexes, generate a specialized search over J09. In the first version without wildcards, filters and dynamic paths; handle keys with a dot by an explicit quoted notation or J01. Do not change the target variable on an error. For several values prefer J01, so that the JSON is not gone through repeatedly.

<a id="j03"></a>

### J03 – Optional JSON items

**Implemented scope.** `"key"?:`; a missing item does not change the target, a wrong value that is present is an error.

**Difficulty:** 2 · **Usefulness:** 5

**Reason:** To accept partial updates of a configuration or commands, for example from Home Assistant.

```csharp
json.parse(message, {
    "position"?: out position,
    "tilt"?: out tilt
});
```

**Implementation:** Generate a found flag for each mapped item. A missing optional item leaves the target value unchanged. A present value of a wrong type is an error, not an absence; a JSON null is not an absence without an explicit rule either. For nesting, set the inheritance of optionality.

<a id="j04"></a>

### J04 – Default values of missing items

**Implemented scope.** `"key"?: out target = constant`; used only after a successful validation.

**Difficulty:** 2 · **Usefulness:** 5

**Reason:** To add implicit values simply when older or incomplete messages are read.

```csharp
json.parse(message, {
    "online"?: out online = true,
    "timeout"?: out timeout = 30
});
```

**Implementation:** After the document is verified, add type-checked default values only for items not found. In the first version require a constant expression (L37). Use the same commit as J10; default values must not be applied with invalid JSON.

<a id="j05"></a>

### J05 – Deserialization of arrays and arrays of structures

**Implemented scope.** Arrays of fixed length and arrays of structures; `count: out n`; an excess element is a capacity error.

**Difficulty:** 4 · **Usefulness:** 4

**Reason:** To accept a variable number of measurements or configurations in the static memory of a PLC.

```csharp
real[16] temperatures;
int count;
json.parse(message, {
    "temperatures": out temperatures
});
// The actual number of elements must be available separately.
```

**Implementation:** The generated deserializer iterates over the array, watches the capacity and converts the type of the element, for structures it uses J07. Define an explicit output of the number of elements (for example `out temperatures, count: out count`, syntax open) and a rule for unused elements. Excess elements are an error, not a silent truncation. For the atomic variant count in the temporary memory of the array.

<a id="j06"></a>

### J06 – Generated serialization of structures

**Implemented scope.** `json.serialize(value)` for structures and arrays as a typed JSON template.

**Difficulty:** 3 · **Usefulness:** 5

**Reason:** To convert a data structure to JSON automatically without writing out the single properties by hand.

```csharp
struct WeatherData
{
    real temperature;
    int humidity;
    bool raining;
}
message = json.serialize(weather);
```

**Implementation:** Generate a serializer from the type information and declarations of members, recursively for supported nested structures and arrays. Use the writer [X08](strings.md#x08)/[X10](strings.md#x10) to the target `string[N]`. The compiler may keep a write cursor inside; no new language type arises, a separate `StringBuilder` is rejected ([X12](strings.md#x12)). No reflection at run time; names of keys and formatting known at compile time. In the first version support only value data structures, not arbitrary objects, references or cyclic graphs.

<a id="j07"></a>

### J07 – Generated deserialization of structures

**Implemented scope.** `json.deserialize(message, out value)`: all members that are not ignored are required.

**Difficulty:** 4 · **Usefulness:** 5

**Reason:** The mirror conversion of JSON to a typed data structure, for example for the configuration of a device.

```csharp
WeatherData weather;
bool ok = json.deserialize(message, out weather);
```

**Implementation:** The compiler makes a mapping of the members of the structure and a specialized handler J01/J09. Check required members, types, ranges and unknown keys by the same policy as J01. To update an existing structure use temporary values and the commit J10; distinguish complete deserialization from a partial patch mode.

<a id="j08"></a>

### J08 – Attributes for JSON serialization/deserialization

**Implemented scope.** `[JsonName]`, `[JsonFormat]`, `[JsonIgnore]` on members of a structure.

**Difficulty:** 2 · **Usefulness:** 4

**Reason:** To separate the internal names of Takt from the public communication format.

```csharp
struct WeatherData
{
    [JsonName("temp")]
    [JsonFormat("F1")]
    real temperature;
    [JsonIgnore]
    bool valid;
}
```

**Implementation:** Analyze the attributes at compile time and project them to the mapping J06/J07. Check duplicate resulting names, type compatibility of the format and rules for ignored members. JsonFormat affects the output, not automatically the admissible input values. The metadata do not have to exist at run time.

<a id="j09"></a>

### J09 – Single-pass JSON scanner/parser

**Implemented scope.** A shared scanner without a heap and DOM, input up to 255 bytes, at most 32 levels.

**Difficulty:** 4 · **Usefulness:** 5

**Reason:** To provide a common economical run-time infrastructure for reading JSON without a heap or DOM.

```csharp
// Low-level principle (pseudocode).
ReadObjectStart(cursor);
while (ReadNextKey(cursor, out keySpan))
    DispatchOrSkipValue(cursor, keySpan);
```

**Implementation:** The shared scanner works over an immutable input buffer and an index; it represents tokens by a section of data, not by copies. The generated dispatch uses the known keys and target types. Validate whole documents including skipped values, numbers, escape sequences, Unicode and the end of input. For nesting use a stack with a fixed limit or a similar state mechanism. The comparison of keys must consider escape sequences and letter case. Set limits of input, depth, tokens and conversions; rejecting duplicates of all keys requires limited records, alternatively check explicitly only mapped keys. Measure time and memory on the target PLC; it is not a compile-time operation without overhead.

<a id="j10"></a>

### J10 – Atomic deserialization (validation and commit)

**Implemented scope.** Two passes: a check of all values without writing, then the write; without copies of values.

**Difficulty:** 3 · **Usefulness:** 5

**Reason:** Not to execute a part of a control command if the rest of the document is invalid.

```csharp
if (json.parse(payload, {
    "enabled": out requestedEnabled,
    "temperature": out requestedTemperature
}))
{
    ApplySettings(requestedEnabled, requestedTemperature);
}
```

**Implementation:** Read to statically limited temporary values and commit after complete validation of syntax, types and capacity. On an error change no target. Exclude ambiguously aliasing targets or define the order of writing; for the first version allow only ordinary writable data variables, not properties or direct physical outputs. It is all-or-nothing from the point of view of the parser on an error, not a guarantee of a hardware-atomic write with respect to interrupts or external communication. A direct mode can be an explicit option for low memory use, with documented partial writes on an error.

### Common architecture and an integrated example

```text
Making JSON:    template / type definition → type analysis → generated write → limited buffer
Reading JSON:   input buffer → shared scanner → generated dispatch → validation → commit
```

Both sides can share conversions of numbers, work with encoding and definitions of formats. The parser and writer are to return a distinguishable error state (syntax, type, range, missing item, capacity, depth); `bool` is a simplified interface. The exact representation of diagnostics remains open.

```csharp
on every(10s)
{
    mqtt.Publish("house/weather", json $$"""
        {
            "temperature": {{weather.Temperature:F1}},
            "humidity": {{weather.Humidity}},
            "wind": { "speed": {{weather.WindSpeed:F2}} },
            "raining": {{weather.Raining}}
        }
        """);
}

on mqtt.MessageReceived(string topic, string payload)
{
    if (topic != "house/office/blinds/set") return;

    int position;
    int tilt;
    if (json.parse(payload, {
        "position": out position,
        "tilt": out tilt
    }))
    {
        if (position >= 0 && position <= 100 && tilt >= 0 && tilt <= 100)
        {
            blinds.SetPosition(position);
            blinds.SetTilt(tilt);
        }
    }
}
```

The sample assumes that publishing is conditional on a successful build of the whole JSON and that both percentage values match the actual API of the blinds. The language must define how a serialization error is passed to the caller; until then it is an illustrative shortcut. Neither valid JSON nor atomic parsing replaces a check of application ranges, permissions and safety conditions before a command is executed.

### Recommended order of implementation

1. X01–X03, X07: lexer, raw literals, indentation and normalization at compile time.
2. X04–X06, X10: typed segments of interpolation, conversions and a write with a capacity check.
3. X08–X09, X11, X13: JSON templates, syntax check, appending with `+=` and capacity analysis.
4. J09, J01, J03, J04, J10: a limited scanner and safe typed reading without a DOM; introduce the atomic mode together with the first reception of control commands.
5. J02, J06–J08, J05: paths, generated conversions of structures, attributes and arrays.

The difficulties of the follow-up items assume that the common infrastructure exists; the estimates cannot be added mechanically. P1 at J09 expresses the basic building block for reading JSON, not a need to implement it before simpler functions of the language.

**Relation to [X30](strings.md#x30):** `string[N tracked]` and `Truncated` can catch a loss of contents during serialization to a limited buffer. A truncated JSON must not be reported as a successful serialization or sent as a valid document. During deserialization a truncation of the target value stays a capacity error by J10; tracking the flag does not change the all-or-nothing semantics. For building messages from parts use `+=` and the [built-in methods](strings.md#metody-retezcu), which propagate the flag of the sources. See [X30](strings.md#x30).
