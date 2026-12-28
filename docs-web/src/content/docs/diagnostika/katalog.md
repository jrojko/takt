---
title: Compiler diagnostics
slug: diagnostika-taktu
description: All codes of the Takt compiler, the original wording, causes and ways to correct them.
sidebar: { order: 10 }
tableOfContents: { minHeadingLevel: 2, maxHeadingLevel: 2 }
related: [skalarni-typy, typove-konverze, inkrementace-dekrementace, cyklus-for, retezce-kodovani, procesni-atributy]
sources: [TaktCompiler/src/Takt.Syntax/Diagnostics/Diagnostic.cs, TaktCompiler/src/Takt.Syntax/Diagnostics/SyntaxErrors.cs, TaktCompiler/src/Takt.Compiler/SemanticErrors.cs, TaktCompiler/src/Takt.Interop.Mosaic/ProjectLoader.cs, TaktCompiler/src/Takt.Compiler/IR/IrLowering.cs, TaktCompiler/src/Takt.Compiler/IR/IrLowering.WebView.cs, TaktCompiler/src/Takt.Backend.XPro/XProEmitter.cs]
---

Start with the first message that explains the problem. An error in the syntax can cause several subsequent messages: after correcting it, run the check again. The format of the output is, for example:

```text
Example.takt(4,17): error TK2004: constant value 300 is out of the range of 'byte'
```

