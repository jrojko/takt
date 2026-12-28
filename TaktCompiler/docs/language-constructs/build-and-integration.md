# Build, preprocessor and integration

[← Overview of language constructs and proposals](README.md)

## Current implementation

| ID | Construct | State | Implemented | Remaining |
|---|---|---|---|---|
| [P01](#p01) | `#if`, `#elif`, `#else`, `#endif` | Implemented |  | — |
| [P02](#p02) | `#define`, `#undef`, project and built-in symbols | Implemented |  | — |
| [P03](#p03) | `#error`, `#warning` | Implemented |  | — |
| [P04](#p04) | `#region`, `#endregion` | Implemented |  | — |
| [P05](#p05) | `[Conditional(...)]` – conditional method calls | Implemented |  | Run-time verification. Events, calls through an interface and methods called automatically are out of scope and are reported. |
| [P06](#p06) | The project `.taktproj` and the choice of the target | Implemented |  | — |
| [P07](#p07) | Import of `.mlb` libraries and IEC name bindings | Implemented |  | — |
| [P08](#p08) | Calls of IEC functions and `VAR_IN_OUT` parameters | Implemented |  | — |
| [P09](#p09) | Instances and calls of IEC function blocks | Implemented |  | — |
| [P10](#p10) | IEC globals, symbol catalog and `extern` | Implemented |  | — |
| [P11](#p11) | IEC structures, arrays and type mapping | Implemented |  | — |
| [P12](#p12) | I/O symbols `IO` from IOConfigurator and the catalog | Implemented |  | — |
| [P13](#p13) | `[IecExport]` – adapter of a Takt component for ST | Implemented |  | — |
| [P14](#p14) | Mixed Takt/ST cycle and initialization of ST programs | Implemented |  | — |
| [P15](#p15) | Takt library without a root `program` | Implemented |  | — |
| [P16](#p16) | `[Public]` – publishing a Mosaic symbol | Implemented |  | — |
| [P17](#p17) | `[PublicApi]` – export for the Teco API | Implemented |  | — |
| [P18](#p18) | `[HaLight]` – light entity | Implemented |  | — |
| [P19](#p19) | Web overviews `webViews` | Implemented |  | — |
| [P20](#p20) | Check of the Mosaic settings for publishing | Implemented |  | — |
| [P21](#p21) | `[HaSwitch]` – switch entity | Implemented |  | — |
| [P22](#p22) | `[HaButton]` – button entity | Implemented |  | — |
| [P23](#p23) | `[HaBinarySensor]` – binary sensor | Implemented |  | — |
| [P24](#p24) | `[HaSensor]` – numeric or text sensor | Implemented |  | — |
| [P25](#p25) | `TaktRevision` – match of the build and the metadata | Implemented |  | — |
| [P26](#p26) | `[Device]`, `[Status]`, `[Control]`, `[Command]` – properties and commands of a component for the web and HA | Verified |  | Deferred: CRC and a counter of captured changes instead of the mark with a period, bit packing across instances. Not verified: the change to daylight saving time, separate `ExportSplit`/`ExportCommands`/`ExportFull` on K. Open decisions: `full` without the members that are not exported. |
| [P27](#p27) | `[Web]` and the profile binding `[HaLight]`/`[HaCover]` on an instance | Verified |  | Not verified: upload to K through the GUI and variants B on K. Open decision: a mailbox per web session. |

## Proposals P

The examples in this part keep the original proposed syntax. The supported form and the scope are in the table and at the individual items.

<a id="p01"></a>

### P01 – Conditional compilation

**Supported behaviour.** The compiler processes nested directives `#if`, `#elif`, `#else` and `#endif` at the beginning of a line after optional indentation. The conditions use symbols, `true`, `false`, `!`, `==`, `!=`, `&&`, `||` and parentheses. Inactive source may contain invalid Takt, but the structure and the conditions of the directives must be valid. The compiler replaces the inactive text with spaces, so that diagnostics use the original positions.

**Difficulty:** 2 · **Usefulness:** 5

**Reason:** to disable a piece of code quickly, declarations included, without commenting it out by hand; configuration of simulation, testing and the production version.

```csharp
#if false
    irrigation.Takt();
    sauna.Takt();
#endif

#if SIMULATION && !RELEASE
    SimulateInputs();
#elif DEBUG
    TraceInputs();
#else
    ReadInputs();
#endif
```

**Implementation.** A stack of nested conditions tracks the active branch and the previous selection. In active code the preprocessor respects comments and literals. In a trusted workspace, VS Code dims inactive source, including unsaved edits, through the same preprocessor. It takes the symbols and the target platform from the saved project that includes the file. A separate file uses the default target F2. If more projects include the file, it stays displayed without dimming. [Editor](../../../docs/developers/vscode.md#takt-in-the-editor).

[Preprocessor](../../src/Takt.Syntax/Parsing/Preprocessor.cs), [test that positions, comments and literals are kept](../../tests/Takt.Tests/Syntax/ParserTests.cs).

<a id="p02"></a>

### P02 – Definition of symbols

**Supported behaviour.** The project key `"defines"` and the repeatable option `--define SYMBOL` set the initial set of symbols of every file. `#define` and `#undef` change only the current file. Symbols are case-sensitive and an undefined symbol means `false`. `TAKT`, `FOXTROT_2`, `FOXTROT_K` and `FOXTROT_L` are reserved. The platform symbol corresponds to the target used, including an override by `--target`.

**Difficulty:** 2 · **Usefulness:** 5

**Reason:** to allow project variants without changes in the source files and to adapt the code to the target PLC.

```csharp
#define LOCAL_TRACE
#undef LOCAL_TRACE

#if FOXTROT_2 && MQTT
    mqtt.Takt();
#endif
```

```json
{
  "defines": ["DEBUG", "MQTT", "WEATHER_STATION"]
}
```

**Implementation:** a set of case-sensitive symbols, project and CLI definitions as an input of the preprocessor. Recommended model: `#define`/`#undef` are effective in the current file, project symbols are the default for every file. A symbol that does not exist is `false`. Define built-in symbols, for example `TAKT`, `FOXTROT_1`, `FOXTROT_2`, `SIMULATOR`, only from verified information about the build, not from an assumption; decide which are reserved. `DEBUG`/`RELEASE` represent the build configuration, not necessarily the state of the PLC. No text macros and no `#include`.

[Preprocessor](../../src/Takt.Syntax/Parsing/Preprocessor.cs), [project model](../../src/Takt.Compiler/Project/TaktProject.cs), [test of the configuration of symbols and the target](../../tests/Takt.Tests/Cli/CliTests.cs).

<a id="p03"></a>

### P03 – Diagnostic directives

**Supported behaviour.** An active `#error` creates the error TK0014, an active `#warning` creates the warning TK0015. Inactive diagnostic directives are ignored.

**Difficulty:** 1 · **Usefulness:** 4

**Reason:** to check combinations of build configurations that are not allowed and to point out a non-standard mode.

```csharp
#if MQTT && ESPNET && EXCLUSIVE_TRANSPORT
    #error Select only one transport.
#endif

#if SIMULATION
    #warning Simulation build.
#endif
```

**Implementation:** an active directive creates a standard error or warning with a position in the source file; in an inactive branch it is ignored. Connect it to the existing diagnostics of Mosaic and VS Code.

[Preprocessor](../../src/Takt.Syntax/Parsing/Preprocessor.cs), [tests of active and inactive diagnostics](../../tests/Takt.Tests/Syntax/ParserTests.cs).

<a id="p04"></a>

### P04 – Source code regions

**Difficulty:** 1 · **Usefulness:** 2

**Reason:** organization of extensive declarations and support for folding in the editor.

```csharp
#region Ground floor
Light kitchen;
Light livingRoom;
#endregion
```

**Implementation.** The compiler leaves the directives out before parsing and keeps the source positions. VS Code takes care of pairing the line marks for folding. The earlier form in a comment works too, for example `// #region` and `// #endregion`. [Folding configuration](../../../TaktWorkbench/syntaxes/takt.language.json).

[Preprocessor](../../src/Takt.Syntax/Parsing/Preprocessor.cs), [test of regions in active code and literals](../../tests/Takt.Tests/Syntax/ParserTests.cs).

<a id="p05"></a>

### P05 – Conditional method calls (`Conditional`)

**Difficulty:** 2–3 · **Usefulness:** 3

**Reason:** diagnostic code can be called in the usual way without repeated `#if` blocks.

**Supported behaviour.** The attribute requires a single positional build symbol and a `void` target: a free function or an ordinary method of a component (`type` and `program`), called on a single instance or over an array of instances. The call is left out according to the state of the symbol at the position of the caller. The body and the arguments remain type-checked. The compiler creates a node of an omitted call, which is not lowered to a real call nor to the state of its arguments; the evaluation of the receiver is left out too (for example the index in `items[Next()].Trace()`). [Check of the attribute and the symbol](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Attributes.cs), [analysis of the call](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [tests of the output and diagnostics](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [tests of component methods](../../tests/Takt.Tests/Semantics/ConditionalMethodTests.cs).

**Out of scope** (TK5002 with the reason), because they would need semantics of their own:

- events and their handlers,
- interface methods and component methods that implement an interface method (a call through the interface would always run),
- methods called automatically: `Takt`, `[Startup]`, `[CycleStart]` and `[CycleEnd]`.

```csharp
[Conditional(DEBUG)]
void Trace(int code) { /* ... */ }

void Takt()
{
    Control();
    Trace(42);
}
```

**Follow-up proposal:** events and indirect calls would need separate semantics. Removal of a declaration with no other uses is solved by O03.

<a id="p06"></a>

### P06 – The project `.taktproj` and the choice of the target

**Difficulty:** 2 · **Usefulness:** 5

The project JSON determines the files and globs of the sources, the target `F2` or `K`, the output and the inputs of the integration (`libraries`, `libraryPaths`, `symbols`, `defines`, `realComparisons`, `optimizations`, `iecSources`, `iecPrograms`, `ioConfig`, `webViews`, `mosaicProject`, `homeAssistant`). Relative paths are evaluated against the project file. The default target is `F2` and the default output is `out`. `realComparisons` (`ieee`, the default, or `platform`) determines the behaviour of [comparisons of real numbers with NaN](../../../docs-web/src/content/docs/reference/platformy-plc.md). `optimizations` is a list of the optional passes `O02`, `O05`, `O06`, `O07`, `O08`, `O09`, `O11`, `O12`, `O15` and `O16`; without the key or with `[]` only the basic optimizations stay on. See [optional passes](optimizations.md#optional-passes). `--target` also changes the platform symbol of the preprocessor. `check` checks the project and the semantics, some checks of the xPRO profile run only in `build`.

Example `{"name":"House","target":"K","sources":["src/**/*.takt"],"output":"out"}`. [Project model](../../src/Takt.Compiler/Project/TaktProject.cs), [project loading](../../src/Takt.Interop.Mosaic/ProjectLoader.cs), [CLI](../../src/Takt.Cli/Program.cs), [CLI tests](../../tests/Takt.Tests/Cli/CliTests.cs).

<a id="p07"></a>

### P07 – Import of `.mlb` libraries and IEC name bindings

**Difficulty:** 2–3 · **Usefulness:** 5

The project key `libraries` or the CLI option `--lib` attaches a Mosaic library. The compiler reads the ST declarations from a Windows-1250 `.mlb`, builds a catalog of functions, blocks and structures and passes references to the libraries to the build. For example `StdLib.TON timer;` resolves the block through the library qualifier and `ton timer;` selects from the flat IEC namespace. IEC names are compared without regard to case and culture. An unqualified Takt symbol takes precedence over IEC, several IEC candidates lead to an ambiguity diagnostic. Names of inputs equal to a Takt keyword can be written in capitals, for example `IN:`.

[Library reader](../../src/Takt.Interop.Mosaic/MlbReader.cs), [library lookup](../../src/Takt.Interop.Mosaic/ProjectLoader.cs), [IEC namespace](../../src/Takt.Compiler/Binding/IecScope.cs), [semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [CLI tests](../../tests/Takt.Tests/Cli/CliTests.cs).

<a id="p08"></a>

### P08 – Calls of IEC functions and `VAR_IN_OUT` parameters

**Difficulty:** 2–3 · **Usefulness:** 5

An IEC function takes all inputs by position or all by name `parameter: expression`. Every input is given once, without implicit default values. `VAR_IN_OUT` requires a positional `ref` with a writable place of exactly the same type, including the capacity of a string. The function maps the return value and the parameters to elementary types including `STRING[N]`. The arguments are captured in the order of writing and the backend fills the slots of the instance, passes the real addresses for `ref` and performs `CAL`.

For example `int length = STRING_TO_UPPER(ref text);` with `string[80] text` and the matching ConvertLib. [Binding of arguments](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [lowering to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [xPRO](../../src/Takt.Backend.XPro/XProEmitter.cs), [tests of the order and diagnostics](../../tests/Takt.Tests/CodeGen/CompilerReviewTests.cs), [integration example](../../tests/verify/Strings.takt).

<a id="p09"></a>

### P09 – Instances and calls of IEC function blocks

**Difficulty:** 3 · **Usefulness:** 5

An IEC FB can be a static member or an element of a one-dimensional array of instances from zero. The call `timers[i](IN: run, PT: 300ms);` writes only the named `VAR_INPUT` inputs that are given, the instance keeps the others. The output `timers[i].Q` is for reading. Supported members have an elementary type. Both the numbers and the choice of the instance can arise at run time. The backend uses the ST layout and the entry `FB_L0`, a possible `__InstanceInit__` is handled in the initialization of the instance. The positions of the inputs and their modes are checked in the binder. For string inputs the lowering to IR uses a special copying path before the scalar inputs are captured, so the tests of the order of scalar inputs do not prove a general order for mixed types.

[Binding of the call](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [initialization](../../src/Takt.Compiler/IR/IrLowering.cs), [lowering of arguments to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [xPRO](../../src/Takt.Backend.XPro/XProEmitter.cs), [tests of a dynamic index](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [tests of the order](../../tests/Takt.Tests/CodeGen/CompilerReviewTests.cs).

<a id="p10"></a>

### P10 – IEC globals, symbol catalog and `extern`

**Difficulty:** 2 · **Usefulness:** 5

IEC globals are read from `VAR_GLOBAL` in `iecSources` or from `globals` in the `symbols` files. They are available directly by name, a write to `VAR_GLOBAL CONSTANT` and to symbols with `read` access is forbidden. `extern bool Alarm;` creates a named Takt declaration bound to an existing IEC global of the same simple name. The type must match including the capacity of a string, for an enum or a nominal scalar it corresponds to the underlying representation. `extern` accepts value types and structures, the declaration of a whole array in this form is limited. xPRO refers to the original symbol without a new allocation. The catalog can determine the name on the PLC separately by `symbol`.

Reading of ST declarations is a selection of the supported declarations, ST itself is compiled by Mosaic. [ST reader](../../src/Takt.Compiler/Iec/StDeclarations.cs), [symbol catalog](../../src/Takt.Interop.Mosaic/SymbolCatalogFile.cs), [binding of declarations](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs), [tests of structures and globals](../../tests/Takt.Tests/Interop/IecStructTests.cs), [semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs).

<a id="p11"></a>

### P11 – IEC structures, arrays and type mapping

**Difficulty:** 2–3 · **Usefulness:** 5

`TYPE TMotor : STRUCT speed : INT; END_STRUCT; END_TYPE` from an ST source or a library is the type `TMotor` in Takt. For example `TMotor copy = motor;` copies the value and `copy.speed` is a `short`. The mapping covers the scalars BOOL, SINT, USINT/BYTE, INT, UINT, DINT, UDINT, REAL, LREAL, WORD/DWORD, the time types from [T01](date-and-time.md#t01), `STRING[N]` and, for supported globals, also arrays of values and structures. The catalog maps `ARRAY[lo..hi,...] OF T` to a contiguous row layout. The reader covers declarations of structures and globals with supported types and numeric array bounds. Unsupported members and ST default values of imported structures have a diagnostic. The interface of imported functions and FB ports uses a narrower elementary mapping.

[Import of declarations](../../src/Takt.Compiler/Iec/StDeclarations.cs), [IEC mapping](../../src/Takt.Compiler/Binding/IecScope.cs), [types](../../src/Takt.Compiler/Symbols/Symbols.cs), [import tests](../../tests/Takt.Tests/Interop/IecStructTests.cs), [integration scenario of structures](../../tests/Integration/test_structs.py).

<a id="p12"></a>

### P12 – I/O symbols `IO` from IOConfigurator and the catalog

**Difficulty:** 2–3 · **Usefulness:** 5

`"ioConfig": "../House/IOConfigurator"` imports aliases such as `IO.Button`, the `symbols` catalog can also create multi-level paths `IO.Study.Button`. For example `IO.Light = IO.Button;`. The reader takes the type and the direction from the configuration and the device descriptors. Inputs in the area `#x6000–#x6FFF` and catalog symbols with `read` access are read-only. The compilation uses the Mosaic symbol, the physical address is resolved by the PLC build. Faulty device descriptions are diagnosed and an unsupported type of an alias is reported when it is used.

[IOConfigurator reader](../../src/Takt.Interop.Mosaic/IoConfiguratorReader.cs), [catalog](../../src/Takt.Interop.Mosaic/SymbolCatalogFile.cs), [tests of access and import](../../tests/Takt.Tests/Interop/IoConfiguratorTests.cs), [integration scenario](../../tests/Integration/test_ioimport.py).

<a id="p13"></a>

### P13 – `[IecExport]` – adapter of a Takt component for ST

**Difficulty:** 3 · **Usefulness:** 5

`[IecExport] type Switch { in bool command; out bool state; void Takt() { state = command; } }` adds the ST `FUNCTION_BLOCK Switch` to `.iec.st`. The `in` and `out` ports are scalar slots `VAR_INPUT` and `VAR_OUTPUT`. The adapter binds their addresses and enters the xPRO body of the method `void Takt()`. Data members are in `VAR` and locals in `VAR_TEMP`. The name is the simple name of the type and must be unique also against imported IEC POUs regardless of case.

The limits cover `ref` ports, `readonly` members, multidimensional arrays and arrays with bounds other than the length form, members published in PUBLIC, Takt instances inside the adapter and local arrays. The xPRO profile limits the types of members and ST names (keywords, `__`). A scalar REAL initializer must be exactly representable by the form that Mosaic ST uses. The attribute is meant for a `type`, export of a free function as an IEC `FUNCTION` remains open.

[Checks of the attribute](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Attributes.cs), [ST adapter](../../src/Takt.Backend.XPro/XProEmitter.cs), [tests of the adapter and the limits](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [tests of initializers](../../tests/Takt.Tests/CodeGen/CompilerReviewTests.cs), [integration scenario](../../tests/Integration/test_export.py).

<a id="p14"></a>

### P14 – Mixed Takt/ST cycle and initialization of ST programs

**Difficulty:** 3 · **Usefulness:** 5

For example `"iecSources": ["user.st"], "iecPrograms": ["prgUser"]` attaches an ST source and puts `PROGRAM prgUser` into the cycle. The generated process P0 calls, in this order, web commands, the beginning of the cycle, cyclic Takt methods, the end of P0, the listed ST programs and the preparation of the web states. P58 calls the initialization of an ST program only if the need follows from its declarations and nested blocks. `iecPrograms` must refer to declarations in `iecSources` and needs a root Takt program. The declaration `TASK ... (Number := n)` connected with `PROGRAM ... WITH ...` in the project configuration occupies the number `n` for [native processes](L05-program-processes.md). The ST code is copied into the build to be compiled in Mosaic.

[Project loading](../../src/Takt.Interop.Mosaic/ProjectLoader.cs), [analysis of the ST initialization](../../src/Takt.Compiler/Iec/StDeclarations.cs), [generation of P0/P58](../../src/Takt.Backend.XPro/XProEmitter.cs), [tests](../../tests/Takt.Tests/CodeGen/CompilerReviewTests.cs), [example project](../../../examples/07-mixed-takt-st/README.md).

<a id="p15"></a>

### P15 – Takt library without a root `program`

**Difficulty:** 2–3 · **Usefulness:** 5

A project without a `program` with at least one `[IecExport]` type is a library. For example `[IecExport] type Step { void Takt() {} }` is enough to create an adapter. Mosaic controls the calls of the instances from ST. The build contains the ST adapters and, depending on the content, the xPRO initialization of globals in P58, the process P0 is not generated. Neither `iecPrograms` nor `webViews` are allowed in a library. A project with neither a program nor an exported type reports TK4011.

[Compilation model](../../src/Takt.Compiler/Compilation.cs), [xPRO backend](../../src/Takt.Backend.XPro/XProEmitter.cs), [library tests](../../tests/Takt.Tests/CodeGen/LibraryTests.cs), [integration example](../../../examples/09-library-for-st/README.md), [run-time test](../../tests/Integration/test_library.py).

<a id="p16"></a>

### P16 – `[Public]` – publishing a Mosaic symbol

**Difficulty:** 3 · **Usefulness:** 5

`[Public] global string[24] message;` publishes a global. `[Public] int intensity;` on a data member publishes the supported static paths of instances, for example `House.rooms[1].intensity`. The attribute belongs to a writable scalar or string, including an enum or a nominal scalar in their underlying type. The published data live directly in the generated ST mirror `.public.st` with the directive `{PUBLIC}`, xPRO uses references to them bound at initialization. Collisions of names regardless of case, ST names and the same layout of array elements are validated too. Publishing a retentive global and arrays or whole structures is rejected.

[Computation of paths](../../src/Takt.Compiler/Exports/PublicExports.cs), [ST mirror](../../src/Takt.Backend.XPro/XProEmitter.Public.cs), [tests of the layout and limits](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [integration scenario](../../tests/Integration/test_publicstrings.py).

<a id="p17"></a>

### P17 – `[PublicApi]` – export for the Teco API

**Difficulty:** 2 · **Usefulness:** 4

`[PublicApi] global int serial;` marks a supported writable scalar or string for `TecoApi.pub`. It shares the rules for the target, the layout and collisions with [P16](#p16). The declaration `[Public, PublicApi] global int serial;` writes both ST directives to one cell of the mirror. The Home Assistant catalog is added through the respective HA attributes.

[Check of attributes](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Attributes.cs), [generation of directives](../../src/Takt.Backend.XPro/XProEmitter.Public.cs), [reference output](../../tests/Takt.Tests/Golden/Public.public.st.txt), [tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs).

<a id="p18"></a>

### P18 – `[HaLight]` – light entity

**Difficulty:** 3 · **Usefulness:** 5

The attribute is written on a member with an instance of a component. It requires a writable data member `bool state` or a port `out bool state` or `ref bool state` bound to a PUBLIC I/O alias or a `[Public]` global. The compiler publishes the data member. The same PLC symbol is both the state and the target of the command in the catalog. For example `[HaLight(Name = "Kitchen", Id = "kitchen")] Lamp kitchen;`, where `Lamp` has the data member `bool state;`.

For all HA attributes the named non-empty literals `Name` and `Id` are mandatory. `Id` allows lower-case ASCII letters, digits, `_` and `-`, uniqueness is checked after hyphens are changed to underscores. A target may have one HA attribute. `entities.json` contains PLC symbols, the integration adds their physical addresses from the output of Mosaic.

[Checks of attributes](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Attributes.cs), [computation of the symbol](../../src/Takt.Compiler/Exports/PublicExports.cs), [generation of metadata](../../src/Takt.Compiler/Exports/HaCatalog.cs), [tests of the binding to outputs](../../tests/Takt.Tests/Interop/IoConfiguratorTests.cs), [integration scenario](../../tests/Integration/test_public.py).

<a id="p19"></a>

### P19 – Web overviews `webViews`

**Difficulty:** 3 · **Usefulness:** 5

The project key `"webViews": ["web/House.webview.json"]` reads a host description with a name, a command symbol and groups `bits`, `lights`, `commands` and `field`. For example the group `{"name":"windows","kind":"bits","items":[{"symbol":"IO.OK101"}]}` writes a `bool` value to bit 0 of an exported array of UDINT. Further items get bits by their order, more than 32 items use a further field. `lights` writes the state of a light, `commands` passes a code to a supported writable member of a Takt instance, `field` publishes a single supported value.

The compiler verifies paths, types, names and commands, creates the ST mirror, the IR for the distribution of commands before the Takt cycle and the collection of states after the ST programs, and the metadata `<name>.web.json`. It passes the `ui` data on unchanged. A state path must name a symbol, the command channel has no confirmation and a path of the type `iecGlobal.member` is not split. The description is available only with a root `program`.

[Reading of the description](../../src/Takt.Compiler/Exports/WebView.cs), [lowering to IR](../../src/Takt.Compiler/IR/IrLowering.WebView.cs), [generation of the cycle](../../src/Takt.Backend.XPro/XProEmitter.cs), [tests](../../tests/Takt.Tests/CodeGen/WebViewTests.cs), [complete example](../../tests/verify/web/WebView.webview.json), [integration scenario](../../tests/Integration/test_webview.py).

<a id="p20"></a>

### P20 – Check of the Mosaic settings for publishing

**Difficulty:** 1–2 · **Usefulness:** 4

`"mosaicProject": "../House"` sets the project or a particular `.PLC` file. The compiler can also derive the project from the parent directory of IOConfigurator. In `check` and when PUBLIC or web overviews are used, it reads the section `[filesystem]` and warns with TK0101 about missing exports `.pub`, `.pux` V3 in UTF-8, `.exp` and the settings for sending to the PLC, and also about the shortened name `shortedsend` with a part longer than 8 characters. An invalid project given explicitly is reported as TK0100. The settings of the file stay unchanged by the check.

[Check of the .PLC file](../../src/Takt.Interop.Mosaic/MosaicSettings.cs), [choice of the project](../../src/Takt.Interop.Mosaic/ProjectLoader.cs), [CLI tests](../../tests/Takt.Tests/Cli/CliTests.cs).

<a id="p21"></a>

### P21 – `[HaSwitch]` – switch entity

**Difficulty:** 2 · **Usefulness:** 4

`[HaSwitch(Name = "Fan", Id = "fan")] global bool fan;` publishes a writable `bool` global or data member and creates a `switch` entity. The same symbol is both the state and the command. The validation of the name and ID from [P18](#p18) applies.

[Binding and type check](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Attributes.cs), [entity catalog](../../src/Takt.Compiler/Exports/HaCatalog.cs), [export tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [reference output](../../tests/Takt.Tests/Golden/Public.entities.json.txt).

<a id="p22"></a>

### P22 – `[HaButton]` – button entity

**Difficulty:** 2 · **Usefulness:** 4

`[HaButton(Name = "Reset", Id = "reset")] global bool reset;` publishes a writable `bool` global or data member and uses it as the command bit of a `button` entity. The program typically clears the bit after handling it. The attribute itself generates neither the handling nor the clearing. The validation of the name and ID from [P18](#p18) applies.

[Binding and type check](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Attributes.cs), [split of entity types](../../src/Takt.Compiler/Exports/PublicExports.cs), [entity catalog](../../src/Takt.Compiler/Exports/HaCatalog.cs), [reference output](../../tests/Takt.Tests/Golden/Public.entities.json.txt), [export test](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs).

<a id="p23"></a>

### P23 – `[HaBinarySensor]` – binary sensor

**Difficulty:** 2 · **Usefulness:** 4

`[HaBinarySensor(Name = "Window", Id = "window", DeviceClass = "window")] global bool windowOpen;` publishes a `bool` as a `binary_sensor`. The attribute belongs to a writable global or data member, the catalog adds no command symbol. `DeviceClass` is an optional non-empty literal. [P18](#p18) applies to the other arguments.

[Check of arguments](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Attributes.cs), [entity catalog](../../src/Takt.Compiler/Exports/HaCatalog.cs), [export tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [reference output](../../tests/Takt.Tests/Golden/Public.entities.json.txt).

<a id="p24"></a>

### P24 – `[HaSensor]` – numeric or text sensor

**Difficulty:** 2 · **Usefulness:** 5

`[HaSensor(Name = "Temperature", Id = "temperature", Unit = "°C")] global float temperature;` publishes a writable global or data member as a `sensor`. The target is a built-in number, a nominal scalar with a numeric underlying type or `string[N]`. A numeric sensor accepts the optional `Unit`, `DeviceClass`, `StateClass`. A text sensor takes only `Name` and `Id`. The catalog adds no command symbol.

[Check of arguments and types](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Attributes.cs), [entity catalog](../../src/Takt.Compiler/Exports/HaCatalog.cs), [tests of the numeric and text export](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs), [scenario of a text sensor](../../tests/Integration/test_publicstrings.py).

<a id="p25"></a>

### P25 – `TaktRevision` – match of the build and the metadata

**Difficulty:** 2 · **Usefulness:** 4

When entities or web overviews are exported, `takt build` generates a published `TaktRevision` of the type UDINT and the matching eight-digit hexadecimal `revision` in the metadata. The generated P58 sets the value, computed from the first 32 bits of SHA‑256 over the generated content, the attached sources and the identity of the libraries, in the first pass, with the number 0. For example web metadata with `"revision":"0000002a"` match the PLC value 42. `TaktRevision` is a reserved export name. The comparison is done by the reader of the metadata.

[Computation of the revision and build](../../src/Takt.Cli/Program.cs), [hash and format of the revision](../../src/Takt.Compiler/Exports/HaCatalog.cs), [declaration of PUBLIC_OUT](../../src/Takt.Backend.XPro/XProEmitter.Public.cs), [test of a library change](../../tests/Takt.Tests/Cli/CliTests.cs), [test of web metadata](../../tests/Takt.Tests/CodeGen/WebViewTests.cs).

<a id="p26"></a>

### P26 – `[Device]`, `[Status]`, `[Control]`, `[Command]` – properties and commands of a component for the web and HA

**Implemented scope.** Attributes, table of the profiles `light` and `cover`, semantic checks TK5013–TK5015 and the export model (D-088). Strategy `split`: export root with segments, wrappers and a change mark, section `"export"` in `.taktproj`, `layout.json` (D-089). Command channel: command table, mailboxes of HA and the web in `TaktCommand`, a common dispatcher with validation, initial NaN of the arguments (D-090). Strategy `full`: the instance as a block in a segment, the owner through a pointer, materialization of properties without storage, TK5020 (D-091). Catalog `<name>.export.json`, export listing, gate `takt mosaic-verify` after the compilation by Mosaic which blocks the deployment (TK5021), `webDirectory` (D-092). Completion and help in VS Code. Verified on F2, K and CP-1001.

**Difficulty:** 4 · **Usefulness:** 5

`[Device("light")]` on the declaration of a type determines the profile of the component from the table of the compiler. The exported members are marked by attributes: `[Status("position")]` on a property with a getter (reading), `[Control("on")]` on a property with a getter and a setter (reading, and writing through the setter) and `[Command("set_position")]` on a `void` method with value parameters (an action without a stored value, with several parameters too). For example:

```takt
[Device("light")]
type DimmableLight {
    bool isOn;
    byte level = 100;
    [Control("on")] bool On { get => isOn; set => isOn = value; }
    [Control("brightness", Max = 100, Unit = "%")]
    byte Brightness { get => level; set { if (value <= 100) { level = value; } } }
}
```

The profile `light` has the mandatory property `on` (`bool`, only `[Control]`) and the optional `brightness` (an integer, a dimmable light). The profile `cover` has the mandatory `position` and the optional `tilt` (a number, both `[Status]` and `[Control]`) and the optional commands `open`, `close`, `stop` and `set_position(position[, tilt])`. `[Status]` and `[Control]` accept `Min`, `Max` (numeric literals in the range of the type), `Unit` and `Segment`. `[Device]` accepts `Strategy = "full" | "split"` and the default `Segment` of the type.

The check reports an unknown profile and a missing mandatory property (TK5013), a property outside the profile, a duplicate property, an unsuitable kind or type, `[Control]` without a setter, a unit on a `bool`, an unsuitable command (TK5014) and `Min`/`Max` outside the type (TK5015). The model marks a getter of the form `get => member` of the same type without a conversion as a direct field or port, others as computed; a setter `set => field = value` as a direct write. A type without `[Device]` affects neither the model nor the output.

**Strategy `split` (D-089).** Selected instances get cells in the ST global `TaktExport`: segments from `.taktproj`
(`"export": { "strategy": "split", "segments": [ { "name": "fast", "period": 100 } ] }`), each with an 8 B wrapper
(`mark`, `len`, `01 02`, `ilen`) and contiguous data. A direct field is a cell itself, a `[Public]` field, a computed getter and a port
are copied at the end of the cycle (P64). The mark of a segment increases once per period, after the data of the segment, and after a restart
it does not continue from the old value. An unknown segment is TK5017, a segment above 65 535 B is TK5018, above 8 kB the warning TK5019.
Without a selected instance the output is byte for byte the same as before.

**Strategy `full` (D-091, default).** An exported declaration (an instance or a whole array of components) moves as the block
`TaktExport.<segment>.<path>.self` to its segment and the owner accesses it through a pointer (D-034 for a whole
instance; `this`, references and calls do not change). The client reads the stored data of the instance as they are. A property from a stored field
is in the block; a computed getter, a port and a `[Public]` field are materialized into cells after the block and the manifest reports them
(`storage`). `Segment` of a property with `full` is TK5014, a type without a verified layout (a reference to an interface, a slice…) is TK5020.
The gate verifies the layout of the instance through the layout instance `L_T_<type>`.

**Command channel (D-090).** Every `[Control]` and `[Command]` of an exported instance has a command id of this build. HA has its own mailbox in the ST global `TaktCommand`. The web
reserves one of the two default mailboxes for one command, for three seconds at most. The client writes the command in one
transfer and verifies the identity of the confirmation. At the beginning of the cycle, before `program.Takt()`, the PLC handles HA and then the web.
Before it calls the setter or the method it verifies the reservation, the revision, the id, the right of the client and the values of the arguments.
It clears the command field after processing. The catalog describes [command protocol 2](../export-catalog.md#command-protocol-2).

**Catalog and outputs (D-092).** `takt build` writes the catalog `<name>.export.json`. The catalog separates the identity of a device
(path, profile, ID of the web and HA, properties, ranges, rights, parameters of commands) from the placement (segment, offset, address) and from the ids
of the commands of this build. The listing `<name>.export.txt` arises with it. After the compilation by Mosaic, `takt mosaic-verify`
verifies the layout and the catalog against the `.map` (and the revision against the `.lst`), adds the addresses and writes the templates `www/TK*.XML`, the bindings
`www/TKBIND.JS` and `entities.json` v2. TaktAutomation runs this step by itself after every build with a catalog and on an error
(TK5021) it does not deploy the build. The format is described in [export-catalog.md](../export-catalog.md).

**State of verification (block 8).**

- *Implemented:* everything above, including the initial NaN of the arguments in the mailboxes after a restart (D-090), a copy of the web files to
  `webDirectory` (D-092) and completion of attributes, profiles, properties and segments in VS Code.
- *Verified:* unit and golden tests; F2 the separate examples `ExportSplit`, `ExportCommands`, `ExportFull`
  and `ExportCatalog` and the pilot `ExportPilotF2` (restart, concurrent run of 600 s, the same and a different build); K the pilot (restart, concurrent run
  with alternating datagrams); CP-1001 the pilot after four uploads through the Mosaic GUI (restart, concurrent run of 600 s, the same and a different
  build, marks by the PLC clock).
- *Not verified:* the change to daylight saving time for the mark (D-089), the separate examples on K, upload to K through the GUI and variants B
  on K.
- *Deferred:* CRC (`CRCM`) and a counter of captured changes instead of the mark with a period, bit packing of properties across instances,
  the estimate for the strategy that was not chosen is only approximate in the listing. Variants A and B of splitting an instance (X18) are out of scope.

[Table of profiles](../../src/Takt.Compiler/Exports/DeviceProfiles.cs), [check and model](../../src/Takt.Compiler/Exports/DeviceExports.cs), [targets of attributes](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Attributes.cs), [tests](../../tests/Takt.Tests/Semantics/DeviceExportTests.cs), [layout of `split`](../../src/Takt.Compiler/IR/IrLowering.Export.cs), [layout tests](../../tests/Takt.Tests/CodeGen/ExportSplitTests.cs), [tests of `full`](../../tests/Takt.Tests/CodeGen/ExportFullTests.cs), [commands](../../src/Takt.Compiler/IR/IrLowering.Commands.cs), [command tests](../../tests/Takt.Tests/CodeGen/ExportCommandsTests.cs), [catalog](../../src/Takt.Compiler/Exports/ExportCatalog.cs), [gate](../../src/Takt.Interop.Mosaic/ExportVerification.cs), [catalog tests](../../tests/Takt.Tests/CodeGen/ExportCatalogTests.cs), proposal, plan.

<a id="p27"></a>

### P27 – `[Web]` and the profile binding `[HaLight]`/`[HaCover]` on an instance

**Implemented scope.** Selection of instances into the export model, ID of the web and of the entity, segment of the instance, checks TK5016, TK5011 and TK5010. Templates `DATA`, bindings `TKBIND.JS` and `entities.json` v2 from the catalog (D-092). Rules for clients (D-094). Verified on F2, K and CP-1001 (a real web server, HA entities against a PLC, a live Home Assistant including `[Control("tilt")]` on a moving blind).

**Difficulty:** 3 · **Usefulness:** 5

An instance of a type with `[Device]` is selected on the declaration: `[Web]` (optionally `Name`, `Id`, `Segment`), `[HaLight(Name, Id)]` for the profile `light` and `[HaCover(Name, Id, DeviceClass)]` for `cover`, or both attributes. For example `[Web, HaLight(Name = "Living room", Id = "living_room")] DimmableLight livingRoom;`. An HA attribute on an instance of a type with `[Device]` binds the properties of the profile to one entity. On a type without `[Device]`, `[HaLight]` remains the earlier binding to `bool state` ([P18](#p18)). `[Public]` is independent of the selection.

The selection applies to nested instances and to elements of an array of components with a fixed length (`[Web] Blind[4] blinds;` gives the paths `blinds[i]`; the web ID is the path of the element). An error is reported on a reference member, a global, a type without `[Device]` and for an HA binding to a whole array. The model carries the path, the profile, the targets, the web ID (explicit, otherwise the path), the HA entity and the segment of the instance. The segment of a property is determined by its own `Segment`, otherwise by the instance, otherwise by the type. A collision of web IDs reports TK5016, a collision of entity IDs (also with the older HA attributes) TK5010.

The outputs for both clients arise from the catalog (D-092): the page reads `TKD<n>.XML`/`TKDATA.XML` and sends commands through
`TKCMD.XML` according to `TKBIND.JS`, the HA integration reads `entities.json` v2 in EPSNET blocks. The rules for clients (a missing revision
field is a different build, do not wait for the mark after a command, behaviour after a restart, the shared web mailbox) are described by D-094.

**State of verification (block 8).** *Verified:* the selection web / HA / both / nothing and segments in the pilot on F2, K and CP-1001; the real
web server of CP-1001 (login, `TKD*.XML`, POST); the entities `light` and `cover` of the integration against a PLC
(`test_ha_export_live.py` 4/4 on F2, K and CP-1001) and in a live Home Assistant, including `[Control("tilt")]` on a moving blind; an old page and an old catalog after the upload of a different build (F2,
CP-1001). *Not verified:* variants B and a repeated upload on K.

[Check and model](../../src/Takt.Compiler/Exports/DeviceExports.cs), [check of HA attributes](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Attributes.cs), [separation from D-034](../../src/Takt.Compiler/Exports/PublicExports.cs), [tests](../../tests/Takt.Tests/Semantics/DeviceExportTests.cs).
