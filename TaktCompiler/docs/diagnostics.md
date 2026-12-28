# Compiler diagnostics

Format: `file(line,column): error TKnnnn: message` (lines and columns from 1). The codes are stable.

## TK0xxx – syntax (implemented)

| Code | Meaning | Example |
|---|---|---|
| TK0001 | Unexpected token; it gives the expected tokens (if there are ≤ 8), and a hint for a missing `;` at the end of a line | `Type Light {` → `unexpected '{'; expected '('` |
| TK0002 | Invalid character; for a non-ASCII one it recalls the rule of ASCII identifiers | `bool stateŘ;` |
| TK0003 | A number joined with letters (for example an invalid time unit) | `500msx`, `1.5sec` |
| TK0004 | Unterminated string | `"abc` |
| TK0005 | Unterminated block comment | `/* …` |
| TK0006 | An integer outside the range of 64 bits | `99999999999999999999` |
| TK0007 | A time literal outside the range of the signed 32-bit TIME | `600h`, `2147483648ms` |
| TK0008 | Invalid array dimension (the length is not positive, reversed bounds) | `int[0] a;`, `int[5..1] a;` |
| TK0009 | The file cannot be read | |
| TK0010 | Invalid date or time literal, or an invalid constant part of `date`/`tod`/`dt` from numbers (D-081) | `@2026-02-29`, `@24:00`, `date(2023, 2, 29)`, `date(year, 13, 1)` |
| TK0011 | Units repeat, are not in descending order, or a fraction cannot be expressed in whole milliseconds | `1s2min`, `1min2m`, `0.1ms` |
| TK0012 | Invalid delimiters or indentation of a multiline raw string | A line of text starts before the indentation of the closing quotes |
| TK0013 | Invalid preprocessor directive, its condition or pairing | `#else` without `#if`, a missing `#endif`, a statement after `#else` |
| TK0014 | An error requested by an active directive `#error` | `#error Select a build mode.` |
| TK0015 | A warning requested by an active directive `#warning` | `#warning Simulation build.` |
| TK0016 | error | invalid interpolated string: {0} |
| TK0017 | error | invalid JSON template: {0} |

## TK0100 – project

| Code | Meaning |
|---|---|
| TK0100 | an error of the project file, a missing source, library or symbol catalog |
| TK0101 | warning: the `.PLC` of the Mosaic project lacks a setting that Takt needs for published variables (`.pub`, `.pux` V3 UTF-8, `.exp`, sending to the PLC; D-058), or files are sent under a shortened name `shortedsend` with a part longer than 8 characters (D-092) |

## Semantics (stage B, implemented)

The texts are templates (`{0}` = a filled-in value). Each code has a test in `tests/Takt.Tests/Semantics/SemanticErrorTests.cs`.

### TK1xxx – names and symbols

| Code | Severity | Text |
|---|---|---|
| TK1001 | error | '{0}' is already declared in {1} |
| TK1002 | error | the name '{0}' does not exist in the current context |
| TK1003 | error | type '{0}' not found |
| TK1004 | error | '{0}' is ambiguous: {1} |
| TK1005 | error | namespace or IEC library '{0}' not found |
| TK1006 | error | '{0}' is a {1}, not a {2} |
| TK1007 | error | '{0}' does not contain a member '{1}' |
| TK1008 | error | '{0}' is the name of a built-in type and cannot be declared |
| TK1009 | error | extern '{0}' does not match any IEC global variable |
| TK1010 | error | '{0}' is used both as a namespace and as a declaration |
| TK1011 | error | a local variable, constant or parameter '{0}' is already defined in this or an enclosing scope |
| TK1012 | error | IEC symbol '{0}' has type '{1}', which Takt 0.2 cannot represent |
| TK1013 | error | cyclic dependency on type alias '{0}' |

### TK2xxx – types

