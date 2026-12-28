# Basic language constructs

[← Overview of language constructs and proposals](README.md)

## Current implementation

| ID | Construct | State | Implemented | Remaining |
|---|---|---|---|---|
| [L01](#l01) | Source text, comments and identifiers | Implemented |  | — |
| [L02](#l02) | Compilation units and common visibility | Implemented |  | — |
| [L03](#l03) | `namespace` – namespaces | Implemented |  | — |
| [L04](#l04) | `using` and name lookup | Implemented |  | — |
| [L05](#l05) | `program` – root instance and native processes | Implemented |  | — |
| [L06](#l06) | `type` – components and static instances | Implemented |  | — |
| [L07](#l07) | Data members and access through `.` | Implemented |  | — |
| [L08](#l08) | `interface` – contract and indirect call | Implemented |  | — |
| [L09](#l09) | `struct` – composite values and copying | Implemented |  | — |
| [L10](#l10) | `enum` – enumeration values | Implemented |  | — |
| [L11](#l11) | `global` – global storage | Implemented |  | — |
| [L12](#l12) | `global retain` – retentive storage | Implemented |  | — |
| [L13](#l13) | Local variables and temporary storage | Implemented |  | — |
| [L14](#l14) | `var` – inferred type of a local variable | Implemented |  | — |
| [L15](#l15) | Functions, methods and the return type | Implemented |  | — |
| [L16](#l16) | By-value, `ref`, `out` and named arguments | Implemented |  | — |
| [L17](#l17) | Order of evaluation and capture of the receiver | Implemented |  | — |
| [L18](#l18) | Default values of parameters | Implemented |  | — |
| [L19](#l19) | `_` – ignoring an output value (discard) | Implemented |  | — |
| [L20](#l20) | Declaration of a variable in an `out` argument | Implemented |  | Run-time verification. Other contexts are out of scope of the item. |
| [L21](#l21) | Ban on recursion and limit of the call depth | Implemented |  | — |
| [L22](#l22) | `T[n]` – fixed arrays of values and structures | Implemented |  | — |
| [L23](#l23) | `T[lo..hi]` – arrays with explicit bounds | Implemented |  | — |
| [L24](#l24) | `T[n, m]` – multidimensional arrays | Implemented |  | — |
| [L25](#l25) | Arrays of component instances | Implemented |  | — |
| [L26](#l26) | Indexing and bounds checks | Implemented |  | — |
| [L27](#l27) | `in`, `out`, `ref` – component ports | Implemented |  | — |
| [L28](#l28) | Static binding of ports and taking a reference with `&` | Implemented |  | — |
| [L29](#l29) | Local references `ref` | Implemented |  | — |
| [L30](#l30) | Fixed arrays of references | Implemented |  | — |
| [L31](#l31) | Arrays of references with a derived length | Implemented |  | — |
| [L32](#l32) | Static data, object and list initializers | Implemented |  | — |
| [L33](#l33) | Instance initializer and order of initialization | Implemented |  | — |
| [L34](#l34) | `readonly` – immutable parameters of an instance | Implemented |  | — |
| [L35](#l35) | Properties – `get`, `set`, `=>` | Implemented |  | Automatic properties with storage and declarations of properties in an interface. |
| [L36](#l36) | Attribute sections and checks of their targets | Implemented |  | — |
| [L37](#l37) | `const` – constants and constant expressions | Implemented |  | — |
| [L38](#l38) | `alias` – symbolic naming | Implemented |  | Run-time verification. |
| [L39](#l39) | `typedef` – nominal scalar types | Implemented |  | — |
| [L40](#l40) | `nameof`, `sizeof`, `countof`, `offsetof` | Implemented |  | Deferred, out of scope: `offsetof`. |
| [L41](#l41) | `static assert` – compile-time check | Implemented |  | — |
| [L42](#l42) | `static if` – type-oriented conditional compilation | Implemented |  | Selection between declarations as a further extension. |
| [L43](#l43) | Compile-time test of a type / interface | Implemented |  | — |
| [L44](#l44) | Ternary conditional operator `?:` | Implemented |  | — |
| [L45](#l45) | Chained comparisons | Implemented |  | — |
| [L46](#l46) | `in` – membership in a range | Implemented |  | — |
| [L47](#l47) | `in` – membership in a set of values | Implemented |  | — |
| [L48](#l48) | Direct access to single bits | Implemented |  | — |
| [L49](#l49) | Access to ranges of bits | Implemented |  | — |
| [L50](#l50) | `[Flags]` – named bit flags | Implemented |  | — |
| [L51](#l51) | `static foreach` – compile-time iteration | Deferred |  | — |
| [L52](#l52) | `switch` as an expression | Implemented |  | — |
| [L53](#l53) | Multiple assignment | Implemented |  | Run-time verification. |
| [L54](#l54) | `defer` – deferred cleanup when a block is left | Deferred |  | — |
| [L55](#l55) | Saturating arithmetic and `clamp` | Implemented |  | Run-time verification. |
| [L56](#l56) | Built-in properties of arrays | Implemented |  | The index of a dimension must be constant. |
| [L57](#l57) | Optional trailing comma | Implemented |  | — |

## Catalog L

The items are ordered by area and importance. The examples at proposals show the intended form. For partially covered items the present scope is described separately.

[A01 – iteration over an array (`foreach`)](group-operations-and-aggregation.md#a01) is in the chapter about group operations.

<a id="l01"></a>

### L01 – Source text, comments and identifiers

**Difficulty:** 1 · **Usefulness:** 5 · **Priority:** P1

The source is a sequence of tokens. An identifier matches `[a-zA-Z_][a-zA-Z_0-9]*`, for example `State_1`; `State` and `state` are different names. Reserved keywords are in lower case. Contextual words such as `const`, `readonly` and `var` have a special meaning only at the respective places. The lexer skips spaces, tabs, line ends, a comment `// line` and a block `/* text */` (blocks do not nest). Unclosed comments and literals have errors of their own. xPRO distinguishes names that differ only in case by assigning different output names.

**Source code** · [grammar](../../Takt.g4), [xPRO names](../../src/Takt.Backend.XPro/XProNames.cs). **Tests** · [lexer tests](../../tests/Takt.Tests/Syntax/LexerTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs).

<a id="l02"></a>

### L02 – Compilation units and common visibility

**Difficulty:** 2 · **Usefulness:** 5 · **Priority:** P1

Declarations from the sources of the project are processed together. For example `type Counter { }` in one file can be used in `program Main { Counter c; void Takt() { } }` in another. The order of files does not decide about the visibility of declarations. The order of some bindings in an instance has its own rule [L28](#l28). A syntax unit contains declarations, `using` and namespaces; the top level has no executable statements. The compiler first registers the declarations of all units and then binds types and bodies.

**Source code** · [grammar](../../Takt.g4), [compilation](../../src/Takt.Compiler/Compilation.cs), [declarations and signatures](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs). **Tests** · [parser tests](../../tests/Takt.Tests/Syntax/ParserTests.cs), [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs).

<a id="l03"></a>

### L03 – `namespace` – namespaces

**Difficulty:** 1 · **Usefulness:** 5 · **Priority:** P1

`namespace Home.Ground { global bool occupied; }` groups declarations. The same namespace can continue in another file and can be addressed with a qualified name, for example `Home.Ground.occupied`. Dots separate the partial names. Inside the block the grammar supports declarations and `using`; another `namespace` block is written separately. The declaration pass merges the parts, registers the symbols before binding and reports duplicates and a clash of a namespace with a declaration. The backend uses the full identity of a symbol to generate names.

**Source code** · [grammar](../../Takt.g4), [declarations and signatures](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [lookup and types](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Lookup.cs), [xPRO names](../../src/Takt.Backend.XPro/XProNames.cs). **Tests** · [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs).

<a id="l04"></a>

### L04 – `using` and name lookup

**Difficulty:** 2 · **Usefulness:** 5 · **Priority:** P1

`using Home.Ground;` makes the simple names of the given namespace available in the file or the respective namespace. `using StdLib;` can do the same with an IEC library that is already imported. In an expression a local/parameter takes precedence, then a member of the instance, then the nearest namespace, then the `using` imports and finally the IEC catalog. Different candidates at the same level are an error. For a qualified name only the first part is looked up in this way and the nearest one found decides (D-114). The directive affects the binding of symbols before the IR arises. The configuration of sources and libraries is the matter of the project.

**Source code** · [grammar](../../Takt.g4), [lookup and types](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Lookup.cs), [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs). **Tests** · [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs).

<a id="l05"></a>

### L05 – `program` – root instance and native processes

**Difficulty:** 2 · **Usefulness:** 5 · **Priority:** P1

A project can declare one root `program` with an optional name, for example `program { bool running; void Takt() { running = true; } }`. Its members form the common static state of all processes. A project without a root can export components to IEC by `[IecExport]`. The root can have [`ref` members of an interface with their own initial binding](group-operations-and-aggregation.md#a15).

Methods with the attribute `[Cycle]` belong to P0. Without them the default entry is the method `void Takt()` without parameters and without a process attribute. A program can exist without both entries too. Further attributes assign methods to phase, time and restart processes or to the end of the cycle. Methods with `[Task]` get free native processes and `Tasks` controls their activation. P58 initializes static values and bindings as needed. [Overview of attributes, rules of tasks and results of verification](L05-program-processes.md).

**Source code** · [grammar](../../Takt.g4), [declaration of the program](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [assignment of processes](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Processes.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [native processes](../../tests/Takt.Tests/CodeGen/ProcessTests.cs), [libraries](../../tests/Takt.Tests/CodeGen/LibraryTests.cs).

<a id="l06"></a>

### L06 – `type` – components and static instances

**Difficulty:** 3 · **Usefulness:** 5 · **Priority:** P1

`type Counter { int n; void Step() { n = n + 1; } }` can be used as a member `Counter counter;` of the program or of another component. Every declared instance has its own identity and state. A component cannot be created at run time, copied, declared as an ordinary local or global, nor nested in itself directly or indirectly. The list after `:` names the implemented interfaces. The compiler checks the graph of nesting and creates a data structure and common method bodies parametrized by the address of the instance.

**Source code** · [grammar](../../Takt.g4), [declarations and signatures](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [lowering to IR](../../src/Takt.Compiler/IR/IrLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs).

<a id="l07"></a>

### L07 – Data members and access through `.`

**Difficulty:** 2 · **Usefulness:** 5 · **Priority:** P1

In `type` and `program` a member has the form `T name [= initializer];`, for example `int count = 2;`. Inside a method it is resolved as a member of the current `this` (the implicit receiver), from outside for example `counter.count`. The dot also qualifies namespaces, enumerations and IEC names and gives access to methods and properties. The binder distinguishes a data place, a signature and a compile-time symbol. The binder looks up built-in members of data types (strings, arrays, date and time, numbers and `[Flags]` enumerations) in a single [catalog](../../src/Takt.Compiler/Builtins/BuiltinMembers.cs). An entry gives the receiver type, the parameters, the result, the condition of availability, a description and a possible limit of the target. Names are case-sensitive. Built-in types have no user members, so there is no collision; in a group call over an array the method of the element takes precedence over a built-in method of the array. The same catalog is used by [completion in VS Code](../../../docs/developers/vscode.md#takt-in-the-editor) (`takt editor-members`, `takt builtin-members`). String methods are described by the [chapter about strings](strings.md#metody-retezcu). xPRO addresses the data relative to the instance. For a member through a particular reference it generates an offset from a sample static instance in `P 58`; without a sample instance and with two dynamic indexes on the path it rejects this case.

**Source code** · [grammar](../../Takt.g4), [declarations and signatures](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [lowering to IR](../../src/Takt.Compiler/IR/IrLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [xPRO regression tests](../../tests/Takt.Tests/CodeGen/CompilerReviewTests.cs).

<a id="l08"></a>

### L08 – `interface` – contract and indirect call

**Difficulty:** 3 · **Usefulness:** 5 · **Priority:** P1

`interface ICounter { void Step(); }` and `type Counter : ICounter { void Step() { } }`. An interface contains method signatures; the type must supply the same return value and number, types and modes of parameters. A value of an interface is used through a reference, for example the port `ref ICounter target;` and the call `target.Step();`. The IR and xPRO carry the address of the object and the numbers of labels and use the indirect `CAI`. The xPRO profile rejects a method that would implement methods of several interfaces at the same time.

**Source code** · [grammar](../../Takt.g4), [declarations and signatures](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [lowering to IR](../../src/Takt.Compiler/IR/IrLowering.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [xPRO regression tests](../../tests/Takt.Tests/CodeGen/CompilerReviewTests.cs).

<a id="l09"></a>

### L09 – `struct` – composite values and copying

**Difficulty:** 3 · **Usefulness:** 5 · **Priority:** P1

`struct Point { int x = 1; int y; }` composes value fields including other structures and fixed arrays of values. `Point p; Point q = p;` inside a method copies the value. The semantics watches the finite size; besides data, a structure can contain `static assert`. Ports, methods, attributes, `readonly` and instances of components are not part of a data structure. Structures can be passed by value or by reference, returning a structure and local arrays of structures are rejected. The backend maps the members to structured storage and lowers copies to work with a data block or with its members.

**Source code** · [grammar](../../Takt.g4), [declarations and signatures](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [binding of statements](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs), [lowering to IR](../../src/Takt.Compiler/IR/IrLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [tests of IEC structures](../../tests/Takt.Tests/Interop/IecStructTests.cs).

<a id="l10"></a>

### L10 – `enum` – enumeration values

**Difficulty:** 2 · **Usefulness:** 5 · **Priority:** P1

`enum Mode : byte { Off, Auto = 3, Manual, }` has the members 0, 3, 4. The underlying type is one of the integer types `sbyte`, `byte`, `short`, `ushort`, `int`, `uint` (default `int`). The initializer is a constant integer expression or a value of the same enumeration. The binder verifies the range and detects cycles also with forward references. `Mode.Auto` has the nominal type of the enumeration, ordinary assignment and comparison require the same enumeration. A conversion to/from an integer is explicit (`Mode(3)`) and does not require an existing member. xPRO and IEC use the underlying type. Bit enumerations are described by [L50](#l50).

**Source code** · [grammar](../../Takt.g4), [declarations and signatures](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [lowering to IR](../../src/Takt.Compiler/IR/IrLowering.cs). **Tests** · [enumeration tests](../../tests/Takt.Tests/CodeGen/EnumFlagsTests.cs), [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs).

<a id="l11"></a>

### L11 – `global` – global storage

**Difficulty:** 2 · **Usefulness:** 5 · **Priority:** P1

`global int total = 10;` introduces shared storage in a file or namespace. A global can be a value, a structure or a fixed array of them. Instances of components and IEC FBs belong among members. The static initializer follows the rules of [L32](#l32). xPRO declares ordinary globals by `#reg` and generates the necessary initialization. Published globals use the matching ST mirror.

**Source code** · [grammar](../../Takt.g4), [declarations and signatures](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [initializers and bindings](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs), [lowering to IR](../../src/Takt.Compiler/IR/IrLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [library tests](../../tests/Takt.Tests/CodeGen/LibraryTests.cs).

<a id="l12"></a>

### L12 – `global retain` – retentive storage

**Difficulty:** 2 · **Usefulness:** 5 · **Priority:** P1

`global retain int counter;` compiles to xPRO `#rem` without an initialization write. In `build`, TK9001 at the declaration is given to every scalar, structure or array with `retain` that has an explicit initializer, takes over default values of structure members (also through nested structures and arrays), or is published through the PUBLIC mirror. The rule applies to applications and libraries.

**Out of scope (deferred)** · initial values of retentive variables. The ban (TK9001) applies until it is settled when the initial value is set, so that it does not overwrite the stored one (D-013). It does not mean that initialization is not possible.

**Verification in the F2 simulator (2026-11-30)** · the program [Retain.takt](../../tests/verify/Retain.takt) and the test [test_retain.py](../../tests/Integration/test_retain.py): scalar types `int`, `bool`, `float` and `time`, `string[16]`, arrays of `int` and `bool`, a structure and an array of structures; every retentive variable has a non-retentive twin as a check that the restart took place. All the runs listed passed with 57/57 checks:

| Procedure (from HALT) | `retain` | Other globals |
|---|---|---|
| warm restart, also a second time without a new write | kept | cleared |
| cold restart | cleared | cleared |
| upload of the same program with a warm restart | kept | – |
| upload of the same program with a cold restart | cleared | – |
| upload with a new `retain` variable after the existing ones or before them, warm restart | old values kept under the right names also after the addresses moved, the new one is 0 | cleared |
| end of the simulator process in HALT, a new start over the same data, warm restart | kept | cleared |

**Changes of retentive declarations ([measurement](../../../docs/developers/platform.md#retentive-variables))** · after an upload with a warm restart, the values are converted to the new type, cut or cleared, depending on the kind of the change. After another such upload in the F2 simulator, the values of variables whose declaration did not change were lost as well. The cause has not been found. **After a change of retentive declarations, therefore, do not rely on retentive values being kept**; keeping was verified only for an unchanged program and for an added variable by the table above.

After the simulator process was ended **in RUN** (without a preceding HALT since the write), all retentive values were zero after a warm restart. The behaviour of a real power failure cannot be derived from that. Not verified: a power failure of a physical PLC, retention on K and the behaviour of pure ST with the same changes of declarations.

**Source code** · [grammar](../../Takt.g4), [declarations and signatures](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [lowering to IR](../../src/Takt.Compiler/IR/IrLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs).

<a id="l13"></a>

### L13 – Local variables and temporary storage

**Difficulty:** 2 · **Usefulness:** 5 · **Priority:** P1

`int sample = Read();` inside a block declares a local with a type and an optional run-time initializer. The name is valid from the declaration on and must not collide with a local, a parameter or a local constant in the active enclosing scope. The local is initialized every time the declaration runs, including in a loop. Without an expression it gets the default value, for example an empty string or a structure with the default values of its members. Local instances of components, local arrays of structures and local arrays of references are rejected. The generator reserves space in the temporary Y frame of the call. In addition xPRO rejects the initialization of a local array in a method of an `[IecExport]` type.

**Source code** · [grammar](../../Takt.g4), [binding of statements](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [tests of locals](../../tests/Takt.Tests/CodeGen/LocalInferenceTests.cs).

<a id="l14"></a>

### L14 – `var` – inferred type of a local variable

**Difficulty:** 1 · **Usefulness:** 4 · **Priority:** P2

`var temperature = sensor.GetTemperature();`, `var power = sum(meters.Power);` or `var timeout = 30min;` derives a fixed type of the local. The inference also works in the declaration of the `for` initializer. The initializer must be an expression of a scalar, enumeration, string or structure type allowed in local storage. Literals have the usual types and capacities. A list or object initializer, arrays and local references require an explicit declaration of the type.

The binder processes the initializer before it introduces the name, and converts later assignments to the derived type. A visible type or alias named `var` takes precedence. An ordinary local with a particular type enters the IR. [Binding and inference](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs) · [Lowering to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs) · [Tests of locals](../../tests/Takt.Tests/CodeGen/LocalInferenceTests.cs)

<a id="l15"></a>

### L15 – Functions, methods and the return type

**Difficulty:** 3 · **Usefulness:** 5 · **Priority:** P1

`int Twice(int x) { return x + x; }` is a free function and `void Takt() { count = Twice(count); }` is a method, a member of a type or program. Methods have an implicit context of the instance, functions do not. The return type can be `void`, a scalar, an enumeration, a nominal scalar or a string (except in interface signatures). Overloading of the same name and returning a structure or an array are rejected. The lowering uses separate subroutines and, for methods, the address of the receiver.

**Source code** · [grammar](../../Takt.g4), [declarations and signatures](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [xPRO regression tests](../../tests/Takt.Tests/CodeGen/CompilerReviewTests.cs).

<a id="l16"></a>

### L16 – By-value, `ref`, `out` and named arguments

**Difficulty:** 3 · **Usefulness:** 5 · **Priority:** P1

`void Read(int start, ref int sum, out bool ok) { sum = sum + start; ok = true; }` is called for example as `Read(2, ref total, out ready);`. A value argument is converted, `ref` and `out` require the same mode and a writable place of the exact type. The parser accepts an `in` parameter, the semantics rejects it. Named value arguments follow the positional ones, for example `Scale(2, limit: 10);`; names are case-sensitive. The arguments are evaluated in the order of writing, the ABI passes them in the order of the parameters. xPRO uses typed frames and addresses for `ref`/`out`. The binder does not prove that an `out` parameter is really written.

**Source code** · [grammar](../../Takt.g4), [declarations and signatures](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [argument tests](../../tests/Takt.Tests/CodeGen/OptionalArgumentTests.cs), [xPRO regression tests](../../tests/Takt.Tests/CodeGen/CompilerReviewTests.cs).

<a id="l17"></a>

### L17 – Order of evaluation and capture of the receiver

**Difficulty:** 3 · **Usefulness:** 5 · **Priority:** P1

In `values[Pick()] = Read();` the choice of the target and the index check run before the right side. In `sensors[Pick()].Read(ch: Index(), scale: Scale())` the receiver is determined first and then the arguments are evaluated in the order of writing. The same rule applies to ordinary left and right operands, except constructs that define conditional evaluation, for example `&&` or `?:`. The lowering captures an address or a value in a temporary place if a later read after a call would change the result. For named arguments it keeps the order of calls and of reads relative to them; it [reorders automatically](../../../docs-web/src/content/docs/reference/metody-a-volani.md) arguments without side effects and passes them directly to the parameters of the ABI.

**Source code** · [binding of arguments](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [split of xPRO expressions](../../src/Takt.Backend.XPro/XProEmitter.Split.cs). **Tests** · [order of operands, arguments and the address of an assignment](../../tests/Takt.Tests/CodeGen/CompilerReviewTests.cs).

<a id="l18"></a>

### L18 – Default values of parameters

**Difficulty:** 1–2 · **Usefulness:** 5 · **Priority:** P1

**Reason:** To shorten common calls and use the existing named arguments.

```csharp
void SwitchOn(int brightness = 100, time timeout = 30min)
{
    // ...
}

light.SwitchOn();
light.SwitchOn(50);
light.SwitchOn(timeout: 5min);
```

**Supported behaviour.** Free functions, methods of components and of the program and interface methods accept constant expressions as default values of value parameters of a scalar, enum or string type. The expression is evaluated at the place of the declaration and converted to the type of the parameter. Mandatory parameters precede optional ones. A named argument can skip an earlier optional parameter. All explicit arguments are evaluated in the order of writing.

The default value is determined by the static signature used in the call. An interface and its implementation can declare different default values. Takt fills the value in at the call site and passes the complete list of arguments by the existing ABI. Calls of imported IEC functions and blocks follow the rules of the IEC integration. The form with default values is meant for functions and methods.

**Verification:** Tests of omission, named arguments, constant expressions, invalid default values and calls through an interface.

**Source code** · [declarations and signatures](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs). **Tests** · [argument tests](../../tests/Takt.Tests/CodeGen/OptionalArgumentTests.cs).

<a id="l19"></a>

### L19 – `_` – ignoring an output value (discard)

**Difficulty:** 1 · **Usefulness:** 4 · **Priority:** P2

**Reason:** Not to declare helper variables for results that the caller does not need.

```csharp
sensor.Read(out temperature, out _, out _);
```

**Supported behaviour.** `out _` ignores an output of a Takt function or method, including a call through an interface. If a declaration of `_` is visible at the given place, the ordinary rules for passing that variable apply. The argument `ref _` always requires an existing writable variable.

The compiler assigns separate storage of the type of the parameter to every ignored output and initializes it in every call like a local variable without an initializer. Side effects of the call are kept.

**Verification:** Tests of several discards of different types, indirect calls and the rejection of `ref _`.

**Source code** · [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs). **Tests** · [argument tests](../../tests/Takt.Tests/CodeGen/OptionalArgumentTests.cs).

<a id="l20"></a>

### L20 – Declaration of a variable in an `out` argument

**Difficulty:** 1–2 · **Usefulness:** 4 · **Priority:** P2

**Reason:** A natural form for Try… methods, reading of sensors and the planned extraction of JSON.

```csharp
if (TryReadTemperature(out float temperature))
    Process(temperature);
```

**Supported behaviour.** `Read(out float temperature);` and `Read(out var temperature);` declare a local variable of the type of the `out` parameter. An explicit type must match exactly, including the capacity of a string. The declaration is allowed in a separate call of a Takt function or method, including an interface method, and in the condition of an ordinary `if`: in a call that forms the whole condition or is an operand of its `&&` chain.

```csharp
if (ready && TryRead(out var raw) && TryScale(raw, out float value))
    Use(value);
```

A local with the usual default value arises before the call. The name can be used after the call, in further operands of the same `&&` chain, in both branches of the respective `if` and to the end of the enclosing block. The arguments of the same call and the preceding operands do not see the new name. If the short-circuit evaluation skips the call, the default value stays in the `else` branch and after the statement. Collisions of names are an error as with ordinary locals. The usual rule for `out` parameters applies, by which the compiler does not check the write inside the called method.

**Out of scope of the item** are declarations in other expression contexts: under `||`, `!` or a comparison, in an operand of `?:`, in an initializer, in loop headers, in `switch` and in a call left out by the attribute `[Conditional]`. They report TK4020.

**Verification:** Tests of conditions, of the `&&` chain, of the scope, of name collisions and of the parameter type.

**Source code** · [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [binding of statements](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs). **Tests** · [tests of locals](../../tests/Takt.Tests/CodeGen/LocalInferenceTests.cs), [tests of conditions with `out`](../../tests/Takt.Tests/Semantics/OutConditionTests.cs), [run-time sample](../../tests/verify/Block1.takt).

<a id="l21"></a>

### L21 – Ban on recursion and limit of the call depth

**Difficulty:** 3 · **Usefulness:** 5 · **Priority:** P1

`void Loop() { Loop(); }` is the error TK4009. A method may call itself only in other instances that form no cycle, for example in a tree (D-120). The check covers direct and indirect calls, possible implementations of interfaces and synchronous events. From the entries of the program the longest path is checked against the limit F2 17 and K 16; for a library the transition from ST is counted, with an unknown IEC depth a warning can arise when the reserve is small. The backend checks the generated initialization chain separately (F2 24, K 16). Thanks to the limit, the work with frames can be laid out statically.

**Source code** · [initializers and bindings](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs), [call graph](../../src/Takt.Compiler/Analysis/CallGraph.cs), [lowering to IR](../../src/Takt.Compiler/IR/IrLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [xPRO regression tests](../../tests/Takt.Tests/CodeGen/CompilerReviewTests.cs), [library tests](../../tests/Takt.Tests/CodeGen/LibraryTests.cs).

<a id="l22"></a>

### L22 – `T[n]` – fixed arrays of values and structures

**Difficulty:** 2 · **Usefulness:** 5 · **Priority:** P1

`int[3] values = [1, 2, 3];` declares three items with the indexes 0 to 2. The element type and the length belong to the shape of the array; values are written with `[ … ]`. An array as a whole can be neither assigned nor passed as a parameter. An array of values can be declared locally, an array of structures as a member or global. The backend uses a contiguous layout and lowers local constant lists to a table copied every time the declaration runs.

**Source code** · [grammar](../../Takt.g4), [lookup and types](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Lookup.cs), [initializers and bindings](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs), [binding of statements](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs), [lowering to IR](../../src/Takt.Compiler/IR/IrLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs).

<a id="l23"></a>

### L23 – `T[lo..hi]` – arrays with explicit bounds

**Difficulty:** 2 · **Usefulness:** 5 · **Priority:** P1

`short[-2..2] readings;` has five items from −2 to 2 inclusive. The bounds are integer literals with an optional minus. They are allowed for arrays of values and structures, except the shapes rejected by the `[IecExport]` adapter; ports and arrays of instances require the simple form. When addressing, the lowering subtracts the lower bound and sets the check by the length of the dimension.

**Source code** · [grammar](../../Takt.g4), [lookup and types](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Lookup.cs), [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs).

<a id="l24"></a>

### L24 – `T[n, m]` – multidimensional arrays

**Difficulty:** 3 · **Usefulness:** 5 · **Priority:** P1

`global int[2, 1..3] table = [[1, 2, 3], [4, 5, 6]];` is read for example as `table[1, 3]`. The number of indexes must match the number of dimensions and the dimensions of the initializer must have exact lengths. The layout is by rows in one block. The binder and the lowerer convert the coordinates to a linear offset and check every dimension. The supported elements and the limits of ports and the export are the same as with explicit bounds.

**Source code** · [grammar](../../Takt.g4), [lookup and types](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Lookup.cs), [initializers and bindings](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs), [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs).

<a id="l25"></a>

### L25 – Arrays of component instances

**Difficulty:** 3 · **Usefulness:** 5 · **Priority:** P1

`Counter[3] counters;` creates three separate instances. `counters[i].Step();` calls a method of the selected element. A positive fixed length and a single dimension from zero apply. The array can be initialized by a list of object initializers that binds the ports of every element. xPRO uses a static layout of the elements. The profile rejects an array of instances with ports that are arrays of references with a derived length. Arrays of imported IEC FBs use their own rules of the integration.

**Source code** · [grammar](../../Takt.g4), [lookup and types](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Lookup.cs), [initializers and bindings](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs), [lowering to IR](../../src/Takt.Compiler/IR/IrLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [xPRO regression tests](../../tests/Takt.Tests/CodeGen/CompilerReviewTests.cs).

<a id="l26"></a>

### L26 – Indexing and bounds checks

**Difficulty:** 2 · **Usefulness:** 5 · **Priority:** P1

`values[i]` reads a particular item, `values[i] = 7;` changes it if it is writable. The binder rejects a constant index outside known bounds, for a dynamic index xPRO generates `RCHK`. For a derived length it checks the stored count also with a constant index. For a multidimensional array it checks every dimension; the limit of two dynamic indexes concerns several indexed places in one path, for example `groups[i].values[j]`. Indexing of a bit register has its own rules [L48](#l48).

**Source code** · [grammar](../../Takt.g4), [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [xPRO regression tests](../../tests/Takt.Tests/CodeGen/CompilerReviewTests.cs).

<a id="l27"></a>

### L27 – `in`, `out`, `ref` – component ports

**Difficulty:** 3 · **Usefulness:** 5 · **Priority:** P1

`type Relay { in bool command; out bool relay; ref int counter; }` declares three ports in an instance. `in` is read-only and can be connected to a data place of exactly the same type or to an ordinary value expression; `out` and `ref` allow reading and writing and require a writable target. Values, structures and the respective arrays are possible in all modes, components and interfaces only with `ref`. The dereference is implicit, for example `relay = command;`. A computed `in` expression is evaluated again on every read of the port. A direct binding of exactly the same type can stay a reference place; other expressions use the ordinary implicit conversions.

**Source code** · [grammar](../../Takt.g4), [declarations and signatures](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [initializers and bindings](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs), [lowering to IR](../../src/Takt.Compiler/IR/IrLowering.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs).

<a id="l28"></a>

### L28 – Static binding of ports and taking a reference with `&`

**Difficulty:** 3 · **Usefulness:** 5 · **Priority:** P1

`Relay r = { command = &input, relay = output, counter = &total };` sets the ports during initialization. `&` is optional in these reference bindings; a separate pointer value in an expression is not supported. An `in` port can get an ordinary expression instead of an address, for example `command = inputA && inputB`; the value is derived from the current source on every read. A direct place must have the exact type, including the capacity of a string; an expression can use an ordinary implicit conversion. `out` and `ref` ports still require an addressable variable, a member or an element with a constant index, with the exact type or an implementation of the required interface. A binding through a port of a sibling requires that the sibling is declared earlier. The binder checks the type, the writability and the order; the initialization prepares the binding or the getter before the instance is used.

**Source code** · [grammar](../../Takt.g4), [initializers and bindings](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs), [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [lowering to IR](../../src/Takt.Compiler/IR/IrLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [xPRO regression tests](../../tests/Takt.Tests/CodeGen/CompilerReviewTests.cs).

<a id="l29"></a>

### L29 – Local references `ref`

**Difficulty:** 2 · **Usefulness:** 5 · **Priority:** P1

`ref int selected = &values[i];` inside a method initializes a reference to the element selected in the declaration. `selected = 5;` changes the value of the target. The reference stays bound to the place determined once, which can also be selected by a run-time index. The binder requires an initializer, the same type and, for a value, a writable addressable target; it also supports a local reference to an interface. The binder rejects a particular component type and an array of references in a local declaration. The lowering stores the address in a local and dereferences it on every further use.

**Source code** · [grammar](../../Takt.g4), [binding of statements](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs), [initializers and bindings](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [xPRO regression tests](../../tests/Takt.Tests/CodeGen/CompilerReviewTests.cs).

<a id="l30"></a>

### L30 – Fixed arrays of references

**Difficulty:** 3 · **Usefulness:** 5 · **Priority:** P1

`ref ICounter[2] counters;` in a component can be bound as `{ counters = [&first, &second] }`. The length of the initializer is exactly 2, the rules of type match and writability of ports apply. For every element the backend stores a separate address or a pair of interface data. Reads, calls and iteration access the original targets, which can be shared with other arrays.

**Source code** · [grammar](../../Takt.g4), [declarations and signatures](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [initializers and bindings](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs), [lowering to IR](../../src/Takt.Compiler/IR/IrLowering.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs). **Tests** · [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs).

<a id="l31"></a>

### L31 – Arrays of references with a derived length

**Difficulty:** 3 · **Usefulness:** 5 · **Priority:** P1

`ref ICounter[] counters;` makes it possible to pass a different number of references to every instance, including the list `[]`. The length is determined by the initializer of the port, not by a variable at run time. The IR uses the pair count and pointer to the hidden storage of the initializer. Indexing uses the stored count; [iterations and aggregations](group-operations-and-aggregation.md) are supported. xPRO does not support such a port in a type used as an array of instances.

**Source code** · [grammar](../../Takt.g4), [declarations and signatures](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [initializers and bindings](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs), [lowering to IR](../../src/Takt.Compiler/IR/IrLowering.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [xPRO regression tests](../../tests/Takt.Tests/CodeGen/CompilerReviewTests.cs).

<a id="l32"></a>

### L32 – Static data, object and list initializers

**Difficulty:** 3 · **Usefulness:** 5 · **Priority:** P1

`struct Config { int limit = 2; }` and `global Config[2] config = [{ limit = 5 }, {}];` combine default members and overriding. `{ member = value }` allows a partial list of members, a list `[ … ]` has an exact length. Both forms allow a trailing comma and can nest in data structures. Static values must be constant and type-compatible; the binder rejects unknown or repeated members. The IR writes the initialization out by the layout of the data, or uses a table. A local scalar expression can be a run-time one; the binder does not support a local `{…}` for a structure.

**Source code** · [grammar](../../Takt.g4), [initializers and bindings](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs), [binding of statements](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs), [lowering to IR](../../src/Takt.Compiler/IR/IrLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [xPRO regression tests](../../tests/Takt.Tests/CodeGen/CompilerReviewTests.cs).

<a id="l33"></a>

### L33 – Instance initializer and order of initialization

**Difficulty:** 3 · **Usefulness:** 5 · **Priority:** P1

`Counter c = { reset = &button, n = 10 };` combines the binding of a declared port with overriding a default data member. All ports must be bound. An initializer from outside does not replace the configuration of a nested instance. The lowering first binds the ports, then initializes the children and then applies the explicit initial values of the instance member. Publishing attributes can change the physical storage of the data, but values are still overridden after the initialization of the child.

**Source code** · [grammar](../../Takt.g4), [initializers and bindings](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs), [lowering to IR](../../src/Takt.Compiler/IR/IrLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [xPRO regression tests](../../tests/Takt.Tests/CodeGen/CompilerReviewTests.cs).

<a id="l34"></a>

### L34 – Immutable parameters of an instance (`readonly`)

**Supported behaviour.** A data member of a type or program, for example `readonly time autoOff = 30min;`, can be set during initialization, including overriding the default value in an instance initializer. At run time it is read-only. The protection also applies to elements of an array, members of a structure and passing a writable reference. For `ref` ports the binding is set once by the standard initializer and the port itself can still write to its target. A `readonly` member cannot be published through PUBLIC, used as the target of commands of a web overview, nor included in a type exported by the adapter to ST.

**Difficulty:** 2 · **Usefulness:** 5

**Reason:** parametrization of reusable components without the risk of an unintended change of their configuration during operation. Unlike `const`, every instance can have a different value.

```csharp
type Light
{
    readonly time autoOff;
}

Light kitchen = { autoOff = 30m };
Light garage  = { autoOff = 5m };
```

**Implementation:** a modifier of the symbol, writing allowed only in the defined initialization phase and a ban on further writes, including passing a writable reference. For references, distinguish the immutability of the binding from the immutability of the target value: a light needs an immutable binding to the relay, but can change the state of the relay. The initialization can be known during compilation, which makes O08/O09 possible. `readonly` by itself must not automatically mean that the value cannot be overwritten externally; such symbols must be protected or excluded from the given optimization.

The binder checks writability in an assignment and also when an address is taken for `ref` or `out`. The initializer writes through the initialization IR.

**Source code** · [declarations and signatures](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [initializers and bindings](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs), [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs). **Tests** · [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs).

<a id="l35"></a>

### L35 – Properties of objects

**Difficulty:** 2–3 · **Usefulness:** 4

**Reason:** separation of the internal state, I/O and the public interface without writing getters and setters by hand. Access to derived values without duplicate memory.

```csharp
type Light
{
    bool IsOn => relay;
    bool IsOff => !relay;

    bool State
    {
        get => relay;
        set => SetState(value);
    }
}
```

**Implementation:** generate the getter and the optional setter as ordinary methods, `value` as the implicit parameter of the setter. A property itself allocates no storage unless it is explicitly an auto-property. A getter need not be pure, so the optimizer must not merge it automatically. A property without stable storage cannot be published directly as an addressable PLC variable or passed as `ref`; possible publishing should be solved by a separate snapshot.

A read invokes the getter on every evaluation. In a simple assignment the receiver is determined once before the right side is evaluated and the setter gets the converted value in the parameter `value`. A property can also be read in an aggregation, for example `count(lights.IsOn)`. A compound assignment (`p.X += 1`) and `++`/`--` call the getter and then the setter, the receiver is determined once. The compiler rejects appending to a string by `+=` (TK2048), because it requires a stored variable. It also rejects passing by `ref` and `out` and attributes for direct publishing of a property.

Scalar and string properties in `type` and `program` are supported, including `get`/`set` with a block and with an expression. The getter is mandatory, the setter optional. The compiler lowers them to synthetic methods.

**Source code** · [declarations and signatures](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [binding of statements](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs). **Tests** · [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs).

<a id="l36"></a>

### L36 – Attribute sections and checks of their targets

**Difficulty:** 1 · **Usefulness:** 5 · **Priority:** P1

`[Public] global bool enabled;` uses an attribute before a declaration. The grammar allows several sections, several attributes in one section and positional arguments or named ones in the form `Name = expression`. Names of attributes and arguments are compared exactly. The binder uses a closed set of attributes and checks the supported target, duplicates and the signature. The attribute itself creates no value at run time; its meaning is taken over by a particular phase, for example publishing, a phase of the cycle, `[Flags]` or `[Conditional]`.

**Source code** · [grammar](../../Takt.g4), [validation of attributes](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Attributes.cs), [lowering to IR](../../src/Takt.Compiler/IR/IrLowering.cs). **Tests** · [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs), [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs).

<a id="l37"></a>

### L37 – Constants and constant expressions (`const`)

**Difficulty:** 2 · **Usefulness:** 5

**Reason:** named thresholds, array sizes, time limits and configuration known during compilation. A basis for further compile-time constructs.

```csharp
const int FloorCount = 3;
const int RoomCount = FloorCount * 5;
const time LongPressTime = 800ms;
const time AutoOff = 30m;
const time WarningAt = AutoOff - 30s;

Light[RoomCount] lights;
```

Constants inside a type are common to its instances, for example `Light.LongPressTime`.

A member of an enumeration can have a constant integer expression or a constant of the same enumeration. For example `High = 1 << Shift` can refer to the constant `Shift`. In the initializer of an enumeration its members can be used directly by name as values of the underlying type. A qualified reference such as `Alarm.High` keeps the type of the enumeration. The compiler also evaluates forward references and diagnoses cycles and values out of range.

The compiler uses the typed evaluator of constant expressions in initialization, static checks, array bounds and optimization.

**Array bounds.** The length and both bounds `lo..hi` of every dimension and the capacity of `string[N]` may be a constant integer expression, for example `int[Rooms * 10] values;` or `int[First..First + Count - 1, 4] table;`. A constant declared later, a constant of a type (`Light.Count`), a member of an enumeration converted to an integer and `sizeof` or `countof` of a type, a global variable or a data member can be used too, also when declared later (D-114). An ordinary variable is not a constant (propagation of constants [O02](optimizations.md#o02) is deferred). An expression that is not constant or not an integer reports TK2084, a cycle between constants TK2036, a type that depends on itself through its bound TK2113, and a length that is not positive, reversed bounds or a value out of range the existing diagnostics of bounds.

The supported form is for example `const int Rooms = 3 * 5;` or `const int Local = Rooms + 1;` inside a block. The evaluated value is stored in the symbol and substituted into bound expressions before the lowering to IR.

**Source code** · [initializers and bindings](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs), [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs). **Tests** · [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [enumeration tests](../../tests/Takt.Tests/CodeGen/EnumFlagsTests.cs), [tests of array bounds](../../tests/Takt.Tests/Semantics/ArrayBoundTests.cs).

<a id="l38"></a>

### L38 – Symbolic aliases (`alias`)

**Difficulty:** 1–2 · **Usefulness:** 4

**Reason:** shortening of long paths in a hierarchy of objects or I/O and alternative names of types without allocation of further data.

```csharp
alias temperature = IO.Sauna.Temperature;
alias heater = IO.Sauna.Heater;
alias mainLight = lights[0];
alias Celsius = float;

if (temperature > maxTemperature)
    heater = false;
```

**Implementation:** an alias in the symbol table refers to the original symbol or a statically known path; the compiler expands it before code generation. Keep the type, the writability and the identity of the original object. In the first version allow only static paths and constant indexes. A type alias does not create a new strongly distinct type; the proposed [`typedef` (L39)](#l39) serves that.

A **type alias** (`alias Celsius = float;`, `alias Label = string[20];`) is declared at the top level or in a namespace. `ResolveTypeAlias` binds the target type at the place of the declaration, checks cycles and returns the original type without an effect on the layout.

A **path alias** is another name of the same thing. The target is a static path: a global, an IEC global, an I/O symbol `IO.…`, a constant, a variable or parameter, a member of them, an array element with constant indexes and a bit or a range of bits with a constant selection. An alias can be declared at the top level, in a namespace, as a member of a `type` or `program` and inside a block.

```csharp
alias Heater = IO.Sauna.Heater;
alias MainLight = lights[0];

type Zone
{
    int[4] data;
    alias Last = data[3];       // only the code of this type sees it
    void Takt() { alias First = data[0]; First = Last; }
}
```

- An alias has the type, the writability and the identity of the target. It takes no memory and the generated code is the same as with the path written directly. It can be passed as `ref`/`out` if the target allows it, and it can be chained.
- The path is bound in the environment of the declaration. A later local of the same name therefore does not change its meaning. A local alias is valid from the declaration to the end of the block, a member alias only inside the declaring type; it is not accessible through `instance.Alias`. At the top level and among members an alias is valid also before its declaration.
- The kind of the alias is decided by what the names in the form denote: if the path leads to a variable, a constant or another path alias, it is a path alias, otherwise a type alias.
- A dynamic index or bit selection, a property, a call, an expression with an operator, a type in a member or local alias and a cycle report TK2088. The error is reported at the declaration even if the alias is not used.
- Neither `static` members nor the access `Program.member` to variables arise from this; the path follows the same visibility rules as an ordinary expression.

**Source code** · [path aliases](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Aliases.cs), [lookup and types](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Lookup.cs). **Tests** · [tests of path aliases](../../tests/Takt.Tests/Semantics/AliasTests.cs), [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [tests of nominal types](../../tests/Takt.Tests/CodeGen/NominalTypeTests.cs), [run-time sample](../../tests/verify/Block1.takt).

<a id="l39"></a>

### L39 – Nominal scalar types (`typedef`)

**Difficulty:** 2–3 · **Usefulness:** 4 · **Priority:** P2

**Reason:** To prevent unintended interchange of values with the same representation in the memory of the PLC but with a different meaning. The types can denote physical quantities and their scales, identifiers of rooms, floors and devices or other application values. Unlike `alias` (L38), a new nominal type identity arises.

```csharp
typedef float Celsius;
typedef float Pascal;
typedef float Hectopascal;
typedef float Watt;
typedef float Kilowatt;

typedef byte RoomId;
typedef byte FloorId;
typedef byte Percentage;

Celsius temperature = Celsius(23.5);
Pascal pressure = Pascal(101325);
RoomId room = RoomId(5);
FloorId floor = FloorId(2);

// temperature = pressure;   // type error
// room = floor;             // type error

Hectopascal hpa = Hectopascal(float(pressure) / 100.0);
```

**Supported behaviour.**

- `typedef T Name;` at the top level or in a namespace creates a new type over a built-in numeric scalar, `word` or `dword`. The underlying type can also be named by a transparent alias. Separate declarations have different identities even with the same underlying type. `alias` keeps the identity of the target.
- Initialization, assignment, value parameters, references, ports and interface signatures check the nominal identity. `var` and arrays keep it. The explicit conversion `T(expression)` works between a nominal type and a built-in numeric or bit scalar by the rules of the underlying type. A conversion between two nominal types requires an intermediate step through a built-in scalar.
- Values of the same nominal type support `==` and `!=`. A numeric underlying type adds `< <= > >=` and binary `+` and `-`. The sum and the difference keep the nominal type. For other operations over the underlying values, including numeric aggregations, use an explicit conversion.
- The underlying type determines the range of values and the format on the PLC. For example `typedef byte Percentage;` takes over the range 0–255. A conversion with the same representation needs no xPRO conversion instruction.

**Optional metadata:** Attributes on the declaration of a type can later serve to pass information to generators of a web interface and of the Home Assistant integration. For example:

```csharp
[Unit("°C")]
typedef float Celsius;

[Unit("W")]
typedef float Watt;
```

Metadata are deferred, out of scope of L39. The attribute `Unit` is an illustrative proposal here, not a claim about existing support. It does not change the type compatibility, the values or the behaviour of operators. The way metadata propagate to published variables and the possibility to override them must be specified in the integration layer.

**Boundaries with IEC and publishing.** `extern` with a nominal type requires that the underlying type matches the type of the IEC variable. In Takt a variable declared in this way has the nominal type. The ST and PUBLIC adapters expose the underlying type. `[HaSensor]` accepts a nominal numeric value and the unit can be given by the existing argument `Unit` directly at the variable.

**Verification:** Tests of the independent identity of two types over the same scalar, of the difference between `alias` and `typedef`, of the forbidden implicit assignment and passing of parameters, of explicit conversions, comparisons and allowed operators, of type inference by `var`, of references, interfaces, arrays and of the same layout and generated xPRO for operations without a conversion of the representation. Verify possible metadata separately in the integration generators.

Dimensional algebra and automatic conversions of physical units are not part of this proposal.

**Source code** · [declarations and signatures](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [lowering to IR](../../src/Takt.Compiler/IR/IrLowering.cs). **Tests** · [tests of nominal types](../../tests/Takt.Tests/CodeGen/NominalTypeTests.cs).

<a id="l40"></a>

### L40 – Compile-time information about symbols and types

**Difficulty:** 1–3 · **Usefulness:** 4

**Reason:** to remove manual maintenance of sizes, counts and names; to allow checks of memory structures, diagnostics and generation of integration metadata.

```csharp
nameof(mainLight)                // "mainLight"
countof(lights)                  // number of elements of a static array
sizeof(CommunicationBlock)       // size in bytes
offsetof(CommunicationBlock, state)
```

**Implementation:** built-in operators evaluated from the symbol table and the type information. `sizeof` and `offsetof` must follow from the real target layout, including alignment and possible bit packing. If the final layout is known only in Mosaic, use a relocation / late evaluation, or do not allow the construct for the given type yet. `offsetof` returns a byte offset only for byte-addressable members; a bit offset needs a rule of its own. Determine whether `nameof` returns the simple or the qualified name (default proposal: simple).

The separate entries have the exact rules for [`nameof`](expressions-and-conversions.md#b01), [`sizeof`](expressions-and-conversions.md#b02) and [`countof`](expressions-and-conversions.md#b03). `offsetof` is deferred, out of scope of this original common entry, and the compiler does not offer it.

**Source code** · [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs). **Tests** · [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [layout tests](../../tests/Takt.Tests/Semantics/SizeofLayoutTests.cs).

<a id="l41"></a>

### L41 – Static checks (`static assert`)

**Supported behaviour.** `static assert(2h30m == 150min, "Unexpected timeout");` verifies a constant condition of the type `bool` during compilation. The check may stand in a file, a namespace, in the body of a `type`, `program` or `struct` and inside a block of a method or function. A false condition reports TK2034 with an optional message. A condition that is not constant or not logical reports TK2033.

**Difficulty:** 1–2 · **Usefulness:** 5

**Reason:** to catch configuration errors before the program is uploaded to the PLC.

```csharp
static assert(MinTemperature < MaxTemperature);
static assert(countof(buttons) == countof(relays),
              "Each button must have a relay.");
```

**Implementation:** use the L37 evaluator. The condition must be a constant of the type `bool`; `false` raises a compilation error at the original position with an optional text. No resulting xPRO code. Allow it in a declaration context too.

**Source code** · [declarations and signatures](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [initializers and bindings](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs), [binding of statements](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs). **Tests** · [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs).

<a id="l42"></a>

### L42 – Static condition (`static if`)

**Supported behaviour.** `static if (countof(lights) == 1) … else …` works in bodies of methods and functions. It requires a condition known during compilation, otherwise it reports TK2039. Both branches must form valid syntax. The type analysis and xPRO generation work only with the selected branch.

**Difficulty:** 2–3 · **Usefulness:** 4

**Reason:** a conditional choice of code by constants and type information of the language, which the preprocessor does not know.

```csharp
static if (countof(lights) == 1)
    lights[0].SwitchOff();
else
    foreach (light in lights)
        light.SwitchOff();
```

**Implementation:** the parser creates both syntactically valid branches. The semantic analysis evaluates the condition and processes only the selected branch; the inactive branch is not type-checked to the extent needed for metaprogramming. The selected branch replaces the node `static if` before code generation. In the first version only in bodies of methods, later over declarations too.

Difference from an ordinary `if (ConstFalse)`: an ordinary branch is type-checked in the standard way even if the optimizer removes it. Difference from `#if`: the preprocessor can hide syntactically invalid code too.

**Source code** · [binding of statements](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs). **Tests** · [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs).

<a id="l43"></a>

### L43 – Compile-time test of a type or interface

**Supported behaviour.** `device implements ISwitchable` returns a constant `bool` by the static type of the object or expression. For example `devices[index] implements ISwitchable` tests the type of the element without evaluating the index at run time. For a component the declared interfaces are tested. For a reference to an interface the result is `true` for its own declared interface. The call form `implements(device, ISwitchable)` accepts the name of a type, of a variable or a member path.

**Difficulty:** 2–3 · **Usefulness:** 3

**Reason:** to process an object conditionally by its real static type without run-time reflection and without requiring a common interface of all elements.

```csharp
static foreach (device in [light, blind, heater])
{
    static if (device implements ISwitchable)
        device.SwitchOff();
}
```

**Implementation:** the compiler evaluates the relation between the type of the object and the interface in the semantic analysis. The form `static if (device implements ISwitchable)` works in bodies of methods and functions. For a reference to an interface its declared type is used. The static iteration from the sample is the separate proposal L51.

**Source code** · [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs). **Tests** · [positive semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs).

<a id="l44"></a>

### L44 – Ternary conditional operator (`?:`)

**Supported behaviour.** The operator `?:` is already listed among the supported Takt expressions (see the table Supported basis of the language). The state of the implementation is taken over from this documentation; the detailed rules below were not verified separately in the grammar, the semantic analysis or the xPRO backend when they were added.

**Difficulty:** 1–2 · **Usefulness:** 5

**Reason:** a brief and readable choice of a value by a logical condition without a separate `if` statement and helper variables in the source code. Useful in assignments, method calls, computations and composition of messages.

```csharp
int brightness = nightMode ? 20 : 100;
time timeout = occupied ? 30min : 5min;

relay = manualMode ? manualState : automaticState;
lights.SetBrightness(nightMode ? 20 : 100);

float activePower = sum(meters.IsActive() ? meters.Power : 0.0);
```

**Proposed semantics:** the condition is of the type `bool` and is evaluated exactly once. Both branches are type-checked and must have compatible resulting types by the rules of implicit conversions of Takt. At run time only the selected branch is evaluated, including its possible side effects. The operator has a lower precedence than `||` and is right-associative, that is `a ? b : c ? d : e` means `a ? b : (c ? d : e)`. For stateful expressions in the individual branches, the general rules of their evaluation in the PLC cycle must be respected.

**Implementation:** a typed node of a conditional expression; in the semantic analysis a check of the logical condition and determination of the resulting type of both branches. The xPRO backend can use a conditional jump, two branches and their join to a common result, or a direct write to the target if the order of evaluation is kept. No new run-time infrastructure is needed. A constant condition can be simplified after the type check by O01 and O03.

The assignment `position = summerMode ? 30 : 100;` corresponds to:

```csharp
if (summerMode)
    position = 30;
else
    position = 100;
```

IEC has a similar function `SEL(G, IN0, IN1)`, for example `SEL(summerMode, 100, 30)`. If the backend uses this function, the required evaluation of only the selected branch must be kept; identical semantics of the call cannot be assumed automatically.

**Verification:** add or verify tests of both results of the condition, nested expressions, operator precedence, type compatibility, constant conditions, evaluation of the condition exactly once and no evaluation of the other branch with side effects. Verify separately the combination with aggregations (A08) and reactive expressions.

**Source code** · [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs). **Tests** · [xPRO generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [diagnostic tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs).

<a id="l45"></a>

### L45 – Chained comparisons

**Difficulty:** 1–2 · **Usefulness:** 5 · **Priority:** P1

**Reason:** Readable checks of intervals and limits without repeating the middle expression.

```csharp
if (0 <= position <= 100)
    blinds.SetPosition(position);

if (18.0 <= sensor.GetTemperature() <= 24.0)
    ComfortMode();
```

**Supported behaviour.** A chain can combine `<`, `<=`, `>` and `>=` and returns `bool`. Every neighbouring pair is typed separately by the rules of an ordinary comparison. The operands are evaluated from left to right, at most once. The first false comparison ends the evaluation. The operators `==` and `!=` have a precedence level of their own.

The compiler uses a common operand from temporary storage and skips the remaining operands by conditional jumps. It evaluates a constant chain during compilation. Stateful expressions respect the general cyclic semantics R01–R06.

**Verification:** Tests of limit values, mixed operators, types that are not allowed, a single call of the getter and short-circuit evaluation.

**Source code** · [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs). **Tests** · [comparison tests](../../tests/Takt.Tests/CodeGen/ComparisonTests.cs).

<a id="l46"></a>

### L46 – `in` – membership in a range

**Difficulty:** 2 · **Usefulness:** 5 · **Priority:** P1

**Reason:** Common checks of ranges of position, temperature, time and numeric parameters.

```csharp
if (position in 0..100)
    blinds.SetPosition(position);

if (temperature in 18.0..24.0)
    ComfortMode();
```

**Supported behaviour.** The expression `value in lower..upper` includes both bounds and returns `bool`. The value and both bounds are always evaluated once in the order of writing. The operands must have a common ordered type available by the rules of a relational comparison. Strings can have different capacities and are compared by CP1250 bytes.

Reversed constant bounds report TK2052 and reversed dynamic bounds give `false`. The interval uses the ordinary order also for `tod`. A time range over midnight can be expressed by two intervals joined by `||`. A constant test is evaluated during compilation.

**Verification:** Tests of bounds, dynamic bounds, reversed intervals, the form with real numbers and combinations with the A08 aggregations.

**Source code** · [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs). **Tests** · [comparison tests](../../tests/Takt.Tests/CodeGen/ComparisonTests.cs).

<a id="l47"></a>

### L47 – `in` – membership in a set of values

**Difficulty:** 2 · **Usefulness:** 5 · **Priority:** P1

**Reason:** To replace repeated comparisons joined by a logical OR, mainly for enumerations and error codes.

```csharp
if (mode in [Mode.Auto, Mode.Night, Mode.Holiday])
    EnableAutomaticControl();
if (errorCode in ignoredErrors)
    return;
```

**Supported behaviour.** The expression `value in [item, …]` evaluates a scalar or string value once, for an empty list too. It compares the individual expressions by an ordinary `==` in the order of writing. The first match returns `true` and skips the remaining expressions. An empty list returns `false`. A constant list with a constant value is evaluated during compilation.

The expression `value in array` evaluates the value searched for exactly once before the address of the array is determined. The elements must be scalars or strings comparable with the value by an ordinary `==`. It supports fixed arrays including multidimensional ones and arrays of references with a fixed or derived length. The elements are walked in the order of `foreach`, for multidimensional arrays by rows and for references through their targets. The first match returns `true`. An empty array or a pass without a match returns `false`.

For an explicit list the compiler generates a series of comparisons with jumps. For an array it uses the same pass with an early end as [A04](group-operations-and-aggregation.md#a04). The form uses the original array directly.

**Verification:** Tests of an empty list, enums, incompatible types, duplicates, a dynamic array and short-circuit evaluation.

**Source code** · [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs). **Tests** · [comparisons and lists](../../tests/Takt.Tests/CodeGen/ComparisonTests.cs), [search in an array](../../tests/Takt.Tests/CodeGen/ArrayMembershipTests.cs).

<a id="l48"></a>

### L48 – Direct access to single bits

**Difficulty:** 1–2 · **Usefulness:** 5 · **Priority:** P1

**Reason:** Natural access to status registers and communication protocols without manual masks.

```csharp
word status;
status[0] = true;
status[channel] = false;

if (status[7])
    ReportAlarm();
```

**Supported behaviour.** `register[index]` returns `bool` for a register of the type `byte`, `word` or `dword`. Index 0 is the least significant bit. An integer index must lie in the interval 0–7 for `byte`, 0–15 for `word` or 0–31 for `dword`. The compiler checks a constant index, xPRO checks a dynamic index by the instruction `RCHK`. In a read, the value of the register is evaluated first and then the index, each exactly once. A write accepts any expression of the type `bool` and requires a writable register. For example, for `byte[4] packet`, `packet[1][7] = true;` writes the highest bit of the second byte.

In a write, the address of the register is determined first and the index is evaluated and checked once. Then the right side is evaluated and a mask changes the selected bit. The other bits stay in the form they have after the evaluation of the right side. It is a read and a write of the whole register without a guarantee of atomicity. A reference can be created to the register. A bit slice provides no address of its own.

**Verification.** Tests for `byte` cover the extreme bits 0 and 7, the rejection of index 8, a dynamic index and access through a reference.

**Source code** · [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [tests of bit selections](../../tests/Takt.Tests/CodeGen/BitSelectionTests.cs).

<a id="l49"></a>

### L49 – Access to ranges of bits

**Difficulty:** 2–3 · **Usefulness:** 5 · **Priority:** P2

**Reason:** To simplify decoding and composition of multi-bit fields in Modbus registers and binary protocols.

```csharp
word status;
uint errorCode = status[4..7];
status[8..11] = nextCode;
```

**Supported behaviour.** `register[lower..upper]` supports `byte`, `word` and `dword` with constant integer bounds within the width of the register. Both bounds are included and can be equal. A read returns a `uint` aligned to bit 0, also when a single bit is selected. For example `byte(0xA5)[4..7]` is `10`.

A write accepts an integer or bit right side from zero to `2^width − 1`. The value is evaluated once after the target is determined. An invalid constant raises the diagnostic TK2057. For a dynamic value the width is checked before the write by `RCHK`, so neither a negative nor a too large value passes. The write keeps the surrounding bits by the state after the evaluation of the right side. A slice over all 8, 16 or 32 bits allows the whole register to be written. With a width of 32 bits, a signed source is checked for a negative value and an unsigned source fits whole.

**Verification.** Tests for `byte` cover the slices `0..7` and `4..7`, the rejection of the bounds `0..8` and the rejection of a write of the value 256 to an eight-bit slice.

**Source code** · [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs). **Tests** · [tests of bit selections](../../tests/Takt.Tests/CodeGen/BitSelectionTests.cs).

<a id="l50"></a>

### L50 – `[Flags]` – named bit flags

**Difficulty:** 1–2 · **Usefulness:** 5 · **Priority:** P1

**Reason:** To name alarms, states and flags instead of magic numbers and manual masks.

```csharp
[Flags]
enum Alarm : ushort
{
    None = 0,
    Fire = 1 << 0,
    Intrusion = 1 << 1,
    WaterLeak = 1 << 2,
    Overheating = 1 << 3,
    Emergency = Fire | WaterLeak
}

alarms |= Alarm.Fire;
alarms.Clear(Alarm.WaterLeak);
alarms.Toggle(Alarm.Intrusion);
if (alarms.HasAny(Alarm.Emergency))
    ReportAlarm();
```

**Supported behaviour.** The attribute `[Flags]` allows the bit operators `&`, `|`, `^` and `~` for values of the same enumeration. The result is the same enumeration type. `~` inverts all bits in the width of the underlying type, including unnamed ones. A signed underlying type interprets the sign bit by the ordinary rules of its type. Automatic numbering of members stays the same as for an ordinary enumeration.

`value.HasAny(mask)` returns `true` for a non-zero intersection and `value.HasAll(mask)` when the mask is fully covered. A zero mask gives `false` and `true` respectively. The value and the mask are evaluated once from left to right.

The statements `|=`, `&=` and `^=` use the bit union, intersection and exclusive OR. The call `target.Set(mask)` corresponds to `target |= mask`, `target.Clear(mask)` corresponds to `target &= ~mask` and `target.Toggle(mask)` corresponds to `target ^= mask`. The target must be a writable place of a `[Flags]` type and the mask must be of the same type. The call takes one positional value argument and has no return value.

The compiler first determines the address of the target and loads the original value. Then it evaluates the mask and writes the result of the ordinary bit operation to the captured target. The target and the mask are evaluated exactly once. The update keeps the width of the underlying type and gives no guarantee of atomicity.

The underlying type `byte` keeps the nominal type of the enumeration and the width of 8 bits. For a flag with the value 128 the complement gives the value 127 of the same type. The tests cover composition of members, the complement and zero masks.

**Source code** · [validation of attributes](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Attributes.cs), [declarations and signatures](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [lowering of bodies to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs). **Tests** · [enumeration tests](../../tests/Takt.Tests/CodeGen/EnumFlagsTests.cs).

<a id="l51"></a>

### L51 – Static iteration (`static foreach`)

**Difficulty:** 3–4 · **Usefulness:** 4

**Reason:** metaprogramming, mainly iteration over heterogeneous groups of objects without a common interface and possibly generation of declarations.

```csharp
static foreach (device in [light, blind, heater])
    device.Takt();
```

The result is three separate calls; no heterogeneous array arises in the memory of the PLC. Another possibility is a compile-time range `0..7`.

**Implementation:** expand the body for every statically known element before the final type analysis of the body. Every iteration has a separate local scope and a particular type of the element. Later it can be extended to declarations; then the generation of unique names and collisions of symbols must be solved. In the first version, forbid `break`/`continue` inside a static iteration or define their compile-time meaning unambiguously. Stateful expressions that arise by the expansion have a separate identity.

Unlike O06, the expansion is part of the semantics, not an optional optimization. Neither inlining nor elimination of references follows from it automatically.

<a id="l52"></a>

### L52 – `switch` as an expression

**Difficulty:** 2 · **Usefulness:** 5 · **Priority:** P1

**Reason:** A more readable replacement of nested ternary operators when settings are computed or states converted.

```csharp
int brightness = mode switch
{
    Mode.Day => 100,
    Mode.Evening => 50,
    Mode.Night => 10,
    _ => 0
};
```

The selector is evaluated once and must have a scalar type. Equality labels and the bounds of relational labels must be constants convertible to the type of the selector. Duplicate equality labels after the conversion raise an error. The labels are tried in the order of writing and only the result expression of the first match is evaluated. All branches are type-checked. A comma after the last branch is allowed.

The default branch `_` can only be the last one. It can be left out when the labels cover both values of the type `bool` or the whole range of an integer type or enumeration. For enumerations the whole range of the underlying type counts, including values without a named member. For integer expressions the check takes the 32-bit intermediate results of xPRO into account. If the compiler does not prove completeness, it requires `_`. That also holds for real selectors, whose value can be NaN.

The result expressions must be scalars or strings. For strings the largest capacity is used. For scalars, the type of some branch is searched for to which all results can be converted implicitly. If there are more such candidates, the unambiguously narrowest type that has an implicit widening to all other candidates is chosen. When it is ambiguous, the type of some branches must be determined by an explicit conversion.

`switch` binds more tightly than multiplication and more loosely than unary operators. Parentheses are used for a compound selector, for example `(a + b) switch { 0 => 10, _ => 20 }`. The IR shares comparisons and jumps with the statement [S03](control-flow.md#s03) and writes the results to a common place as [L44](#l44) does. For a constant selector it compiles only the selected result expression.

Relational labels use `<`, `<=`, `>` or `>=` on types that support relational comparison. A real selector with the value NaN matches none of them; in the mode [`realComparisons: platform`](../design-decisions.md), however, it matches the labels `>` and `>=`. An overlap is allowed. For example a temperature of 18 degrees matches the first three labels and selects the first branch.

```csharp
int fanSpeed = temperature switch
{
    < 20.0 => 0,
    < 25.0 => 30,
    < 30.0 => 60,
    _ => 100
};
```

[Grammar](../../Takt.g4#L318) · [Binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs) · [Lowering to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs) · [Targeted tests](../../tests/Takt.Tests/CodeGen/SwitchExpressionTests.cs)

<a id="l53"></a>

### L53 – Multiple assignment

**Difficulty:** 2 · **Usefulness:** 4 · **Priority:** P2

**Reason:** Exchange of values, moves of states and clear group assignments.

```csharp
(a, b) = (b, a);
(previousTemperature, temperature) = (temperature, ReadTemperature());
(red, green, blue) = (255, 128, 0);
```

**Supported behaviour.** Both sides are in parentheses and have the same number of at least two items. The compiler first determines the addresses of all targets from left to right (indexes are evaluated once), then evaluates all right sides from left to right to temporary values and finally stores the values in the order of the targets. `(i, items[i]) = (i + 1, 7);` therefore writes to the element with the original `i`. Every pair is type-checked as an ordinary assignment. Strings and structures are copied through temporary storage. The statement is not atomic towards other PLC tasks and it is not a safety interlock.

The target is a variable, a member or an array element. A different number of items reports TK2085, a property or a bit selection as a target TK2086 and an obviously identical target twice TK2087. Targets whose identity cannot be determined during compilation (for example `items[i]` and `items[j]`) are written in the order from left to right. The right side must be a list in parentheses; there is no tuple type and the statement cannot be used as an expression nor in a `for` header.

[Grammar](../../Takt.g4) · [Binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs) · [Lowering to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs) · [Targeted tests](../../tests/Takt.Tests/Semantics/MultiAssignmentTests.cs) · [Run-time sample](../../tests/verify/Block1.takt)

<a id="l54"></a>

### L54 – `defer` – deferred cleanup when a block is left

**Difficulty:** 2–3 · **Usefulness:** 3–4 · **Priority:** P3

**Reason:** To avoid duplicate cleanup at early returns, for example when working with a communication buffer.

```csharp
void ProcessMessage()
{
    communication.Lock();
    defer communication.Unlock();

    if (!ReadMessage())
        return;

    if (!ValidateMessage())
        return;

    Process();
}
```

**Proposed semantics:** A proposal for the first version: `defer` is bound to a lexical block, it is activated only when the statement is reached and it runs when the block is left normally, including by `return`, `break` and `continue`, in the reverse order of activation. The deferred statement is evaluated during the cleanup, not during the registration; the return value of the method is evaluated before the cleanup. Limit the registration to being reached at most once within one activation of the block, so that no dynamic queue is needed. It does not ensure execution on STOP, a power failure or a PLC crash.

**Implementation:** The control flow analysis generates cleanup blocks for all relevant exit edges. A `defer` reached conditionally needs activation flags; unconditional ones can be direct calls. For S12 sequences and reactive blocks, forbid the use for now or first set the rules.

**Verification:** Tests of a normal and an early return, the LIFO order, conditional registration, nested blocks and loops.

<a id="l55"></a>

### L55 – Saturating arithmetic and `clamp`

**Difficulty:** 1–2 · **Usefulness:** 5 · **Priority:** P1

**Reason:** Safe computation of counters, brightness and positions within defined limits.

```csharp
counter = saturatingAdd(counter, 1);
brightness = saturatingSub(brightness, 10);
position = clamp(position, 0, 100);
```

The first argument determines the type of the result. The supported types are `sbyte`, `byte`, `short`, `ushort`, `int` and `uint`, for `saturatingAdd` and `saturatingSub` also `time` ([T04](date-and-time.md#t04)); `tod` is not supported. The other arguments are converted implicitly to this type by the ordinary rules. The calls accept positional value arguments. A user declaration of the same name takes precedence in the lookup.

`saturatingAdd(x, y)` and `saturatingSub(x, y)` evaluate the operands once from left to right and limit the mathematical result to the range of the type of `x`. xPRO computes the sum or the difference exactly in `LREAL` and converts the result back to the integer type only after the range check.

`clamp(x, lo, hi)` in addition accepts `float` and `double`. The bounds can be constants as well as run-time values and are converted implicitly to the type of `x`. The arguments are evaluated once from left to right and the result is `min(max(x, lo), hi)` as with IEC `LIMIT`:

- if the bounds are reversed at run time (`lo > hi`), the result is `hi`;
- if both bounds are constants and are reversed, the compilation reports TK2069;
- if any argument of a real type is NaN, the result is NaN. This holds for constant evaluation too.

A type of the first argument other than numeric reports TK2067. Every operation can be evaluated already during compilation if all its arguments are constant. `clamp(x + y, …)` uses the ordinary arithmetic rules for the inner sum `x + y`.

[Binding of expressions](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs) · [Lowering to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs) · [Targeted tests](../../tests/Takt.Tests/CodeGen/IntegerLimitTests.cs) · [Run-time sample](../../tests/verify/Block1.takt)

<a id="l56"></a>

### L56 – Built-in properties of arrays

**Difficulty:** 1–2 · **Usefulness:** 4 · **Priority:** P2

**Reason:** Readable access to information about the shape of an array without manual maintenance of bounds and counts.

```csharp
int[-5..10] values;
if (index in values.LowerBound..values.UpperBound)
    values[index] = value;
```

All results have the type `int`. The read-only property `Length` returns the total number of elements (16 in the example) and `Rank` the number of dimensions (1). The properties `LowerBound` and `UpperBound` are available for one-dimensional arrays (−5 and 10 in the example). The methods `GetLength(dimension)`, `GetLowerBound(dimension)` and `GetUpperBound(dimension)` accept one positional constant integer index from zero to `Rank - 1`. In a group call, a method of the same name on an element of an array of components or interfaces takes precedence.

Data known during compilation are constants and the array expression is not evaluated when they are read. For a reference array with a derived length, `Length` and `GetLength(0)` are loaded from the array descriptor and the array expression is evaluated once. The lower bound is 0 and the upper bound is the length minus one. An empty reference array therefore has the length 0 and the upper bound −1. For `countof` ([B03](expressions-and-conversions.md#b03)) the number of elements must be known during compilation.

**Source code** · [binding of array properties](../../src/Takt.Compiler/Binding/SemanticAnalyzer.ArrayProperties.cs). **Tests** · [built-in properties](../../tests/Takt.Tests/CodeGen/BuiltinPropertyTests.cs).

<a id="l57"></a>

### L57 – Optional trailing comma

**Difficulty:** 1 · **Usefulness:** 4 · **Priority:** P2

One comma may stand after the last item of a non-empty list if an unambiguous syntactic end of the list follows it. For example `f(1, name: 2,)`, `int[2, 3,]` and `for (i = 0,; i < 3; i++,)` have the same number of items and the same meaning as the variants without the trailing comma. The rule also applies with a line end or a comment after the comma. A comma alone, an empty item between commas and two trailing commas are syntax errors.

**Source code** · [ANTLR grammar](../../Takt.g4), [EBNF](../../Takt.ebnf). **Design decision** · [D-096](../design-decisions.md#d-096-an-optional-trailing-comma). **Tests** · [syntax and match of the xPRO code](../../tests/Takt.Tests/CodeGen/TrailingCommaTests.cs).
