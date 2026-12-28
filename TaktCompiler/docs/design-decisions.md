# Design decisions

Decisions in force about the compiler, its output and the connected tools, with reasons. D numbers are permanent, because the code, tests and documentation refer to them. A new decision gets the next free number (D-077 to D-079 are not used); a replaced one stays as a single line with a link.

- The [language reference](../../docs-web/src/content/docs/reference/lexikalni-stavba.md) decides the rules of the language. Here they have the reason and what follows from them for the compiler. [Which documentation decides about what](../../docs/developers/semantics.md)
- The [overview of the platform](../../docs/developers/platform.md) summarizes the measured behaviour of PLCs, simulators and xPRO.
- What remains to be done or verified is only in the [open points](../../docs/developers/open-points.md).

“Verified” at a decision means a run of a program. F2, K and L without further detail are simulators, CP-1001 is a real PLC. An X with a number is an experiment whose source is in [probes](../tests/Integration/probes) if a link leads to it; the sources of the others are not published.

## Syntax and project

### D-001 The AST is part of `Takt.Syntax`, not `Takt.Compiler`

`Takt.Syntax` contains the grammar, the generated parser, the conversion to the AST and the AST itself, and gives out only the AST and diagnostics. ANTLR types cannot be reached from the AST.

**Why:** the conversion of the parse tree to the AST needs ANTLR types. In `Takt.Compiler` the whole compiler would depend on ANTLR.

### D-002 Parser generation by our own MSBuild target, ANTLR 4.13.1

- The runtime `Antlr4.Runtime.Standard` and the ANTLR tool have the same version. The jar is downloaded from Maven Central to `tools/antlr/` at the first build and its SHA-256 is verified; other contents are a build error.
- The parser is generated to `src/Takt.Syntax/obj/Antlr/`, it is not in Git, and `-Werror` turns ANTLR warnings into errors. It needs Java 11 or newer (`JAVA_HOME` or `PATH`).

**Why not `Antlr4BuildTasks`:** it downloads the jar and Java silently and is harder to check.

### D-003 A reference to `bool` is a bit address

A reference of type `bool` carries a bit address (byte address × 8 + bit number) and works with `LDIB`/`WRIB`. Other scalars carry a byte address.

**Why:** Mosaic packs separate BOOLs by bits, and both `LEA` and `LEAX` return a bit address for them. Confusing the addresses would write to foreign memory.

### D-004 Calling convention of methods

- `A0 = this`, `LINK n` takes it to base X; members of the instance are read with `LDX/WRX`, locals in the Y frame with `LDY/WRY/LEAY`. A scalar result is in A0. A method called with `CAI` starts with `POP 1`.
- Parameters are in a static block of the method, the caller writes them absolutely.
- A method that lies on a cycle of the type call graph (`CallGraph.Reentrant`, including events, interfaces and computed inputs) copies its parameters to the Y frame right after entry and restores the idle values of the block (D-063).

**Why the copy:** the ban on recursion (TK4009) applies by instances. The same method can therefore run in two instances at once, for example in a cascade of events, and the inner call would overwrite the parameters of the outer one.

### D-005 An array of references with a derived length as a member of a type

`ref ISwitchable[] lights;` has the form `{ pointer data; udint count; }` in the instance. The references themselves lie statically in a hidden member of the instance that contains the initializer. The type thus has a single layout even if the length differs between instances; `foreach` goes up to `count` and an index is checked against `count`.

### D-006 A reference to an interface = an object and label numbers

The reference has the form `#struct R_<I> { pointer this; udint m_<method> … }` and costs 4 × (1 + number of methods) bytes. `__indx` gives the label number, the call is `CAI`. The entry `V_<type>_<method>` does `POP 1` and falls through to the ordinary entry of the method.

Parameters are passed in the block of the **interface** method. The implementation copies them to its Y frame after `LINK` (for `ref`/`out` the address), so that a nested call of another implementation can use the same block. The `#pou` sections are in the order of dependencies, because `__indx` knows no forward reference.

**Why not a table of methods:** `#table`/`LTB` has the name of the table fixed in the instruction. A pointer to a table in the object would change the layout of types with `[IecExport]`.

### D-007 The operator `&`

`&` can be used only on a named symbol, a member or an array element with a constant index. Where a reference is expected, it is optional.

### D-008 Internal names in xPRO

- The form is `<prefix>_<namespace>_<name>` with underscores instead of dots. Prefixes: `T_` type, `P_` program, `G_` global, `F_` function, `M_` method.
- Names that are equal after conversion to upper case get a stable suffix `_c<n>` by ordinal order. The same holds for parameters and interface slots.
- Names exported to IEC and PUBLIC do not change, and a collision among them is an error.

**Why:** the xPRO assembler does not distinguish letter case, Takt does.

### D-009 Assignment and expression statements

An assignment is a statement, not a value; `if (a = b)` is an error. A chain `a = b = c;` is allowed only as a separate statement with plain `=` and targets of the same scalar type: the targets are captured from left to right, the right side is evaluated once and written from right to left without calling getters. `++` and `--` do have a value.

### D-010 `enum`

Replaced by D-046.

### D-011 The parameter mode `in`

A parameter `in T x` is not supported and is a semantic error. Parameters are by value, `ref` and `out`.

### D-012 Root program

