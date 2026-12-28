# Compiler optimizations

[← Overview of language constructs and proposals](README.md)

## Current implementation

| ID | Construct | State | Implemented | Remaining |
|---|---|---|---|---|
| [O01](#o01) | Constant folding | Implemented |  | — |
| [O02](#o02) | Constant propagation | Partial | Optional analysis of the flow of constants in the CFG for scalar locals whose address does not escape. | Wider arithmetic, global and instance data and alias analysis. |
| [O03](#o03) | Dead code / unused code elimination | Implemented |  | Deferred: removal of data (globals, members, hidden state), of dead writes, unused locals and of statements after `return`, `break` and `continue`. |
| [O04](#o04) | Algebraic simplification and strength reduction | Implemented |  | Deferred: rules that would drop the operand, narrow integer types, real types and strength reduction. |
| [O05](#o05) | Inlining of function and method bodies | Partial | Optional automatic inlining of a short function with a scalar return value or of a direct method; a helper method of the same instance without parameters and with a single call site; small scalar setters. | A general body with more parameters, other instances, an explicit `inline` recommendation, a cost model for extensive code. |
| [O06](#o06) | Automatic loop unrolling | Partial | Optional unrolling of group calls and of a short foreach over fixed arrays. Omission of redundant index checks. Incremental addressing in loops over fixed arrays of components and data structures. | General for and while loops, incremental addressing for arrays behind a reference, slices and scalar arrays, a more precise cost model. |
| [O07](#o07) | Devirtualization of interface calls | Partial | Proof of a single target of static bindings and of computed inputs, sharing of identical getters, removal of an unreachable reading variant and limited O09 specialization. | A general analysis of the flow of references, a cost model of a more extensive specialization. |
| [O08](#o08) | Elimination of statically known references | Partial | Optional direct addressing of a scalar port of a particular instance with a provably static binding; reading of the export from fixed addresses; reuse of the bit base of an immutable port of a data structure. | Dynamic paths, forwarding, elimination of the storage of a reference. |
| [O09](#o09) | Specialization of instances / partial evaluation | Partial | Optional shared variants of direct methods without parameters by an initial condition over a readonly configuration, possibly by the representation of a scalar input; constant computed inputs and sharing of identical getters. | A general analysis of the flow of constants, further conditions, a combination of more ports, a cost model for larger arrays. |
| [O10](#o10) | Sharing of the memory of local variables | Implemented |  | Deferred: user locals inside a method, strings beyond the present rule, static parameter blocks and sharing of static memory between methods. |
| [O11](#o11) | Common subexpression elimination | Partial | Optional reuse of pure expressions of scalar locals in a basic block and omission of a copy in an identical member of the frame. | Analysis of further types and of data that do not escape outside the local block. |
| [O12](#o12) | Peephole optimization of xPRO | Partial | Optional merging of integer constants with an instruction, removal of an immediate jump, inversion and redirection of jumps, omission of a repeated load of a value from the stack and of unused labels. | Further combinations of instructions and an analysis of flags. |
| [O13](#o13) | Optimization modes and report | Partial | Independent options O02, O05, O06, O07, O08, O09, O11, O12, O15 and O16 in the project JSON for A/B measurement. A report of the applied rules `takt build --optimization-report`. | Presets O0/O1/O2/Os/Om/Otime, memory metrics and a display of the report in VS Code. |
| [O14](#o14) | Splitting of deep expressions for the xPRO stack | Implemented |  | — |
| [O15](#o15) | Common initialization of equal instances | Implemented |  | Separate instances outside an array and wide types. |
| [O16](#o16) | Common timer routines | Implemented |  | `after`, `every`, `pulse`, `delay` and `blink`. |

- The split of expressions because of the stack limit is described by [O14](#o14). The operand stack is judged independently of the call depth.

Sources: [lowering of expressions to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [split of deep expressions](../../src/Takt.Backend.XPro/XProEmitter.Split.cs) and [code generation tests](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs).

## Optional passes

A project can turn on the individual actively verified passes separately.

```json
"optimizations": ["O02", "O05", "O06", "O07", "O08", "O09", "O11", "O12", "O15", "O16"]
```

The default value is an empty list. The basic optimizations that already exist
(O01, O03, O04, O10 and proven bounds checks) stay active.
The partial options can be measured one after another over identical source. The compilation watches
that the layout and the same input/output bindings are kept. TaktDum
uses all eight options. The tests of the individual passes are in
[OptimizationTests.cs](../../tests/Takt.Tests/CodeGen/OptimizationTests.cs).

## Proposals O

The examples in this part keep the original proposed syntax. The supported form and the scope are in the table and at the individual items.

Optimizations are mostly not language constructs, but they were part of the discussion and form a natural complement of the proposal. Their aim is to minimize program memory, data memory and the time of the cycle while the observable semantics is kept. For a PLC, the worst execution time, predictability, diagnostics and the stability of published addresses must be judged too.

<a id="o01"></a>

### O01 – Constant folding

**Supported behaviour.** The type analysis evaluates the supported constant expressions. The lowering to IR uses the resulting constant also in an ordinary expression outside the context of a mandatory initialization.

**Difficulty:** 1–2 · **Usefulness:** 5

**Reason:** to eliminate arithmetic that can be done during compilation; infrastructure shared with `const` and `static assert`.

```csharp
x = 10 * 60 * 1000;  // → x = 600000;
```

**Implementation.** The binder carries the result in `ConstantValue`. The lowering to IR creates a constant if the result is known. The evaluation distinguishes `REAL` and `LREAL`, checks the range of a constant integer result and diagnoses an integer division by zero. A non-finite real result in an ordinary expression is left to run time. [Binding of constant arithmetic](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L831), [use of the constant in IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L863), [test of constant expressions](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs#L524), [test of `LREAL` precision](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L1522).

<a id="o02"></a>

### O02 – Constant propagation

**Difficulty:** 2–3 · **Usefulness:** 4

**Reason:** to propagate statically proven values of variables also without an explicit `const`.

```csharp
int a = 10;
int b = a * 2;
output = b + 5;       // → output = 25;
```

**Implementation.** The data flow analysis over basic blocks keeps a value only if
all reachable preceding blocks agree on it. It processes scalar locals
whose address does not escape. It folds logical operations and exact 32-bit integer operations
without overflow, evaluates `IsNaN`, `IsFinite` and `IsInfinity` of a known value, replaces
a known read with a constant, simplifies conditional jumps and removes constant writes
to locals that are not read. Dynamic addresses, index
checks, unknown calls and operations with an undefined result keep their meaning.
[IR pass](../../src/Takt.Compiler/IR/IrLocalOptimizer.cs).

<a id="o03"></a>

### O03 – Dead code / unused code elimination

**Implemented scope.** The lowering to IR leaves out the unreachable branch of an ordinary `if` with a constant condition and the body of a `while` or `for` with a condition known to be `false`; the initializer of the `for` runs. Functions and methods that nothing can start are not emitted to xPRO, nor are their parameter blocks and the tables of local arrays.

**Supported behaviour.** A constant `if` and `while (false)` are simplified in the lowering to IR. A `for` with a false test still runs the initializer. The binder analyses ordinary conditions and loops whole before the simplification, including the bindings of calls. [Lowering of statements to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L185), [test of the removal of branches and of keeping the initializer](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L1493).

Functions and methods that nothing can start are not emitted to xPRO. Their Y frames, tables of initial values of local arrays and parameter blocks disappear with them. The roots are:

- initialization in `P 58`, `Takt()` of the program, `[Startup]`, `[CycleStart]`, `[CycleEnd]` and methods of web overviews;
- all methods of types with `[IecExport]`, because ST calls them through the adapter.

From the roots, direct calls and the numbers of interface entries that reachable code stores in references are followed. That is why all interface methods of every instance bound to a reference stay, even if some of them is not called. Event handlers are called directly from the place of `emit`.

Only the code changes. Globals, instance layouts, hidden state, published and retentive data stay, and so do the output of `takt dump-ir` and the dependency graph. Semantic checks and the diagnostics of the lowering to IR apply to the whole source. Diagnostics of the backend itself (for example TK9002) are not reported for a method that is not emitted. ST code should not call a Takt method other than through `[IecExport]`. A missing root would show as an undefined label in the build, not as a silent change of behaviour. A build in Mosaic has not been run yet. [Reachability](../../src/Takt.Backend.XPro/XProEmitter.Reachability.cs), [tests](../../tests/Takt.Tests/CodeGen/OptimizationTests.cs).

**Difficulty:** 2–3 · **Usefulness:** 5

**Reason:** to reduce program memory by unreachable branches and unused methods, possibly by internal state that is really not needed.

```csharp
const bool Debug = false;
if (Debug) Trace();    // the whole block can disappear
```

**Deferred.** Removal of data changes addresses and the layout. Moreover, ST code can read globals, and retentive and public areas would need an ABI policy of their own. Removal of dead writes, unused user locals and of statements after `return`, `break` and `continue` is deferred too.

<a id="o04"></a>

### O04 – Algebraic simplification and strength reduction

**Implemented scope.** Operators with a neutral constant are removed for `int` and `uint` (`+ 0`, `- 0`, `* 1`, `/ 1`, `| 0`, `^ 0`, `<< 0`, `>> 0`) and for `bool` (`== true`, `!= false`, `&& true`, `|| false`). `x == false` is `!x` and `!!x` is `x`. The remaining operand is evaluated as before.

**Supported behaviour.** `int x = Read() + 0;` compiles as storing the result of a single `Read()`. The rules are applied in the lowering to IR, they remove only the operator and the constant and evaluate the remaining operand as before, including calls, short-circuit evaluation and index checks.

| Type | Rules (for commutative operators they apply also with the constant on the left) |
|---|---|
| `int`, `uint` | `x + 0`, `x - 0`, `x * 1`, `x / 1`, `x \| 0`, `x ^ 0`, `x << 0`, `x >> 0` → `x` |
| `bool` | `x == true`, `x != false`, `x && true`, `x \|\| false` → `x`; `x == false` → `!x`; `!!x` → `x` |

[Rewriting rules](../../src/Takt.Compiler/IR/FunctionLowering.cs), [tests of integer identities](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L1456), [tests of logical and bit identities](../../tests/Takt.Tests/CodeGen/OptimizationTests.cs).

**Difficulty:** 1–2 · **Usefulness:** 3

**Reason:** shorter and possibly faster code for simple operations.

```csharp
x == true  // → x (bool)
x + 0      // → x (only for safe type cases)
x * 8      // → x << 3 (only with equivalent integer semantics)
```

**Deferred.**

- Rules that would drop the operand (`x * 0`, `x && false`, `x || true`), and the form `x != true`.
- Narrow integer types, which have their own rules for the width of the intermediate result.
- Real types: `x + 0.0` changes negative zero, and the behaviour of the PLC for NaN and floating-point rounding is not verified.
- Strength reduction: for example `x * 8` (`LD`, `MUL`) and `x << 3` (`LD`, `SHL`) have the same number of instructions and the difference in execution time on the target PLCs has not been measured.

<a id="o05"></a>

### O05 – Inlining of function and method bodies

**Difficulty:** 3 · **Usefulness:** 5

**Reason:** small component methods, properties and wrapping calls can have zero call overhead.

```csharp
inline void SwitchOff() { relay = false; }
light.SwitchOff();  // can compile directly to a write
```

**Implementation:** expand the method body at the call site, remap parameters, local variables, `this`, returns and references; evaluate the arguments once. The implicit state of a reactive construct must keep the original identity of the instance and of the place of declaration also with several inlined calls. An automatic heuristic choice of small methods, `inline` as an optional recommendation to the compiler. Take the growth of the code, the limits of debugging and source mapping into account.

**Implemented (O05).** The first case is a small expression returned by a single
`return` from a scalar non-virtual method or function. The function has at most
one value parameter that is neither narrow nor wide and is used exactly once.
The list of supported nodes excludes calls, writes, reactive state and
short-circuit branches. When further memory is read, an unknown argument is materialized
before the body is evaluated. A constant index may become direct addressing
only after a proof that it is within all bounds of the array; otherwise the run-time check stays.
[Implementation](../../src/Takt.Compiler/IR/FunctionLowering.Optimization.cs).

The generated export reads the properties of contracts by a getter in every cycle. O05 inlines
small getters without branching into it too, for any instance. The value is only
stored in a cell of the same type, so a narrow or wide result and a member
of a structure behind a `ref` port are allowed here as well. A getter with branching, state or a call is still called
([D-104](../design-decisions.md)).

An extension of O05 also inlines a void method of the same instance without parameters
if it has a single syntactic call site and the body is small. It keeps
the local variables, the return from the inlined method, the order of statements and the original
reactive state of the component. A further case is at most three scalar
value parameters and four simple writes of constants or parameters
to own fields. The values of non-constant arguments are stored before
the first write with the same width as the original parameter. Calls through
an interface, reentrant methods and exported IEC types use their
original way of calling. A read of a scalar port in a getter without parameters
of the same instance uses the original rules for direct and computed inputs.

<a id="o06"></a>

### O06 – Automatic loop unrolling

**Difficulty:** 2–3 · **Usefulness:** 4

**Reason:** to reduce the overhead of indexing and loops over short static arrays; to open the way for further optimizations.

```csharp
foreach (light in lights) light.SwitchOff();
// With a known number of three elements, for example:
lights[0].SwitchOff();
lights[1].SwitchOff();
lights[2].SwitchOff();
```

**Implementation:** derive the number of iterations, expand small loops by a cost model, keep the order, the bounds checks and the meaning of `break`/`continue`. For an ordinary loop, all unrolled copies must keep the identity of a possible original implicit state; that differs from the language expansion `static foreach`. The optimization can be turned off and needs no new keyword.

**Optional unrolling.** A group call without parameters over a directly addressable
fixed array can be unrolled to at most 64 elements (with arguments to eight). Value
arguments are captured once before the first call. A short `foreach` of up to eight
elements with a simple body keeps the alias of the element, a common target of `break` and a separate
target of `continue` for every iteration. Extensive statements and dynamic collections use
the general loop.

**Implemented in generated loops.** A group call, foreach and aggregation
over a fixed array use a private index from zero, which only the compiler increases.
If the upper bound of the loop does not exceed the length of the array, the check of the loop bound already proves
a valid index. The IR carries this proof and the backend leaves out the redundant RCHK. Explicit
user indexing and indexing of a slice keep the check.
[Code generation tests](../../tests/Takt.Tests/CodeGen/OptimizationTests.cs).

**Incremental addressing (implemented).** A loop that is not unrolled walks through a fixed array of components or data
structures with a static address (a member of the program or of an instance, an element with a constant index) through a private pointer to
the current element. The pointer starts at `&array[0]` and after the body moves by the size of the element (`ADD __sizeof(T)`). The loop condition
compares the pointer with the address of the last element. No index arises for the body, so an access to an element no longer computes
`base + index × size`:

```text
LEAX cells[0]                 ; before the loop
WRY  p
L0: LDY p
LEAX cells[11]
GT
JMD  L2                       ; after the last element
LDY  p                        ; this for c.Takt()
CAL  M_Cell_Takt
L1: LDY p
ADD  __sizeof(T_Cell)         ; next element
WRY  p
JMP  L0
```

The overhead of the loop is the same as with an index (initialization 2, condition 4, step 3 instructions; with O12 the index condition has 3).
Every access to an element is shorter: a call of a method of the element by 3 instructions, a read or a write of a member by 1 instruction, and
`MUL size` is replaced by reading the offset of the member. It applies to `foreach`, group calls and the aggregations `any`, `all`, `none`,
`count` and the membership `in`. Numeric aggregations (`sum`, `min`, `max`, `avg`) need the index and stay indexed.
The order of iterations, `break` and `continue` (target before the step) do not change. IEC blocks, arrays behind a reference, slices and arrays of scalars
use an index. The report counts the loops as `O06/incremental-loops`.

Verified in the F2 simulator: programs with `break`, `continue`, a nested `foreach`, arrays and strings in an element, data
structures, a group call with an argument and aggregations give the same values with O06 and with all passes as without them.
The same holds for the bodies of groups (A13) whose array lies directly in `this`: the elements are addressed from the base of the instance.
In TaktDum one loop is affected (`Irrigation.Takt` over eight valves). The other arrays are unrolled, in total
2 instructions fewer (10054 → 10052 after O12).

<a id="o07"></a>

### O07 – Devirtualization of interface calls

**Difficulty:** 3 · **Usefulness:** 4

**Reason:** to remove an indirect call through an interface if the particular type or target is provably known.

```csharp
ISwitchable device = kitchenLight;
device.SwitchOff();  // → a direct call of Light.SwitchOff
```

**Implementation.** An immutable port or a local reference with a proven type
of the target uses a direct `CAL` to the ordinary entry of the implementation. For a method shared
by instances, all declarations of the owner are compared for the port. In a closed
program without external IEC instantiation, a single implementation
of the interface in the program can be used too, including generated group adapters. The address of
the instance and the parameter block of the interface are kept.

For computed inputs, a single getter in the set of possible targets is proven.
Getters with an identical tree of selected expressions and the same owner can be
shared. Operations with reactive state slots of their own are not merged.
If all declared bindings are computed, the branch that reads
from an ordinary address is left out. O07 refines an existing O09 variant with the particular getter
if all matching declarations have the same binding. It creates no
further copies of the method body for the sake of devirtualization.
[Implementation](../../src/Takt.Compiler/IR/IrLowering.Devirtualization.cs).

<a id="o08"></a>

### O08 – Elimination of statically known references

**Difficulty:** 3–4 · **Usefulness:** 5

**Reason:** to reduce the use of data memory and indirect accesses to I/O if the targets of references are immutable and known during compilation.

```csharp
Light kitchen = { relay = IO.Kitchen.Relay };
kitchen.SwitchOff();  // a possible equivalent: IO.Kitchen.Relay = false;
```

**Implementation:** after static elaboration, propagate the target symbol/address or a relocatable link to the specialized or inlined code. Remove the storage of the reference only when every use of it is eliminated, including indirect and external accesses. Shared general methods may still need references. Consider the ratio of data and program memory; direct addressing can enlarge the code when many instances are specialized.

**Implemented (O08).** For a read or a write of a scalar port whose
instance is a directly declared member or an element of a fixed array with a constant
index, the provable target of the declared binding can be used. The same holds
for a direct port declared in the program. Dynamic addresses, forwarding
and computed inputs still compile in the general way. The storage of the reference and its
initialization are kept because of the other accesses. IecExport types are
excluded from this rewriting.
[Implementation](../../src/Takt.Compiler/IR/IrLowering.Optimization.cs).

With repeated bit access to an own immutable port of a data
structure, O08 uses from the third place on a bit address computed
once at the entry to the activation. It stores it in a local of the frame, adds no
member to the instance layout and keeps the byte addresses and the reference.
[Implementation](../../src/Takt.Compiler/IR/FunctionLowering.Optimization.cs).

The export always reads one known instance. With O08 it therefore reads its ports (to data
structures too) directly from the target of the binding, fields stored in the export from their cell,
and replaces `readonly` fields with the value from the declaration, so the index check
disappears too. The getter must be inlined by the O05 pass.

A scalar member of a global structure that the export only copies lies with O08
directly in the cell of the export (`stored-exports`). The copy at the end of the cycle and the original
place in memory disappear. The structure must not be used whole anywhere (a copy,
`ref`), its type must have no other variable and it must be neither retentive nor
public. [Implementation](../../src/Takt.Compiler/IR/IrLowering.ExportGlobals.cs),
decision D-110.

<a id="o09"></a>

### O09 – Specialization of instances / partial evaluation

**Difficulty:** 4–5 · **Usefulness:** 5

**Reason:** to use universal components without paying the memory and time overhead for functions that are off in each instance.

```csharp
Light kitchen = { autoOff = 0ms };
Light garage  = { autoOff = 5m };
// With a statically known autoOff, the auto-off branch can be removed for kitchen.
```

**Implementation:** specialization of methods by a provably constant configuration, followed by propagation of values, elimination of unreachable branches and optionally removal of an unused hidden timer. Share the specializations for the same configuration. Allow a change of the instance layout only for internal objects that do not escape and whose ABI, references and retention permit it; otherwise remove only the code. `readonly` by itself is not enough as a proof of a compile-time value.

**Implemented (O09).** Direct void methods without parameters can share
variants by the result of the first condition over a readonly boolean member
or the equality of a readonly member with a constant. The proof uses the particular
declared initializer or an explicit default value. If the type has
a single scalar input that may be computed, the variant can in addition
distinguish the direct and the computed representation and leave out its detection
at run time. The layout, the receiver and the implicit state stay common; a call
through a dynamic reference and IecExport types use the general method.
A group call of a fixed array of up to 64 elements with a uniform configuration
uses a common loop; with different configurations, direct calls
of the variants are emitted in the original order of the declaration. Unrolling can enlarge the code.
[Implementation](../../src/Takt.Compiler/IR/IrLowering.Optimization.cs).

An extension of O09 evaluates together all possible computed getters
of the given scalar port. If all of them return the same constant,
the branch of the computed representation loads this constant directly. The direct
reference branch is kept. A getter of the same owner and with an identical
constant return value is shared in the initialization. The comparison of
real constants respects the bit representation including negative zero.

For a boolean input of a component an eager expression can be shortened too, if
the closed program proves that all its bindings are constant
getters or static reads of internal memory. The proof admits no
forwarding, external inputs, dynamic addresses or externally instantiated
types. A getter with a possible side effect is evaluated in the same way as before.
For example the expression `blindEnv.rain & window` stops reading the state of the window when
it does not rain. For a declared window without a sensor the computed input is constantly
false.

<a id="o10"></a>

### O10 – Sharing of the memory of temporaries and local variables

**Implemented scope.** The methods of one type share members of the Y frame. Scalar and pointer temporaries of the compiler whose lifetimes do not overlap share a member also inside a method. String buffers are reused inside a method.

**Supported behaviour.** All methods of a type have one structure of the Y frame in xPRO, but every call gets a frame of its own (`LINK`). The structure therefore has no members of its own for every method: it contains only as many members of each kind as the most demanding method needs. Strings are shared by size (the n-th largest string of every method uses the n-th string member with the largest capacity needed), other locals by the declared type in xPRO. The sharing does not depend on the call graph, events or calls through an interface. It also applies to `VAR_TEMP` of an `[IecExport]` adapter.

**Frame size.** The members stand in the order scalars and pointers, then arrays, structures and references, finally strings and arrays of strings. `LINK` of a method takes only the beginning of the structure up to the last member that the method uses: a method without locals has `LINK 0`. For a part of the structure, another `#struct <POU>__frame<n>__` with the same first `n` members arises in xPRO and MosaicL computes its size through `__SizeOf`, so the Takt compiler need not know the layout rules. The addresses of the members are still determined only by `<POU>__temp__`. With an `[IecExport]` adapter the ST compiler declares the structure, so a method with locals in the adapter allocates the whole frame. The reason was an overflow of the system stack on K ([limits of the targets](../../../docs/developers/platform.md#limits-of-the-targets)); the shortened frames ran on both F2 and K. [Tests](../../tests/Takt.Tests/CodeGen/FrameSizeTests.cs). A member is named after the first local that uses it, so its name may belong to another method.

Inside a method, scalar and pointer temporaries of the compiler (`__t`, `__i`, `__d`) whose lifetimes do not overlap share a member. The lifetime is determined by a data flow analysis over the IR with jumps and loops. A variable whose address the IR takes, or which would be read on some path before the first write, has a member of its own. User locals, strings, arrays, structures and references to interfaces are not shared inside a method by this pass. The IR does not change. Permanent state, parameters, published and retentive data are not shared. [Frame layout](../../src/Takt.Backend.XPro/XProEmitter.Frame.cs), [tests](../../tests/Takt.Tests/CodeGen/OptimizationTests.cs).

The sum of the fields of 55 frame structures of the projects from `tests/verify` and of the test projects of code generation fell from 4804 B to 3601 B. It is a static sum from the declarations, which includes the omission of methods that are not called. The sharing was verified by a comparison of the xPRO before and after the change: in functions with the same instructions, every read of the frame gets a value from the same writes. It has not run in the simulator yet.

In the successive writes `label = CONCAT("A", source); label = CONCAT("B", source);` both operations can use the same free temporary text buffer of the corresponding capacity. The helper slots of the backend from [O14](#o14) are available for the next statement after the previous one ends. [String temporaries in IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [recycling of helper slots in xPRO](../../src/Takt.Backend.XPro/XProEmitter.Split.cs#L44), [test of the reuse of a buffer](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L1538).

[Built-in string methods](strings.md#metody-retezcu) in addition leave out some buffers and copies. A method writes directly to an untracked target if no operand can share memory with it; otherwise the result arises in a helper buffer, so the observable behaviour is the same. `EndsWith` compares the end of the source in place. A constant call is evaluated during compilation by the same rules. A reading method does not by itself force the original value of the target to be captured with `+=` or the short-circuit evaluation of `&&`; its receiver and arguments decide about that. The match of the optimized and the non-optimized path at run time is verified by targets that are also an operand, in the [run-time scenario](../../tests/Integration/test_stringmethods.py). It has not been run yet. [Tests of the choice of the target](../../tests/Takt.Tests/CodeGen/StringMethodTests.cs).

[Templates](strings.md#x10) are written directly to the target by the same rule and [`+=`](strings.md#x11) appends all separate parts after a single search for the end. The intermediate results of the formats `F` and `D` and of JSON escaping return for further use after the value is composed, so that the frame on the stack does not grow with the number of holes. Members for scalar helper values are assigned by the lifetime analysis described above. [Tests](../../tests/Takt.Tests/CodeGen/InterpolationTests.cs).

**Difficulty:** 3–4 · **Usefulness:** 4

**Reason:** minimization of data memory for lifetimes of local values that do not overlap.

```csharp
{ real t = ReadTemperature(); Process(t); }
{ real p = ReadPressure();    Process(p); }
```

**Deferred.** Sharing of user locals inside a method (in the sample they form a small part of the frames and it would worsen the watching of values), of strings beyond the present rule, of static parameter blocks and of static memory between methods that cannot be active at the same time.

<a id="o11"></a>

### O11 – Common subexpression elimination

**Difficulty:** 3 · **Usefulness:** 3

**Reason:** to remove a repeated computation of an identical expression.

```csharp
a = (temperature - offset) * scale;
b = (temperature - offset) * correction;
```

**Implementation.** In a basic block, the available result of a scalar
expression is kept in a private local. Repeated pure subexpressions in one statement can be evaluated only once by creating
a temporary local. A write to an operand or to the local with the result
invalidates the respective entry. The pass is limited to pure operations over `int`, `uint`
and `bool`, without escaped addresses. Reactive operators and reads of I/O stay separate.
In addition the backend leaves out scalar copies between locals to which O10 assigned the same member
of the frame. [IR pass](../../src/Takt.Compiler/IR/IrLocalOptimizer.Common.cs).

<a id="o12"></a>

### O12 – Peephole optimization of xPRO

**Difficulty:** 2–3 · **Usefulness:** 4

**Reason:** to improve the generated machine code or intermediate code without a complex analysis of the source syntax.

```text
JUMP next
next:
    ...
```

**Implementation.** Within a function body the backend captures structured
instructions and symbolic labels. A pair of `LD dint/udint k` and the following
integer instruction `ADD`, `SUB`, `MUL`, `EQ`, `GT`, `GTS`, `LT` or
`LTS` is merged into its immediate form for `0 <= k <= 32767`.
The meaning of the operation and the effect on the stack are kept. The pass removes
a jump to the following label, inverts a conditional jump over one
unconditional jump and redirects jumps through acyclic chains of further
unconditional jumps. Source comments stay in the code.

Neither `WR`, `WRX` nor `WRY` takes the value off the stack. The pass therefore leaves out
the load of a variable that has just been stored, and a repeated load of the same constant
after it is written. This holds for `bool` and 32-bit types; a narrowed value is read
again. A write to a temporary that nothing reads afterwards disappears too. When
a constant is an operand of the next operation, it must be on the stack separately for every operand
(`x = 5; if (x == 5)` needs two values).

Every label takes space in the program (about 4 B according to six compilations), even if
nothing jumps to it. Only the targets of jumps stay, one at each place.
[Implementation](../../src/Takt.Backend.XPro/XProEmitter.Peephole.cs).

<a id="o13"></a>

### O13 – Optimization modes and report

**Difficulty:** 2–3 · **Usefulness:** 4

**Reason:** to choose a compromise between speed, program/data memory and ease of debugging; to measure the real benefit of the individual passes.

| Mode (proposal) | Purpose |
|---|---|
| `-O0` | No optional optimizations; easy debugging |
| `-O1` | Basic safe optimizations |
| `-O2` | Advanced optimizations |
| `-Os` | Prefer small program code |
| `-Om` | Prefer small data memory |
| `-Otime` | Prefer speed while the semantics is kept |

The name `-Ofast` discussed originally is replaced here with `-Otime`, so that it does not suggest that a change of arithmetic or time semantics is acceptable.

```text
Takt optimization report (illustrative)
Program size:          18420 B
Data memory:            3816 B
Constants folded:          142
Unused methods removed:     12
Methods inlined:            47
References eliminated:      36
```

**Report (implemented).** The item `"optimizationReport": "out/optimization-report.json"` in `.taktproj` writes a report in `takt build` and also in a build from Mosaic. A relative project path is taken from the directory of the `.taktproj`; a path from the CLI takes precedence and is taken from the working directory. `takt check` writes no report.

The command `takt build <project> --optimization-report file.json` writes how many times each rule of the enabled passes was applied in this compilation, and prints a summary to the standard error output. Applications during code generation are counted, mostly static places, not executions per cycle. The rules of an enabled pass are in the report also with zero, so it is visible that the pass ran but found no opportunity. For O12 the report also gives the number of instructions in function bodies before and after the pass; declarations and process boundaries are not part of it. The report does not change the generated code. For TaktDum the xPRO with the report on is byte for byte identical and the O12 counts in TaktBench match the measurement (187 immediate operands, 35 removed jumps, 222 instructions fewer).

| Pass | Rules in the report |
|---|---|
| O02 | `propagated-reads`, `resolved-branches`, `removed-stores` |
| O05 | `inlined-returns`, `inlined-methods` |
| O06 | `unrolled-loops`, `unrolled-iterations`, `incremental-loops` |
| O07 | `direct-calls`, `computed-inputs`, `shared-getter-bindings` |
| O08 | `direct-references`, `cached-bit-bases`, `bit-base-accesses`, `stored-exports` |
| O09 | `specialized-variants`, `specialized-calls`, `constant-inputs`, `lazy-conditions`, `shared-constant-getter-bindings` |
| O11 | `shared-subexpressions`, `reused-subexpressions`, `elided-copies` |
| O12 | `immediate-operands`, `removed-jumps`, `inverted-branches`, `threaded-jumps`, `kept-values`, `removed-stores`, `removed-labels` |
| O15 | `shared-initializers`, `shared-instances`, `derived-bindings` |
| O16 | `timer-routines`, `timer-calls` |

The JSON has `schemaVersion` 1, `program`, `target`, `enabled`, `rules` (`pass`, `rule`, `description`, `count`) and for O12 `instructions` (`beforePeephole`, `afterPeephole`). It is also meant for TaktFuzz: it recognizes from it whether the generated program really used a rule. [Report](../../src/Takt.Compiler/OptimizationReport.cs), [JSON writer](../../src/Takt.Cli/OptimizationReportFile.cs), [tests](../../tests/Takt.Tests/CodeGen/OptimizationTests.cs).

**Remaining:** mode presets, metrics of program and data memory by individual passes and a display of the report in VS Code. Get the real size from the final Mosaic artifact or mark it as an estimate; measure the cycle time on the target PLC under comparable conditions. Mandatory compile-time constructs and correctness cannot be turned off, not even in `-O0`.

<a id="o14"></a>

### O14 – Splitting of deep expressions for the xPRO stack

**Difficulty:** 2–3 · **Usefulness:** 5

`result = a + (b + (c + (d + (e + (f + (g + (h + i)))))));` can exceed the eight levels of the operand stack even if all values are of the type `int`. Before emission the backend rewrites the function to statements with temporary results, so that the expression fits on the stack. It handles deep call arguments, conditions and return expressions, among others, in the same way. `LREAL` takes two levels. The emission still performs a check with the diagnostic `TK9002` for cases that the pass did not reduce below the limit.

**Implementation.** `SplitDeepExpressions` measures the demands of IR expressions and addresses, captures partial values in the Y frame and makes the rest of the expression refer to helper variables. It keeps the order of evaluation and uses the 32-bit format for narrow integer intermediate results. Calls with side effects have already been captured by the lowering to IR in the order of evaluation. [Split of expressions in the backend](../../src/Takt.Backend.XPro/XProEmitter.Split.cs), [computation and check of the depth](../../src/Takt.Backend.XPro/XProEmitter.cs#L1110), [tests of the shapes of expressions and of narrow intermediate results](../../tests/Takt.Tests/CodeGen/CompilerReviewTests.cs#L438), [test of the program `StackSplit`](../../tests/Integration/test_stacksplit.py).


<a id="o15"></a>

### O15 – Common initialization of equal instances

**Implemented scope.** An optional routine common to the elements of an array of instances and to export bindings; it gets the different values through the stack.

**Difficulty:** 3 · **Usefulness:** 4

**Reason:** an array of tens of lights or blinds had the bindings and initial values written out separately for every element, even if they differed only in addresses.

**Implementation.** Array elements with the same bindings are initialized by one routine. The caller leaves the different values for it on the operand stack, seven at most.
Common values are directly in the routine. For numeric fields this also holds for the most frequent value, the exceptions are written right after the call. The order
stays: bindings, initialization of the type, values from the declaration. The routine arises only if the estimate saves at least 32 B. Values of `double` and `date`, strings
and structures are written as before, the pass leaves out `[IecExport]` types. The common routine is another level of calls; if the program exceeded the allowed
depth because of it, it compiles without it. Only the code after the start changes, not the ordinary cycle.
[Implementation](../../src/Takt.Compiler/IR/IrLowering.InitRecords.cs), decision D-108.

When the export holds the fields of all elements, their cells lie at the same
distances for every instance. The routine then gets the address of a single byte cell
and computes the others (`derived-bindings`): a byte by adding the distance, a `bool` by
a bit address. It needs at least four instances; larger types are still
passed separately (D-110).

<a id="o16"></a>

### O16 – Common timer routines

**Implemented scope.** An optional routine for `hold` and for `duration` instead of the computation written out at every place.

**Difficulty:** 2–3 · **Usefulness:** 4

**Reason:** the computation of `hold` took about 200 B at every place and `duration` about 150 B, because it was written out whole every time.

**Implementation.** The program has at most one routine for `hold` and one for `duration`. The state of every use is in a small structure inside the instance, the routine
gets its address and the inputs on the operand stack. It has no static parameters, so more processes can call it. The meaning, the measurement of time and the clearing
of the state do not change. The computation written out stays when the program has a timer of that kind only once, for types with more than 16 instances (the call would extend
every cycle), for `[IecExport]` types and for a program that another call would bring to less than two levels from the allowed depth.
[Implementation](../../src/Takt.Compiler/IR/IrLowering.Timers.cs), decision D-109.


## Performance scenario TaktDum (CP-1001)

The measurement of an application for controlling a house on CP-1001 (192.0.2.22, CPU-only configuration)
gives a practical order of further optimizations. The original Takt had a cycle time of
18.49 ms at rest and 19.55 ms with 31 blinds moving, ST 15.96 and 16.87 ms.
After changes to the common Takt components, 15.70 and 17.10 ms were measured.
The declarations of the wiring of all 61 lights and 31 blinds stayed the same.
The details and the measuring scripts are in an internal measurement record
and in tests/cyklus_cp1001.py, tests/profil_cp1001.py.

| Proposals | Real pattern and a separate performance test | Verification of the semantics |
|---|---|---|
| O07, O08, O09 | An array of 61 lights with a direct port and with an expression over several inputs; 43 without a long press, 18 with a long press. Watch the number of CAI, of accesses to ports and the size of the specializations. | Changes of every contact, parallel contacts, a long press, a binding to groups, the identity of the hidden state and the published addresses. |
| O06 | Group calls and foreach over arrays of 61 lights and 31 blinds; measure the removed RCHK, the address computation and the number of instructions in a cycle. | The last element, nested loops, break/continue, references, slices and a really invalid user index still checked. |
| O05, O02, O01 | A pure conversion of a duration to float with a constant argument, repeated in 31 instances. The original program contained 14 places of CAL F_Ms_L0. | The same type of the result, 32-bit rounding, a single evaluation of every argument, the order of side effects and the identity of the reactive state. |
| O11, O12 | Publishing of the position, the angle and the state flags of 31 blinds. Repeated acquisition of the object base and multiplication of bit addresses. | The same values after every cycle, aliases, calls and observable intermediate writes; NaN and the handling of bounds are kept. |
| O13 | The whole project at rest and with all blinds moving. With every pass measure the code and R, min/median/mean/max from SW22 and the mean from the number of cycles. | 299 functional checks on F2 and on the test CPU, 21 common scenarios against ST/the simulator. |

To measure the benefit of the compiler, identical source must be built with the old
and the new compiler. Manual optimizations already made in the application can
mask the potential benefit of O02 and O05, so it makes sense to measure the original
source or a separate minimal pattern too. Measure on CP-1001 without communication
with the debugger, with the same state of the clock and inputs; no performance tests
on the live installation of a house. Judge the costs of xPRO instructions and the size of the program
for K/L, and separately for F2.


The first partial change (elimination of a redundant RCHK) on the identical
optimized source of TaktDum, target L, reduced the number of static
RCHK instructions from 55 to 42. The xPRO listing differs only by the removal
of these 13 instructions, 14 of the same instructions disappeared from 11 reference
listings of smaller examples. The K/L compilation and the check by TaktBridge passed,
the complete compiler suite 2426 passed tests (3 skipped conditionally),
F2 299/299 functional checks.

The following measurement on CP-1001 (Mosaic 2026.1(3)) on the same source
of TaktBench showed code 63 546 → 63 466 B (−80 B, −0.126 %).
After an explicit cold restart and with 240 samples of SW22 per state,
the original code reached 15.701 ms at rest and 17.095 ms with
31 blinds moving. The new code reached in two separate runs on average
15.761 and 17.136 ms (+0.38 and +0.24 %). No speed-up was proven in this
application. The details are in an internal measurement record.


An isolated microbenchmark on the same CP-1001 did confirm the benefit
of removing RCHK. Two methods over the same array of 256 elements in one
program differed, comments and labels aside, only in the
RCHK in the loop body. With alternating groups of 256, 512, 1024 and 2048
checks the overhead was 0.053, 0.107, 0.209 and 0.434 ms. That corresponds
to about 0.21 µs per RCHK. In TaktBench at most
236 dynamic checks per cycle were removed. The expected saving of the
instructions themselves is therefore about 0.05 ms (0.32 %), below the resolution
of a single SW22 sample. The increase in the time of the whole project cannot
be attributed to the elimination of the checks; its particular cause was not isolated.


## Measurement of the new optional passes on TaktDum

A cumulative A/B comparison of the same TaktBench source, CP-1001, 240 samples
of SW22 per state, a cold restart before every variant (20 December 2026).

| Passes | Code [B] | Rest [ms] | 31 drives moving [ms] |
|---|---:|---:|---:|
| base including the RCHK elimination | 63 466 | 15.768 | 17.149 |
| O05 | 62 570 | 15.523 | 16.953 |
| O05 + O08 | 62 570 | 15.608 | 17.025 |
| O05 + O08 + O09 | 63 018 | 15.147 | 16.550 |

O05 eliminated 66 static CAL places; O08 three static indirect
accesses to I/O (its separate time benefit is below the limit of this measurement);
O09 specialized Light.Decode into four variants for the combinations of
longZone and a direct or computed port keys. O09 enlarged the resulting
program by 448 B against O05 + O08, but reduced the cycle time by 0.46–0.48 ms.
All three changes together: −448 B, −3.94 % at rest and −3.49 % in motion.
The raw results and the method are in an internal measurement record.


## Measurement of the O05/O08/O09 extensions in the control of blinds

In the second stage of TaktDum an identical application was again measured on
CP-1001. The initial build already used the first versions of all three passes.

| Cumulative extension | Code [B] | Rest [ms] | 31 drives moving [ms] |
|---|---:|---:|---:|
| previous O05/O08/O09 | 63 018 | 15.153 | 16.559 |
| O05 – inlining of helper methods | 62 650 | 13.519 | 14.938 |
| O08 – shared bit base | 62 618 | 13.427 | 14.815 |
| O09 – constant computed inputs | 61 098 | 12.936 | 14.240 |

O05 removed ten calls of helper methods from every Blind.Takt;
O08 replaced twelve computations of the bit address of the state port with two
direct computations and one shared; O09 removed both CAI for window
in Blind.Takt and sharing of identical getters made the whole build smaller.
The total change is −1 920 B, −14.63 % at rest and −14.01 % in motion.
The raw results are in an internal measurement record and the accompanying
analysis in an internal measurement record.


A fresh comparison on the same CP-1001 with a reference copy of the original ST
and a following repeated measurement of the final Takt:
ST 59 690 B, 15.955 / 16.875 ms; Takt 61 098 B, 12.943 / 14.240 ms.
The code in Takt is 2.36 % larger, the cycle 18.88 % shorter at rest
and 15.62 % shorter in motion. Both builds have an isolated image of
I/O in RAM. ST also contains the original web code.


## Measurement of O02/O06/O11 on the reference house (CP-1001)

| Cumulative variant | Code [B] | Rest [ms] | 31 blinds moving [ms] |
|---|---:|---:|---:|
| STBench (original ST) | 59 690 | 15.955 | 16.875 |
| previous O05/O08/O09 | 61 098 | 12.940 | 14.243 |
| + O02 | 61 098 | 12.930 | 14.242 |
| + O06, up to 32 elements | 61 098 | 12.765 | 14.114 |
| + O11 | 61 050 | 12.721 | 14.053 |
| + extension of O06 to 64 elements | 61 450 | 12.469 | 13.844 |

O02 has an identical xPRO output in this particular program. O06 sped up
group calls, unrolling of 61 lights in `Light.Takt` brought a further saving
at the cost of 400 B. O11 reduced the code by 48 B. Against ST the final variant is
21.85 % faster at rest and 17.96 % with the blinds moving, the code is 2.95 %
larger. The whole measurement and the raw data are described in an internal measurement record.


## Measurement of O07/O12 on the reference house (CP-1001)

| Cumulative variant | Code [B] | Rest [ms] | 31 blinds moving [ms] |
|---|---:|---:|---:|
| STBench (original ST) | 59 690 | 15.955 | 16.875 |
| previous Takt O02–O11 | 61 450 | 12.455 | 13.820 |
| + O07, a single possible target | 61 450 | 12.460 | 13.820 |
| + O07, shared getters and proof of the representation | 61 050 | 12.368 | 13.712 |
| O07, trial copies of methods for particular getters | 61 226 | 12.456 | 13.809 |
| the chosen O07 + O12 | 60 762 | 12.200 | 13.510 |

O07 saved 400 B by sharing getters and removing an unreachable variant
of reading. Direct calls through new copies of methods added 176 B in the trial
against this variant and slowed the run down; the final O07 refines targets in
variants that already exist. O12 removed 222 static xPRO instructions
and saved another 288 B. Against ST the final program is 23.53 % faster
at rest and 19.94 % with the blinds moving, while the code grew by 1.80 %.
The whole measurement and the raw data are described in an internal measurement record.