Links in the chapters give the severity and the code right at the cause described; see [how to read messages in the introduction](/#how-to-read-tkxxxx-messages). Lines and columns are counted from 1. The code `TK…` is a stable identifier; the original message templates come directly from the compiler. The compiler fills in the placeholders `{0}`, `{1}` etc. according to the place and circumstances. For a template consisting only of `{0}`, the whole text is put together at the place where the error was found.

| Output | What to read from it |
| --- | --- |
| `takt check` | Diagnostics of loading the project, syntax and semantics. |
| `takt build` | In addition, diagnostics from the conversion to the intermediate representation and from generating xPRO. |
| Dependency graph | Can point out opaque dependencies that do not stop ordinary compilation. |
| Mosaic | Mosaic's own messages are not Takt codes. If the error arose when Mosaic compiled the xPRO, open its log. |

An **error** stops the build; a **warning** points out a behavior or limitation even though compilation can continue. A code can be entered directly in the search. The [machine-readable catalog](/generated/diagnostiky.json) also contains the paths to the definitions and links to topics.

## Notation and preprocessing

### TK0001

**Unexpected token.** The compiler expects another part of the notation; depending on the context, it lists the expected tokens. If only the next line is highlighted, check the previous semicolon and the pairing of parentheses.

### TK0002

**Invalid character.** Use ASCII characters in an identifier, for example `stavR` instead of `stavŘ`. Keep Czech text in a comment or a string.

### TK0003

**Invalid number or unit.** `0b102` contains a digit outside the binary system; use `0b10` for two or the decimal notation `102` for one hundred and two. In the notation `500msx`, correct the unit to `500ms`. See [integer literals](/skalarni-typy/#integer-literals).

Incorrect:

```takt verify=body expect=TK0003
int number = 0b102;
```

Possible correction:

```takt verify=body
int number = 0b10;
```

### TK0004

**Unterminated string.** Add the closing quotation mark and check whether a preceding backslash has turned it into a part of the content by mistake.

### TK0005

**Unterminated block comment.** Add the closing `*/`. Block comments do not nest; the first `*/` ends the comment being read.

### TK0006

**The literal is too large already when the notation is processed.** The prefixed notation `0x1_0000_0000` exceeds 32 bits; decimal notation has another limit of syntactic processing. A cast does not fix an invalid literal. A validly written value that does not fit in the target type is another situation (error [TK2004](#tk2004)). See [type and range of literals](/skalarni-typy/#integer-literals).

Incorrect:

```takt verify=body expect=TK0006
uint number = 0x1_0000_0000;
```

Possible correction:

```takt verify=body
uint number = 0xFFFF_FFFF;
```

### TK0007

**Duration too long.** `600h` is 2,160,000,000 ms, which is more than the positive maximum of the type `time`. Use a duration in the supported range, or represent a long interval in another way.

### TK0008

**Invalid array dimension.** The length `int[0]` is not positive; in `int[5..1]`, the lower bound is greater than the upper one. Choose a positive length or ordered bounds according to the actual indexes.

### TK0009

**The source file cannot be read.** Check the path, availability and permissions; the particular reason comes from the error of reading the file. If a source listed in the project configuration does not exist at all, already loading the project can fail (error [TK0100](#tk0100)).

### TK0010

**Invalid date or time of day.** This concerns both literals and constant parts of the constructors of calendar values. Correct `@2026-02-29` to an actual date: February 29, 2026 does not exist.

Incorrect:

```takt verify=body expect=TK0010
date day = @2026-02-29;
```

Possible correction:

```takt verify=body
date day = @2026-02-28;
```

### TK0011

**Wrong composition of a time literal.** Use every unit at most once, from the largest to the smallest, for example `2min1s` instead of `1s2min`. The notation must give whole milliseconds, so `0.1ms` does not create a duration of type `time`.

### TK0012

**Invalid raw string.** In the multi-line notation, the indentation of the closing quotation marks determines the base of the indentation of the content. If a line is too far to the left, align it or move the closing delimiter. See [strings](/retezce-kodovani/).

### TK0013

**Preprocessor error.** Check the name of the directive, the expression of the condition and the pairing. A separate `#else` is not a valid branch: it must belong to an earlier `#if` closed by `#endif`.

### TK0014

**Active `#error`.** The compilation was stopped by the author of the source, for example because of an unsupported combination of options. Correct the setting that selected this branch according to the attached message; do not delete the directive just to let the compilation pass.

### TK0015

**Active `#warning`.** The text was written by the author of the source, for example to distinguish a simulation from a compilation for a PLC. Check the preprocessor condition and the selected mode.

### TK0016

**Invalid string interpolation.** Check the delimiters, the closing of the inserted expression and the state after any doubling of braces. The notation can be syntactically correct, but the compiler can still reject an unsupported type of the expression (error [TK2072](#tk2072)) or its format (error [TK2073](#tk2073)).

### TK0017

**Invalid JSON template.** Check the end of the template, the balance of the delimiters and the places of the inserted expressions. This error belongs to the notation of the template, not to the content of a message read at run time.

## Project and Mosaic

### TK0100

**The project or one of its inputs cannot be loaded.** According to the text, check the project file, the items `sources`, `iecSources` and `iecPrograms`, libraries, symbol catalogs, the I/O configuration or the path to the Mosaic project. Add a missing source to the folder given in the project or correct its path; paths are usually evaluated relative to the project directory. See [first project](/prvni-projekt/).

### TK0101

**The Mosaic settings do not correspond to the expected publishing of variables.** The text identifies the problem with the exports `.pub`, `.pux` (V3, UTF-8), `.exp` or with sending data to the PLC. It also reports a shortened name for sending files (`shortedsend`) with a part longer than 8 characters: the PLC has 8.3 names, and Ctrl+F9 aborts sending the files with an error. Correct the corresponding option in the Mosaic project; Takt does not overwrite it.

## Names and symbols

### TK1001

**Repeated declaration.** For example, two declarations `type Meter { }` in the same namespace introduce one symbol twice. Merge the declarations or rename one of them. Signatures with a different list of parameters are not a way to overload your own method in Takt.

Incorrect:

```takt expect=TK1001
type Meter { } type Meter { } program { }
```

Possible correction:

```takt verify=full
type Meter { } type Gauge { } program { }
```

### TK1002

**The name is not available in the current context.** Add a declaration, correct the letter case of a Takt name, or use a qualified name. For a local variable, check whether it is used in the right block.

### TK1003

**Type not found.** For `Lamp l;`, check the declaration of the type, whether the file is included in the project, and its namespace. It is not enough that a value with a similar name exists.

### TK1004

**The name refers to several candidates.** Add a qualification, e.g. `Home.Lamp` instead of `Lamp`, if several imports make the same name available.

### TK1005

**Namespace or IEC library not found.** Correct the path in `using` or make sure that the project loads the corresponding library. A match between the name of a file and the name of the library namespace used is not guaranteed.

### TK1006

**Wrong kind of symbol.** You are using a declared type, a namespace or another symbol at a place where another kind is needed, for example the type `Lamp` as a value. Use a particular variable or instance.

### TK1007

**The member does not exist.** For `value.speed`, compare the name of the member with the type of the object, the corresponding interface or the members of the enumeration; members are not looked up dynamically at run time.

### TK1008

**Reserved name of a built-in type.** Choose a name of your own instead of `int`, `byte` etc. If the use is rejected already by the grammar, the compiler reports an unexpected symbol (error [TK0001](#tk0001)).

### TK1009

**An `extern` declaration has no counterpart.** Check whether the corresponding IEC global variable is in the loaded catalog or I/O import, and whether the name matches. An `extern` declaration does not create the variable by itself.

### TK1010

**One name denotes both a declaration and a namespace.** Rename one of the branches, e.g. use `type HouseController` instead of `type House` if you already have `namespace House`.

### TK1011

**A local name is used in the current or an enclosing block.** `int a = 1; { int a = 2; }` does not create a new nested variable of the same name. Rename it or, if you want to change the original variable, write `a = 2;`.

Incorrect:

```takt verify=body expect=TK1011
int a = 1; { int a = 2; }
```

Possible correction:

```takt verify=body
int a = 1; { a = 2; }
```

### TK1012

**The imported IEC type cannot be represented.** The message names the unsupported type and the symbol. If possible, create an adapter on the IEC side that passes the value in a type supported by Takt with a known range and units.

### TK1013

**Cycle among type aliases.** Untangle the chain of aliases so that it leads to a particular type declaration. Mutual references without an underlying type cannot be resolved.

## Types, values and constants

### TK2001

**There is no allowed implicit conversion.** For example, assigning an `int` variable to a `short` needs deliberate narrowing. Consider a wider target type; otherwise use an [explicit conversion](/typove-konverze/) only if it corresponds to the required behavior when range or precision is lost.

### TK2002

**There is no binary operator for the pair of types.** For example, `true + 1` is not arithmetic with the number 1. If you really need a numeric contribution of a logical value, express it with the condition `(flag ? 1 : 0) + 1`.

### TK2003

**Unsuitable operand of a unary operator.** `flag++` makes no sense for a `bool`. If you want to toggle a logical value, write `flag = !flag;`. See [increment and decrement](/inkrementace-dekrementace/).

### TK2004

**The constant is outside the range of the type.** For example, `byte mask = 300;` does not fit in a `byte`. Choose a wider type or change the value; adding a cast to the same narrow type does not save the constant.

Incorrect:

```takt verify=body expect=TK2004
byte mask = 300;
```

Possible correction:

```takt verify=body
ushort mask = 300;
```

### TK2005

**An interface method is missing.** Add the required method to the component, or remove an interface whose contract the component is not to fulfill.

### TK2006

**An existing method does not meet the signature of the interface.** Compare the return type and both the types and the modes of the parameters. For example, a method required as `bool IsOn()` cannot be implemented by `int IsOn()`.

### TK2007

**What follows the colon of a component is not an interface.** Replace the type given by mistake with an interface. In Takt, the list of interfaces does not introduce inheritance between components.

### TK2008

**Unsupported construct.** The particular part of the message is decisive, not the historical version number in the message template. For example, instead of a local component instance, use a member instance with a statically known location. Further limitations can be revealed only when generating xPRO (error [TK9001](#tk9001)).

### TK2009

**An interface used as a value.** An interface has no value storage of its own. Use a `ref` binding to an existing component that implements the interface.

### TK2010

**`program` used as a type.** The root program is the configuration of an application, not a template for further instances. Move a reusable part into a `type`.

### TK2011

**Cyclic nesting of values.** A type cannot directly or indirectly contain another instance of itself, for example `struct S { S s; }`. Break the chain of nesting. A finite size must be known in advance.

### TK2012

**Missing array length.** In an ordinary fixed declaration, give the length, e.g. `int[2]` instead of `int[]`. The inference of the count and the use of the length that are specific to reference arrays cannot be transferred to ordinary arrays.

### TK2013

**The condition is not a `bool`.** `if (count)` does not form a condition by itself. Express the purpose with a comparison, e.g. `if (count != 0)`.

Incorrect:

```takt verify=body expect=TK2013
int count = 0; if (count) { }
```

Possible correction:

```takt verify=body
int count = 0; if (count != 0) { }
```

### TK2014

**Copying a component by assignment.** A component has its own identity, state and bindings. Change the individual data or work with a reference to an existing instance instead of `a = b;` for whole components.

### TK2015

**The expression has no value.** Do not put a `void` result into an assignment or among operands. Call the method as a statement, or change its signature if it is to return a result.

### TK2016

**An interface is listed more than once.** Correct the list after the colon so that one interface is listed only once, including cases where two names point to the same declaration.

### TK2017

**The value cannot be indexed.** Check the type to the left of the square bracket. Index an array or a corresponding indexable value; for a member of a structure, use the name of the member.

### TK2018

**A constant index is out of bounds.** For `int[2] values;`, `values[2]` has an invalid index; use 0 or 1. With explicit bounds, go by the declaration. The static diagnostic is not a promise to check all dynamic indexes at run time.

### TK2019

**Unsuitable `foreach` iteration.** The message specifies whether a suitable array, a supported element or a match of the types and the iteration mode is missing. Check the type of both the source and the iteration variable; a scalar alone is not a list of elements.

### TK2020

**An array index is not an integer.** Do not use a logical value or an enumeration member as an index without expressing the meaning. Use an integer variable corresponding to the bounds of the array.

### TK2022

**Division by a constant zero.** Correct the denominator in the expression, e.g. in `10 / (3 - 3)`. For a variable denominator, handle the zero value in the logic of the program; this message deals only with a zero known at compile time.

### TK2023

**The explicit conversion is not supported.** Instead of `(int)flag` for a `bool`, use `flag ? 1 : 0` if you want to get the number 0 or 1. See the [conversion rules](/typove-konverze/#what-happens-in-a-conversion).

### TK2024

**Old notation of an explicit conversion.** Replace `int(measured)` with `(int)measured`. This does not change a call of a built-in function or of a constructor with several parts.

Incorrect:

```takt verify=body expect=TK2024
float measured = 21.75; int value = int(measured);
```

Possible correction:

```takt verify=body
float measured = 21.75; int value = (int)measured;
```

### TK2025

**Inadmissible underlying type of an enumeration.** Change `enum Mode : float { A }`, for example, to `enum Mode : byte { A }` if the range of values is sufficient.

### TK2026

**The value of an enumeration member is out of range.** In `enum Mode : byte { A = 255, B }`, `B` would automatically get 256. Set other values, or choose a wider underlying type.

### TK2027

**Invalid number of bits of a shift.** The constant must be in the range 0 to 31. `value << 32` does not represent a shift into the next word; choose another way if you need a result across several words.

### TK2028

**The member is not allowed in a structure.** Methods, ports and component instances do not belong in a `struct`. Use a structure for data; put logic and bindings into a component.

### TK2029

**The capacity of a string is not in the range of 1 to 255 bytes.** `string[256]` does not declare a longer buffer. Shorten the message, split it or consider another representation according to the receiver.

### TK2030

**The literal cannot be stored in the selected encoding.** `ascii"č"` cannot be encoded in ASCII. If the receiver expects UTF-8, use `utf8"č"` and provide capacity for its bytes. See [strings and encoding](/retezce-kodovani/).

Incorrect:

```takt verify=body expect=TK2030
string text = ascii"č";
```

Possible correction:

```takt verify=body
string[3] text = utf8"č";
```

### TK2031

**The number of indexes does not correspond to the number of dimensions.** Check the declared shape and provide one index for every dimension used according to the syntax of the array in question.

### TK2032

**The branches of `?:` have no common type.** Unify the type of the values in both branches. `flag ? 1 : "off"` mixes a number with text; return either two numbers or two strings.

### TK2033

**`static assert` requires a constant `bool`.** Move a check based on the value of a PLC input to ordinary code. A static assertion is evaluated by the compiler before the program is created.

### TK2034

**The static assertion is false.** Change the configuration or the constants so that the assumption stated by the author holds; if the assertion has its own message, use it as a guide.

### TK2035

**Unsuitable argument of an introspection operation.** Go by what the message requires; e.g. `countof(value)` with a scalar variable has no array length that could be returned.

### TK2036

**Constants depend on themselves.** In `const int A = B; const int B = A;`, an independent value is missing. Replace one of the references with a constant expression without a cycle.

### TK2037

**The text of a constant exceeds the capacity.** Correct `const string[1] Name = "ab";` by increasing the capacity or shortening the text. Count the bytes in the selected encoding.

### TK2038

**A constant belongs to the type, not to an instance.** Use the name of the declaring type instead of the name of the instance through which you are trying to read the constant.

### TK2039

**`static if` cannot be decided at compile time.** Use a constant expression of type `bool`, or, for a value available only at run time, an ordinary `if`.

### TK2040

**Invalid declaration of a `readonly` member.** Unlike an attempt to write to a valid read-only member (error [TK3014](#tk3014)), here the problem is already in the declaration. Adjust the kind of member or the combination of modifiers according to the text supplied.

## Expressions, timing and data processing

### TK2041

**A stateful operation has no instance state of its own.** Use it in a method of a component or of the root program, in which the compiler can keep state between calls. Neither a free function nor a method of an `[IecExport]` export provides this context.

### TK2042

**Edge detection did not get a single positional `bool`.** Instead of `falling(1)`, use `falling(alarm)` for a signal of type `bool`, or insert an explicit comparison.

### TK2043

**Sampling expects one scalar or string.** For example, `changed(values)` for a whole array is not supported. Sample a particular element or a derived summary value.

### TK2044

**`firstCycle()` is used outside a run-time expression of a program.** Use it in code that is executed in an application with a root `program`, not in the declaration of a constant.

### TK2045

**`firstCycle()` has no parameters.** Separate the condition into an expression, e.g. `firstCycle() && ready`, instead of passing `ready` as an argument.

### TK2046

**Invalid group call over an array.** A `void` method without `ref` and `out` parameters can be called on a group over an addressable array and only as a statement. For separate return values, use explicit iteration.

### TK2047

**An aggregation or projection does not meet the requirements of the operation.** The message distinguishes, e.g., a missing `empty:` for an array that can be empty, unsupported stateful expressions in the projection, or elements referring to different arrays. First correct the source and type of the projection, then decide what empty data are to mean.

### TK2048

**Invalid property or work with it.** Check the allowed type, exactly one getter, at most one setter and the way of assignment. For example, a property without a getter is not a valid declaration.

### TK2049

**A time operation did not get a valid interval or signal.** The interval at the required place must be a positive constant of type `time`; for example, replace `every(0ms)` with `every(1s)` if the event is to occur every second.

Incorrect:

```takt verify=body expect=TK2049
bool wake = every(0ms);
```

Possible correction:

```takt verify=body
bool wake = every(1s);
```

### TK2050

**An event or its handler is used in an unsupported context.** An event is raised by the declaring component with `emit`. Declare the handler in the root program and check its signature and whether the compiler can find the source of the event already at compile time.

### TK2051

**The value and both limits of a range must have a common ordered type.** Unify the types before using `in`; do not mix, for example, time and a string.

### TK2052

**A constant range has reversed limits.** `value in 9..1` is not a descending set; correct the notation to `value in 1..9` if it is to express a closed interval.

Incorrect:

```takt verify=body expect=TK2052
int value = 7; bool valid = value in 9..1;
```

Possible correction:

```takt verify=body
int value = 7; bool valid = value in 1..9;
```

### TK2053

**There must be a scalar or string to the left of a membership test.** Compare a particular member of a structure or an individual element, not the whole composite object.

### TK2054

**A bit slice does not have a supported type on the left.** Use `byte`, `word` or `dword`. Choose the conversion to a bit type by the width and meaning of the representation.

### TK2055

**Invalid bit index or bounds.** Select one bit with an integer index; give both bounds of a range as constants. This notation does not allow selecting a group of variable width at run time.

### TK2056

**The bit range does not fit in the width of the type or is reversed.** Correct the bounds so that the lower one is not greater than the upper one and both are among the valid indexes. For example, for the eight-bit `byte`, the valid indexes are 0 to 7.

### TK2057

**The value written does not fit in the bit range.** Use an integer in the range given in the message. For a wider value, change the selection of bits or first process it according to the intended meaning.

### TK2058

**A default argument cannot be assigned to this parameter.** Use a default value for a supported value parameter; neither `ref` nor `out` can get a constant as a substitute.

### TK2059

**A required parameter comes after an optional one.** Change the notation `void Set(int a = 0, int b)`, e.g., to `void Set(int b, int a = 0)`. Check the order in existing positional calls.

### TK2060

**`var` has no initializer from which a type can be determined.** Instead of `var count;`, write `var count = 0;`, or declare the type explicitly.

Incorrect:

```takt verify=body expect=TK2060
var count;
```

Possible correction:

```takt verify=body
var count = 0;
```

### TK2061

**The type of the result cannot be used for this `var` declaration.** The expression itself has a type, but the given kind of value or storage cannot be inferred by this notation. Use a declaration of a supported form and, if needed, an explicit type.

### TK2062

**`typedef` has an unsupported base.** Use a built-in numeric or bit type; declare a structure or component with the construct intended for the given kind.

### TK2063

**Invalid initializer of an enumeration member.** The value must be a constant integer or a value of the same enumeration. Do not take it over at run time or directly from another enumeration.

### TK2064

**The right operand of an array membership test is not a suitable array.** Use an addressable array of scalars or strings. Membership of objects is not derived from the equality of structures or components.

### TK2065

**The arms of a `switch` expression do not cover all possibilities.** Add a complete breakdown with supported patterns or a single catch-all arm `_` at the end.

### TK2066

**A `switch` expression has no unambiguous result type.** Adjust the values of the arms, or write the needed conversion directly in the corresponding arm, so that the results have a common supported type.

### TK2067

**A built-in function needs another type of the first argument.** For example, signed functions or real mathematical functions do not accept the same types as operations over integer bounds. Correct the type by the range and units of the value, not just with an arbitrary cast; the message says which types the call expects.

### TK2069

**The lower bound of `clamp` is greater than the upper one.** Correct the order or the value of the bounds. This is a problem known at compile time; the correct order of bounds computed at run time must be ensured by the program.

### TK2070

**Invalid choice of an array dimension.** The number of the dimension must be positional, an integer, constant and in the range of the given array. The first dimension is denoted by 0.

### TK2071

**A constant negative value of an argument of a string method.** The message says whether it is, for example, an index or a length. Correct the constant, and check the input if this value is computed only at run time.

### TK2072

**Unsupported type in an interpolation.** Instead of a whole structure, give particular members or a value first converted to a supported text form.

### TK2073

**The format is not suitable for the type or context.** `F0` to `F9` belong to `float` and `double` values; `D1` to `D9` format an integer outside JSON. Change the actual type of the value or choose a format valid in the given context.

### TK2074

**The inserted expression is not a valid value for a JSON template.** Choose a string, `bool`, integer or enumeration; for a real number, give `F0` to `F9`. A structure is not a separate inserted scalar.

### TK2075

**A JSON message can exceed the capacity of the string.** A result that is too long turns into an empty string; invalid truncated JSON is not used. Increase the capacity, shorten the fields of the message, or use `string[N tracked]` and check the result.

### TK2076

**The interpolated text certainly does not fit.** Already the computed minimum is greater than the capacity of the target. Increase the capacity of the string or shorten the fixed part, and allow for possible truncation.

### TK2077

**A constant JSON does not fit.** The size is known at compile time. Correct the declared capacity or make the JSON itself smaller instead of relying on truncation.

### TK2078

**Wrong JSON operation.** Check the name of the operation, the number and kind of the arguments and the run-time context. For example, `json.deserialize` expects a resulting structure or array; for one value, use a suitable `json.tryGet` or `json.parse`.

### TK2079

**The place cannot take over a value from JSON.** For `out`, use an existing writable variable or another form allowed for the particular operation. The attached text identifies the error of type or addressability.

### TK2080

**The type cannot be converted to JSON or read from JSON at this place.** According to the message, adjust the particular member or the intermediate representation; not every Takt data structure is at the same time an exchange format.

### TK2081

**Invalid JSON mapping.** Check the names and paths of the mapped members. The mapping must be unambiguous; correct a conflicting or unavailable member according to the attached reason.

### TK2082

**Invalid JSON path.** Correct the form and the segment given in the message. For `json.tryGet`, the path must be known at compile time as a constant string.

### TK2083

**Invalid attribute for JSON.** See whether the attribute is on a supported kind of declaration and whether it has the corresponding arguments. The compiler attaches the particular limitation to the message.

### TK2084

**An array dimension or string capacity is not an integer constant.** If `n` is a run-time variable, `int[n]` does not determine a size with it. Use a known constant or another supported form of the interface.

### TK2085

**The numbers of targets and values of a multiple assignment differ.** Assign one value to every target; it is not an assignment of the same value to all targets.

### TK2086

**Unsuitable target of a multiple assignment.** Use a variable, a data member or an element. Move setting a property or a bit selection to a separate statement.

### TK2087

**One target is given twice in the same multiple assignment.** Remove the superfluous write or make it separate if both operations are actually to be executed.

### TK2088

**An alias does not point to the right kind of symbol.** The text says which kind is expected. Adjust the qualified name of the target or choose another kind of alias declaration.

## Reactivity, events and groups

### TK2089

**`triggered` expects an event, not a lasting level.** To react to a newly active input, use `rising(input)`. If the control is to last for the whole time of the level, choose a mechanism intended for a level.

### TK2090

**A modifier was not attached to a reactive expression.** Use a supported operation, for example `pulse`, `delay`, `rising` or `every`. A modifier alone does not change an ordinary `bool` into a reactive state.

### TK2091

**A modifier is inside the operand of another reactive expression.** Move `triggered`, `until` or `while` to an allowed outer level, or break the behavior down into several separate expressions.

### TK2092

**`triggered` and `while` cannot be combined.** Decide whether the run is to be started by an event or controlled by a level. If you need both conditions, separate the starting from the other logic.

### TK2093

**A repeated or wrongly ordered modifier.** Write at most one of each kind in the order `triggered`, `until`, `while`, and do not combine `triggered` and `while` in the same expression (error [TK2092](#tk2092)).

### TK2094

**`repeat` uses a finite source that does not reactivate by itself.** Repeat a suitable recurring source, not the result of an exhausted `pulse`, `delay`, `repeat` or finite `then`.

### TK2095

**The number of repetitions is not a valid constant.** Use an integer from 0 to 2,147,483,647. If the number is known only at run time, model it with your own state and counter.

### TK2096

**`on repeat` needs an event source.** For a lasting `bool`, use `if`, or create an event `rising(…)` if the reaction is to occur only on an edge.

### TK2097

**A finite reactive expression runs only the first time in the life of the instance.** Without a corresponding restart, it runs from the moment when execution first gets to it. Attach a trigger or a level if it is to be activated repeatedly.

### TK2098

**All iterations share one reactive state.** If another state is needed for every channel, put every channel in its own instance or use explicitly separate states instead of the same expression in a loop.

### TK2099

**A phase of `then` other than the last does not end by itself.** Only finite phases belong before the last phase; otherwise, execution might not get to the next one at all.

### TK2100

**Invalid `signal` declaration.** A local `signal` requires a reactive initializer and must not be declared in the header of a `for`. An ordinary `bool` value does not create a snapshot of a reactive operation.

### TK2101

**A component does not implement an event promised by an interface.** Add the event required by the contract, or change the list of interfaces actually implemented.

### TK2102

**An event of a component does not have the signature required by the interface.** Compare the parameters and their modes; a mere match of the name of the event is not enough.

### TK2103

**Invalid `[Aggregate]` contract.** The text specifies an unsuitable target, return type or aggregating operation. For a group, choose an aggregation with a corresponding type of the result and meaningful behavior.

### TK2104

**A group cannot act as a single instance of an interface.** The methods must not have `ref` or `out` parameters, and those that return a value need `[Aggregate]`. Otherwise, work with the elements individually.

### TK2105

**The minimum or maximum value of an empty group is not defined.** Building the graph revealed that a particular binding of a group for `min` or `max` does not pass even one element. Add elements or choose another behavior that makes sense even without them.

### TK2106

**An initializer of a reference member of the program that is not allowed.** Distinguish initializing the program's own binding from an ordinary assignment of a value. Adjust the kind of reference and the target according to the text of the message.

### TK2107

**The length of a constant array does not correspond to the number of values given.** Give the exact number of items: `const int[2] Limit = [1];` needs a second value, or the length 1.

Incorrect:

```takt expect=TK2107
const int[2] Limit = [1]; program { }
```

Possible correction:

```takt verify=full
const int[2] Limit = [1, 2]; program { }
```

### TK2108

**A constant array is not stored as a writable variable.** Read the individual elements. For copying, binding or passing a whole array, use an ordinary data array supported by the given operation.

### TK2109

**Wrong number or mode of the arguments of a calendar operation.** Pass the individual parts to a constructor by position in the required number; for a conversion with one input, use a supported conversion.

### TK2110

**The time base requires a run-time context.** Move an expression with `Cycle` or `elapsed(…)` from a constant computation to executed code. In addition, some values need a root program.

### TK2111

**Incorrect use of the native tasks `Tasks`.** `Tasks` is a reserved name, not a variable. Use a declared task and its valid member: `Tasks.Name.Enabled`, `Tasks.Name.Enable()` or `Tasks.Name.Disable()`. See [process attributes](/procesni-atributy/).

### TK2112

**Inadmissible chained assignment.** In a separate statement, only plain `=` and writable targets of the same scalar type can be chained. Strings, compound operators and the selection of individual bits or slices belong in separate assignments. See [chained assignment](/prikazy-prirazeni/#chained-assignment).

~~~takt verify=body expect=TK2112
int a = 0;
short b = 0;
a = b = 1;
~~~

### TK2113

**The type of a variable depends on itself.** An array bound or string capacity is computed from a variable or member whose type it is to determine. Give the length as a number or as a separate constant.

~~~takt verify=full expect=TK2113
global int[countof(values)] values;
program { }
~~~

Possible correction:

~~~takt verify=full
const int Count = 4;
global int[Count] values;
program { }
~~~

## Bindings, initializers and writing

### TK3001

**Unbound reference of an instance.** In the initializer, add a binding to a particular existing target. The declaration of a port in a component says what has to be connected by whoever creates the instance.

### TK3002

**A binding requires an address, but the expression does not provide one.** `out` and `ref` ports and other reference contexts need an addressable place. A computed expression can be used only for an `in` port; leave out `&` with it.

### TK3003

**A writable reference points to a read-only target.** Connect a writable variable, or change the mode of the interface to reading if the component really does not need writing. Another kind of target that is not writable is specified by the message.

### TK3004

**The types in a binding do not match.** A binding does not serve as a conversion of a value. Adjust the type of the storage or of the port, or use an intermediate variable of a suitable type.

### TK3005

**A member is given twice in an initializer.** Keep one initial value or binding, e.g. `{ level = 2 }` instead of `{ level = 1, level = 2 }`.

### TK3006

**An initializer names a member that does not exist.** Correct the name according to the declaration of the type. For ordinary access to a nonexistent member outside an initializer, the compiler uses another message (error [TK1007](#tk1007)).

### TK3007

**An initial value is not constant.** If it is determined by a run-time variable, move the assignment to executed code. Do not confuse the initialization phase with an ordinary PLC cycle.

### TK3008

**An array initializer does not have the prescribed number of elements.** Adjust the length or the list deliberately; do not rely on the compiler filling in the remaining elements of an explicit list.

### TK3009

**A binding points to a target declared later.** Arrange the dependent declarations in the order required by the message: first the target, then the instance or member that refers to it.

### TK3010

**Incorrect initializer of an array of references.** Use a list of bindings like `[&a, &b]`, not a list of ordinary values `[a, b]`.

### TK3011

**The operator `&` is at an invalid place.** Use it in a context where a reference is expected, and with an addressable target; an expression like `&(a + b)` does not create temporary storage. Bind a computed input port with an ordinary expression without `&`.

### TK3012

**An object initializer is trying to initialize an unsuitable target.** Use an initializer corresponding to the declared type, for example a scalar expression for a scalar, not a list of member assignments `{ … }`.

### TK3013

**A local reference has no target.** Bind it to an existing variable right in the declaration. A reference is not an empty address meant to be connected later.

### TK3014

**The target is not writable.** Do not change the value of the port `in int input;` with `input++;`. Use a local copy, or a writable port if it corresponds to the interface of the component. See [increment and decrement](/inkrementace-dekrementace/).

Incorrect:

```takt expect=TK3014
type Meter {
    in int input;
    void Takt() { input++; }
}
program { }
```

Possible correction:

```takt verify=full
type Meter {
    in int input;
    void Takt() { int value = input; value++; }
}
program { }
```

### TK3015

**The left side of an assignment is not a storage place.** For example, `(a + b) = 2;` has no variable to write to. Assign the new number to a particular variable.

## Statements, calls and processes

### TK4001

**Not all paths return a value.** Add a `return` for the remaining branches or move a common return before the end of the method. Use `void` only if the caller does not need a result.

### TK4002

**`return` does not correspond to the signature.** `return;` is without a value; `return x;` requires a return type and a compatible value. Bring the statement into line with what the method publicly promises.

### TK4003

**A jump statement has no corresponding control construct.** For example, `continue;` belongs inside a loop. If you want to leave a method, use a valid `return` instead of a nonexistent jump target.

### TK4004

**A free value expression is not a statement.** Instead of `x + 1;` alone, write `x += 1;` if you want to change `x`. An increment, a decrement or a call can also be used as a separate statement.

### TK4005

**An assignment is at the place of a value expression.** Instead of `int y = (x += 2);`, write `x += 2;` and then `int y = x;`. See [the for loop](/cyklus-for/) and [increment and decrement](/inkrementace-dekrementace/).

Incorrect:

```takt verify=body expect=TK4005
int x = 1; int y = (x += 2);
```

Possible correction:

```takt verify=body
int x = 1; x += 2; int y = x;
```

### TK4006

**The number of arguments does not match.** Compare the call with the signature, and check whether you are calling another function of the same name or a wrong variant of a built-in operation.

### TK4007

**The passing mode is missing or wrong.** Use the right modifier for the corresponding parameter, for example `ref value` for a reference parameter. Adding the modifier alone is not enough if the target is not writable.

### TK4008

**The target of a call is neither a method nor a function.** Check which symbol was actually found. The value `int count` cannot be called as `count()`; if a method is meant, use its name or a qualification.

### TK4009

**Direct or indirect recursion.** The message shows the cycle of calls and, if it goes through references, also the instances (`through instances`). In a tree of instances it means that a node is its own descendant: correct the binding of one of them. The error can also arise when a computed input port reads a value that in turn depends on the same port. Rewrite the cycle as iteration, explicit state between PLC cycles or another procedure with a finite call depth.

### TK4010

**The calls exceed the limit of the target.** Go through the computed chain and shorten the deepest path. This is a limitation of the particular PLC platform, not of the size of the file or the syntactic number of parentheses.

### TK4011

**The compiler found several root programs.** Keep one `program` in the given application and separate shared logic into components or a library.

### TK4012

**The implicit cyclic entry point has a wrong signature.** If the method `Takt` in the root `program` is to be the automatic entry point, declare `void Takt()` without parameters. See [process attributes](/procesni-atributy/).

### TK4013

**There is nobody to connect a port of the root program.** A `program` has no outer owner. Move an ordinary port to a component; the program's own initializable `ref` member of an interface type has different rules.

### TK4014

**Incorrect call of an IEC function block or use of its member.** Use named inputs and pass the required `VAR_IN_OUT` in the corresponding call as `name: ref variable`. Such a member is not assigned like an ordinary member of an instance.

### TK4015

**Invalid named argument.** Check the name in the signature, its order relative to positional arguments and whether the parameter is filled in twice.

### TK4016

**A `ref` or `out` argument is not a writable variable.** Use a stored value that may be written; do not pass a literal, a computation or a read-only member.

### TK4017

**The actual depth of calls inside IEC is not known.** The computation counts one IEC call as one level, but does not know its inside. Check the real chain in Mosaic and leave a reserve with regard to the limit of the target.

### TK4018

**An export to ST can exceed the call depth.** Takt knows its part of the path from the exported type, not the preceding levels in the ST program. Verify the whole chain in the Mosaic project or shorten the calls under the export.

### TK4019

**A required argument is missing.** Add an argument for the parameter named in the message. The named arguments given for other parameters do not replace it.

### TK4020

**The declaration of a variable in `out` is in a context that is not allowed.** Use a separate call, an admissible condition of an `if` or its `&&` chain, or declare the variable beforehand.

### TK4021

**The selector of a `switch` statement is not a scalar.** Switch by a particular scalar value, e.g. a member of a structure or an enumeration value, not by a whole array or structure.

### TK4022

**A `case` value is not a compile-time constant.** Replace the run-time variable with a constant, or use a chain of `if` conditions if the comparison is to depend on current data.

### TK4023

**Several branches use the same `case` value.** Compare the resulting values of the constants, not just the text. For example, `case 2:` and `case 1 + 1:` are not two different possibilities.

Incorrect:

```takt verify=body expect=TK4023
int x = 0; switch (x) { case 2: break; case 1 + 1: break; }
```

Possible correction:

```takt verify=body
int x = 0; switch (x) { case 2: break; case 3: break; }
```

### TK4024

**A `switch` statement has several `default` branches.** Keep only one default branch and, if needed, decide on more detailed behavior inside it.

### TK4025

**A section can run to its end without an exit.** Add `break;`, `return` or another valid explicit exit. Write an intentional transition to the next section as `nobreak;`, do not leave it implicit.

### TK4026

**`nobreak` does not lead to a following section.** Put it as the last top-level statement of a section that is followed by another section. In the last branch, use a suitable explicit exit.

### TK4027

**The graph cannot determine all synchronous dependencies.** For example, a call to opaque code may not have a complete description of side effects. Do not take a missing edge in the graph as proof of independence; verify the code or the contract of the library.

### TK4028

**A native process cannot be assigned.** On the given target, the process can be unavailable, occupied by existing IEC code, or the pool P10–P40 for `[Task]` can be exhausted. Adjust the arrangement of the processes or the selected process, not arbitrarily their order. If the signature of a method with an attribute itself does not meet the requirements, the compiler rejects it already as an invalid declaration (error [TK5002](#tk5002)). See [process attributes](/procesni-atributy/) and [xPRO generation](/implementace-procesu/).

## Attributes and publishing

### TK5001

**Unknown attribute.** Check the exact name and letter case. An annotation of a similar name from another language does not thereby get a valid meaning in Takt.

### TK5002

**The attribute does not belong on this kind of declaration or signature.** For example, `[Cycle] void Tick(int value)` is not a valid process entry point. Use a parameterless `void` method in the root program; it can read the value from the state of the program.

Incorrect:

```takt expect=TK5002
program {
    [Cycle] void Tick(int value) { }
}
```

Possible correction:

```takt verify=full
program {
    [Cycle] void Tick() { }
}
```

### TK5003

**A type with `[IecExport]` does not have the required entry point.** Add exactly the corresponding method `void Takt()` without arguments if the type is to work as an exported block.

### TK5004

**A member of an exported type does not meet the IEC contract.** The message specifies the particular member or construct. Simplify the public interface to supported IEC types and move unsupported members out of the export.

A computed binding of an input port can be used for a Takt component. A port exported with `[IecExport]` requires an addressable data place.

### TK5005

**Two exports form the same external IEC name.** It is not enough to distinguish `Mode` and `mode`: IEC does not distinguish letter case. Rename one of the exports.

### TK5006

**Two published PLC variables have colliding names.** Also check the names generated for array elements and structure members. Distinguish them by more than letter case.

### TK5007

**An attribute has wrong arguments or a wrong combination.** Correct the number, type and values, or the conflict with another attribute. For example, the combination `[Task] [Cycle]` on the same method is invalid.

Incorrect:

```takt expect=TK5007
program {
    [Task] [Cycle] void Worker() { }
}
```

Possible correction:

```takt verify=full
program {
    [Task] void Worker() { }
}
```

### TK5009

**The selected member cannot be published with this attribute.** The supported target depends on the particular attribute. Check the global variable or data member of a supported type; for a structure or an array, use the rules of the given direction of publishing.

### TK5010

**A Home Assistant entity identifier is already in use.** Set a unique identifier; a different displayed name alone does not solve a collision of the identifier.

### TK5011

**Unsuitable Home Assistant attribute.** Correct the type or place of the declaration, or remove a conflicting second attribute. The attached text says which property of the entity cannot be created from the symbol.

### TK5012

**Invalid web overview.** The message can arise during generation even if the check of the language itself passes. Correct colliding names, paths to values, groups or the configuration of commands according to the message given.

### TK5013

**Invalid profile of an exported device.** Correct the declaration `[Device]` according to the cause given. A profile can require particular properties or commands that are missing on the type.

### TK5014

**Invalid export member.** The detail identifies, for example, a duplicate name of a property or command, a wrong type of the member or a missing setter for `[Control]`. For a command, also check the return type and the passing of arguments.

### TK5015

**Invalid limits of a numeric property.** `Min` and `Max` must be values usable for the type of the property, and the lower limit must not be greater than the upper one.

### TK5016

**An instance cannot be published in the chosen way.** According to the detail, correct the type of the instance, a duplicate ID, the structure of an array or a different assignment of the same instance to segments for the web and Home Assistant.

### TK5017

**Unknown export segment.** Correct the name of the segment on the published instance or add it to the project configuration. The message lists the names of the segments that the project knows.

### TK5018

**The memory layout of the export cannot be put together.** The message says whether some property has no verified layout, or whether the data of a segment exceed the capacity of the length in the header. In the latter case, divide the properties among several segments.

### TK5019

**The export exceeds the limit of a web page.** For one page, Foxtrot reads at most 8 KiB of data of this type. If an individual segment is too large, divide it. If only the sum of the segments exceeds the limit, do not load them all on one page.

### TK5020

**An instance cannot be published with the `full` strategy.** The whole block of an instance can be read only if its members have a verified memory layout. The detail identifies the obstacle; for such an instance, use the `split` strategy.

### TK5021

**Verification of the export after the build in Mosaic failed.** The command `mosaic-verify` prints the particular reason instead of a fixed template. The cause can be an unreadable project, a missing or outdated Mosaic map, or a mismatch of the build, a symbol or a size. If the compiled program has another revision than the catalog, Mosaic kept an older program; use **Build all**. Use the outputs of Takt and Mosaic from the same build, correct the cause given in the message and upload the program to the PLC only after successful verification.

## xPRO generation

### TK9001

**The construct is not supported by the xPRO target or by one of the stages of generation.** The same code has several templates depending on where it arises. For example, a limitation can arise in addressing or in the emission of an adapter. The particular construct in the message is decisive; change the way it is expressed or use a supported alternative, not just another name.

### TK9002

**The expression needs more than eight levels of the evaluation stack.** The compiler tries to split the expression by itself; if that is not enough, split the computation into statements and intermediate results. Preserve the order of evaluation and the conditionality of calls, especially in logical expressions.