| Code | Severity | Text |
|---|---|---|
| TK2001 | error | cannot implicitly convert '{0}' to '{1}' |
| TK2002 | error | operator '{0}' cannot be applied to operands of type '{1}' and '{2}' |
| TK2003 | error | operator '{0}' cannot be applied to an operand of type '{1}' |
| TK2004 | error | constant value {0} is out of the range of '{1}' |
| TK2005 | error | '{0}' does not implement interface method '{1}' |
| TK2006 | error | method '{0}' does not match the signature of interface method '{1}': {2} |
| TK2007 | error | '{0}' is not an interface |
| TK2008 | error | {0} is not supported in Takt 0.2 |
| TK2009 | error | interface '{0}' can only be used through a 'ref' reference |
| TK2010 | error | program '{0}' cannot be used as a type |
| TK2011 | error | type '{0}' contains itself through {1}; instances must have a finite static size |
| TK2012 | error | array '{0}' needs a length; only reference arrays may infer it from the initializer |
| TK2013 | error | condition must be of type 'bool', not '{0}' |
| TK2014 | error | instances of '{0}' cannot be copied by assignment |
| TK2015 | error | {0} has no value (void) |
| TK2016 | error | interface '{0}' is listed more than once |
| TK2017 | error | cannot index a value of type '{0}' |
| TK2018 | error | index {0} is outside the bounds of '{1}' ({2}) |
| TK2019 | error | {0} |
| TK2020 | error | array index must be an integer, not '{0}' |
| TK2022 | error | division by constant zero |
| TK2023 | error | cannot convert '{0}' to '{1}' |
| TK2024 | error | use '({0})value' for an explicit conversion |
| TK2025 | error | underlying type of enum '{0}' must be an integer type (byte, sbyte, short, ushort, int, uint), not '{1}' |
| TK2026 | error | value of '{0}.{1}' ({2}) is out of the range of '{3}' |
| TK2027 | error | shift count {0} is out of the range 0..31 |
| TK2028 | error | {0} cannot be a member of struct '{1}' |
| TK2029 | error | string capacity must be 1..255, not '{0}' (string[N] is a string of at most N characters) |
| TK2030 | error | string literal {0} |
| TK2031 | error | '{0}' has {1} dimension(s), {2} index(es) given |
| TK2032 | error | the branches of '?:' have no common type: '{0}' and '{1}' |
| TK2033 | error | static assertion requires a constant bool expression |
| TK2034 | error | static assertion failed{0} |
| TK2035 | error | '{0}' requires {1} |
| TK2036 | error | cyclic dependency on constant '{0}' |
| TK2037 | error | value of constant '{0}' exceeds its string capacity of {1} |
| TK2038 | error | constant '{0}' must be accessed through its declaring type '{1}' |
| TK2039 | error | static if requires a constant bool expression |
| TK2040 | error | readonly member '{0}' {1} |
| TK2041 | error | '{0}' requires a run-time method of a Takt type or program without [IecExport] |
| TK2042 | error | '{0}' requires one positional bool argument |
| TK2043 | error | '{0}' requires one positional scalar or string argument |
| TK2044 | error | 'firstCycle()' requires a run-time value expression in a project with a root program |
| TK2045 | error | 'firstCycle()' takes no arguments |
| TK2046 | error | a bulk array call {0} |
| TK2047 | error | '{0}' {1} (invalid context, projection, array length or the argument `empty:` for an aggregation) |
| TK2048 | error | property '{0}' {1} |
| TK2049 | error | '{0}' {1} (invalid time condition or interval) |
| TK2050 | error | {0} (invalid use of an event or its handler) |
| TK2051 | error | range membership requires a common ordered type, not '{0}', '{1}' and '{2}' |
| TK2052 | error | the lower bound of a constant range exceeds its upper bound |
| TK2053 | error | membership requires a scalar or string value, not '{0}' |
| TK2054 | error | bit ranges require a byte, word or dword receiver, not '{0}' |
| TK2055 | error | bit selection requires an integer index or constant integer range bounds |
| TK2056 | error | bit bounds {0}..{1} must be ordered and within 0..{2} for '{3}' |
| TK2057 | error | bit range assignment requires an integral value within 0..{0} |
| TK2058 | error | parameter '{0}' must be a scalar or string passed by value to have a default |
| TK2059 | error | required parameter '{0}' must precede parameters with defaults |
| TK2060 | error | a 'var' declaration requires an initializer expression with its own type |
| TK2061 | error | cannot infer a local value of type '{0}' with 'var' |
| TK2062 | error | typedef '{0}' requires a built-in numeric or bit-string type, not '{1}' |
| TK2063 | error | enum member '{0}' requires a constant integer or a value of its own enum type |
| TK2064 | error | array membership requires an addressable array of scalar or string elements, not '{0}' |
| TK2065 | error | switch expression requires exhaustive patterns or one '_' arm in the last position |
| TK2066 | error | switch arms need an unambiguous common scalar or string type: {0} |
| TK2067 | error | '{0}' requires {2} as its first argument, not '{1}' |
| TK2069 | error | the lower clamp bound exceeds the upper bound |
| TK2070 | error | array dimension must be a positional compile-time integer in the range 0..{0} |
| TK2071 | error | argument '{0}' of string method '{1}' cannot be negative |
| TK2072 | error | a value of type '{0}' cannot be interpolated |
| TK2073 | error | format '{0}' is not valid for '{1}' here: F0..F9 formats a float or double, D1..D9 an integer outside JSON |
| TK2074 | error | a value of type '{0}'{1} is not a JSON value: use a string, bool, integer, enum, or a float or double with a format F0..F9 |
| TK2075 | warning | the JSON text may need {0} bytes but the destination holds {1}; a longer message becomes an empty string (use string[N tracked] to detect it) |
| TK2076 | warning | the text needs at least {0} bytes but the destination holds {1}; the rest is always cut |
| TK2077 | error | the constant JSON text has {0} bytes but the destination holds {1} |
| TK2078 | error | {0} |
| TK2079 | error | '{0}' cannot receive a JSON value: {1} |
| TK2080 | error | type '{0}' has no JSON representation here: {1} |
| TK2081 | error | invalid JSON mapping: {0} |
| TK2082 | error | invalid JSON path "{0}": {1} |
| TK2083 | error | attribute [{0}] {1} |
| TK2084 | error | an array bound or a string capacity must be a constant integer expression |
| TK2085 | error | a multiple assignment has {0} targets but {1} values |
| TK2086 | error | a target of a multiple assignment must be a variable, field or element, not a property or a bit selection |
| TK2087 | error | '{0}' is assigned twice in one multiple assignment |
| TK2088 | error | alias '{0}' must name {1} |
| TK2089 | error | 'triggered' requires an event (rising, falling, changed, after, every or repeat of an event), not a level; use rising(...) to react to its edge |
| TK2090 | error | the operand of '{0}' must be a reactive expression: pulse, delay, blink, hold, repeat, then, rising, falling, changed, after or every |
| TK2091 | error | 'triggered', 'until' and 'while' cannot be used inside the operand of another reactive expression |
| TK2092 | error | 'triggered' and 'while' cannot be combined |
| TK2093 | error | '{0}' is repeated or out of order; write at most one 'triggered', 'until' and 'while', in this order |
| TK2094 | error | the source of 'repeat' cannot be pulse, delay, repeat or a finite 'then': a finished source never produces again |
| TK2095 | error | the count of 'repeat' must be a constant integer in the range 0..2147483647 |
| TK2096 | error | 'on repeat' requires an event source; use 'if' or rising(...) for a level source |
| TK2097 | warning | this finite reactive expression has no 'triggered' or 'while': it runs only once per instance, from the first time this code is reached |
| TK2098 | warning | a reactive expression in a loop shares one state among all iterations |
| TK2099 | error | every operand of 'then' except the last must finish by itself: pulse, delay, repeat or a finite 'then' |
| TK2100 | error | invalid use of 'signal': {0} |
| TK2101 | error | '{0}' does not implement interface event '{1}' |
| TK2102 | error | event '{0}' does not match interface event '{1}': {2} |
| TK2103 | error | [Aggregate] on '{0}' {1} |
| TK2104 | error | '{0}' cannot be used as one '{1}': {2} |
| TK2105 | error | the empty group '{0}' cannot be used as one '{1}': '{2}' aggregates with '{3}', which has no value for no elements |
| TK2106 | error | reference member '{0}' cannot have this initializer: {1} |
| TK2107 | error | constant array '{0}' has {1} value(s), its length is {2} |
| TK2108 | error | constant array '{0}' is data in code memory: {1} |
| TK2109 | error | '{0}' takes one argument (a conversion) or {1}, all positional |
| TK2110 | error | '{0}' requires a run-time value expression{1} |
| TK2111 | error | Invalid declaration or use of `Tasks`, an unknown task or operation. |
| TK2112 | error | Invalid target or operator of a chained assignment. |
| TK2113 | error | the type of {0} '{1}' depends on itself (through the bound of an array or a string capacity) |