Replaced by D-086 and the rules of [L05](language-constructs/basics.md#l05).

### D-013 Initialization of bindings and default values

- In the process `P 58` the ports of each instance are bound, then the default values of the type and its descendants are written and finally the data from the initializer of the instance. Zero values are not written.
- `global retain` must not have an initial value, not even one taken over from members of a structure. The conversion to IR ends with TK9001 at the declaration.

**Why:** `P 58` runs after a warm restart too, and a declarative value would overwrite the stored one. When to set it is [open](../../docs/developers/open-points.md#retain).

### D-014 Diagnostics

- The format is `file(line,column): error TKnnnn: message`, numbering starts from 1 and a tab is one column.
- Codes are permanent, texts are in English. Ranges: TK0xxx syntax and project, TK1xxx names, TK2xxx types, TK3xxx bindings and initialization, TK4xxx control flow and calls, TK5xxx export, TK9xxx backend. [List](diagnostics.md)
- After a syntax error the AST is not built, so no consequential semantic errors appear.

### D-015 Project format

`*.taktproj` is JSON and contains only what cannot be found out reliably from the Mosaic project (not the CPU type, I/O or memory).

## Types, bindings and calls

### D-016 Implicit conversions and typing of operators

An implicit conversion must not lose information. `int` and `uint` therefore go to `float` only explicitly (the mantissa has 24 bits) and `int` with `uint` have no common type (TK2002). An integer constant is converted if it fits the target exactly. Conversions are expressed in the bound tree by the node `BoundConversion`.

### D-017 Local variables

A local without an initializer is zero, and so is a local array. Component instances cannot be local. A `ref` local must be bound at its declaration (TK3013) and is not redirected at run time.

### D-018 Types of ports

`in` and `out` are scalars or arrays of them. A reference to a component or interface is always `ref`, because with `in`/`out` it would not be clear what the called side may do with the instance. `[IecExport]` allows only scalar `in`/`out` (TK5004).

### D-019 Model of IEC symbols

- The interface of libraries is read directly from `.mlb` (Windows-1250), including whether a POU has `__InstanceInit__`.
- The IEC namespace is flat and does not distinguish letter case; the library is an optional qualifier. The search goes first to Takt, then through `using`, finally to IEC. I/O symbols are only under `IO`.
- An unsupported type does not hide the symbol. The error TK1012 comes only when it is used.

### D-020 Arrays of references

A port or `ref` variable of an array type is always an array of references bound by elements. There is no reference to a whole array. A length can be derived only here; a data array must have it (TK2012).

### D-021 Bindings of nested instances

An instance binds references where it is declared. The initializer of an outer instance may set only constant data of members, not nested instances (TK2008). A binding to a port of a sibling requires the sibling to be declared earlier (TK3009), because ports are initialized in the order of declarations.

### D-022 Parameters and return values

In Takt methods positional arguments stand before named ones. An IEC FB is called only with named inputs and its outputs are read as members. A return value is a scalar, a string or `void`.

### D-023 Call depth

- It is counted from the entry of the process: `Takt()` is 1, each nested call adds 1, an IEC POU 1. An interface adds an edge to all implementations.
- Limits: running F2 17, K 16, L 24; initialization in `P 58` F2 24, K 16, L 24. Exceeding them is TK4010. If the deepest path contains an IEC POU and fewer than two levels remain, TK4017 warns.

**Why F2 is more careful while running:** a recursion overflowed at the 18th level, but the pattern `CAL` + `LINK` alone passed up to 24. The compiler does not know the depth inside a library.

### D-024 PUBLIC names for the collision check

Collisions are checked over the paths `Program.instance.member` and full names of globals regardless of letter case, together for PUBLIC and PUBLIC_API. Mosaic writes exactly these paths to `.pub`.

### D-025 IEC names equal to Takt keywords

The input `IN` is written as `IN:`; `in:` is a keyword. That is enough, because IEC names do not distinguish letter case.

### D-026 A project without a program

Replaced by D-057.

## IR and the xPRO output

### D-027 Order of evaluation of calls in expressions

- Operands are evaluated in the order they are written, in a call first the receiver and then the arguments as they are written. In an assignment the address of the target is determined before the right side, the address of a `ref`/`out` when its argument is evaluated. Inputs of an IEC FB are written only after all arguments are evaluated.
- The compiler may reorder arguments without side effects unless an argument with statements of its own follows them.
- Nested calls are lifted before the parameters are written, because a call of the same method would otherwise overwrite the parameter block being filled.

### D-028 Naming and conventions in the generated xPRO

- A label must not have the name of a POU: functions `<POU>_L0`, methods `M_<type>_<method>`, initialization `I_<type>`. The Y frame must be named `<POU>__temp__`.
- The parameter block of a function is its instance (base X); the block of a method `A_<type>_<method>` is addressed absolutely.
- `true` is `LD bool -1`; a comparison returns all ones, so `NEG` is a logical negation.
- Locals are cleared at their declaration. A zero frame after `LINK` is measured, not guaranteed.

### D-029 IEC export through an ST adapter

An `[IecExport]` type gets a generated ST `FUNCTION_BLOCK`: `in` are `VAR_INPUT`, `out` `VAR_OUTPUT`, references hidden members `ref_<port>`, the state `VAR` and the body `{ASM}`. The instance has a single layout, the one the ST compiler makes from the declaration.

**Why:** Mosaic does not compile a second `#pou` section for an ST POU, and our own `.mlb` would need an unknown binary footer.

### D-030 Scalar types on the stack and arrays

- Integer types are 32-bit on the stack, a stored value is extended by the sign of its type. Arithmetic of narrow types computes in 32 bits **with a sign** and only the store truncates it, so `byte a - byte b` can be negative. The emitter therefore chooses signed instructions for `byte` and `ushort` too (`IrScalarType.ComputesSigned`).
- This has a consequence for every place that holds an intermediate result: temporary cells of `?:`, `switch`, `prev`, `changed`, `min` and `max` are `dint`, text is made with `DINT_TO_STRING` and the interpolation buffer has the width of `int` if the value can lie outside the range of the type.
- Subnormal constants and negative zero are loaded by a bit pattern. The IEC adapter rejects a REAL initializer whose bits would change on the way through ST.
- An array index: address + `RCHK` + index × size, for `bool` arrays bit address + index.

**The most common mistake in changes:** storing an intermediate result in a cell of the declared narrow type. It caused several findings of the reviews.

### D-031 `this` for calls of own methods

Replaced by D-042. The finding that A0 after `LINK` is not `this` holds.

### D-032 Unsupported forms (TK9001)

A method shared by several interfaces and an array of instances with a port `ref T[]` of derived length. Separate parameter blocks of the interfaces prevent the first, missing storage of bindings for each element the second. `check` already reports them.

### D-033 A mixed Takt and ST project

- `iecSources` are ST files of the project; `takt build` copies them to the output with CRLF and a final line end. The generated code calls programs from `iecPrograms` in `P 0`, and they must be declared in `iecSources` (TK0100).
- `P 58` calls `<prg>__InstanceInit__` only when the ST compiler creates it: the declaration has an initial value, a pointer or a type with initialization (`StDeclarations`). A call of a missing label does not get through the build, leaving out an existing one leaves the variables zero.
- What the ST adapter refers to goes to `<name>.decl.mos` before it, the rest to `<name>.mos`. `<name>.files` gives the order, because the assembler knows no forward references between files.
- Names that get to ST must not contain `__`.

## Export to PUBLIC and Home Assistant

### D-034 PUBLIC, PUBLIC_API and Home Assistant through an ST mirror

- `takt build` creates `<name>.public.st` with structures that copy the paths of published variables. The file must be **first**.
- A published data member is a pointer to a cell of the mirror in the instance, in all instances of the type. The program binds the whole tree in `P 58` before it calls the initializations. A published global is directly a cell of the mirror.
- A `retain` global cannot be published (TK9001), because the mirror is not retentive.
- HA attributes publish the variable in PUBLIC. `entities.json` contains symbols, not addresses.

**Why not `#reg public`:** it publishes the whole variable with internal members, converts names to upper case and does not support PUBLIC_API.

### D-035 Short-circuit evaluation of `&&` and `||`

The right side is evaluated only when it decides. A jump is generated for a call, an index with a bounds check and a division at run time; otherwise `AND`/`OR` is enough. Calls from the right side are lifted only behind the jump. ST by contrast always evaluates both operands.

### D-036 A local array in the Y frame

The array lies in `<POU>__temp__` and is filled at its declaration by a `MOV` from a byte table, in a loop at every iteration. The table always has the full length, because `MOV` would otherwise read behind it. Methods of a type with `[IecExport]` must not have a local array (TK9001); their locals lie in the `VAR_TEMP` of the adapter.

### D-037 Import of I/O symbols from IOConfigurator

- The source is `IOConfigurator/config.xml` and the module descriptors, not `CONFIG.ST`, which can be older. [Rules and format](io-import.md)
- The name is `IO.<alias>`. The index of the object gives the direction: `#x6000–#x6FFF` input, `#x7000–#x7FFF` output.
- A missing descriptor, an unknown object and a duplicate alias are project errors (TK0100). The import guesses nothing.

### D-038 `[HaLight]` on a light whose state is directly an output

The state of a light may also be a port `out bool state`. If it is bound to an I/O alias with the PUBLIC flag or to a global with `[Public]`, the entity uses that name. Another binding is TK5011, because the symbol would not be in `.pub`.

### D-039 Build number in the PLC

- A program with metadata publishes `TaktRevision : UDINT {PUBLIC_OUT}`. It is the first 32 bits of the SHA-256 of the generated sources, computed with zero in its place, and `revision` in the catalogs is the same number. It is written first in `P 58`.
- A client reads the value before a command and blocks the entities on a mismatch. The name is reserved (TK9001).

**Why:** the identity of a program in the PLC does not say which catalog it belongs to. Two different builds match with a probability of 2⁻³².

### D-040 Arrays of IEC FB instances and members of an element with a dynamic index

The address of a member is the address of the same member in element 0 plus index × size of the element, for `bool` × 8. The generator thus does not need to know the offset. A path with two run-time indexes (`r[i].l[j].on`) and an index followed by a member through a reference remain TK9001; the form of the address after the conversion to IR decides, so only `build` reports them.

### D-041 Web overviews `webViews`

- A description `*.webview.json` refers to symbols; the compiler makes from them fields in the PUBLIC mirror, the channel `web_cmd` and `<view>.web.json` with the revision. Commands are processed **before** `Takt()`, the state is packed after it and after ST programs.
- Command codes: base + n × 16 + action; the ranges must not overlap and must fit in `UINT` (TK5012). The compiler only passes the `ui` data on.
- A command has no confirmation and two quick writes can overwrite each other. The target of a command must be a Takt instance, not a member of an IEC global. New projects should use the common export (D-088), which has a confirmation. [Format](web-view-design.md)

### D-042 `this` from base X

`LEAX byte %X0` gives the address of the instance anywhere after the prologue, in an ST function block too. Nothing is stored, so it does not matter who called the method. [Experiment X9](../tests/Integration/probes/X9-link-call-storage/README.md)

### D-043 A member of an instance through a reference

`P 58` computes the offset of a member as a difference of addresses in a sample instance (`LEA sample~member − LEA sample`) and stores it in the cell `O_<type>`. It cannot be done in the method, because `#reg __root` stands only after the methods. The path may have one dynamic index and the type must have at least one instance in the program (otherwise TK9001). With `constantOffsets` on, a constant is used for verified types (D-075).

## More types

### D-044 The type `sbyte`

`sbyte` is SINT and extends implicitly to signed types. On the stack it is extended with `EXTB` after loading.

### D-045 Explicit conversions `(T)x`

- Between numbers, `time` ↔ integer and enumeration ↔ integer; other pairs are TK2023. Narrowing of an integer wraps around, a real number is truncated toward zero, outside the range of the target the result is undefined.
- For a constant an overflow is the error TK2004, not a wraparound.
- `EXTB` right after `EXTW` does nothing on F2, so the emitter removes the preceding `EXTW`.

### D-046 Enumerations `enum`

An enumeration is a separate scalar type with an integer base (default `int`). Only the same enumeration can be compared, it has no arithmetic and conversion is explicit without a membership check. The IR and the backend see only the base type, and so do ST, PUBLIC and `extern`.

### D-047 The types `date`, `tod`, `dt`

- The representation is the same as in ST: `date` and `dt` are LREAL seconds since 1 January 1970, `tod` milliseconds since midnight in 4 bytes. They can be shared with ST and PUBLIC.
- A shift of `dt` by `time` computes in whole milliseconds with rounding (`RNDD`), because LREAL does not express fractions of a second exactly. `tod ± time` does not wrap over midnight.
- The day is taken from `dt` with `floor`, not with the conversion `SCNV $3231`, which rounds to the nearest day.
- In xPRO they are declared with the short names `tod` and `dt`. MosaicL does not write the long names of globals to the map.
- The values take two levels of the stack and the depth check must count with that.

### D-048 `word`, `dword`, bitwise operators and hexadecimal literals

- `word` and `dword` are bit strings without arithmetic and without `<`, `>`. `byte` is a number, even though IEC declares it as BYTE.
- The precedence of operators is as in C#. `~` over a narrow type is masked to its width so that the value on the stack stays correctly extended.
- Shifts work with 32 bits without a sign, the count is modulo 32. A signed number cannot be shifted (TK2002), because xPRO has no arithmetic shift to the right.
- An integer constant next to a bit string is taken by the bits of its width, so that masks can be written as `w & ~0x00FF`.

### D-049 Data structures `struct` next to components `type`

- A `struct` is a value (it is copied), a `type` is a component with an identity. A `struct` has no methods or ports.
- A copy of a structure is a block move through absolute addresses (`LEA`, `SRC`, `LEA`, `MOV %X0`). The zero instance `Z_T` serves for clearing and as a sample for offsets.
- Structures and globals from ST and libraries are imported. An IEC structure cannot be initialized in Takt (TK2008), because Takt does not call its `__InstanceInit__`.
- Returning a structure from a function, a local array of structures and `{ … }` for a local are missing (TK2008).

**Why two keywords:** if a data type were recognized by missing methods, adding a method would silently change the meaning of an assignment. `class` would promise `new` and reference semantics, which Takt does not have.

### D-050 Strings `string[N]`

- `N` is the number of characters (1–255) in the Windows-1250 code page, in memory there is one more byte. An assignment truncates to the capacity of the target; references require the same capacity.
- The string result of a function is a hidden parameter `__result`; an interface method cannot return a string (TK2008).
- Helper strings are shared between statements and have a capacity by the value. The first version with 255 B per operation overflowed the system stack on K.
- The instructions have traps that the emitter avoids. [Overview](../../docs/developers/platform.md#string-instructions)
  - `SCNV` writes directly to the target only as the first part of `DST … PDST`.
  - `SRGT` and `SDEL` always get a target for the whole result.
  - `SINS` and `SREP` are not issued if the result can exceed 255 B; it is composed from parts.
  - A negative length for `DELETE` and `REPLACE` is passed as −32768.
- A receiver captured afterwards must not get a helper string that a later argument used in the meantime.

### D-051 Arrays of strings `string[N][M]`

The first bracket is the capacity, the second the length of the array. It is stored as one block of M × (N + 1) bytes, the same as in ST. An element is therefore addressed by a computation, never by the operand `names[i]`, which would mean the i-th character.

### D-052 Published strings and the HA text sensor

`[Public]`, `[PublicApi]` and `[HaSensor]` may be on `string[N]`, not on an array of strings (TK5009). A text sensor has no `Unit`, `DeviceClass` or `StateClass` (TK5007), because Home Assistant does not allow them for text.

### D-053 The type `double`

- LREAL, 8 bytes, two levels of the stack. Integers and `float` extend to it implicitly, back only explicitly. A conversion to an integer **truncates**, unlike `LREAL_TO_DINT`, which rounds.
- A decimal literal has the type `float`; used as `double` it gets its exact value, not the value rounded to REAL.
- Constants that are not integers are loaded from exact bytes, because MosaicL reads the text of `LDQ lreal` for some numbers differently by a unit of the last place.

### D-054 Arrays with bounds and multidimensional arrays

- `int[1..5]`, `int[3, 4]`; an array of strings `string[8][1..3]`. The type holds the dimensions, the IR and the backend work with one flat block by rows.
- With several dimensions each is checked separately at run time. An index out of bounds stops the PLC, the same as in ST.
- Arrays of instances and references, types of ports and members of `[IecExport]` are one-dimensional from zero (TK2008, TK5004), because PUBLIC paths and the adapter count on it.
- A member named like an xPRO type gets the suffix `_c1`, otherwise the assembler rejects it.

### D-055 The conditional operator `?:`

Only the chosen branch is evaluated, unlike the IEC `SEL`. The type of the result is the common type of the branches; structures, instances and arrays cannot be chosen (TK2032).

### D-056 Splitting deep expressions into the Y frame

The operand stack has 8 levels. A pass before emission moves a subexpression that would exceed them to a helper variable `__d<n>`. It measures the same way as the check TK9002, which stays as a safeguard. The order does not change, because calls are already lifted and only reads and operators are moved. Narrow integer types are stored as 32-bit (D-030).

**When you add a new operation**, its depth has to be added to `Depth`. A missing case shows as a silent overwrite of operands, not as an error.

### D-057 Library mode: a project without a `program`

- A project without a `program` and with at least one `[IecExport]` type is a library. `P 0` is not generated, the cycle belongs to the configuration of tasks in Mosaic; `P 58` sets globals, offsets and the revision.
- The depth is counted from `Takt()` of the exported type with one more level. Takt does not know how many levels ST adds above it, so TK4018 warns.
- In a library `iecPrograms` are an error (TK0100), web overviews TK5012. An exported type may run in one task only, because the parameter blocks are static.

### D-058 Required settings of the Mosaic project

If the program publishes something, both `check` and `build` read the `.PLC` of the project and warn with TK0101 when required options are missing. `mosaicProject` gives the project, otherwise the folder above `ioConfig`. Takt does not write to a Mosaic project; the exceptions are folders listed explicitly in `export` (D-092, D-095).

| Key in `.PLC`, section `[filesystem]` | Value | Why |
| --- | --- | --- |
| `genpub` | 1 | required: the HA integration and the web read `.pub` with addresses |
| `genpuxver`, `puxutf8` | 3, 1 | recommended: structures with offsets and the direction `PUBLIC_OUT` |
| `geniecexp` | 1 | recommended: IEC declarations |
| `autofiletransfer`, `sendpub`, `sendpux`, `sendexp` | 1 | recommended: the files are sent to the PLC; a `shortedsend` part may have 8 characters at most |

## Events and groups

### D-059 Static event bindings through references and interfaces

The path of an `on` handler may go through `ref` members including interfaces and arrays with a constant index. The compiler replaces it with the path of the owned instance (`ConnectEventHandlers`), so neither the IR nor the dependency graph gets a new form. Only the component itself may `emit`. There are no handlers inside a `type`.

**Condition of correctness:** a reference is bound once, in a static initializer. If rebinding at run time were allowed, event bindings would have to be designed again.

### D-060 Group operations and composition of groups

- `[Aggregate(…)]` only on interface methods and only `any`, `all`, `min`, `max`, `sum`. `none`, `count` and `avg` would mean something else over a nested group than over its elements.
- The conversion of an array to an interface creates a synthetic adapter without data; its `this` is the address of the storage of the array. The bodies of the methods are the same nodes as in a group call.
- An integer `sum` overflows like `+`. Real `min` and `max` return NaN if any element is NaN, so they always go through all of them.
- The same instance twice in one group registration is an error (TK2050).
- A call through an empty bound array (`parts = []`) has no target and does not count as recursion (D-120).

## Optimization and the shape of the code

### D-061 Uncalled code, identities and members of the Y frame

- Unreachable functions and methods are not issued. Data, layout, `dump-ir` and the dependency graph do not change. The roots are `P 0`, `P 58` and all methods of types with `[IecExport]`.
- Neutral operands are left out only for `int`, `uint` and `bool`, and only when the other operand remains.
- Methods of a type and temporary variables whose lifetimes do not overlap share members of the frame.
- `LINK` ends after the last member the method uses; scalars stand before strings. MosaicL computes the size of a part of the frame from the helper structure `<POU>__frame<n>__`, because a mistake in our own computation would mean a write outside the frame.
- The compiler does not watch the sum of frames along a call path. [Open point](../../docs/developers/open-points.md#system-stack)

### D-062 Comparison of real numbers with NaN

- `realComparisons` in `.taktproj`: `ieee` (default) gives `false` with NaN for all comparisons except `!=`, `platform` uses the same instructions as ST.
- In the mode `ieee`, `a > b` compiles as `b < a` and `a >= b` as `b <= a`.
- `<=` is `LTF` + `LD %S0.0` + `OR` on F2, `GTF` + `NEG` on K and L. The difference is necessary: the new F2 simulator returns `false` for `GTF` with NaN, a real CP-1001 `true`.
- K and L get code by a real CP-1001, not by the built-in simulator, which behaves differently with NaN (D-083). Tests in it only print such differences (`SIMDIFF`).
- Constant expressions are always evaluated by IEEE 754.

### D-063 Omitted default values are not written at a call

The parameter block holds the default value and the called method restores it before it returns; a reentrant method and an interface implementation restore it right after copying the parameters. It concerns only parameters that some call omits. `TaktParameterDefaults` sets the values at the beginning of `P 58` and of every `P 0`, because it is not certain that `P 58` runs after an online change. A library has no `P 0`, so it writes all arguments.

### D-064 Arguments without a stack bank of their own

`NXT`/`PRV` around the write of arguments is left out when nothing waits in the bank. It stays inside string building and for the operand of a negative `float`. The flag “nothing waits” may be set only at the beginning of a statement or for the first operand.

### D-065 Inputs of IEC blocks are written directly

A helper variable for an input is created only when the result would change without it: a later input calls something, or the value reads the same instance. String inputs are copied in advance.

### D-066 `rising()` as the instruction `LETX`

The detector has one state bit that starts with the value `true` after a reset too, so that the first sample does not give an edge. The result is always stored in a variable, because `LETX` changes state and the expression must not be repeated or moved. `LETX` is an undocumented instruction that ST uses for `R_EDGE`. `falling`, `changed` and `prev` still have two slots.

### D-067 A temporary value used at once as a whole

An assignment `t = V` is joined with the statement right after it that uses the whole `t`, only if `t` occurs nowhere else and the types are the same. An array element and a reference as a target are not joined.

### D-068 The address of an array element in a helper variable

The address of the target `a[i] = v` is computed in advance only when the value calls something or needs statements of its own. Otherwise the value is evaluated first. It can be noticed only when both indexes are out of bounds: the program stops at the other one.

### D-069 A negative jump condition and the NaN test

`NEG` right before a jump is replaced by the opposite jump (`JMD`). NaN in `float` is recognized as `bits & $7FFFFFFF > $7F800000` in an unsigned comparison.

## Cooperation with ST

### D-070 FUNCTION_BLOCK and FUNCTION from the ST sources of the project

The interfaces of blocks and functions are also read from `iecSources` and they are called like library ones. Inputs and outputs of other than elementary types are TK1012 when used.

### D-071 `VAR_IN_OUT` structures of IEC block instances

It is passed by name and with `ref` (`block(data: ref x)`), the type must match and it cannot be omitted (TK4014), because the block would work with the address 0. Mosaic does not know an array written directly in `VAR_IN_OUT`, but it knows a named array type (D-073).

**Mind this:** an instance named like its type in a different letter case crashed MosaicL (`Tally tally;` next to a block with `VAR_IN_OUT`).

### D-072 Mathematical functions

- `sin` to `rad` are one instruction by the type of the argument. An `int` or `uint` variable is TK2067, because it would silently lose precision in `float`. Outside the domain they return NaN without a check.
- `tan` has its own reduction of the angle, because both the instruction and ST return infinity for |x| ≥ π/2. `sin/cos` is not used: for large angles it gave inaccurate results on F2.
- Unlike OSCAT, `deg` and `rad` do not wrap. If `DEG` is in the project as an IEC function, that one is called.
- The compiler computes a constant result and it can differ from the PLC in the last bit; an infinite or NaN one is computed at run time.

### D-073 A named array type from ST as `VAR_IN_OUT`

The alias `NAME : ARRAY[…] OF T` from a `TYPE` block is replaced by the array when the interface is read. An alias of an alias is not looked up.

### D-074 `[Public]` and `[PublicOut]` for a structure and an array

- A whole global of a `struct` or array type can be published. Array elements can have names of their own (`[Public("zal_101", "zal_103")]`) or names from an enumeration (`[Public("root", Names = Enumeration)]`). `[NotPublic]` takes a member out, `[PublicOut]` gives the direction.
- A published structure can be passed as `ref`, because the ST mirror has the same layout as the Takt structure (D-075). A `ref` to an element with a run-time index stays TK9001; access to its members goes through a table of pointers filled in `P 58`.
- Where all members are output only, `{PUBLIC_OUT}` stands at the root and `.pub` shows `PUB_INOUT`. `.pux` carries the real direction.

### D-075 Memory layout, the gate after a Mosaic build and constant offsets

- The rule in `StructLayout.cs`: the order of declaration without alignment, consecutive `bool` members share a byte, every other member starts on a new one. [Sizes and extent of verification](../../docs/developers/platform.md#layout-of-structures-in-memory)
- The rule is measured, not guaranteed. `takt build` therefore writes `<name>.layout.json` and [`takt mosaic-verify`](export-catalog.md) compares it with the map after the build. On a mismatch the program must not be uploaded; constant offsets would write to foreign bytes.
- `constantOffsets` (default `false`) replaces run-time offsets with constants. Run-time ones stay for `word`, `dword`, watched strings, `ref` ports and IEC types.
- An assignment of a published structure with a known address is one block move.

### D-076 A byte buffer as `VAR_IN_OUT` of a library block

A library block with a byte buffer in `VAR_IN_OUT` (for example `TUni_BUFF` from ComLib) gets the address of the first byte. You can pass a `byte` array of at most the declared length, an element of a byte array (`ref rx[n]`, the buffer starts there) or a `string[N]` variable. Another element type or a longer array is TK2001. The caller watches the length from the given element. The language has no byte literal; a string passed through `ref` is enough.

### D-080 Constant arrays in code memory

- `const T[N] name = [ … ];` for `byte` to `uint` and `float`, one-dimensional from zero. The data lie in the code (`#data`) and take neither RAM nor time at the start.
- Only `name[i]` with an index check can be read. A write is TK3014, a `ref` to an element TK3003, the whole array outside indexing TK2108, because in code memory there is nothing to point to.
- There are no local constant arrays and no arrays of `bool`, `string`, `double`, structures or several dimensions (TK2008).

### D-081 `date`, `tod` and `dt` composed from numbers

`date(y, m, d)`, `tod(h, m, s[, ms])` and `dt(…)` compose a value at run time. **An invalid input gives zero** (`@1970-01-01`, `@00:00`), not a clamp to the limits: data from a bus often use `0xFFFF` as “not present” and a clamp would make a valid late date of it. Invalid constants are TK0010. Three functions written in Takt (`Calendar/CalendarRuntime.takt`) implement them; only the called ones get to the program.

### D-082 The time base of a cycle: `Cycle` and `elapsed`

- Time is the millisecond counter `%SL52`. It does not change during a cycle; that is verified on the F2 and K simulators, not on a PLC or in interrupts. `Cycle.Now` therefore reads it directly, without a copy.
- `Cycle.Now` overflows and after 2^31 ms it is negative as `time`. Times are not compared with `<`; `elapsed(start)` measures them, it is exact up to 2^31 ms and then stays at the maximum. It does not distinguish a distance over 2^32 ms from a short one.
- `Cycle.Delta` is zero in the first cycle, `Cycle.Count` is one. Together with `Cycle.First` they need a `program`, in a library they are TK2110. The variables are created only when used.

### D-083 The target L for the CP-1001

- A separate target `L` and the symbol `FOXTROT_L`; `FOXTROT_K` is not defined on it. The call limits are 24 levels, the code is otherwise the same as for K.
- **For comparison with NaN a real CP-1001 decides, not the L simulator.** A real PLC behaves like an older F2, the simulator differently. The targets K and L therefore have no operand tests (D-062). For a physical CP-1000 it is an assumption by the similarity of the series.
- Conversions and arithmetic with infinities and NaN on the CP-1001 differ from IEEE 754. Takt does not even them out. [Table of differences](../../docs/developers/platform.md#real-numbers-nan-and-infinities)

### D-084 Generated ST files in a build through the plugin

`CompileFile` of the plugin may return only xPRO for `.takt`. The generated ST files therefore belong to the Mosaic project and its `.mak`; the hook before the build writes them and returns them in the field `generated`. Mosaic manages `.mak`, Takt only reports a missing or wrongly placed file (TK0100). An unchanged file is not rewritten or listed, otherwise Mosaic would always consider the program not compiled.

### D-085 Hook configuration in the project directory

`takt.automation.json` may lie in the folder of a Mosaic group and of a project. The project one must not contain `projects` and counts paths from its own folder. D-093 decides whether it runs.

### D-086 Native processes of a program

Takt processes are blocks `P n` … `E n` that call methods over the same `__root`. `P 58` runs before the user restart processes. When assigning `[Task]` the compiler skips numbers taken by ST programs and `.mcf`; with a fixed process outside `P 0` it reports a collision. [Rules of the language](language-constructs/L05-program-processes.md)

### D-087 A computed binding of an input port

An input port can be bound to an expression, which is computed at every read. The slot then carries a pointer and a selector: zero means a data address, otherwise the label number of the getter plus one. A port that has a data reference everywhere keeps the original form. The getter is issued before the initializer, because `__indx` requires a backward reference. The `[IecExport]` adapter accepts only data ports (TK5004).

## Common export for the web and Home Assistant

The [export catalog](export-catalog.md) describes the file formats and the command protocol, the [contract specification](takt-contract-specification.md) the notation of contracts. Here are the reasons and the conditions that correctness stands on.

### D-088 One export model for the web and Home Assistant

The type determines the kind of component and the properties, the instance the choice of targets. Properties are written on a property, not on a field; the compiler recognizes a getter `get => field` as direct storage, but a command always goes through the setter. A property outside the profile is an error. A type without a selected instance generates nothing.

### D-089 The `split` strategy: segments, wrappers and the change mark

- Published values lie in one global `TaktExport` by segments. A segment has an eight-byte header with a change mark and after it data without gaps. A member `get => field` lies directly in the export cell, the others are copied at the end of the cycle in `P 64`.
- The mark grows by periods and follows the PLC clock. **Reason:** the original start from `%SL52` repeated after a cold restart, so a client could see a known mark with different data. With the clock, the start after a restart lies behind all earlier marks.
- Moving the clock back breaks this property. [Open point](../../docs/developers/open-points.md#export-web-a-home-assistant)
- A segment over 65,535 B is TK5018, over 8,192 B the warning TK5019 because of the limit of a web page.

### D-090 Commands through a mailbox and a common dispatcher

The first version of the protocol, where the web and HA had one mailbox each, is replaced by [protocol 2](export-catalog.md#command-protocol-2). This still holds:

- A client never writes a state cell, that would bypass the setter. The exceptions are commands for which the compiler allowed a direct write (D-106, D-107).
- The handler runs at the beginning of `P 0`, so both the program and the export see the result in the same cycle. All parameters are verified in advance, an invalid command calls nothing.
- After each command the mailbox is emptied and the arguments are NaN, after the start too. **Reason:** the web server silently skips a field that cannot be converted; an old value would otherwise be used as a new one.
- There is no checksum: one POST is written as a whole between two cycles (300 trials on the CP-1001).
- The mailbox is not a security boundary. The web server also writes an address that is not on the page.

### D-091 The `full` strategy: an instance as a block in a segment

The client reads a whole stored instance. The exported declaration is moved to the segment and its owner accesses it through a pointer; the code of the methods does not change. Properties without storage in the block (computed, from a port, `[Public]`) are copied to cells after the block.

- `Segment` on a property is TK5014, a type without a verifiable layout TK5020.
- Pointer bytes in the block are addresses; a client must not interpret them. The block contains internal fields too, so no secret data may be in it.

**Rejected:** a copy of the instance every cycle (needless work) and a header directly in the parent (instances from different parents would not share a segment).

### D-092 The catalog and the gate after a Mosaic build

- `<name>.export.json` separates the permanent identity of devices from the addresses and command numbers of one build.
- After a build `takt mosaic-verify` verifies the layout, the revision and the map, fills in the addresses and writes the files for the web and HA. On an error it deletes them so that a client does not get addresses of another program (TK5021).
- TaktAutomation runs the gate by itself by the result of `mosaic-frontend` (`afterBuild`), before the hooks of the project. It therefore cannot be forgotten in the configuration.
- The gate does not catch an upload from the Mosaic window directly to the PLC. Then only the revision check protects the client.
- Writing to `webDirectory` is an explicit exception from the rule that Takt does not write to a Mosaic project.

### D-125 The program revision without a listing

- Only MosaicL writes the listing `.lst`. Without it `takt mosaic-verify` reads the build number from the sources that Mosaic compiled (`Sysgen/*.mas`). Another revision than in the catalog is TK5021.
- The newest file with a number decides. The names contain a number that changes with the list of sources, so a file of an earlier compilation can stay in the folder.
- The program `.prg` is searched for the same number. If it is missing there, the gate prints a note and does not fail.
- If there is no number to compare, the gate prints that it did not check the revision, as before.

**Why:** an incremental compilation in Mosaic can keep the generated source of an earlier build: after a change of logic in another file than the first one, Mosaic created a new `.map` and `.prg` with the old logic, the gate passed and the catalog got a revision that the program does not have.

**Rejected:** skipping the `.mas` files older than the build of Takt, because exactly these show the kept source. An error for a number missing in `.prg`. The format is not documented, so a new version of Mosaic could stop correct builds.

**Verified** in Mosaic 2026.1: L by builds in the window, K on the files of a full build.

### D-093 Allowed folders instead of approving the hook configuration

A hook runs only when its configuration, the folder of the configuration and the project folder lie under one of `hooks.allowedRoots` in `settings.json`. Real paths are compared after links are resolved. The default list is empty and a configuration outside it stops the build. The list is separate from `mcp.allowedRoots`, because running a hook and letting an agent change Mosaic are different risks. The earlier approval by SHA-256 had to be repeated after each edit.

### D-094 Rules for export clients

- **A missing revision field means another build**, the same as another value. The name of the field contains the address, so after a change of the layout an old page does not get it at all. The client then decodes nothing and sends nothing.
- After its own command the client reads the state again even with the same mark, because the mark grows only at the end of the period.
- An uncertain command is not repeated; the client reports an uncertain result.
- Nothing in the export is retentive. A restart changes neither the revision nor the identity of the program.

### D-095 The Home Assistant catalog in the PLC

With `haDirectory` the gate saves the catalog as `ENTITIES.JSN` and possibly `VAR.PUB`, Mosaic sends them to the PLC and the integration downloads them from there. The user thus enters only the address of the PLC, and after a program upload the entities refresh by themselves. The names are 8.3, because the CP-1001 rejects a longer extension. A missing or older `.pub` is an error of the gate.

### D-096 An optional trailing comma

One comma may follow the last item of a nonempty list if the grammar determines the end of the list. It applies to arguments and indexes, not to brackets around an expression or `..`.

### D-097 The target decides division by zero at run time

For integer and real division by zero Takt generates neither a check nor a substitute value. The result is a property of the platform and a program should not rely on it. [Measured values](../../docs/developers/platform.md#integer-division) A constant divisor of zero is TK2022. `int.MinValue / -1` ends the F2 simulator; whether Takt should handle it is [open](../../docs/developers/open-points.md#language-and-compiler).

### D-098 Unary minus, the common type and narrow intermediate results

- `-byte` and `-ushort` are `int`, `-uint` is TK2003. A negative integer **constant** always has the type `int`, otherwise `-2147483648` could not be written.
- The common type of two numbers is one of them. The smallest common supertype is not looked for (`short` and `ushort` is TK2002). For two constants that fit the type of the other one, the wider type wins, at equal width the signed type.
- An operand of a bitwise operator is taken in the width of its type. The intermediate result `(a - b)` of two `byte` values is therefore narrowed to `byte` before `>>`.

### D-099 `[Expose]` at the initializer of an instance

The attribute can be written before the `{ … }` of an array element or a nested component. `Id` is required, because the identity must not depend on the index: moving a row in a table would change the entity in Home Assistant. Only `Expose`, `Split`, `Fast` and `Slow` are allowed; the strategy `full` is not available here.

### D-100 `Clients` of an entity

`Clients = "web"` or `"ha"` limits a whole entity. The PLC itself rejects a command from another mailbox. Only a part of an entity cannot be limited: instead the type offers a companion entity (the state as a `[Sensor]`, turning off as a `[Button]`), so that HA gets only entities it can serve as a whole.

### D-101 Compact `TKBIND.JS`

The web server sends about 120 kB/s without compression, so the bindings are written economically by default; `"webBindings": "full"` serves for debugging. The small `TKREV.JS` is always read without a cache. D-107 determines the cache key.

### D-102 Gzip for web files

The server does not compress, so the gate also writes `.GZ` versions, which the browser unpacks through `DecompressionStream`. The `.JS` files stay as a fallback. The output is deterministic.

### D-103 Common code for commands of array elements

Commands of neighbouring elements that differ only by the index have one code with the element computed from the command number. Neither the command numbers nor the protocol change. A gap in the array, another client or other limits end the block.

### D-104 Getters inlined into the export

With O05 on, a small getter is inlined into the export. A getter with branching, state or a call is still called.

### D-105 Values from Home Assistant in one write

`[Input]` fields lie one after another in the segment and the counter `[InputMark]` after them. HA writes them in one request (246 B at most) without the mailbox. Before that it verifies RUN, `TaktRevision` and the identity of the upload `S70..S73`: the revision is computed from the sources, but Mosaic assigns the addresses. The integration checks the range, the PLC does not. On the CP-1001 none of 17,764 writes was torn.

### D-106 Common commands from Home Assistant by a direct write

- HA writes directly a command that only assigns constants or parameters to fixed contiguous addresses. The compiler decides. A condition, call, computation, text or group stays with the dispatcher. `[Checked]` forces the dispatcher.
- The integration checks the range and type. The check before a write is as in D-105, an uncertain write is not repeated.

### D-107 Common commands from the web by a direct write

- Before a write the page verifies RUN, the revision and the identity of the upload in `TKRUN.XML`. After a change it writes nothing and reloads.
- `TKBIND.JS` is cached by the fingerprint of its contents, not by the revision, because the same revision can have other addresses.
- The dispatcher knows only commands that at least one client cannot write directly. A command without an address is therefore a build error, not a silent return to the mailbox. The HA catalog has version 3.
- **Remaining risk:** there is a short gap between the check and the write. The program and the web are therefore uploaded together.

### D-108 Common initialization of instances and a single export clock

- O15: one routine of the type initializes array elements with the same bindings; it gets differing values on the stack (seven at most). The order bindings → initialization of the type → declaration is kept; where it would matter, the element is not shared.
- The routine is another call level. If the program would exceed the limit, it is compiled without O15.
- A table of addresses in the code is rejected: `__offset` and `__indx` do not say in which area a symbol lies.

### D-109 Common timer routines and needless loads

- O16: one routine for `hold` and one for `duration`, the state passed by address. It stays in place for a single use, for a type with more than 16 instances, in an `[IecExport]` type and near the call limit.
- O12: `WR` does not remove the value from the stack, so it does not have to be loaded again. **A kept value is an operand**: another operand with the same constant has to be loaded. The first version made this mistake for `x = k; if (x == k)`.
- Every label costs about 4 B, even an unused one.

### D-110 Zero memory after the start and a smaller export

- Non-retentive memory is zero after both a cold and a warm restart, so hidden state with the value zero is not initialized. The exceptions are types that IEC code can create as retentive or temporary.
- A scalar member of a global structure that the export only copies can lie directly in the export. The structure must then not be used as a whole anywhere.
- Bindings of an element to the export are computed from one address, because export members lie without gaps (D-075).

### D-111 The web for the PLC is packed during a build in Mosaic

With `"web"` and `webDirectory` the gate `mosaic-verify` packs the web. A separate command was always one step behind, because Mosaic builds the program again before an upload. A web that cannot be packed stops the deployment (TK5021). The browser runtime is a part of the compiler; after its change `TaktWeb/runtime/build-runtime.mjs` has to be run, otherwise the build of the compiler ends with an error.

## Rules refined by compiler tests

### D-112 JSON and strings

- An input of `json.parse`, `tryGet` and `deserialize` that was truncated to 255 B while it was composed gives `Capacity`. Earlier, reading a truncated text could succeed.
- `string(text)` keeps a JSON template and the loss flag. A bare `$` at the beginning of a path is TK2082, because in JSONPath it means the root.
- The other rules are in the [description of JSON](language-constructs/json.md) and of [strings](language-constructs/strings.md).

### D-113 Comparison of constant strings

A comparison of two constant strings is a constant expression. The order is by bytes in Windows-1250 or the chosen encoding, so the same as at run time.

### D-114 Compile-time constructs

- `nameof`, `sizeof` and `countof` see members regardless of the order of declaration, and a member has priority over the same name from outside. A simple name in the bound of an array sees only members declared earlier. A circular dependency is TK2113.
- An alias of a range of bits (`alias Mode = status[4..7];`) is for reading and writing.
- The first part of a qualified name is looked up from the inner namespace and the nearest match applies. In an inactive part of the preprocessor only conditions and pairing are checked.

### D-115 The language of the web and of the Web Designer

- The optional key `language` in `site.json` (`"cs"`, `"en"`) sets the language of messages, numbers and dates of the web. The author of the web decides, not the browser of a visitor, because the names and texts of the pages are in one language too. The Designer writes the key to every new web. A web without the key was created before it was introduced and stays Czech.
- The Web Designer has a language of its own, independent of it. It writes the texts it puts into the web in the language of the web.
- The source language is English: the English text in the code and in `schema.json` is the key of the translation and Czech is the translation. A missing translation shows as an English sentence, not as an empty place; a test watches the completeness. An unknown language means English.

### D-116 The language of TaktAutomation and TaktBridge

- The source language is English, the same as in the Web Designer (D-115): the English text in the code is the key and Czech is the translation.
- `TAKT_AUTOMATION_LANGUAGE` sets the language, then `language` in `settings.json`, then the language of Windows. The hook host, the CLI and Bridge read the same, so that the Mosaic panel does not mix languages. An invalid value must not stop a build, only `doctor` reports it.
- Descriptions of the MCP tools are in English only, because an agent reads them. Names of Mosaic items and windows are taken exactly from its resources.
- Error codes, JSON fields and reasons do not change with the language.

### D-117 The language of the handbook

- The source of the handbook is English and has the addresses in the root of the web, Czech is a translation under `/cs/`. A fingerprint of the English chapter in `translations.json` watches that they match. The same applies to the tools (D-115, D-116).
- The slugs stayed the same in both languages, because they are permanent identifiers. A link to a chapter published before the change therefore still works, it only opens the English version.
- The offline edition, the print and the index `generated/temata.json` do not change file names. The index without a prefix is English, the Czech one is in `generated/cs/`.

### D-118 The language of the examples

- The examples in `examples/` are in English only: folders, files, identifiers, displayed names, comments and README files. The Czech handbook explains them in Czech. A second set of examples would have to be maintained and tested separately.
- A source inserted in the handbook exists once. The English comment is the key and a Czech chapter replaces it from `docs-web/scripts/cs-texts.json`; a missing translation stops the build. The code is the same in both languages.
- The identifiers of entities and the web changed in the examples too. Who has already uploaded an example to a PLC and Home Assistant will see new entities after uploading the new version and removes the old ones by hand.
- Comments that Mosaic itself writes to `.mak` and `CONFIG.XML` in the language of its installation and the test programs in `TaktCompiler/tests` stay unchanged.

### D-119 The language of the documentation for developers

- The rules in `AGENTS.md`, the documentation for developers, the decisions, the change logs and the comments in the sources and scripts are in English only. A second language version would have to be kept in step by hand and nothing would check it. Users have the handbook, the user interfaces and the README files in Czech (D-115 to D-118).
- File names and headings of these documents are English too. The names of the handbook chapters stay, because they are permanent addresses (D-117), and so does `xpro-backend-plan.md`, which every generated file mentions.
- Test data, texts of the Mosaic user interface and tests of Czech behaviour are not translated.

## Trees of instances

### D-120 Recursion over a tree of instances

- A method may call itself, directly or indirectly, in other instances if the calls between the bound instances form no cycle. The typical use is `ref Node[] children` with `children = []` in a leaf. References are bound statically (D-059), so the compiler knows the depth and TK4010 applies to it.
- Recursion in the same instance, recursive functions and every cycle of instances stay TK4009, even if a condition limits them at run time.
- For a cycle through references, TK4009 also gives the path of the instances (`through instances P.a.C -> P.b.C -> P.a.C`). The same cycle in several instances is one error.
- A node reachable along several paths is called once for each of them.

**Why:** a check of the types alone would reject every tree, because a node has references to its own type. The generated code needs nothing special, because methods on a cycle of the type call graph already save their parameters (D-004).

**Rejected:** general recursion with a limit of depth needs a rule for exceeding it at run time and does not limit the number of calls. A conversion to iteration with an explicit stack was about three times slower in the simulators than a loop over indices and had the largest code. Expanding a tree into direct code remains a possible optimization.

**Verified** in the F2 simulator (`tests/verify/Tree.takt`). The same program ran in the K and L simulators with an experimental build of the same change. Not verified on a real PLC.

## Names

### D-121 The name of the integration for Home Assistant

- The integration is named **Takt**, its domain is `takt` and its package `takt-homeassistant-<version>.zip`.
- The `unique_id` of the entities does not contain the domain.

**Why:** the integration reads the catalog that the Takt compiler creates, so it belongs to Takt. The name Foxtrot alone would promise support of every PLC and could look like a product of Teco.

### D-124 No names of Teco products in the names of components

- The components are named **TaktAutomation**, **TaktBridge**, **TaktWeb** and **TaktHA**. The programs, the package, the folder of the settings, the pipe, the address in the handbook and the project file `takt.automation.json` follow these names.
- The names Mosaic, Tecomat and Foxtrot stay where they only say what a tool works with: the command `takt mosaic-verify`, the MCP tools `mosaic_*`, the variables `MOSAIC_HOOK_*`, the symbols `FOXTROT_2`, `FOXTROT_K` and `FOXTROT_L`, the setting with the folder of Mosaic, the internal libraries `Mosaic.Client` and `Takt.Interop.Mosaic`.

**Why:** a component named after a product of Teco could look like a product of Teco (as in D-121 and D-122).

## Editor

### D-122 One extension for VS Code

- One extension, **Takt Workbench** (`takt-workbench`), works with Mosaic projects without Takt, with Takt in Mosaic and with Takt alone. Which functions appear follows from the contents of the workspace, not from a setting; a missing tool limits only what needs it.
- The names of commands, settings (`taktWorkbench`), tasks (`plc`) and languages are in one place (`src/core/ids.ts` and `package.json`). D-123 sets the publisher and the licence.
- Work with Mosaic, simulators and PLCs goes only through TaktAutomation; MosaicL is a fallback for F2 projects without Takt and hooks. A real PLC is uploaded to, stopped or started only after a modal confirmation of the address, type, mode and what will happen, and the extension never changes the list of allowed addresses.
- One module owns all diagnostics. An error has one message no matter how many tools report it, and the message of a build ends when its line is edited or the live analysis no longer reports it.
- One module owns the connection to Mosaic and remembers which build runs where. Online values and debugging will be a module of their own, because reading must work without Mosaic; nothing is prepared for them in advance.

**Why:** two extensions, one for Mosaic and one for Takt, would need two installations and two sets of settings, have different commands for a build and show the same error twice, because neither knows what the other reports. Mosaic, Teco and Foxtrot are names of others, so the extension carries the name of this project (as in D-121).

**Rejected:** a third shared extension or an extension pack keeps the separate settings and the duplicate messages. Calling Teco's `VSC2M` for HALT, RUN and the upload to other central units would be a second way to a PLC without the checks of TaktAutomation; HALT and RUN are therefore commands of TaktAutomation.

## Licence and publisher

### D-123 Licence and publisher

- The whole project is under the **Apache License 2.0**. The copyright holder is Juraj Rojko.
- An additional permission ([LICENSE-EXCEPTION.md](../../LICENSE-EXCEPTION.md)) lets users treat generated output as their own, including the inserted parts of Takt. It also covers the folder `examples` and the samples in the handbook; the text of the handbook stays under the Apache License.
- The licence does not apply to the .NET runtime in the released `takt.exe`. [NOTICE](../../NOTICE) states the terms that its recipient accepts.
- The VS Code extension keeps the name **Takt Workbench** (`takt-workbench`) and has the publisher `takt-lang`. The vendor in the properties of the programs is Takt.

**Why:** the compiler inserts its own runtime code (JSON, calendar, mathematics, web pages) into the programs of users, so a licence without an exception would put conditions on them. Examples and samples are meant to be copied into the projects of users, where the conditions would be just as unwanted. Apache 2.0 allows commercial use, has a patent grant and gives no rights to the name of the project. The publisher carries the name of the project and not of a person or of products of others, and Marketplace does not allow its identifier to be changed.

**Rejected:** MIT says nothing about patents and names. MPL 2.0 and GPL would need a wider exception for generated programs, and GPL could conflict with the Microsoft terms for .NET in `takt.exe`.
