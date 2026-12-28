# Expressions, scalar types and conversions

[← Overview of language constructs and proposals](README.md)

## Current implementation

| ID | Construct | State | Implemented | Remaining |
|---|---|---|---|---|
| [V01](#v01) | Logical, integer and real types | Implemented |  | — |
| [V02](#v02) | Bit types `word`, `dword` and 8-bit operations with `byte` | Implemented |  | — |
| [V03](#v03) | Logical literals `true` and `false` | Implemented |  | — |
| [V04](#v04) | Decimal and hexadecimal integer literals | Implemented |  | — |
| [V05](#v05) | Real literals with a decimal part or an exponent | Implemented |  | — |
| [V06](#v06) | Numeric arithmetic and unary signs | Implemented |  | — |
| [V07](#v07) | Equality and relational comparison | Implemented |  | — |
| [V08](#v08) | Logical negation and short-circuit evaluation | Implemented |  | — |
| [V09](#v09) | Bitwise operations and full evaluation of logical operands | Implemented |  | — |
| [V10](#v10) | Bit shifts `<<` and `>>` | Implemented |  | — |
| [V11](#v11) | Operator precedence and grouping with parentheses | Implemented |  | — |
| [V12](#v12) | Simple assignment `=` | Implemented |  | — |
| [V13](#v13) | Implicit conversions and adaptation of constants | Implemented |  | — |
| [V14](#v14) | Explicit scalar conversions `T(expression)` | Implemented |  | — |
| [V15](#v15) | Static properties of scalar types | Implemented |  | — |
| [V16](#v16) | Properties of real types and special values | Implemented |  | — |
| [B01](#b01) | `nameof` – name of a symbol | Implemented |  | — |
| [B02](#b02) | `sizeof` – size in bytes | Implemented |  | — |
| [B03](#b03) | `countof` – number of elements of a fixed array | Implemented |  | — |

## Constructs V and B

<a id="v01"></a>

### V01 – Logical, integer and real types

**Difficulty:** 2–3 · **Usefulness:** 5

The names of types are written in lower case. `bool` corresponds to IEC `BOOL`. `sbyte`/`byte`, `short`/`ushort` and `int`/`uint` have 8, 16 and 32 bits, signed and unsigned. They correspond to IEC `SINT`/`USINT`, `INT`/`UINT` and `DINT`/`UDINT`. `float` is the 32-bit IEC `REAL`, `double` the 64-bit IEC `LREAL`. `void` is the notation of a return without a value. Bit types, strings and date types have rules of their own.

```csharp
short offset = -12;
float gain = 0.5;
double energy = 1.5e300;
bool enabled = true;
```

**Implementation.** A type symbol carries the kind, size, range and IEC name, which are used to choose the IR type and the instruction. Narrow integer values are extended on loading to one 32-bit stack operand, and `LREAL` uses two operands. For `bool` the bit or byte storage depends on the place of the declaration. [Built-in types](../../src/Takt.Compiler/Symbols/Symbols.cs#L239), [mapping to the IR](../../src/Takt.Compiler/IR/IrLowering.cs#L201), [tests of representation, sign and `LREAL`](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L1522).

<a id="v02"></a>

### V02 – Bit types `word`, `dword` and 8-bit operations with `byte`

**Difficulty:** 1–2 · **Usefulness:** 5

`word` has 16 bits and `dword` 32 bits, with the corresponding IEC types `WORD` and `DWORD`. They can be compared for equality, their bits combined and shifted, and bits can be selected by [L48 and L49](basics.md#l48). Numeric arithmetic needs a conversion to a numeric type. A whole nonnegative constant fits, for example, in `word mask = 0x00FF;`. A dynamic value `uint` converts implicitly to `dword`, the conversion of `word` to `uint` is explicit.

`byte` is an unsigned numeric scalar (IEC `USINT`, V01). It supports the bitwise operators [V09–V10](#v09) and selections within eight bits [L48–L49](basics.md#l48). It extends implicitly to `word` or `dword`.

**Implementation.** The type is bound as `IsBitString`, compiles to a separate IR kind and uses the integer xPRO format, with a mask for narrow results. [Symbols and IEC formats](../../src/Takt.Compiler/Symbols/Symbols.cs#L261), [rules of bit types](../../src/Takt.Compiler/Binding/TypeRules.cs#L171), [generation of instructions](../../src/Takt.Backend.XPro/XProEmitter.cs#L1405), [test of the program `Bits`](../../tests/Integration/test_bits.py).

<a id="v03"></a>

### V03 – Logical literals `true` and `false`

**Difficulty:** 1 · **Usefulness:** 5

`bool armed = false;` and `return true;` use the built-in literals of type `bool`. The notation is case-sensitive and the numbers `0` and `1` are integer values. The literal can be used in a condition, initializer, constant or other expressions of a matching type.

**Implementation.** The lexer recognizes the keywords. The AST and the binder keep a `bool` value, the conversion to the IR makes a typed constant and xPRO chooses the corresponding instruction or initialization data. [Grammar](../../Takt.g4#L327), [making the AST literal](../../src/Takt.Syntax/Parsing/AstBuilder.cs#L756), [binding of the literal](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L408), [xPRO test](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L1584).

<a id="v04"></a>

### V04 – Decimal and hexadecimal integer literals

**Difficulty:** 1 · **Usefulness:** 5

`42`, `0x2A` and `0X2a` write the same value. The range of a nonnegative literal ends at `4294967295`. The default type is `int` up to its maximum and then `uint`. The sign is a unary operator, so `-2147483648` is valid as `int`. In a typed context a constant can adapt, for example `byte limit = 0xFF;`. The lexical rules contain no digit separators, type suffixes or binary notation. Typed bounds of arrays have their own notation with decimal literals.

**Implementation.** ANTLR distinguishes decimal, hexadecimal and damaged numeric tokens. The AST loads the magnitude and the binder determines the representation and checks the range. The IR passes the constant in the target type. [Grammar](../../Takt.g4#L407), [conversion of tokens](../../src/Takt.Syntax/Parsing/AstBuilder.cs#L859), [typing and unary minus](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L408), [lexer test](../../tests/Takt.Tests/Syntax/LexerTests.cs#L71), [test of the program `Bits`](../../tests/Integration/test_bits.py).

<a id="v05"></a>

### V05 – Real literals with a decimal part or an exponent

**Difficulty:** 1–2 · **Usefulness:** 5

`3.25`, `2.5E-3` and `1e6` use a point and an optional signed exponent. Digits are required on both sides of the decimal point if it is present. A literal is first interpreted directly in `float` precision. Beyond the finite range of `float`, `double` is tried, for example `1.5e300`. In the context `double d = 0.1;` the compiler uses `double` precision from the original text. When an already stored `float` value is extended, this value is the starting point.

**Implementation.** The binder reads numbers in the invariant culture. `ExactDouble` uses the source text for constant real arithmetic expressions converted to `double`, keeping any integer division and explicit conversions already made. [Grammar](../../Takt.g4#L407), [binding of literals](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L408), [evaluation in `double` precision](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1986), [test of instructions and `LREAL` precision](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L1522).

<a id="v06"></a>

### V06 – Numeric arithmetic and unary signs

**Difficulty:** 2 · **Usefulness:** 5

`+`, `-`, `*`, `/` accept numeric operands with a common type. `%` is the remainder of integer division. The computation `int q = -7 / 3;` gives `-2` and `int r = -7 % 3;` gives `-1`. Unary `+` keeps the type, unary `-` extends a dynamic `byte` or `ushort` operand to `int` and rejects a dynamic `uint`. A negative integer constant must come out in the range of `int`. An ordinary computation uses PLC arithmetic. For fully constant integer operands the binder diagnoses a division or remainder with a zero divisor and a value outside the range of the resulting type. Nominal, time and string operands have special rules. [L39](basics.md#l39), [T04](date-and-time.md#t04), [strings](strings.md).

**Implementation.** The binder computes the common type and folds constants. xPRO uses, for example, `DIVS`/`MODS` for signed, `DIVL`/`MOD` for unsigned, `ADF` for `float` and `ADDF` for `double`. Narrow integer intermediate results on the stack can exceed the width of the stored type. [Binding and constants](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L463), [arithmetic instructions](../../src/Takt.Backend.XPro/XProEmitter.cs#L1357), [test of signed instructions](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L1566), [test of the program `Types`](../../tests/Integration/test_types.py).

<a id="v07"></a>

### V07 – Equality and relational comparison

**Difficulty:** 2 · **Usefulness:** 5

`==`, `!=` test equality and inequality, `<`, `<=`, `>`, `>=` the order. The result is a `bool`. `short sample` can be compared with an integer constant, for example `bool hot = sample >= 80;`. The binder supports a common numeric type, the same enumeration, matching nominal and time types, and two strings by the rules of their topics. `bool` and `word`/`dword` have an equality test. Data structures, components and references are not a general target of these operators. Several relational operators in one row have special semantics [L45](basics.md#l45).

**Implementation.** The binder determines the common representation of the operands and can fold the comparison at compile time. xPRO chooses a signed, unsigned, `REAL` or `LREAL` instruction, or `SCMP` for a string. [Typing of comparisons](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L529), [comparison instructions](../../src/Takt.Backend.XPro/XProEmitter.cs#L1357), [comparison tests](../../tests/Takt.Tests/CodeGen/ComparisonTests.cs), [test of signed instructions](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L1566).

<a id="v08"></a>

### V08 – Logical negation and short-circuit evaluation

**Difficulty:** 2 · **Usefulness:** 5

`!` negates a `bool` value. `&&` evaluates the right side only when the left side is true, and `||` only when it is false. For example `divisor != 0 && 100 / divisor > 10` leaves out the division when the divisor is zero. The condition `!blocked && Ready()` similarly guards a call.

**Implementation.** The conversion to the IR branches before the right operand if it contains, for example, a call, a checked access to an element, a division or a state operation. When the difference in evaluation of a pure operand can be neglected, a plain `AND` or `OR` is enough. The static binding of operands takes place for an expression with short-circuit evaluation too. [Binding of types](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L463), [conversion of short-circuit logic to the IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L1166), [criteria for branching](../../src/Takt.Compiler/IR/FunctionLowering.cs#L1416), [tests of jump generation](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L1866), [test of the program `ShortCircuit`](../../tests/Integration/test_shortcircuit.py).

<a id="v09"></a>

### V09 – Bitwise operations and full evaluation of logical operands

**Difficulty:** 2 · **Usefulness:** 5

`&`, `|` and `^` apply AND, OR and XOR to integer types with a common representation, bit strings or two `bool` values. For a pair of `bool` both sides are evaluated. `~` complements the bits in the width of the integer or bit type. In the expression `word cleared = status & ~0x00FF;` the integer constant is used as a bit pattern in the width of `word`. A negative constant in an ordinary conversion or comparison is subject to the usual range rules. The combination of members of the same `[Flags]` enumeration is described in [L50](basics.md#l50).

For two operands of type `byte`, or for a combination of `byte` and an integer mask that fits in it, the resulting type is `byte`. For example `byte mask = 0xA5; byte inverted = ~mask;` gives `0x5A`. For other combinations the rules of the common type apply.

**Implementation.** The binder determines the common type or adjusts the constant to a bit pattern. xPRO uses `AND`, `OR`, `XOR` and a complement, which masks the excess bits for narrow unsigned values. Unary `&` has a separate meaning in the binding of a reference. [Binding of bitwise operations](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L523), [choice of the common type](../../src/Takt.Compiler/Binding/TypeRules.cs#L171), [complement in xPRO](../../src/Takt.Backend.XPro/XProEmitter.cs#L1198), [test of constants](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs#L230), [test of the program `Bits`](../../tests/Integration/test_bits.py).

<a id="v10"></a>

### V10 – Bit shifts `<<` and `>>`

**Difficulty:** 1–2 · **Usefulness:** 5

`word next = status << 1;` shifts the bits left and keeps the type of the left operand. The right shift is logical. The left operand is an unsigned integer type or `word`/`dword`. A nonnegative constant of type `int` is converted to `uint`, so `1 << n` works too. The right operand is an integer type. A constant count must be in the range `0..31`, a dynamic count is used by xPRO modulo 32. The left shift operator drops bits beyond the width of the result.

For `byte status = 0x81;`, `status << 1` returns `0x02` and `status >> 1` returns `0x40`, both as `byte`. Counts 8 to 31 give zero for an eight-bit value in both directions. For a dynamic count modulo 32 still applies.

**Implementation.** `BindShift` checks the operands and folds a constant shift. xPRO emits `SHL` or `SHR` and by the type adds a mask of the result of a left shift. [Binding of shifts](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L793), [xPRO instructions](../../src/Takt.Backend.XPro/XProEmitter.cs#L1405), [test of the program `Bits`](../../tests/Integration/test_bits.py).

<a id="v11"></a>

### V11 – Operator precedence and grouping with parentheses

**Difficulty:** 1 · **Usefulness:** 5

From the highest precedence: postfix member access, index and call, then unary `! + - & ~`, `* / %`, `+ -`, `<< >>`, the relational layer including `implements` and a final `in`, `== !=`, `&`, `^`, `|`, `&&`, `||`, `?:` and at the end the grammatical `=` and `+=`. `?:` is right-associative. Parentheses change the grouping, for example `(bits & mask) != 0`, and allow expressions of different precedence to be combined. A chain of relational operators is bound as a sequence of comparisons. The grammatical right associativity of assignment by itself does not allow a nested assignment. [L44](basics.md#l44), [L45](basics.md#l45), [V12](#v12).

**Implementation.** The grammar has a separate rule for each precedence. The AST folds binary sequences, has a special form for a relational chain and for parentheses takes over the tree of the inner expression. The backend gets the IR already grouped. [Rules of expressions](../../Takt.g4#L245), [building the AST](../../src/Takt.Syntax/Parsing/AstBuilder.cs#L492), [test of relational precedence](../../tests/Takt.Tests/CodeGen/ComparisonTests.cs#L10), [parser test](../../tests/Takt.Tests/Syntax/ParserTests.cs).

<a id="v12"></a>

### V12 – Simple assignment `=`

**Difficulty:** 1–2 · **Usefulness:** 5

`total = total + 1;` stores the converted value in a writable target. An assignment can be a separate statement or an expression in the initialization or step part of `for`. The target can be, for example, a variable, an array through an index, a writable member of a reference, a bit selection or a property with a setter. An assignment of a structure copies the value. The binder rejects a nested assignment `a = b = 1;`, redirecting a reference at run time, a copy of a component or an IEC FB and an assignment of a whole array. `+=` has a special meaning for [strings](strings.md).

**Implementation.** The binder first recognizes the target, verifies that it is writable and inserts the conversion of the value; for a property it makes a call of the setter and for a bit selection a special operation. The conversion to the IR ensures the dependencies, and the emission distinguishes a scalar, a string, a copy of a structure and other forms of the target. [Binding of an assignment](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1169), [conversion of an assignment to the IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L153), [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [test of a setter in xPRO](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L1410).

<a id="v13"></a>

### V13 – Implicit conversions and adaptation of constants

**Difficulty:** 2–3 · **Usefulness:** 5

The following extensions can be used in an initialization, an assignment, when a by-value argument is passed and in operators. Names in the same row are separate targets.

| Source | Targets |
|---|---|
| `byte` | `ushort`, `short`, `uint`, `int`, `float`, `double`, `word`, `dword` |
| `sbyte` | `short`, `int`, `float`, `double` |
| `short` | `int`, `float`, `double` |
| `ushort` | `int`, `uint`, `float`, `double`, `word`, `dword` |
| `int` | `double` |
| `uint` | `dword`, `double` |
| `float` | `double` |
| `word` | `dword` |
| `date` | `dt` |

An integer constant adapts to an integer or bit type if it fits in it, and to `float` if it is exact in it. For example `byte n = 42;` and `short next = offset + 1;` are valid. When it looks for a common numeric type, the compiler tries to adapt an integer constant to the other operand, then tries to extend one operand to the type of the other. Two integer constants, each of which fits in the type of the other, get the wider type, with the same width the signed one (D-098). It does not insert a third common type, so, for example, two dynamic values `int` and `uint` need an explicit conversion. The compatibility of string capacities is handled by a copy with a length limit. [Strings](strings.md).

**Implementation.** The table `Widening` and `CanConvert` decide on a conversion. The binder inserts a `BoundConversion` and xPRO adds an instruction if the stack representation has to change, for example `ILF`, `ULF`, `ILDF`, `ULDF` or `FDF`. [Conversion rules](../../src/Takt.Compiler/Binding/TypeRules.cs#L17), [choice of the common type](../../src/Takt.Compiler/Binding/TypeRules.cs#L200), [emission of a conversion](../../src/Takt.Backend.XPro/XProEmitter.cs#L1427), [test of the typed tree](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs#L513), [test of the program `Conversions`](../../tests/Integration/test_conversions.py).

<a id="v14"></a>

### V14 – Explicit scalar conversions `T(expression)`

**Difficulty:** 2–3 · **Usefulness:** 5

`byte(level)` or `int(voltage)` accept one positional argument. Conversions work between numeric types, between integer and bit types, between an integer type and an enumeration, and so do the supported conversions of nominal and time types. `bool` is not converted to a number or from a number by a scalar cast. `int(2.9)` gives `2`. A constant `byte(300)` is a range error. At run time a narrowing of an integer value uses the lower bits, so `byte(level)` for `level == 300` gives `44`. The conversion of a real value to an integer type truncates toward zero. The behaviour of a dynamic value outside the range of a real conversion is left to the instruction of the target. Conversions related to IEC time and strings have rules of their own. [Date and time](date-and-time.md), [strings](strings.md), [L39](basics.md#l39).

**Implementation.** The binder distinguishes the name of a type from a called symbol, verifies the allowed pair of types and folds the conversion of a constant. The emission uses, for example, `EXTB`, `EXTW` and masks for narrow types, `IFL`/`UFL` for `REAL` and `IDFL`/`UDFL` for `LREAL`. [Binding of an explicit conversion](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L2034), [allowed pairs](../../src/Takt.Compiler/Binding/TypeRules.cs#L76), [xPRO instructions](../../src/Takt.Backend.XPro/XProEmitter.cs#L1463), [test of constant conversions](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs#L55), [test of the program `Conversions`](../../tests/Integration/test_conversions.py).

<a id="v15"></a>

### V15 – Static properties of scalar types

**Difficulty:** 1 · **Usefulness:** 4 · **Priority:** P2

**Reason:** Limits of the right type without magic constants.

```csharp
byte limit = byte.MaxValue;
int minimum = int.MinValue;
static assert(word.BitCount == 16);
```

The properties `MinValue` and `MaxValue` are constants of the corresponding numeric or bit type. For a real type they return the most negative and the largest finite value. `BitCount` is a constant of type `int` with the logical width of an integer or bit type, that is 8, 16 or 32. A transparent alias makes the same members available. `MinValue` and `MaxValue` of a nominal `typedef` ([L39](basics.md#l39)) have the nominal type directly. The properties are available on integer, bit and, as described above, real types.

The binder makes a typed constant directly. The properties can be used, for example, in `static assert`. [Tests of built-in properties](../../tests/Takt.Tests/CodeGen/BuiltinPropertyTests.cs).

<a id="v16"></a>

### V16 – Properties of real types and special values

**Difficulty:** 1–2 · **Usefulness:** 4 · **Priority:** P2

**Reason:** Diagnostics of invalid measurements and numeric computations.

```csharp
if (!temperature.IsFinite)
    ReportSensorError();

on rising(temperature.IsNaN)
    ReportInvalidSample();
```

The read properties `IsNaN`, `IsFinite` and `IsInfinity` return a `bool` for values of `float`, `double` and nominal types with this basis. The operand is evaluated once. The static `NaN`, `PositiveInfinity` and `NegativeInfinity` have the type on which they were looked up. Both zeros, subnormal numbers and the other finite values satisfy `IsFinite`. Both infinities satisfy `IsInfinity`.

The binder evaluates constant predicates. For a dynamic value xPRO classifies the exponent and mantissa by integer operations over the stored IEEE 754 pattern. An initializer with a special value in the generated IEC ST adapter causes TK9001. Tests check constant expressions, a single evaluation of the operand and the generated xPRO. On F2 a run verified the properties and stored special values; verification on K remains. The [project setting](../design-decisions.md#d-062-comparison-of-real-numbers-with-nan) determines the behaviour of comparison operators with NaN. [Tests of built-in properties](../../tests/Takt.Tests/CodeGen/BuiltinPropertyTests.cs).

<a id="b01"></a>

### B01 – `nameof` – name of a symbol

**Difficulty:** 1 · **Usefulness:** 4

`nameof(Sensor.Limit)` requires an existing name or a dotted path to a symbol and returns the text of the last written member, that is `"Limit"`. A change of letter case of ordinary Takt names affects the lookup itself. The argument cannot be a call or an index. The result is a constant string with at most 255 characters. A visible user symbol of the same name takes precedence in a call.

**Implementation.** The binder evaluates the path in the context of the compilation and makes a `BoundLiteral`. Neither a read of the value of the argument nor a special instruction for `nameof` gets into the program. [Binding of a symbol query](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1806), [test of common constant queries](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs#L569).

<a id="b02"></a>

### B02 – `sizeof` – size in bytes

**Implemented scope.** Value types including `bool`, strings, Takt structures and fixed arrays of these values.

**Difficulty:** 1–3 · **Usefulness:** 4

`sizeof(dt)` returns `8`. `sizeof(matrix)` over `short[2, 3] matrix` returns `12`. The argument is one name of a type or a path to an array or a value variable, and the result is a constant `int`. `sizeof` includes the final zero of a string and, for a tracked string, also the flag byte [X30](strings.md#x30).

The sizes come from the model of the memory layout of the target, which the compiler uses equally for F2 and K:

| Argument | Size |
|---|---|
| scalar, enumeration, nominal type | size of the representation |
| `bool` | 1 |
| `bool[n]` (all dimensions together) | `ceil(n / 8)`; the elements are by bits |
| Takt structure | members one after another without alignment; consecutive `bool` members share a byte by eight bits, another member starts at a new byte; an empty structure has 1 byte |
| array of structures or of values other than `bool` | number of elements × size of an element |

**Out of scope** (TK2035), because the layout is not reliably known or it is not a value: components (`type`, `program`) and their arrays, references including `ref` parameters, interfaces, IEC structures, a structure with a `bool[n]` member that would start at an odd byte (the placement is not verified in this case), an array of undetermined length and a result exceeding `int`. `offsetof` is deferred.

The layout model was compared with the layouts of structures in the maps generated by Mosaic. The results of `sizeof` at run time are verified by the sample [Block1](../../tests/verify/Block1.takt), which was not yet run in a simulator.

**Implementation.** The binder derives the type of the path and multiplies the byte size of an element by the number of elements. The IR registers only a constant, no access to the value of the argument is emitted. [Binding and computation of the size](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1806), [the helper function `ByteSize`](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1952), [tests of sizes and limits](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs#L145), [layout tests](../../tests/Takt.Tests/Semantics/SizeofLayoutTests.cs).

<a id="b03"></a>

### B03 – `countof` – number of elements of a fixed array

**Difficulty:** 1 · **Usefulness:** 4

`int elements = countof(matrix);` over `int[2, 3] matrix` gives `6`. The argument is one name of an array value or a path to such a member. The condition is a length known in the type at compile time, which is computed from all dimensions. Through a port of derived length the actual number is respected when an iteration runs, but it is not available in `countof`.

**Implementation.** The binder returns `ArrayTypeSymbol.Length` as a constant of type `int` without reading the argument. [Binding of `countof`](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1806), [test of common constant queries](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs#L569), [diagnostic test](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs).