### TK3xxx – bindings and initialization

| Code | Severity | Text |
|---|---|---|
| TK3001 | error | reference '{0}' of '{1}' must be bound in the initializer of '{2}' |
| TK3002 | error | '{0}' must be bound to a named variable, member or instance, not to an expression |
| TK3003 | error | '{0}' is read-only and cannot be bound to '{1}' reference '{2}' |
| TK3004 | error | reference '{0}' of type '{1}' cannot be bound to '{2}' of type '{3}' |
| TK3005 | error | member '{0}' is initialized more than once |
| TK3006 | error | '{0}' has no member '{1}' |
| TK3007 | error | initial value of '{0}' must be a constant expression |
| TK3008 | error | array initializer has {0} element(s), '{1}' has length {2} |
| TK3009 | error | binding uses {0}, which is declared later; declare {1} first |
| TK3010 | error | reference array '{0}' must be initialized with an array of references, e.g. [&a, &b] |
| TK3011 | error | {0} |
| TK3012 | error | an object initializer can only initialize an instance of a type, not '{0}' |
| TK3013 | error | reference variable '{0}' must be initialized with a variable it refers to |
| TK3014 | error | cannot assign to '{0}': {1} |
| TK3015 | error | the left-hand side of an assignment must be a variable, member or array element |

