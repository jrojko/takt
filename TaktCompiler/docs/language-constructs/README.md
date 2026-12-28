# Takt – language constructs and proposed extensions

A catalog of 230 constructs, properties and proposals: what is implemented, what is missing and why the form was chosen. The meaning for users is given by the [language reference](../../../docs-web/src/content/docs/reference/lexikalni-stavba.md), the [open points](../../../docs/developers/open-points.md) sum up unfinished work.

## Areas

- [Basic language constructs](basics.md) · L
- [Expressions, scalar types and conversions](expressions-and-conversions.md) · V, B
- [Build, preprocessor and integration](build-and-integration.md) · P
- [Date and time](date-and-time.md) · T
- [PLC cycle and reactive constructs](cycle-and-reactivity.md) · R
- [Events and communication between components](events.md) · E
- [Control constructs](control-flow.md) · S
- [Compiler optimizations](optimizations.md) · O; [optional passes and their settings](optimizations.md#optional-passes)
- [Strings, formatting and making messages](strings.md) · X
- [JSON and typed conversions](json.md) · J
- [Group operations, aggregation and composition of interfaces](group-operations-and-aggregation.md) · A
- [Common rules of reactive expressions](reactivity-rules.md) · R12–R21
- [Program processes](L05-program-processes.md) · L05

## Starting points and design principles

Takt is a statically oriented component language for Teco Foxtrot PLCs with a syntax inspired by C#. There is a working compiler integrated in the Mosaic compilation, and a VS Code extension for editing, compiling, uploading and running through TaktBridge and TaktAutomation.

- Keep the classic imperative PLC cycle and explicit calls of component methods; the automatic call of `Takt()` belongs to the root program.
- Prefer static instances, typed references, interfaces and composition to dynamic allocation or a hidden runtime.
- Make time, a change of value and events natural language constructs.
- Prefer a predictable execution model and memory use to a syntactic shortcut with unclear semantics.
- Use compilation to existing IEC / xPRO mechanisms as much as possible, and the principle of zero-cost abstractions where it can be proven.
- Keep interoperability with existing ST code and IEC symbols. Takt identifiers are case-sensitive, identifiers that come from IEC are case-insensitive.
- Do not make Takt a general synchronous reactive language at any price. More complex constructs must have a concrete benefit for automation.

## Current implementation

<a id="summary-table"></a>

### Summary table of constructs and proposals

IDs are numbered from one in each area by the order in the table. The state applies to the scope of the item. **Partial** means support for a part of the proposal or a difference between what the semantic check allows and what xPRO compiles. **Proposal** means a scope that the current compiler does not cover. The supported notation, behaviour and limits are at the single items.

| ID | Construct / function | Difficulty | Usefulness | Priority | Implementation state | Version / issue |
| -- | ------------------- |:---------:|:----------:|:--------:| ----------------- | ------------- |
| [L01](basics.md#l01) | Source text, comments and identifiers | 1 | 5 | P1 | Implemented | — |
| [L02](basics.md#l02) | Compilation units and common visibility | 2 | 5 | P1 | Implemented | — |
| [L03](basics.md#l03) | `namespace` – namespaces | 1 | 5 | P1 | Implemented | — |
| [L04](basics.md#l04) | `using` and name lookup | 2 | 5 | P1 | Implemented | — |
| [L05](basics.md#l05) | `program` – root instance and native processes | 2 | 5 | P1 | Implemented | — |
| [L06](basics.md#l06) | `type` – components and static instances | 3 | 5 | P1 | Implemented | — |
| [L07](basics.md#l07) | Data members and access through `.` | 2 | 5 | P1 | Implemented | — |
| [L08](basics.md#l08) | `interface` – contract and indirect call | 3 | 5 | P1 | Implemented | — |
| [L09](basics.md#l09) | `struct` – composite values and copying | 3 | 5 | P1 | Implemented | — |
| [L10](basics.md#l10) | `enum` – enumeration values | 2 | 5 | P1 | Implemented | — |
| [L11](basics.md#l11) | `global` – global storage | 2 | 5 | P1 | Implemented | — |
| [L12](basics.md#l12) | `global retain` – retentive storage | 2 | 5 | P1 | Implemented | — |
| [L13](basics.md#l13) | Local variables and temporary storage | 2 | 5 | P1 | Implemented | — |
| [L14](basics.md#l14) | `var` – inferred type of a local variable | 1 | 4 | P2 | Implemented | — |
| [L15](basics.md#l15) | Functions, methods and the return type | 3 | 5 | P1 | Implemented | — |
| [L16](basics.md#l16) | By-value, `ref`, `out` and named arguments | 3 | 5 | P1 | Implemented | — |
| [L17](basics.md#l17) | Order of evaluation and capture of the receiver | 3 | 5 | P1 | Implemented | — |
| [L18](basics.md#l18) | Default values of parameters | 1–2 | 5 | P1 | Implemented | — |
| [L19](basics.md#l19) | `_` – ignoring an output value (discard) | 1 | 4 | P2 | Implemented | — |
| [L20](basics.md#l20) | Declaration of a variable in an `out` argument | 1–2 | 4 | P2 | Implemented | Run-time verification remains. |
| [L21](basics.md#l21) | Ban on recursion and limit of the call depth | 3 | 5 | P1 | Implemented | — |
| [L22](basics.md#l22) | `T[n]` – fixed arrays of values and structures | 2 | 5 | P1 | Implemented | — |
| [L23](basics.md#l23) | `T[lo..hi]` – arrays with explicit bounds | 2 | 5 | P1 | Implemented | — |
| [L24](basics.md#l24) | `T[n, m]` – multidimensional arrays | 3 | 5 | P1 | Implemented | — |
| [L25](basics.md#l25) | Arrays of component instances | 3 | 5 | P1 | Implemented | — |
| [L26](basics.md#l26) | Indexing and bounds checks | 2 | 5 | P1 | Implemented | — |
| [L27](basics.md#l27) | `in`, `out`, `ref` – component ports | 3 | 5 | P1 | Implemented | — |
| [L28](basics.md#l28) | Static binding of ports and taking a reference with `&` | 3 | 5 | P1 | Implemented | — |
| [L29](basics.md#l29) | Local references `ref` | 2 | 5 | P1 | Implemented | — |
| [L30](basics.md#l30) | Fixed arrays of references | 3 | 5 | P1 | Implemented | — |
| [L31](basics.md#l31) | Arrays of references with a derived length | 3 | 5 | P1 | Implemented | — |
| [L32](basics.md#l32) | Static data, object and list initializers | 3 | 5 | P1 | Implemented | — |
| [L33](basics.md#l33) | Instance initializer and order of initialization | 3 | 5 | P1 | Implemented | — |
| [L34](basics.md#l34) | `readonly` – immutable parameters of an instance | 2 | 5 | P1 | Implemented | — |
| [L35](basics.md#l35) | Properties – `get`, `set`, `=>` | 2–3 | 4 | P2 | Implemented | — |
| [L36](basics.md#l36) | Attribute sections and checks of their targets | 1 | 5 | P1 | Implemented | — |
| [L37](basics.md#l37) | `const` – constants and constant expressions | 2 | 5 | P1 | Implemented | — |
| [L38](basics.md#l38) | `alias` – symbolic naming | 1–2 | 4 | P2 | Implemented | Run-time verification remains. |
| [L39](basics.md#l39) | `typedef` – nominal scalar types | 2–3 | 4 | P2 | Implemented | Type metadata deferred. |
| [L40](basics.md#l40) | `nameof`, `sizeof`, `countof`, `offsetof` | 1–3 | 4 | P1 | Implemented | `offsetof` deferred. |
| [L41](basics.md#l41) | `static assert` – compile-time check | 1–2 | 5 | P1 | Implemented | — |
| [L42](basics.md#l42) | `static if` – type-oriented conditional compilation | 2–3 | 4 | P2 | Implemented | — |
| [L43](basics.md#l43) | Compile-time test of a type / interface | 2–3 | 3 | P3 | Implemented | — |
| [L44](basics.md#l44) | Ternary conditional operator `?:` | 1–2 | 5 | P1 | Implemented | — |
| [L45](basics.md#l45) | Chained comparisons | 1–2 | 5 | P1 | Implemented | — |
| [L46](basics.md#l46) | `in` – membership in a range | 2 | 5 | P1 | Implemented | — |
| [L47](basics.md#l47) | `in` – membership in a set of values | 2 | 5 | P1 | Implemented | — |
| [L48](basics.md#l48) | Direct access to single bits | 1–2 | 5 | P1 | Implemented | — |
| [L49](basics.md#l49) | Access to ranges of bits | 2–3 | 5 | P2 | Implemented | — |
| [L50](basics.md#l50) | `[Flags]` – named bit flags | 1–2 | 5 | P1 | Implemented | — |
| [L51](basics.md#l51) | `static foreach` – compile-time iteration | 3–4 | 4 | P3 | Deferred | — |
| [L52](basics.md#l52) | `switch` as an expression | 2 | 5 | P1 | Implemented | — |
| [L53](basics.md#l53) | Multiple assignment | 2 | 4 | P2 | Implemented | Run-time verification remains. |
| [L54](basics.md#l54) | `defer` – deferred cleanup when a block is left | 2–3 | 3–4 | P3 | Deferred | — |
| [L55](basics.md#l55) | Saturating arithmetic and `clamp` | 1–2 | 5 | P1 | Implemented | Run-time verification remains. |
| [L56](basics.md#l56) | Built-in properties of arrays | 1–2 | 4 | P2 | Implemented | — |
| [L57](basics.md#l57) | Optional trailing comma | 1 | 4 | P2 | Implemented | — |
| [V01](expressions-and-conversions.md#v01) | Logical, integer and real types | 2–3 | 5 | P1 | Implemented | — |
| [V02](expressions-and-conversions.md#v02) | Bit types `word`, `dword` and 8-bit operations with `byte` | 1–2 | 5 | P1 | Implemented | — |
| [V03](expressions-and-conversions.md#v03) | Logical literals `true` and `false` | 1 | 5 | P1 | Implemented | — |
| [V04](expressions-and-conversions.md#v04) | Decimal and hexadecimal integer literals | 1 | 5 | P1 | Implemented | — |
| [V05](expressions-and-conversions.md#v05) | Real literals with a decimal part or an exponent | 1–2 | 5 | P1 | Implemented | — |
| [V06](expressions-and-conversions.md#v06) | Numeric arithmetic and unary signs | 2 | 5 | P1 | Implemented | — |
| [V07](expressions-and-conversions.md#v07) | Equality and relational comparison | 2 | 5 | P1 | Implemented | — |
| [V08](expressions-and-conversions.md#v08) | Logical negation and short-circuit evaluation | 2 | 5 | P1 | Implemented | — |
| [V09](expressions-and-conversions.md#v09) | Bitwise operations and full evaluation of logical operands | 2 | 5 | P1 | Implemented | — |
| [V10](expressions-and-conversions.md#v10) | Bit shifts `<<` and `>>` | 1–2 | 5 | P1 | Implemented | — |
| [V11](expressions-and-conversions.md#v11) | Operator precedence and grouping with parentheses | 1 | 5 | P1 | Implemented | — |
| [V12](expressions-and-conversions.md#v12) | Simple assignment `=` | 1–2 | 5 | P1 | Implemented | — |
| [V13](expressions-and-conversions.md#v13) | Implicit conversions and adaptation of constants | 2–3 | 5 | P1 | Implemented | — |
| [V14](expressions-and-conversions.md#v14) | Explicit scalar conversions `T(expression)` | 2–3 | 5 | P1 | Implemented | — |
| [V15](expressions-and-conversions.md#v15) | Static properties of scalar types | 1 | 4 | P2 | Implemented | — |
| [V16](expressions-and-conversions.md#v16) | Properties of real types and special values | 1–2 | 4 | P2 | Implemented | — |
| [B01](expressions-and-conversions.md#b01) | `nameof` – name of a symbol | 1 | 4 | P2 | Implemented | — |
| [B02](expressions-and-conversions.md#b02) | `sizeof` – size in bytes | 1–3 | 4 | P1 | Implemented | — |
| [B03](expressions-and-conversions.md#b03) | `countof` – number of elements of a fixed array | 1 | 4 | P1 | Implemented | — |
| [S01](control-flow.md#s01) | Blocks and scope | 1 | 5 | P1 | Implemented | — |
| [S02](control-flow.md#s02) | `if`, `else` – conditional branching | 1 | 5 | P1 | Implemented | — |
| [S03](control-flow.md#s03) | `switch` – multiway statement with explicit `break` / `nobreak` | 2 | 5 | P1 | Implemented | — |
| [S04](control-flow.md#s04) | `while` – loop with a condition | 1 | 5 | P1 | Implemented | — |
| [S05](control-flow.md#s05) | `do … while` – loop with a condition at the end | 2 | 4 | P2 | Implemented | — |
| [S06](control-flow.md#s06) | `for` – loop with initialization and iterators | 2 | 5 | P1 | Implemented | — |
| [S07](control-flow.md#s07) | `break` – ending a loop or `switch` | 1 | 5 | P1 | Implemented | — |
| [S08](control-flow.md#s08) | `continue` – next iteration of a loop | 1 | 4 | P1 | Implemented | — |
| [S09](control-flow.md#s09) | `return` – return from a call | 1 | 5 | P1 | Implemented | — |
| [S10](control-flow.md#s10) | Expression statements | 1 | 5 | P1 | Implemented | — |
| [S11](control-flow.md#s11) | `state` – native state machines | 3–4 | 5 | P2 | Rejected | |
| [S12](control-flow.md#s12) | `sequence`, `await` – non-blocking sequences | 4–5 | 5 | P3 | Rejected | |
| [S13](control-flow.md#s13) | Structured concurrency and interruption of sequences | 5 | 3 | P3 | Rejected | |
| [S14](control-flow.md#s14) | `bind` – declarative derived values | 2–4 | 4 | P3 | Rejected | |
| [P01](build-and-integration.md#p01) | `#if`, `#elif`, `#else`, `#endif` | 2 | 5 | P1 | Implemented | — |
| [P02](build-and-integration.md#p02) | `#define`, `#undef`, project and built-in symbols | 2 | 5 | P1 | Implemented | — |
| [P03](build-and-integration.md#p03) | `#error`, `#warning` | 1 | 4 | P1 | Implemented | — |
| [P04](build-and-integration.md#p04) | `#region`, `#endregion` | 1 | 2 | P3 | Implemented | — |
| [P05](build-and-integration.md#p05) | `[Conditional(...)]` – conditional method calls | 2–3 | 3 | P3 | Implemented | Run-time verification remains. |
| [P06](build-and-integration.md#p06) | The project `.taktproj` and the choice of the target | 2 | 5 | P1 | Implemented | — |
| [P07](build-and-integration.md#p07) | Import of `.mlb` libraries and IEC name bindings | 2–3 | 5 | P1 | Implemented | — |
| [P08](build-and-integration.md#p08) | Calls of IEC functions and `VAR_IN_OUT` parameters | 2–3 | 5 | P1 | Implemented | — |
| [P09](build-and-integration.md#p09) | Instances and calls of IEC function blocks | 3 | 5 | P1 | Implemented | — |
| [P10](build-and-integration.md#p10) | IEC globals, symbol catalog and `extern` | 2 | 5 | P1 | Implemented | — |
| [P11](build-and-integration.md#p11) | IEC structures, arrays and type mapping | 2–3 | 5 | P1 | Implemented | — |
| [P12](build-and-integration.md#p12) | I/O symbols `IO` from IOConfigurator and the catalog | 2–3 | 5 | P1 | Implemented | — |
| [P13](build-and-integration.md#p13) | `[IecExport]` – adapter of a Takt component for ST | 3 | 5 | P1 | Implemented | — |
| [P14](build-and-integration.md#p14) | Mixed Takt/ST cycle and initialization of ST programs | 3 | 5 | P1 | Implemented | — |
| [P15](build-and-integration.md#p15) | Takt library without a root `program` | 2–3 | 5 | P1 | Implemented | — |
| [P16](build-and-integration.md#p16) | `[Public]` – publishing a Mosaic symbol | 3 | 5 | P1 | Implemented | — |
| [P17](build-and-integration.md#p17) | `[PublicApi]` – export for the Teco API | 2 | 4 | P1 | Implemented | — |
| [P18](build-and-integration.md#p18) | `[HaLight]` – light entity | 3 | 5 | P1 | Implemented | — |
| [P19](build-and-integration.md#p19) | Web overviews `webViews` | 3 | 5 | P1 | Implemented | — |
| [P20](build-and-integration.md#p20) | Check of the Mosaic settings for publishing | 1–2 | 4 | P1 | Implemented | — |
| [P21](build-and-integration.md#p21) | `[HaSwitch]` – switch entity | 2 | 4 | P1 | Implemented | — |
| [P22](build-and-integration.md#p22) | `[HaButton]` – button entity | 2 | 4 | P1 | Implemented | — |
| [P23](build-and-integration.md#p23) | `[HaBinarySensor]` – binary sensor | 2 | 4 | P1 | Implemented | — |
| [P24](build-and-integration.md#p24) | `[HaSensor]` – numeric or text sensor | 2 | 5 | P1 | Implemented | — |
| [P25](build-and-integration.md#p25) | `TaktRevision` – match of the build and the metadata | 2 | 4 | P1 | Implemented | — |
| [P26](build-and-integration.md#p26) | `[Device]`, `[Status]`, `[Control]`, `[Command]` – properties and commands of a component for the web and HA | 4 | 5 | P1 | Verified | F2, K and CP-1001 (pilot, block 7); daylight saving time of the mark not verified. |
| [P27](build-and-integration.md#p27) | `[Web]` and the profile binding `[HaLight]`/`[HaCover]` on an instance | 3 | 5 | P1 | Verified | Web on CP-1001, HA entities against the PLC and in a live Home Assistant. |
| [T01](date-and-time.md#t01) | IEC date and time types | 2–3 | 5 | P1 | Implemented | — |
| [T02](date-and-time.md#t02) | Time literals – `800ms`, `2h30m` | 1–2 | 5 | P1 | Implemented | — |
| [T03](date-and-time.md#t03) | Date literals – `@2026-12-24`, `@22:00` | 1–2 | 4 | P1 | Implemented | — |
| [T04](date-and-time.md#t04) | Arithmetic of date and time types | 2–3 | 5 | P2 | Implemented | Run-time verification remains. |
| [T05](date-and-time.md#t05) | Built-in properties of date and time types | 2–3 | 4 | P2 | Implemented | Run-time verification remains. |
| [T06](date-and-time.md#t06) | Conversions of `time`, `tod`, `date` and `dt` | 2–3 | 5 | P1 | Implemented | — |
| [R01](cycle-and-reactivity.md#r01) | `prev` – previous value | 2–3 | 5 | P2 | Implemented | — |
| [R02](cycle-and-reactivity.md#r02) | `rising`, `falling` – edge detection | 2 | 5 | P1 | Implemented | — |
| [R03](cycle-and-reactivity.md#r03) | `changed` – detection of a change of value | 2 | 5 | P1 | Implemented | — |
| [R04](cycle-and-reactivity.md#r04) | `duration` – how long a condition lasts | 2–3 | 5 | P1 | Implemented | — |
| [R05](cycle-and-reactivity.md#r05) | `after` – event after an interval elapses | 2–3 | 5 | P1 | Implemented | — |
| [R06](cycle-and-reactivity.md#r06) | `every` – periodic event | 2–3 | 5 | P1 | Implemented | — |
| [R07](cycle-and-reactivity.md#r07) | `once` – one-time execution | 1–2 | 4 | P1 | Implemented | — |
| [R08](cycle-and-reactivity.md#r08) | `firstCycle`, `startup`, `shutdown` | 2–4 | 4 | P2 | Implemented | `shutdown` deferred. |
| [R09](cycle-and-reactivity.md#r09) | Phases at the beginning and end of the cycle | 3 | 5 | P1 | Implemented | — |
| [R10](cycle-and-reactivity.md#r10) | `firstCycle()` – flag of the first cycle | 2 | 4 | P1 | Implemented | — |
| [R11](cycle-and-reactivity.md#r11) | `on startup`, `[Startup]` – initialization handler | 2 | 4 | P1 | Implemented | — |
| [R12](cycle-and-reactivity.md#r12) | `pulse` – time-limited pulse | 2 | 5 | P1 | Implemented |  |
| [R13](cycle-and-reactivity.md#r13) | `blink` – periodic level signal | 2 | 5 | P1 | Implemented |  |
| [R14](cycle-and-reactivity.md#r14) | `repeat(expression, count)` – limiting the number of pulses | 2–3 | 5 | P1 | Implemented | The count is only a constant. |
| [R15](cycle-and-reactivity.md#r15) | `delay` – time delay | 2 | 4 | P2 | Implemented |  |
| [R16](cycle-and-reactivity.md#r16) | `hold` – extending an active signal | 2 | 4 | P2 | Implemented |  |
| [R17](cycle-and-reactivity.md#r17) | `triggered` – activation and reset of a subexpression | 3 | 5 | P1 | Implemented |  |
| [R18](cycle-and-reactivity.md#r18) | `until` – early end | 2–3 | 5 | P1 | Implemented |  |
| [R19](cycle-and-reactivity.md#r19) | `while` – conditional activity of a reactive expression | 2–3 | 4 | P2 | Implemented |  |
| [R20](cycle-and-reactivity.md#r20) | `then` – succession of finite reactive expressions | 3–4 | 5 | P2 | Implemented | At most 255 phases. |
| [R21](cycle-and-reactivity.md#r21) | `active` and `completed` – observing the life cycle | 3 | 4 | P2 | Implemented | Only a local `signal`. |
| [R22](cycle-and-reactivity.md#r22) | `Cycle` – time base of a cycle | 2 | 5 | P1 | Implemented | Not verified on a real PLC. |
| [R23](cycle-and-reactivity.md#r23) | `elapsed` – time since a given moment | 1 | 5 | P1 | Implemented | Not verified on a real PLC. |
| [E01](events.md#e01) | `on` – unified syntax of event handling | 2–3 | 5 | P1 | Implemented | Run-time verification remains. |
| [E02](events.md#e02) | `event`, `emit` – synchronous user events | 3 | 5 | P1 | Implemented | — |
| [E03](events.md#e03) | Events with parameters | 2–3 | 5 | P1 | Implemented | — |
| [E04](events.md#e04) | Static bindings and explicit order of handlers | 3–4 | 5 | P1 | Implemented | Run-time verification remains. |
| [E05](events.md#e05) | Consumable events – `event bool` | 2 | 5 | P1 | Implemented | — |
| [E06](events.md#e06) | Events in interfaces | 3–4 | 4 | P2 | Implemented | Run-time verification remains. |
| [E07](events.md#e07) | `post` – deferred events | 4 | 4 | P3 | Deferred | — |
| [E08](events.md#e08) | Filter / transformation chains | 2–3 | 3 | P3 | Deferred | — |
| [E09](events.md#e09) | Analysis and visualization of the event graph | 3 | 5 | P1/P2 | Implemented | — |
| [X01](strings.md#x01) | Multiline string literals | 1 | 4 | P1 | Implemented | — |
| [X02](strings.md#x02) | Automatic removal of common indentation | 1 | 4 | P1 | Implemented | — |
| [X03](strings.md#x03) | Raw string literals – `"""` | 1 | 4 | P1 | Implemented | — |
| [X04](strings.md#x04) | Interpolation – `$"..."` | 2 | 5 | P1 | Implemented | Run-time verification remains. |
| [X05](strings.md#x05) | Multiline interpolation – `$$"""` | 2 | 5 | P1 | Implemented | Run-time verification remains. |
| [X06](strings.md#x06) | Format specifications of interpolation | 3 | 5 | P2 | Implemented | Run-time verification remains. |
| [X07](strings.md#x07) | `compact` – normalization of whitespace | 1–2 | 5 | P1 | Implemented | — |
| [X08](strings.md#x08) | `json` – compact typed JSON template | 3 | 5 | P2 | Implemented | Run-time verification remains. |
| [X09](strings.md#x09) | Compile-time check of a JSON template | 3 | 4 | P2 | Implemented | — |
| [X10](strings.md#x10) | Writing an interpolation directly to the target buffer | 3 | 5 | P1 | Implemented | Run-time verification remains. |
| [X11](strings.md#x11) | Optimization of the concatenation `+=` | 2 | 5 | P2 | Implemented | Run-time verification remains. |
| [X12](strings.md#x12) | A separate type `StringBuilder` | 2–3 | 5 | P2 | Rejected | A string has a fixed buffer; `+=` does the job. |
| [X13](strings.md#x13) | Static analysis of the maximum string length | 3 | 4 | P2 | Implemented | — |
| [X14](strings.md#x14) | Ordinary string literal and escape sequences | 1 | 5 | P1 | Implemented | — |
| [X15](strings.md#x15) | `string[N]` – capacity, copying and references | 2–3 | 5 | P1 | Implemented | — |
| [X16](strings.md#x16) | Arrays of strings `string[N][…]` | 2 | 4 | P1 | Implemented | — |
| [X17](strings.md#x17) | String concatenation `+` | 2 | 5 | P1 | Implemented | — |
| [X18](strings.md#x18) | String comparison | 2 | 5 | P1 | Implemented | — |
| [X19](strings.md#x19) | `Length` – string length (`LEN`) | 1 | 5 | P1 | Implemented | IEC `LEN` kept. Run-time verification remains. |
| [X20](strings.md#x20) | `IndexOf` – search in a string (`FIND`) | 1 | 5 | P1 | Implemented | IEC `FIND` kept. Run-time verification remains. |
| [X21](strings.md#x21) | `Left`, `Right` – edge of a string | 1 | 5 | P1 | Implemented | IEC `LEFT`, `RIGHT` kept. Run-time verification remains. |
| [X22](strings.md#x22) | `Substring` – part of a string (`MID`) | 1 | 5 | P1 | Implemented | IEC `MID` kept. Run-time verification remains. |
| [X23](strings.md#x23) | Joining several strings `a + b + c` (`CONCAT`) | 1 | 4 | P1 | Implemented | IEC `CONCAT` kept. |
| [X24](strings.md#x24) | `Insert` – insertion into a string (`INSERT`) | 1 | 4 | P1 | Implemented | IEC `INSERT` kept. Run-time verification remains. |
| [X25](strings.md#x25) | `Remove` – removing part of a string (`DELETE`) | 1 | 4 | P1 | Implemented | IEC `DELETE` kept. Run-time verification remains. |
| [X26](strings.md#x26) | `Replace` – replacing part of a string (`REPLACE`) | 1 | 4 | P1 | Implemented | IEC `REPLACE` kept. Run-time verification remains. |
| [X27](strings.md#x27) | Explicit conversions from and to a string | 2–3 | 5 | P1 | Implemented | — |
| [X28](strings.md#x28) | String assignment `+=` | 2 | 5 | P1 | Implemented | — |
| [X29](strings.md#x29) | Built-in properties of strings | 1–2 | 5 | P1 | Implemented | `Length` (X19), `Capacity`, `FreeSpace`, `IsEmpty`, `IsFull`. |
| [X30](strings.md#x30) | `string[N tracked]` – tracking truncation (`Truncated`) | 2–3 | 5 | P1 | Implemented | Run-time verification remains. |
| [X31](strings.md#x31) | `Contains` – substring test | 1 | 5 | P1 | Implemented | Run-time verification remains. |
| [X32](strings.md#x32) | `StartsWith` – test of the beginning of a string | 1 | 5 | P1 | Implemented | Run-time verification remains. |
| [X33](strings.md#x33) | `EndsWith` – test of the end of a string | 1 | 5 | P1 | Implemented | Run-time verification remains. |
| [A01](group-operations-and-aggregation.md#a01) | `foreach` – iteration over arrays and references | 2 | 5 | P1 | Implemented | — |
| [A02](group-operations-and-aggregation.md#a02) | Group calls of `void` methods over an array | 2 | 5 | P1 | Implemented | — |
| [A03](group-operations-and-aggregation.md#a03) | Group calls of methods with parameters | 2 | 5 | P1 | Implemented | — |
| [A04](group-operations-and-aggregation.md#a04) | Logical aggregations – `any`, `all`, `none` | 2 | 5 | P1 | Implemented | — |
| [A05](group-operations-and-aggregation.md#a05) | `count` – number of elements that meet a condition | 2 | 5 | P1 | Implemented | — |
| [A06](group-operations-and-aggregation.md#a06) | Numeric aggregations – `sum`, `min`, `max`, `avg` | 2–3 | 5 | P1 | Implemented | Run-time verification remains. |
| [A07](group-operations-and-aggregation.md#a07) | Aggregation of member variables and properties | 2 | 5 | P1 | Implemented | — |
| [A08](group-operations-and-aggregation.md#a08) | Aggregation of expressions over one array | 3 | 5 | P2 | Implemented | — |
| [A09](group-operations-and-aggregation.md#a09) | Group operations over arrays of references and interfaces | 2–3 | 5 | P1 | Implemented | — |
| [A10](group-operations-and-aggregation.md#a10) | Heterogeneous groups by an interface | 2 | 5 | P1 | Implemented | — |
| [A11](group-operations-and-aggregation.md#a11) | Declaration of the default aggregation in an interface or type | 1–2 | 4 | P2 | Implemented | Run-time verification remains. |
| [A12](group-operations-and-aggregation.md#a12) | Optional implicit aggregations over an array | 1–2 | 3 | P3 | Deferred | — |
| [A13](group-operations-and-aggregation.md#a13) | Conversion of a group to one interface (Composite) | 3–4 | 5 | P2 | Implemented | Run-time verification remains. |
| [A14](group-operations-and-aggregation.md#a14) | Automatically generated interface adapters | 3–4 | 5 | P2 | Implemented | Run-time verification remains. |
| [A15](group-operations-and-aggregation.md#a15) | Hierarchical composition of groups | 4 | 5 | P2 | Implemented | Run-time verification remains. |
| [A16](group-operations-and-aggregation.md#a16) | Optimizing flattening of groups and direct calls | 3–4 | 4 | P3 | Deferred | — |
| [A17](group-operations-and-aggregation.md#a17) | Group subscription to events and identification of the source | 3–4 | 5 | P2 | Implemented | Run-time verification remains. |
| [A18](group-operations-and-aggregation.md#a18) | Reactive operators over an aggregated value | 2–3 | 5 | P2 | Implemented | — |
| [A19](group-operations-and-aggregation.md#a19) | State operators inside an aggregation, state for each element | 4 | 4 | P3 | Deferred | — |
| [A20](group-operations-and-aggregation.md#a20) | `empty:` – substitute value of an empty aggregation | 2 | 5 | P1 | Implemented | — |
| [J01](json.md#j01) | Declarative extraction of values from JSON | 4 | 5 | P2 | Implemented | Run-time verification remains. |
| [J02](json.md#j02) | Access by a constant JSON path | 2 | 4 | P2 | Implemented | Run-time verification remains. |
| [J03](json.md#j03) | Optional JSON items | 2 | 5 | P2 | Implemented | Run-time verification remains. |
| [J04](json.md#j04) | Default values of missing items | 2 | 5 | P2 | Implemented | Run-time verification remains. |
| [J05](json.md#j05) | Deserialization of arrays and arrays of structures | 4 | 4 | P3 | Implemented | Run-time verification remains. |
| [J06](json.md#j06) | Generated serialization of structures | 3 | 5 | P2 | Implemented | Run-time verification remains. |
| [J07](json.md#j07) | Generated deserialization of structures | 4 | 5 | P2 | Implemented | Run-time verification remains. |
| [J08](json.md#j08) | Attributes for JSON serialization/deserialization | 2 | 4 | P3 | Implemented | Run-time verification remains. |
| [J09](json.md#j09) | Single-pass JSON scanner/parser | 4 | 5 | P1 | Implemented | Run-time verification remains. |
| [J10](json.md#j10) | Atomic deserialization (validation and commit) | 3 | 5 | P2 | Implemented | Run-time verification remains. |
| [O01](optimizations.md#o01) | Constant folding | 1–2 | 5 | P1 | Implemented | — |
| [O02](optimizations.md#o02) | Constant propagation | 2–3 | 4 | P2 | Partial | Propagation of verified scalar locals in the CFG. |
| [O03](optimizations.md#o03) | Dead code / unused code elimination | 2–3 | 5 | P1 | Implemented | — |
| [O04](optimizations.md#o04) | Algebraic simplification and strength reduction | 1–2 | 3 | P2 | Implemented | — |
| [O05](optimizations.md#o05) | Inlining of function and method bodies | 3 | 5 | P2 | Partial | Optional automatic inlining of short functions and direct methods; without a keyword `inline`. |
| [O06](optimizations.md#o06) | Automatic loop unrolling | 2–3 | 4 | P2 | Partial | Group calls and short foreach loops over fixed arrays. |
| [O07](optimizations.md#o07) | Devirtualization of interface calls | 3 | 4 | P2 | Partial | Direct calls with a proven target, sharing and specialization of getters. |
| [O08](optimizations.md#o08) | Elimination of statically known references | 3–4 | 5 | P2 | Partial | Optional direct addressing of statically bound ports and sharing of the bit base; the storage of the reference stays. |
| [O09](optimizations.md#o09) | Specialization of instances / partial evaluation | 4–5 | 5 | P3 | Partial | Optional variants of methods by a known configuration or port binding, and simplification of constant computed inputs. |
| [O10](optimizations.md#o10) | Sharing of the memory of local variables | 3–4 | 4 | P3 | Implemented | — |
| [O11](optimizations.md#o11) | Common subexpression elimination | 3 | 3 | P3 | Partial | Pure expressions of scalar locals and redundant frame copies. |
| [O12](optimizations.md#o12) | Peephole optimization of xPRO | 2–3 | 4 | P2 | Partial | Folding constants into an instruction and simplification of jumps. |
| [O13](optimizations.md#o13) | Optimization modes and report | 2–3 | 4 | P2 | Partial | The options O02, O05, O06, O07, O08, O09, O11, O12, O15 and O16 in `optimizations` and a report of the applied rules (`--optimization-report`); presets of modes are not implemented. |
| [O14](optimizations.md#o14) | Splitting of deep expressions for the xPRO stack | 2–3 | 5 | P1 | Implemented | — |
| [O15](optimizations.md#o15) | Common initialization of equal instances | 3 | 4 | P2 | Implemented | One initialization routine for array elements, differing values through the stack. |
| [O16](optimizations.md#o16) | Common timer routines | 2–3 | 4 | P2 | Implemented | `hold` and `duration` call one routine, the state stays in the instance. |

### Rating scales

**Implementation difficulty:** 1 – trivial local change; 2 – smaller extension; 3 – a new phase of analysis or nontrivial code generation; 4 – changes in several layers of the compiler; 5 – a major change of the execution model or architecture. A range (for example 2–3) expresses the difference between the minimal and the full variant. The estimates are relative, not in time.

**Usefulness:** 1 – marginal; 2 – mostly for comfort; 3 – useful in specific situations; 4 – often usable; 5 – essential for ordinary PLC programs or the concept of Takt.

**Priority.** P1 means basic infrastructure, P2 follow-up extensions and P3 optional or experimental development. The priority considers usefulness, dependencies and the risk of complex semantics. For E09 the analysis and basic views are P1, the follow-up views P2.

**Implementation state:** `Proposal` → `Specified` → `In progress` → `Implemented` → `Verified`. Other possible states: `Partial`, `Deferred`, `Rejected`. The state `Verified` means that the semantics were verified by tests and, as needed, on the target PLC or simulator, not just a successful compilation ([conditions](../../../docs/developers/development.md#when-something-is-verified)). A chapter is closed when each of its items is `Implemented` (or `Verified`), `Deferred` or `Rejected`. Deferred are L51, L54, E07, A12, A16, A19 and general loop unrolling (O06); outside the scope of their items the following are deferred: metadata of `typedef` (L39), `offsetof` (L40), `shutdown` (R08) and initial values of `global retain` (L12), removal of data and dead writes (O03), rules for real types and strength reduction (O04), and sharing of user locals and static memory (O10). A11, A13 and A14 stayed in scope and are implemented.
