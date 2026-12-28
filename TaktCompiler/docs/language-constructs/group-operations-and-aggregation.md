# Group operations, aggregation and composition of interfaces

[← Overview of language constructs and proposals](README.md)

## Current implementation

| ID | Construct | State | Implemented | Remaining |
|---|---|---|---|---|
| [A01](#a01) | `foreach` – iteration over arrays and references | Implemented |  | — |
| [A02](#a02) | Group calls of `void` methods over an array | Implemented |  | — |
| [A03](#a03) | Group calls of methods with parameters | Implemented |  | — |
| [A04](#a04) | Logical aggregations – `any`, `all`, `none` | Implemented |  | — |
| [A05](#a05) | `count` – number of elements that meet a condition | Implemented |  | — |
| [A06](#a06) | Numeric aggregations – `sum`, `min`, `max`, `avg` | Implemented |  | Run-time verification. |
| [A07](#a07) | Aggregation of member variables and properties | Implemented |  | — |
| [A08](#a08) | Aggregation of expressions over one array | Implemented |  | — |
| [A09](#a09) | Group operations over arrays of references and interfaces | Implemented |  | Devirtualization is the separate proposal [O07](optimizations.md#o07). |
| [A10](#a10) | Heterogeneous groups by an interface | Implemented |  | — |
| [A11](#a11) | Declaration of the default aggregation in an interface or type | Implemented |  | Run-time verification. |
| [A12](#a12) | Optional implicit aggregations over an array | Deferred |  | Implicit reduction from the declared contract in a direct call over an array. |
| [A13](#a13) | Conversion of a group to one interface (Composite) | Implemented |  | Run-time verification. |
| [A14](#a14) | Automatically generated interface adapters | Implemented |  | Run-time verification. A direct call without an adapter is [A16](#a16). |
| [A15](#a15) | Hierarchical composition of groups | Implemented |  | Run-time verification. |
| [A16](#a16) | Optimizing flattening of groups and direct calls | Deferred |  | Flattening of automatically generated groups while the order and the semantics are kept. |
| [A17](#a17) | Group subscription to events and identification of the source | Implemented |  | Run-time verification. |
| [A18](#a18) | Reactive operators over an aggregated value | Implemented |  | State for every element is the separate proposal [A19](#a19). |
| [A19](#a19) | State operators inside an aggregation, state for each element | Deferred |  | Separate state and sampling of every element inside an aggregation. |
| [A20](#a20) | `empty:` – substitute value of an empty aggregation | Implemented |  | — |

The statement `devices.SwitchOff();` calls `SwitchOff` one after another for every element of the array. A repeated reference means a repeated call on the same instance. The array must be one-dimensional: a multidimensional array of components or of references to interfaces cannot be declared (TK2008). `ref` or `out` parameters can be handled by an explicit [`foreach`](#a01).

The expressions `any(devices.IsOn())` and `count(devices.IsOn())` work with return values of the type `bool`. The array is determined once and the value arguments of the method are evaluated in the order of writing before the loop. For an empty pass `any` returns `false`, `all` and `none` return `true` and `count` returns `0`. `countof` determines the size of the array during compilation.

### Example of the supported form

```csharp
interface ISwitchable
{
    void SwitchOff();
}

type Light : ISwitchable
{
    ref bool relay;
    void SwitchOff() { relay = false; }
}

type Group
{
    ref ISwitchable[] members;
    void SwitchAllOff()
    {
        members.SwitchOff();
    }
}

program Main
{
    bool output;
    Light light = { relay = &output };
    Group group = { members = [&light] };
    void Takt() { group.SwitchAllOff(); }
}
```

The sources are in the [example of a heterogeneous group](../../../examples/03-interfaces-and-groups/Groups.takt), the [binding of members and calls](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), the [analysis of `foreach`](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs) and the [semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs).

## Catalog A

The examples in this part use the working proposed syntax. The supported form and the scope are in the table and at the individual items.

### Starting points and principles of the design

Takt is a static component language for Teco Foxtrot. Group operations are meant to simplify the work with groups of components without introducing lambdas, generics, dynamic collections, enumerators or allocation of objects at run time. Arrays of objects, references and interfaces already provide a natural basis for this functionality.

The basic design distinguishes three levels:

```csharp
lights.SwitchOff();           // Group command
any(lights.IsOn());           // Explicit aggregation of the results
lightingGroup.IsOn();         // Call of a single composite component
```

- A group command has a natural unambiguous meaning: call the method of all elements.
- For return values, explicit aggregation is the basic and preferred form. The same method can be used with different aggregators.
- A default aggregation declared by the author of the interface is an optional extension, important mainly for the composition of groups into one interface.
- The syntactic shortcuts compile to ordinary loops, conditional jumps and calls; unrolling of a loop is an optimization, not a mandatory property.
- The order is deterministic; the static structure makes it possible to analyse aliases, calls and event bindings.
- Takt identifiers are case-sensitive, identifiers from the IEC environment case-insensitive, in accordance with the design so far.

## Group operations and explicit aggregation

<a id="a01"></a>

### A01 – Iteration over an array (`foreach`)

**Supported behaviour.** The type of the element is written in the iteration. For example `foreach (Light light in lights) light.SwitchOff();` works with the existing instance. For an array of references use `foreach (ref ISwitchable light in group) light.SwitchOff();`. For arrays of values the iteration variable is read-only, for structures it is a copy. A multidimensional array is walked by rows.

**Difficulty:** 2 · **Usefulness:** 5

**Reason:** simple group operations over lights, blinds, rooms and arrays of references to interfaces.

```csharp
foreach (Light light in lights)
    light.SwitchOff();
```

**Implementation.** The binder checks the exact type of the element and the match of `ref` with the kind of the array. The lowering to IR creates an indexed loop over the captured array, its fixed or run-time length and the same targets of the references. `continue` goes to the step of the loop and `break` after the loop. [Binding of `foreach`](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs#L383), [lowering to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L361), [test of groups and explicit calls](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs#L287), [test of the program `Types`](../../tests/Integration/test_types.py).

<a id="a02"></a>

### A02 – Group call of `void` methods over an array

**Supported behaviour.** `lights.SwitchOff();` calls a `void` method over the original instances in the order of the elements as in `foreach`.

**Difficulty:** 2 · **Usefulness:** 5

**Reason:** the most frequent body of a `foreach` may be a single method call. Shorter code for switching lights off, resetting sensors, cyclic handling of components and so on.

```csharp
Light[3] lights;
lights.SwitchOff();
lights.Takt();
```

**Implementation:** when a call is bound to a member of an array, first look for a real member of the array, then for a method of the element type. If the method returns `void`, create an internal node of a group call and lower it to the equivalent of:

```csharp
foreach (Light light in lights)
    light.SwitchOff();
```

The elements are processed in ascending order of the indexes and a run-time length of zero leaves the call out. `lights.Takt()` is an explicit call of a method. For the group use of a return value there is the aggregation expression. The binder uses `BoundArrayCall`, which is lowered to a loop with a call over every element. [Binding of the group call](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1466), [lowering of the call to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L372), [test of the limits and the order](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L263).

<a id="a03"></a>

### A03 – Group call of methods with parameters

**Supported behaviour.** After the array is determined, positional and named value arguments are evaluated once in the order of writing and passed to all calls. `ref` and `out` parameters require an explicit `foreach`.

**Difficulty:** 2 · **Usefulness:** 5

**Reason:** the same control of several components by one statement, for example setting the position of blinds, the brightness or a mode.

```csharp
blinds.SetPosition(50);
lights.SetBrightness(GetBrightness());
```

**Implementation.** After the array is captured, the compiler stores the arguments, evaluated once, in helper variables. It passes them to the frame of the method by the signature. The capture takes place for an empty array too. The binder rejects group passing of `ref` and `out`. [Binding of arguments](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1466), [capture of arguments in the loop](../../src/Takt.Compiler/IR/FunctionLowering.cs#L372), [test of the evaluation of arguments and the rejected modes](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L263).

```csharp
int brightness = GetBrightness();
foreach (Light light in lights)
    light.SetBrightness(brightness);
```

The sample shows the order of evaluation and the repeated use of a value argument.

<a id="a04"></a>

### A04 – Logical aggregations `any`, `all`, `none`

**Difficulty:** 2 · **Usefulness:** 5

**Reason:** frequent decisions by the state of a group of devices without helper variables and manual loops.

```csharp
if (any(windows.IsOpen()))
    heating.SwitchOff();

bool allOn = all(lights.IsOn());
bool allOff = none(lights.IsOn());
```

**Implementation:** built-in type-checked aggregation constructs that accept a projection of the type `bool`. Generate a step-by-step evaluation that ends when the result is decided. Do not create an intermediate array of values.

```csharp
bool result = false;
foreach (Window window in windows)
{
    if (window.IsOpen())
    {
        result = true;
        break;
    }
}
```

`any` ends at the first `true`, `all` at the first `false`, `none` at the first `true` (the result is `false`). The remaining methods are not called, not even with optimizations off. Called methods with side effects therefore need attention; an aggregation is not a replacement for a statement that must process all elements.

The binder recognizes a call of a built-in logical aggregation if a user symbol does not hide the same name. For an empty group the loop initializes the result of `any` to `false` and of `all` and `none` to `true`. The short circuit is done by a jump at the deciding element. [Binding of the aggregation](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1490), [reduction in IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L395), [tests of the short circuit and diagnostics](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L348).

<a id="a05"></a>

### A05 – Number of elements that satisfy a condition (`count`)

**Difficulty:** 2 · **Usefulness:** 5

**Reason:** diagnostics, an overview of the state of rooms, numbers of active appliances or alarms.

```csharp
int activeLights = count(lights.IsOn());
```

**Implementation.** The binder requires a `bool` projection. The IR goes through the whole array and for every true result increases an `int` accumulator, initialized to zero. `countof(lights)` is a separate [query for the length during compilation](expressions-and-conversions.md#b03). [Binding of the aggregation](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1490), [reduction in IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L395), [test of access through one element](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L664).

<a id="a06"></a>

### A06 – Numeric aggregations `sum`, `min`, `max`, `avg`

**Implemented scope.** All four reductions over projections in the scope of [A08](#a08). An integer `sum` overflows like `+`; real `min` and `max` return NaN if any element is NaN.

**Difficulty:** 2–3 · **Usefulness:** 5

**Reason:** computation of the total power, extreme temperatures, average values and other data of a group.

```csharp
float totalPower = sum(meters.GetPower());
float maxTemperature = max(sensors.GetTemperature());
float minTemperature = min(sensors.GetTemperature());
double avgTemperature = avg(sensors.GetTemperature());
```

**Supported behaviour.** The method is called exactly once for every element, in the order of `foreach`. `sum` widens integer types smaller than 32 bits to `int` and uses the type of the method for the other types. An empty array with a derived length returns a typed zero. `min` and `max` keep the type of the method and replace the current value on a strict comparison. `avg` converts every result to `double` before the sum and divides by the length of the array.

**Overflow and invalid real values (D-060):**

- An integer `sum` behaves on overflow like the operator `+` over `int` (the same as [T04](date-and-time.md#t04)). The compiler neither checks nor saturates the overflow. If you need saturation, use `foreach` and `saturatingAdd`.
- `min` and `max` over `float` and `double` return NaN if **any** element is NaN, regardless of its position (the same as `clamp`). All elements are walked and evaluated; after the first NaN there is no more comparing. The usual comparison applies to infinities.
- `sum` and `avg` follow the real addition of the target. They add no special check.
- Real addition in `sum` and `avg` with NaN and infinities gave the same results as IEEE arithmetic in the F2 simulator. It is **not verified at run time** on K and on a physical PLC.

**Cost (measured on F2, static number of instructions).** One real `min` or `max` over an array has 25 instructions more than before (the body of `Takt()` with one `min` over `float[8]`: 33 → 58 instructions; `max` the same). Of those, about 18 more instructions run for every element that is not NaN (a bit test and a flag test). Integer `min`/`max`, `sum` and `avg` did not change. `double` has not been measured. One helper `bool` variable was added to the frame of the method.

The rule for the default value of an empty `min`, `max` and `avg` is described by [A20](#a20). [Typing of the result](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [numeric reductions in IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [tests of output types, extremes and the average](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L432), [NaN tests](../../tests/Takt.Tests/CodeGen/GroupOperationTests.cs).

<a id="a07"></a>

### A07 – Aggregation of member variables and properties

**Difficulty:** 2 · **Usefulness:** 5

**Reason:** there is no need to create methods only to read a value in an aggregation.

```csharp
float totalPower = sum(meters.Power);
bool alarm = any(detectors.Alarm);
float maxTemperature = max(sensors.Temperature);
```

**Implementation:** the same internal projection mechanism as for methods; the member is bound against the type of the element. For a property, generate an ordinary call of the getter. Respect access rights, references and side effects of getters. Do not create an array of values and do not add implicit group writes to properties; a possible group assignment is a separate future proposal.

In the current implementation a direct member is looked up by the type of the element in the same way as for `array[i].Member`. The original elements are walked and a reference array keeps the identity of their targets. The compiler reads every value at most once. Logical aggregations require `bool`, numeric aggregations require a number.

[Binding of a member projection](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1579), [lowering to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L395), [tests of members and built-in properties](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L592), [test of declared properties](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L1410).

<a id="a08"></a>

### A08 – Aggregation of expressions over one array

**Difficulty:** 3 · **Usefulness:** 5

**Reason:** to allow conditions, arithmetic expressions and combinations of several members without lambdas.

```csharp
any(sensors.Temperature > 30.0);
all(batteries.Level >= 20);
count(rooms.Temperature < desiredTemperature);
sum(meters.Voltage * meters.Current);
```

**Implementation:** in the semantic analysis of the aggregation operand, identify the single source array and introduce an implicit symbol of the current element. Map all projections of the same array to the same index. Surrounding scalar variables can be used in the usual way; independent arguments of group calls are evaluated by A03, other scalar subexpressions in the body of the projection by the ordinary rules for every element. The optimizer may take them out of the loop only if the semantics is kept.

```csharp
float result = 0;
foreach (Meter meter in meters)
    result = result + meter.Voltage * meter.Current;
```

In the first version, reject expressions with several different source arrays, for example `any(sensors.Temperature > rooms.Temperature)`. Pairing by index, a Cartesian product or a nested aggregation are different operations that should not be interchanged implicitly. The identity of the source must be recognizable without comparing values of arrays at run time.

The present compiler determines the source array once before the loop. For example in `sum(groups[i].meters.Voltage * groups[i].meters.Current)` it evaluates `i` when it selects the array `meters`, and in the pass uses the same element for both members. For a repeated selection the compiler must recognize the same path to the array and identical indexes. It compares symbols, values of constants and the structure of expressions with reads, indexing, operators, conversions and conditions. A call in an index that is not constant, for example `groups[Next()]`, can give a different result when repeated, so such a selection is allowed only with a single projection.

Then the value arguments of all calls `array.Method(arguments)` in the projection are evaluated once, in the order of occurrence of the calls and in the order of writing of the arguments inside each call. An argument can read surrounding scalar values or an explicitly indexed element, for example `array[0].Limit`. The implicit current element is available only in the loop. The arguments are also prepared for a call that a short-circuit evaluation later skips, and for an empty array too.

The methods of the element themselves and the other scalar subexpressions are evaluated during the pass by the ordinary rules of an expression including `&&`, `||` and `?:`. A nested aggregation, stateful expressions and passing `ref` or `out` in the body of a projection report TK2047.

[Recognition of the same path and index](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1615), [loop and preparation of calls in IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L395), [tests of dynamic indexes, side effects and arguments](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L664).

## Interfaces, groups and composition

<a id="a09"></a>

### A09 – Group operations over arrays of references and interfaces

**Difficulty:** 2–3 · **Usefulness:** 5

**Reason:** to apply group operations without a dependency on a particular implementation of the components.

```csharp
interface ISwitchable
{
    void SwitchOff();
    bool IsOn();
}

ref ISwitchable[3] devices;
devices.SwitchOff();
bool anyOn = any(devices.IsOn());
```

**Implementation.** The binder verifies the method against the declared type of the element and requires compatible bindings of the references. The run-time loop uses the fixed length or the pair address and length. A call through an interface uses the ordinary indirect xPRO dispatch. [Binding of element methods](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L252), [loop over an array of references](../../src/Takt.Compiler/IR/FunctionLowering.cs#L372), [test of fixed and derived arrays of references](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L296).

<a id="a10"></a>

### A10 – Heterogeneous groups by an interface

**Supported behaviour.** A port `ref ISwitchable[]` can be initialized with references to instances of different types with a common interface, for example `{ devices = [&lamp, &fan] }`. Both a group call and an explicit iteration keep the identity and repeated occurrences of references.

**Difficulty:** 2 · **Usefulness:** 5

**Reason:** to group different devices by an ability, for example all appliances that can be switched off or all power meters, regardless of the physical location and the particular type.

```csharp
type DeviceGroup
{
    ref ISwitchable[] devices;

    void SwitchOff() { devices.SwitchOff(); }
    int ActiveCount() { return count(devices.IsOn()); }
}

// Initialization of the member in the parent component:
DeviceGroup group = {
    devices = [&kitchenLight, &officeLight, &livingRoomLedStrip, &garageSocket]
};
```

**Implementation:** use the existing ports with arrays of references to an interface. The initialization verifies the compatibility of all members and stores bindings to existing instances, not copies of them. The same component can implement several interfaces and be a member of several groups. Occurrences of a repeated reference in one group are processed repeatedly by default; the compiler can warn about statically detectable duplicates, but it must not remove them itself. There is no need to introduce a heterogeneous run-time array without a common type; that is different from `static foreach` (L51).

[Binding of initializers](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs), [example of a group](../../../examples/03-interfaces-and-groups/Groups.takt), [test of repeated references and different implementations](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L296).

<a id="a11"></a>

### A11 – Declaration of a default aggregation in an interface or type

**Implemented scope.** `[Aggregate(any/all/min/max/sum)]` on an interface method. The attribute is not allowed on methods of types (without [A12](#a12) it would have no effect).

**Difficulty:** 1–2 · **Usefulness:** 4

**Reason:** the author of an interface defines what its method means for a whole group. The [conversion of an array to an interface](#a13) needs it.

```csharp
interface ILighting
{
    void SwitchOff();

    [Aggregate(any)]
    bool IsOn();

    [Aggregate(sum)]
    float GetPower();
}
```

**Supported behaviour (D-060).**

| Aggregator | Required return type |
|---|---|
| `any`, `all` | `bool` |
| `min`, `max` | numeric |
| `sum` | `int`, `uint`, `float` or `double` (a narrower type would cut the sum) |

- A `void` method needs no attribute and must not have one: a group always calls it over all elements.
- `none`, `count` and `avg` are an error already in the declaration, because [in a nested group](#aggregation-in-a-hierarchy) they do not mean the same as over all leaves. A count can be expressed by a method with `sum` that returns 0 or 1 in a leaf.
- The attribute applies only on an interface method (TK5002 elsewhere). An invalid form or type reports TK2103.
- It has no effect on a call of one instance nor on an explicit aggregation over an array (`all(lights.IsOn())`). A direct `lights.IsOn()` over an array stays an error ([A12](#a12) is deferred).
- The attribute adds neither code nor data.

[Check of the contract](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Groups.cs), [tests](../../tests/Takt.Tests/CodeGen/GroupOperationTests.cs).

<a id="a12"></a>

### A12 – Optional implicit aggregation over an array

**Difficulty:** 1–2 · **Usefulness:** 3

**Reason:** to allow a more compact form where the author of the component determined a default aggregation; at the same time to keep the possibility to express the intention of the programmer explicitly.

```csharp
if (lights.IsOn())              // default any, if A12 is allowed
    ShowIndicator();

if (all(lights.IsOn()))         // explicitly all, without a preceding any
    ShowAllOn();
```

**Implementation:** when a method with a return value is bound over an array, use the explicit aggregator if there is one. Otherwise either use A11 or issue an error, according to the chosen language mode. With an explicit aggregation, bind directly to the projection of the individual elements before the default aggregation is applied; do not create a double reduction. For a real call of a single composite component, however, its contract always applies (see A13).

| Operation | Strict mode | Optional implicit aggregation | Only in composition |
|---|---|---|---|
| `lights.SwitchOff()` | Yes | Yes | Yes |
| `any(lights.IsOn())` | Yes | Yes | Yes |
| `lights.IsOn()` over an array | Error | Only with a declared aggregation | Error |
| `ILighting group = lights` | No | Yes, with a complete contract | Yes, with a complete contract |
| `group.IsOn()` over an interface | — | Yes | Yes |

**Recommendation:** first a strict explicit aggregation; then the A11 declaration and its use in composition. A direct implicit call over an array is an optional function for a later decision. If it is to be optional at the level of the project, the mode must be part of an unambiguous configuration of both the build and the editor. The explicit form stays available in all modes. Without a declared aggregation, a direct call of a method with a result over an array is an error in the implicit mode too.

<a id="a13"></a>

### A13 – Conversion of a group to one interface (Composite)

**Implemented scope.** Implicit conversion of an array where a reference to an interface is bound. The binding is static.

**Difficulty:** 3–4 · **Usefulness:** 5

**Reason:** uniform control of a single device, a room, a floor or a house. From the outside a group behaves as a single component without a wrapping type written by hand.

```csharp
Light[3] rooms;
ref ILighting floor = &rooms;     // reference member of the root program (A15)
Remote remote = { target = &rooms };   // 'ref ILighting target' gets the whole group

floor.SwitchOff();
if (floor.IsOn())
    ShowIndicator();
```

**Supported behaviour (D-060).** An interface exists in Takt only as a reference, so this is a conversion of a **reference to an array** to a **reference to an interface**. It is implicit and arises wherever a reference to an interface is bound:

- a binding of a `ref I` member in an instance initializer,
- an element of a reference array `ref I[]` or `ref I[N]`,
- a local `ref I x = &lights;`,
- a `ref I` member of the root program with its own initializer.

The source may be an owned array of components, `ref T[N]` or `ref T[]`, whose elements implement the interface (or are the interface themselves). The source must be a named array with one dimension.

**Completeness of the contract.** The conversion requires that the interface determines the behaviour of the group for all methods: a `void` method is called over all elements in ascending order of the indexes, a method with a result must have [`[Aggregate]`](#a11). A method without a contract or with a `ref`/`out` parameter forbids the conversion (TK2104). Value arguments are evaluated once. `any` and `all` end at the deciding element as in [A04](#a04).

**Empty group.** `any` returns `false`, `all` returns `true`, `sum` returns zero and a `void` method does nothing. `min` and `max` have no value, so binding a statically empty group to an interface with such a method is the error TK2105.

**Bindings stay static.** `ref` members and elements of reference arrays are bound only in a static initializer and are not rebound at run time (a condition of [D-059](../design-decisions.md)). A local `ref` is bound once in its declaration.

**Events.** An interface with events can be composed, but `on` through a reference to a composite component is the error TK2050. A composite component neither raises nor forwards any events. For events of the individual members, subscribe to the array ([A17](#a17)); watch a change of the state of the whole group through [`on changed(any(...))`](#a18).

The interface of a composite component is a scalar view: `floor.IsOn()` is not an implicit aggregation over an array and from the outside it cannot be replaced with `all` without access to the original members.

[Conversion in the binding of references](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs), [tests](../../tests/Takt.Tests/CodeGen/GroupOperationTests.cs), [sample](../../tests/verify/Composite.takt).

<a id="a14"></a>

### A14 – Automatically generated interface adapters

**Implemented scope.** A hidden type without data of its own whose `this` points to the storage of the array.

**Difficulty:** 3–4 · **Usefulness:** 5

**Reason:** to realize [A13](#a13) by the existing mechanism of interface calls, also when we pass the group to another component.

```csharp
// A conceptual equivalent of what the compiler creates for an array of ILighting implementations.
type <group.ILighting> : ILighting
{
    void SwitchOff() { items.SwitchOff(); }
    bool IsOn() { return any(items.IsOn()); }
    float GetPower() { return sum(items.GetPower()); }
}
```

**Supported behaviour.** The adapter is a hidden type that has **neither instances nor data**: `this` in the reference to the interface points directly to the existing storage of the array (an array of instances, an array of references, or the pair address and length for `ref T[]`). No second array of references arises. The code is generated once for a pair of the interface and the shape of the array (element type, owned or reference, fixed or derived length) and all arrays of the same shape share it. The bodies of the methods are the same loops as in [A02](#a02)–[A06](#a06), so the same holds for NaN and overflow. In diagnostics and in the dependency graph the adapter has the name `<group.…>` and its instance `path.to.the.array<Interface>`.

**Dependency graph.** A call through a composite reference is visible in the graph as a call of the adapter and, from it, of the individual elements. The adapter therefore adds **one level of call depth** (E09; the limit of F2 is 17, of K 16) and a group that calls itself through its members is a recursion (TK4009).

**Cost on both F2 and K (a sample with four methods, the measured static number of instructions of the generated code):**

| Shape of the source | `void` | `any` | `max` | `sum` | Total |
|---|---|---|---|---|---|
| owned array `Lamp[N]` | 28 | 28 | 34 | 29 | 119 |
| `ref ILighting[]` (call through an interface) | 42 | 42 | 48 | 43 | 175 |

- **Data:** the adapter 0 B. A reference to an interface with *k* methods takes 4·(1+*k*) B (the existing representation); an element of a reference array of an interface the same.
- **Stack:** by the existing convention, every method of a type reserves a frame for the temporaries of **all** methods of that type. The sum of the sizes of its fields in the sample is 29 B (owned array) and 45 B (`ref ILighting[]`) for every level of the hierarchy; it grows with the number of interface methods. This is a sum from the declarations, not `__SizeOf` from MosaicL, and without the return information of calls. The real use on K must be measured.
- **Time:** one indirect call (`CAI`) and a loop more than a direct group call. Flattening is [A16](#a16).

[Generation of the adapter](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Groups.cs), [layout in IR](../../src/Takt.Compiler/IR/IrLowering.cs), [dependency graph](../../src/Takt.Compiler/Analysis/DependencyBuilder.cs).

<a id="a15"></a>

### A15 – Hierarchical composition of groups

**Implemented scope.** Groups of groups through a reference array; in the root program `ref` members with their own initializer.

**Difficulty:** 4 · **Usefulness:** 5

**Reason:** the same model for a light, a room, a floor and a building, without having to implement a type only for grouping.

```csharp
program Main
{
    Light[3] kitchenLights;
    Light[5] livingRoomLights;
    Light[3] officeLights;
    Light[2] bedroomLights;

    ref ILighting[] groundFloor = [&kitchenLights, &livingRoomLights];
    ref ILighting[] firstFloor = [&officeLights, &bedroomLights];
    ref ILighting[] house = [&groundFloor, &firstFloor];
    ref ILighting building = &house;

    void Takt()
    {
        building.SwitchOff();
        bool lit = any(house.IsOn());
    }
}
```

**Supported behaviour (D-060).** A group is a reference array whose elements are single components, arrays ([A13](#a13)) or references to interfaces declared earlier. The same can be written in initializers of types with `ref ILighting[] items`.

**Reference members of the root program.** The root program may have a `ref` member with its own initializer, only for interfaces: `ref I x = &…;`, `ref I[] x = [ … ];` or `ref I[N] x = [ … ];`. Without an initializer it stays TK4013, other types and `in`/`out` report TK2106, and so does an initializer of a `ref` member inside a `type`. The bindings are performed in the order of declarations together with the fields, so an initializer may use only an **earlier** declared reference member of the program (TK3009). Thus neither a cycle nor a copy of a reference not yet set can arise. They cannot be rebound at run time.

**Order and meaning.** The elements are processed in the order of the initializer, nested groups at the place of their element. A group is not a set: a component listed twice is called twice. The direct members of `house` are floors, so `count(house.IsOn())` counts lit floors, not lights. The aggregators allowed in [A11](#a11) give the same meaning over a hierarchy as over the leaves (for a real `sum` the rounding may differ by the order of addition). A cycle through a reference to a component is a recursion (TK4009).

**Memory (a reference member of the program).** `ref I x` takes 4·(1+*k*) B. An array with *n* elements takes *n*·4·(1+*k*) B and `ref I[]` another 8 B for the address and the length. The call depth grows by one for every composite level and by another one for the interface between them; for the frames see [A14](#a14).

[Binding of initializers](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs), [tests](../../tests/Takt.Tests/CodeGen/GroupOperationTests.cs), [sample](../../tests/verify/Composite.takt).

<a id="a16"></a>

### A16 – Optimizing flattening of groups and direct calls

**Difficulty:** 3–4 · **Usefulness:** 4

**Reason:** to reduce the overhead of adapter calls, indirect calls and storage of references in a hierarchy.

```csharp
house.SwitchOff();
```

Under suitable conditions it can compile to a sequence of direct calls of the individual lights.

**Implementation:** use the analysis of static bindings (O07/O08), inlining (O05) and optional loop unrolling (O06). Allow the flattening only with proven equivalence including the order, the number of calls, short-circuit evaluation, side effects and arithmetic. Do not go through ordinary manually implemented components only because they contain arrays inside. Do not rewrite an average of groups to an average of leaves and do not remove duplicate calls without an explicit change of the contract. In the mode without optimizations the results must stay the same.

## Events and reactive operations over groups

<a id="a17"></a>

### A17 – Group subscription to events and identification of the source

**Implemented scope.** `on array.Event` and `on array[int i].Event` over a static array, also for `event bool`.

**Difficulty:** 3–4 · **Usefulness:** 5

**Reason:** to react by a single handler to an event of any member of a group and, if needed, to know which one raised it.

```csharp
on keys.StateChanged(bool state)             // without identification of the source
    UpdateLightingStatus();

on keys[int i].StateChanged(bool state)      // i = the position in this group
    PublishLightState(i, state);
```

**Supported behaviour (D-060, follows [E04–E06](events.md#e04)).**

- The source is an owned array of components, `ref T[N]` or `ref T[]` reachable by a static path (also a reference member of the program from [A15](#a15)). The elements can be components as well as interfaces with an event. The array may be only the last step of the path; `on rooms.keys.X` over an array `rooms` is not expanded.
- During compilation the compiler expands the registration to the individual instances in ascending order of the indexes. Nothing is registered at run time.
- The index is optional, has the type `int` and gives the position **in this group**, not a global identity of the instance. The other parameters match the event exactly. An index with a source that is not an array, or of another type, is the error TK2050.
- The same instance listed twice in a group is the error TK2050 (the index would not determine the source). Separate `on` blocks over the same instance still apply in the order of writing.
- An empty group subscribes to nothing.
- For `event bool` the handler is in the list of every instance at the place given by the order of writing, and `true` ends the propagation only for the given `emit`.
- It is not possible to subscribe through a reference to a [composite component](#a13).

**Cost (measured static number of instructions).** The registration itself adds neither code nor data. Every place of `emit` has its own comparison and call for every subscribed instance (the same as with individual handlers), so the code grows with the sum of the sizes of the subscribed groups. The index adds 2 instructions for every subscription.

[Expansion of handlers](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Events.cs), [tests](../../tests/Takt.Tests/CodeGen/GroupOperationTests.cs), [sample](../../tests/verify/Composite.takt).

<a id="a18"></a>

### A18 – Reactive operators over an aggregated value

**Supported behaviour.** For example `on rising(any(detectors.Alarm))` evaluates one aggregated logical value. One state per instance arises for the place where the detector is used, by the rules of [R02](cycle-and-reactivity.md#r02). Stateful expressions inside a projection are rejected. [Binding of the detector](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1766), [lowering of the detector and the aggregation to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L863), [tests of detectors and of the short circuit of an aggregation](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L384).

**Difficulty:** 2–3 · **Usefulness:** 5

**Reason:** control of technology by changes of the state of a whole group and regular publishing of group values.

```csharp
on rising(any(detectors.Alarm))
    house.EmergencyShutdown();

on falling(any(rooms.IsOccupied()))
    lights.SwitchOff();

on changed(count(lights.IsOn()))
    PublishLightingStatus();

on after(all(windows.IsClosed()), 5m)
    heating.Enable();

on every(10s)
    PublishPower(sum(meters.Power));
```

**Implementation:** first evaluate the aggregation to a scalar by A04–A08, then use the existing mechanism of the reactive construct from the [R proposals](cycle-and-reactivity.md). For example `rising(any(...))` needs one state to detect an edge of the aggregated result at the given place of the code and in the given instance. The short-circuit evaluation inside the aggregation is kept. The time of sampling, initialization after a restart, conditional execution and repeated calls of a method follow the general reactive semantics of Takt. The example of an alarm is illustrative and does not replace independent safety functions or permanent safety interlocks.

Distinguish a notification from an individual source and a change of the aggregated state:

```csharp
on lights.StateChanged
    Refresh();                       // Some member changed.

on changed(any(lights.IsOn()))
    PublishRoomState();              // The state of the group changed.
```

<a id="a19"></a>

### A19 – Stateful operators inside an aggregation, state for every element

**Difficulty:** 4 · **Usefulness:** 4

**Reason:** to detect an event of any member also when the aggregated state of the whole group did not change.

```csharp
on rising(any(detectors.Alarm))
    OnFirstAlarm();

on any(rising(detectors.Alarm))
    OnNewAlarm();
```

The first construct detects the transition of the group from no alarm to at least one alarm. The second can detect a further rising edge also when another detector stays active. Several simultaneous edges are merged into one logical value; if we need to identify every source, we use separate events or an explicit iteration with an individual state.

**Implementation:** index the state of the reactive operator by the element (for example a static array of previous values, possibly the state of every timer). For this variant design a separate sampling of all elements and a following aggregation of their results, or an equivalent merged loop without an early end of the update of states. A mere expansion of an ordinary `any` is wrong: skipped elements would not update their previous values. The sampling must have an unambiguous moment in the cycle and respect possible side effects. Do not silently introduce a change of the semantics of ordinary aggregations; if stateful sampling cannot be defined unambiguously, diagnose such a combination as unsupported in the first version.

<a id="a20"></a>

### A20 – `empty:` – substitute value of an empty aggregation

**Difficulty:** 2 · **Usefulness:** 5

In the expression `double average = avg(meters.GetPower(), empty: previousPower);` the value `previousPower` is used only for a group of length zero. `empty:` is mandatory for `min`, `max` and `avg` without a fixed positive length and optional with a fixed positive length. It follows the positional projection, uses the surrounding context and must be convertible to the type of the result. For the other aggregations the binder rejects this argument. Independent value arguments of a call in the projection are evaluated before the pass also for an empty array. [A08](#a08).

**Implementation.** The binder stores the optional substitute value in the node of the aggregation. If the length is derived, the IR branches between the reduction and the substitute expression; with a fixed positive length it generates no substitute branch. [Binding of `empty:`](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1490), [branching in IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L444), [tests of the evaluation order and diagnostics](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L524).

## Common semantic rules

### Overview of the aggregation operators

| Operator | Input type | Pass | Result of an empty group |
|---|---|---|---|
| `any` | `bool` | To the first `true` | `false` |
| `all` | `bool` | To the first `false` | `true` |
| `none` | `bool` | To the first `true` | `true` |
| `count` | `bool` | All elements | `0` |
| `sum` | Numeric | All elements | Typed zero |
| `min` | Numeric | All elements | Value of the expression `empty:` |
| `max` | Numeric | All elements | Value of the expression `empty:` |
| `avg` | Numeric | All elements | Value of the expression `empty:` |

Real `min` and `max` return NaN if any element is NaN ([A06](#a06)).

A reference array with a derived length can be initialized by `[]`. For `min`, `max` and `avg` over such an array type the caller must give `empty:`, otherwise the compiler reports TK2047. An extension to aggregations over time intervals, enums and further types depends on a defined arithmetic and is possible later.

### Aggregation in a hierarchy

| Aggregation | Composable through a hierarchy | Conditions / limits |
|---|---|---|
| `any` | Yes | The groups must provide the same `any` semantics. |
| `all` | Yes | The groups must provide the same `all` semantics. |
| `none` | Not directly | `none(none(...))` is not `none` over the leaves; `!any(...)` over the original predicate or `all` over the group state "none" can be used. |
| `sum` | Conditionally | Without a change of behaviour on overflow, conversions, rounding and a change of the order of operations. |
| `min`, `max` | Conditionally | Non-empty groups, compatible types and defined comparison rules including NaN. |
| `count` | Not directly | Counts of leaves can be added, not the true results of groups counted again. |
| `avg` | Not directly | Needs the sum and the count of the values (or defined weights) if it is to be the average of all leaves. |

For example a ground floor with two rooms at 20 °C and a first floor with six rooms at 24 °C have an average of the floor averages of 22 °C, but the real average of all eight rooms is 23 °C. Neither computation is wrong by itself; they represent different quantities.

For the number of active devices, an interface method `GetActiveCount()` with the aggregation `sum` can be introduced, where a single element returns 0 or 1. For a weighted average, the sum and the count can be passed or a manually written adapter defined. Such contracts need not be introduced as another language construct.

### Rules of evaluation and diagnostics

- The source array is evaluated once. The elements are processed in ascending order of the indexes, in a hierarchy in the order defined by the members of the individual groups.
- A group call of a `void` method must process all elements; logical aggregations have a defined short-circuit evaluation. Numeric aggregations and `count` go through all elements.
- Every operation reads the current values when it runs; it is not an implicit snapshot of the whole group at the beginning of the cycle.
- The purity of methods, getters, references or I/O cannot be assumed. Optimizations must not merge or move observable operations without a proof of equivalence.
- With a direct projection over an array, an explicit aggregation takes precedence over the metadata of the default aggregation. It cannot change an aggregation already performed and hidden behind a scalar interface.
- Duplicate references are generally treated as repeated membership, not as a reason for deduplication. Cyclic compositions and potentially recursive chains of synchronous events should be diagnosed.
- The compiler should report an incompatible type, an ambiguous projection, a missing group contract and an unsupported combination with a stateful operator, ideally with a recommendation of the explicit form.

## Integrated example – lighting of a room

```csharp
interface ILighting
{
    void SwitchOff();
    [Aggregate(any)]
    bool IsOn();
}

type Room : ILighting
{
    Light mainLight;
    Light[4] otherLights;
    Blind[2] blinds;
    Window[2] windows;

    bool IsOn()
    {
        return mainLight.IsOn() || any(otherLights.IsOn());
    }

    bool AllLightsOn =>
        mainLight.IsOn() && all(otherLights.IsOn());

    bool IsOpen => any(windows.IsOpen());

    void SwitchOff()
    {
        mainLight.SwitchOff();
        otherLights.SwitchOff();
    }

    on mainLight.LongPressOff
        otherLights.SwitchOff();

    void Takt()
    {
        mainLight.Takt();
        otherLights.Takt();
        blinds.Takt();
        windows.Takt();
    }
}
```

The parent object can work with an array of rooms by explicit aggregations, or [create a composite interface](#a13) from them (inside the root program):

```csharp
Room[3] rooms;
ref ILighting floor = &rooms;

void Takt()
{
    rooms.SwitchOff();
    bool floorIsLit = any(rooms.IsOn());

    floor.SwitchOff();
    bool isLit = floor.IsOn();
}
```

The example assumes that the respective components exist and are initialized, and the event `LongPressOff` proposed earlier; it is not a complete separate program for a PLC. It uses explicit aggregation over an array, yet it allows transparent composition through an interface. It does not need A12 to be allowed.

## Recommended architecture and order of implementation

The common mechanism should work at the level of the typed tree or IR. There is no need to introduce a public type of a projection or an object that represents an intermediate collection.

```text
Binding of the array member and its element type
                  |
        +---------+----------+
        |                    |
   Group call         Typed projection
        |                    |
   void / loop       Aggregation operator
        |                    |
        +---------+----------+
                  |
        Lowering to loops,
     calls and conditional jumps
                  |
         Optimizations / xPRO
```

### First wave – basic operations (P1)

A02–A07, A09 and A10. Build on [`foreach`](#a01), existing arrays, typed references and interfaces. First direct calls of methods and simple projections; then reads of members and properties (L35). All return values over an array require explicit aggregation. Verify the function without optimizations.

### Second wave – expressions and composition (P2)

A08, A11, A13–A15, A17 and A18. A13/A14 depend on the complete A11 contract and the representation of the interface. Events need E01–E06, reactive aggregations R01–R06. It is not a mandatory common implementation batch; A08 and A18 can be implemented independently of the adapters. For composition prefer predictable semantics and diagnostics to the completeness of all aggregators.

### Third wave – optional extensions and optimizations (P3)

A12, A16 and A19. Decide whether implicit aggregation over an array really improves readability, and whether it will be a language property or an optional mode. Build the flattening optimization on O05–O08, not on a change of the semantics. Deal with individual reactive states only after the sampling and the lifetime of state variables are stable.

## Decided and deferred questions

The questions needed to close the chapter are decided ([D-060](../design-decisions.md)):

1. The default aggregation is written by the attribute `[Aggregate(any)]` on an interface method.
2. Implicit aggregation directly over an array stays deferred ([A12](#a12)); the group contract serves only composition.
3. A one-dimensional array of components or references is converted to an interface; always by an adapter without data of its own.
4. Collisions are resolved by the existing rules: a real member of the array takes precedence over a member of the element. No conflict of the metadata of several interfaces arises, because an adapter implements exactly one interface.
5. For the types of results see [A06](#a06); an integer `sum` overflows like `+`, real `min`/`max` propagate NaN.
6. Aggregations over time types and other non-numeric types stay out of scope.
7. Duplicate references in a group are processed repeatedly; in one group registration to an event they are an error.
8. Group calls with `ref`/`out` arguments are not supported and also prevent the conversion to an interface.
9. For group handlers see [A17](#a17); a composite component neither raises nor forwards events.

The question of sampling and retention of states inside aggregations belongs to the deferred [A19](#a19).

Smaller choices:

| # | Question | Decision |
|---|---|---|
| 1 | Type of the group index | Only `int` |
| 2 | An array in the path of an `on` handler | May be only the last step of the path |
| 3 | Empty group | Subscribes no handler |
| 4 | Reference member of the program with an initializer | Only for interfaces; may use only reference members of the program declared earlier |
| 5 | Diagnostics of a group subscription | Errors are reported as TK2050 |
| 6 | NaN in real `min`/`max` | All elements are always evaluated |
| 7 | `[Aggregate(sum)]` | Only the result `int`, `uint`, `float` or `double` is allowed |

## Basic verification scenarios

| Scenario | Expected result |
|---|---|
| Three lights, `lights.SwitchOff()` | Each is called once in the order of the indexes. |
| `lights.SetBrightness(GetBrightness())` | The argument is evaluated once, the same value is passed to all. |
| States `[false, true, true]`, `any`, `all`, `none`, `count` | `true`, `false`, `false`, `2`; verify the exact numbers of calls too (2, 1, 2, 3). |
| States of all elements `true` or all `false` | Correct limit results of the logical aggregations. |
| Values `[-5, 2, 9]` | `sum = 6`, `min = -5`, `max = 9`, `avg = 2`. |
| Empty array, if supported | Identity values by the [overview of the operators](#overview-of-the-aggregation-operators), an error for `min`, `max`, `avg`. |
| `sum(meters.Voltage * meters.Current)` | Both members of every product come from the same element. |
| Two independent source arrays in one projection | An unambiguous diagnostic, not an implicit zip. |
| A heterogeneous group of lights and sockets | Calls through a common interface, without copying instances. |
| The same reference twice in a group | Two calls, possibly a warning; no silent deduplication. |
| Default aggregation `any`, explicit `all` over the array | `all` is used, not `all(any(...))`. |
| A direct `lights.IsOn()` in the strict mode | A compilation error, even if a default aggregation is declared. |
| Conversion of an array to an interface with an incomplete contract | A compilation error. |
| Two levels of composition with `any` and `void` methods | The correct state and a deterministic order of leaf calls. |
| Floors of different sizes with different temperatures | No silent replacement of the average of all rooms with the average of floors. |
| Cyclic composition | A diagnostic of a statically detectable cycle. |
| Group subscription to an event of one element | The handler gets the matching parameters and the optional index. |
| A second detector goes into alarm while the first is already active | `rising(any(...))` does not react again; A19 detects the new edge. |
| The first element short-circuits the evaluation of `any` | With A19 all relevant per-element states are still updated. |
| Comparison of the optimized and the non-optimized program | The same results, order of observable operations and state of components. |

These scenarios are the assignment for run-time tests. For the scope of block 4 the compiler is verified only by tests over the semantics, the IR, the dependency graph and the build for F2 and K; it is not verified in Mosaic, in the simulators or on a PLC. Tests of [A12](#a12) and [A19](#a19) do not apply yet.

Further, measure the program and data memory and the cycle time on the target PLC. Compare an explicit `foreach`, a group form, a loop aggregation, an unrolled aggregation and generated adapters. Verify mainly the worst pass through a logical aggregation, not only the average case with short-circuit evaluation.

## Conclusion

Group calls of methods and the explicit aggregations `any`, `all`, `none`, `count`, `sum`, `min`, `max` and `avg` have the greatest immediate benefit. Their common implementation over existing arrays makes control logic much simpler without a collection runtime of its own.

Declarative aggregation contracts of interfaces have a further, separate purpose: automatic realization of the Composite design pattern. It is therefore suitable to design them regardless of whether Takt ever allows implicit aggregation directly over an array. The basic principle of the design: **implicit operations where there is a single natural meaning; explicit operations where there are several legitimate interpretations.**