### TK4xxx – control flow and calls

| Code | Severity | Text |
|---|---|---|
| TK4001 | error | not all code paths of '{0}' return a value |
| TK4002 | error | {0} |
| TK4003 | error | '{0}' can only be used inside {1} |
| TK4004 | error | only an assignment, increment, decrement or a call can be used as a statement |
| TK4005 | error | an assignment can only be used as a statement (design decision D-009) |
| TK4006 | error | '{0}' takes {1} argument(s), {2} given |
| TK4007 | error | argument for parameter '{0}' must be passed {1} |
| TK4008 | error | '{0}' is not a method or function |
| TK4009 | error | recursion is not allowed: {0} |
| TK4010 | error | call depth {0} exceeds the limit {1} of target {2}: {3} |
| TK4011 | error | {0} |
| TK4012 | error | implicit entry 'Takt' in program '{0}' must be declared as 'void Takt()' without parameters |
| TK4013 | error | program '{0}' cannot declare reference member '{1}': nothing can bind it (only a 'ref' member of an interface type can be bound by its own initializer) |
| TK4014 | error | {0} |
| TK4015 | error | {0} |
| TK4016 | error | a '{0}' argument must be a writable variable |
| TK4017 | warning | call depth of IEC function blocks is unknown; the computed depth {0} counts each IEC call as one level |
| TK4018 | warning | [IecExport] type '{0}': called from an ST program, the call depth is at least {1} (limit {2} of target {3}); Takt does not know how deep the ST code calls it (D-057) |
| TK4027 | warning in the dependency graph | synchronous dependency analysis is incomplete: '{0}' may execute unknown code |
| TK4028 | error | A process not available on the target, a collision with an IEC process or the range P10–P40 used up. |
| TK4019 | error | '{0}' requires an argument for parameter '{1}' |
| TK4020 | error | a declaration in an 'out' argument requires a standalone Takt call or a call that is the condition of an 'if' or an operand of its '&&' chain |
| TK4021 | error | switch selector must be scalar, not '{0}' |
| TK4022 | error | case label must be a compile-time constant |
| TK4023 | error | duplicate case value |
| TK4024 | error | switch can have only one default label |
| TK4025 | error | switch section can reach its end without an explicit exit |
| TK4026 | error | 'nobreak' must be the last top-level statement of a switch section followed by another section |

### TK5xxx – attributes and exports

| Code | Severity | Text |
|---|---|---|
| TK5001 | error | unknown attribute '{0}' |
| TK5002 | error | attribute '{0}' is not valid on {1} |
| TK5003 | error | [IecExport] type '{0}' must declare 'void Takt()' without parameters |
| TK5004 | error | [IecExport] type '{0}': {1} |
| TK5005 | error | external IEC name '{0}' collides with '{1}' (IEC names are case-insensitive) |
| TK5006 | error | PUBLIC name '{0}' collides with '{1}' (PLC symbols are case-insensitive) |
| TK5007 | error | attribute '{0}': {1} |
| TK5009 | error | [{0}] can only mark a data member or global of a built-in type or string[N], not '{1}' |
| TK5010 | error | Home Assistant entity id '{0}' of '{1}' is already used by '{2}' |
| TK5011 | error | [{0}] {1} (an HA attribute on an unsuitable target or type, two HA attributes on one variable) |
| TK5012 | error | web view '{0}': {1} (an error in the description of a web overview, D-041; only `takt build` reports it) |
| TK5013 | error | device type '{0}': {1} (a type with `[Device]`: a wrong or unknown profile, a missing required property or command of the profile, D-088) |
| TK5014 | error | export member '{0}' of '{1}': {2} (the properties `[Status]`/`[Control]` or the command `[Command]`: a type without `[Device]`, a property outside the profile, a duplicate property, `[Status]` on a write-only property, an unsuitable type, `[Control]` without a setter, a unit on a `bool`, `Min`/`Max` on a non-numeric property, a command with a return value or unsuitable parameters, `Segment` of a property in a type with the strategy `full`, D-091) |
| TK5015 | error | property '{0}' of '{1}': {2} (`Min`/`Max` outside the range of the property type, a non-integer limit of an integer property, `Min` > `Max`) |
| TK5016 | error | exported instance '{0}': {1} (`[Web]` on an instance of a type without `[Device]`, an unsupported array of components, an explicit `Id` on an array, a collision of web IDs, different segments in `[Web]` and in the HA attribute) |
| TK5017 | error | unknown export segment '{0}' (segments of the project: {1}) (a `Segment` of a property, type, `[Web]` or HA attribute that the section `"export"` of the project does not know, D-089) |
| TK5018 | error | export segment '{0}': {1} (a segment longer than 65,535 B; only `takt build` reports it, D-089) |
| TK5019 | warning | export: {0} (a segment or the whole export root over 8,192 B, the limit of one web page; only `takt build` reports it, D-089) |
| TK5020 | error | export strategy 'full' of '{0}': {1} (the type of an instance with the strategy `full` has no verified layout – a reference to an interface, an array of references, a tracked string, an IEC block, `[IecExport]` –, so the block of the instance cannot be decomposed; only `takt build` reports it, D-091) |
| TK5021 | error | {0} (`takt mosaic-verify` reports it after the compilation by Mosaic: the layout manifest or the export catalog does not match the map `.map`, the catalog belongs to another Takt build (`layoutHash`), the compiled program has another revision than the catalog (listing `.lst`), the map is older than the catalog or missing; TaktBridge then marks the build as failed and does not upload it, D-092) |

## The xPRO profile

| Code | Meaning |
|---|---|
| TK9001 | a limit of the xPRO target. `check` reports a method shared by several interfaces, an array of instances with slice ports and a nested Takt component or a local array in an `[IecExport]` type. `build` reports limits that arise in addressing, initialization or emission of the adapter. [Overview of the limits](../../docs-web/src/content/docs/reference/platformy-plc.md) |
| TK9002 | an expression needs more than 8 levels of the PLC stack and the automatic splitting (D-056) could not decompose it – only a fallback case |
