# Control constructs

[← Overview of language constructs and proposals](README.md)

## Current implementation

| ID | Construct | State | Implemented | Remaining |
|---|---|---|---|---|
| [S01](#s01) | Blocks and scope | Implemented |  | — |
| [S02](#s02) | `if`, `else` – conditional branching | Implemented |  | — |
| [S03](#s03) | `switch` – multiway statement with explicit `break` / `nobreak` | Implemented |  | — |
| [S04](#s04) | `while` – loop with a condition | Implemented |  | — |
| [S05](#s05) | `do … while` – loop with a condition at the end | Implemented |  | — |
| [S06](#s06) | `for` – loop with initialization and iterators | Implemented |  | — |
| [S07](#s07) | `break` – ending a loop or `switch` | Implemented |  | — |
| [S08](#s08) | `continue` – next iteration of a loop | Implemented |  | — |
| [S09](#s09) | `return` – return from a call | Implemented |  | — |
| [S10](#s10) | Expression statements | Implemented |  | — |
| [S11](#s11) | `state` – native state machines | Rejected |  | — |
| [S12](#s12) | `sequence`, `await` – non-blocking sequences | Rejected |  | — |
| [S13](#s13) | Structured concurrency and interruption of sequences | Rejected |  | — |
| [S14](#s14) | `bind` – declarative derived values | Rejected |  | — |

Iteration over an array has its own item [A01](group-operations-and-aggregation.md#a01). Compile-time statements are described in [L41](basics.md#l41) and [L42](basics.md#l42), statements with implicit state in [R07](cycle-and-reactivity.md#r07) and [E01](events.md#e01), and raising an event in [E02](events.md#e02).

## Blocks and statements

<a id="s01"></a>

### S01 – Blocks and scope

**Difficulty** 1 · **Usefulness** 5

A block `{ … }` is a sequence of statements, local constants and static assertions. An empty block `{}` is valid. A nested block, and also the body of a branch or loop made of a single statement, has its own lexical scope. A local name is available after its declaration. A repeated declaration of a name from an active local scope, including parameters, causes an error. After the scope ends, the name can be used again.

```csharp
{ int value = 1; Apply(value); }
{ int value = 2; Apply(value); }
```

Name binding uses a stack of scopes that the semantic analysis opens and closes as it goes through the tree. The IR converts a block to a sequence of statements and assigns any run-time declarations as locals of the routine.

[Grammar](../../Takt.g4#L175) · [Binding of scopes](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs#L40) · [IR of a block](../../src/Takt.Compiler/IR/FunctionLowering.cs#L144) · [Test of local scope](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L1258)

<a id="s02"></a>

### S02 – `if`, `else` – conditional branching

**Difficulty** 1 · **Usefulness** 5

`if (condition) statement` allows an optional `else statement`. The condition must have the type `bool`. The corresponding branch is executed. `else if` is a nested `if`, and `else` belongs to the nearest open `if`. An ordinary `if` checks both branches semantically even with a constant condition. [`static if`](basics.md#l42) checks only the chosen branch.

```csharp
if (enabled) output = input;
else output = false;
```

The IR contains a conditional jump to the other branch or past the statement, and with a constant condition it keeps only the reachable branch. xPRO uses `JMC` and `JMP`.

[Grammar](../../Takt.g4#L208) · [Check of the condition](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs#L200) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L185) · [xPRO](../../src/Takt.Backend.XPro/XProEmitter.cs#L866) · [Branching tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs#L387) · [Integration scenario](../../tests/Integration/test_features.py)

<a id="s03"></a>

### S03 – `switch` – multiway statement with explicit `break` / `nobreak`

**Difficulty:** 2 · **Usefulness:** 5 · **Priority:** P1

**Reason:** A clear choice of an action by a mode, state or command; the basis for state machines and the `switch` expression [L52](basics.md#l52). The explicit choice between ending a branch and continuing to the next one removes the risk of unintended fall-through known from C/C++ and keeps the possibility of deliberately sharing the following code.

```csharp
switch (mode)
{
    case Mode.Emergency:
        heating.SwitchOff();
        irrigation.Stop();
        nobreak;

    case Mode.Away:
        lights.SwitchOff();
        break;

    case Mode.Evening:
    case Mode.Night:
        lights.SetBrightness(20);
        break;

    default:
        ReportError();
        break;
}
```

The selector is evaluated exactly once and has a scalar type, including enumerations and nominal scalar types. Each `case` label is a constant expression implicitly convertible to the type of the selector. Duplicates are checked after the conversion. Several neighbouring labels can mark one common body. `default` is optional and may appear once in any position. If no label matches, `default` is executed if there is one, otherwise execution continues after the `switch`. The words `switch`, `case`, `default` and `nobreak` act as keywords in the corresponding positions and can be identifiers elsewhere.

| End | Meaning |
|---|---|
| `break;` | Ends the corresponding `switch`. Inside a nested loop `break` applies as usual to the nearest loop or `switch`. |
| `nobreak;` | An explicit transition directly to the body of the following branch in the order of the source code, without a new test of the label. |
| `return;` / `return expression;` | Ends the method or function; a further `break` is not needed. |
| No explicit end of a reachable path | Compilation error. |
| `nobreak;` in the last branch or outside the corresponding `switch` | Compilation error. |

Every reachable path that would otherwise get to the end of the body of a branch must be explicitly ended with `break` or `nobreak`. `return` ends the current call. A valid `continue` goes to the next iteration of the nearest enclosing loop and thereby also leaves the branch. `nobreak` may stand only as the last statement at the top level of the body of a branch that is followed by another branch. A sequence of labels without statements between them forms one group.

Each group of labels has its own lexical scope. `nobreak` enters at the beginning of the following body including any initializers, also when it is the body of `default`.

The IR first compares the captured selector with the labels and jumps to the chosen body. The bodies are in the order they are written, so `nobreak` continues directly without a jump instruction. A `break` in a branch goes to the common end of the statement. The analysis of return paths follows the succession of branches through `nobreak`, the possibility that the selector has no match, and the targets of jumps in nested constructs.

[Grammar](../../Takt.g4#L217) · [Binding of statements](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs) · [Conversion to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L321) · [Targeted tests](../../tests/Takt.Tests/CodeGen/SwitchTests.cs)

<a id="s04"></a>

### S04 – `while` – loop with a condition

**Difficulty** 1 · **Usefulness** 5

`while (condition) statement` tests a `bool` before each iteration. A call in the condition is evaluated again on return to the beginning. When the first result is `false`, the body is skipped. The whole loop runs within the same call.

The loop with a test after the body is described in [S05 – `do … while`](#s05).

```csharp
while (remaining > 0) remaining = remaining - 1;
```

The IR places the condition at the beginning of the loop, jumps back at the end and after the result `false` continues past the loop. The IR leaves out a loop that is constantly false.

[Grammar](../../Takt.g4#L217) · [Binding of statements](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs#L132) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L221) · [xPRO](../../src/Takt.Backend.XPro/XProEmitter.cs#L866) · [Test of repeated conditions](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L1905)

<a id="s05"></a>

### S05 – `do … while` – loop with a condition at the end

**Difficulty:** 2 · **Usefulness:** 4 · **Priority:** P2

The form `do statement while (condition);` runs the body at least once. After the body is completed it evaluates a condition of type `bool`. With `true` the next iteration starts and with `false` execution continues past the loop. `continue;` in this loop skips to the evaluation of the condition. `break;` skips it and ends the loop. Names declared in the body are valid only in its scope and the final condition does not see them. `do` is a reserved keyword. The semicolon after the final condition is required.

```csharp
int attempts = 0;
bool ready;
do
{
    attempts = attempts + 1;
    ready = TryRead();
}
while (!ready && attempts < 3);
```

The IR uses separate labels for the beginning of the body, the test and the end of the loop. With the constant condition `false` the body stays in the intermediate code without a jump back. The analysis of return paths starts from the fact that the body runs before the first test.

[Grammar](../../Takt.g4#L221) · [Binding of statements](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.cs) · [Targeted tests](../../tests/Takt.Tests/CodeGen/DoWhileTests.cs)

<a id="s06"></a>

### S06 – `for` – loop with initialization and iterators

**Difficulty** 2 · **Usefulness** 5

`for (initialization; condition; iterators) statement` executes the initialization once, tests a condition of type `bool` before each iteration and runs the iterators after the body. The initialization can declare one local for the whole loop or contain a list of expression statements separated by commas. The iterators are the same kind of list. All three parts are optional. An omitted condition is always true.

```csharp
for (int i = 0; i < 8; i = i + 1) sum = sum + samples[i];
```

The IR makes separate labels for the test, the iterators and the end. `continue` continues with the iterators, `break` past the loop.

[Grammar](../../Takt.g4#L220) · [Binding of the loop](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs#L360) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L241) · [xPRO](../../src/Takt.Backend.XPro/XProEmitter.cs#L866) · [Forms in the syntax test](../../tests/Takt.Tests/TestData/syntax/all-syntax.takt#L67) · [Integration scenario](../../tests/Integration/test_features.py)

<a id="s07"></a>

### S07 – `break` – ending a loop or `switch`

**Difficulty** 1 · **Usefulness** 5

`break;` ends the innermost enclosing loop or `switch`. In `do … while` it skips the final test, in `for` the iterators. Use outside a loop and a `switch` is the error TK4003.

```csharp
while (true) {
    if (ready) break;
    Poll();
}
```

The semantic analysis tracks the nesting of loops and `switch` statements. The IR uses the label of the nearest target from the stack. xPRO emits `JMP`.

[Binding of the jump](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs#L150) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L284) · [xPRO](../../src/Takt.Backend.XPro/XProEmitter.cs#L870) · [Diagnostic test](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs#L289) · [Integration scenario](../../tests/Integration/test_features.py)

<a id="s08"></a>

### S08 – `continue` – next iteration of a loop

**Difficulty** 1 · **Usefulness** 4

`continue;` skips the rest of the running body of the innermost loop, even if the statement is inside a nested `switch`. In `while` and `do … while` it continues with the test, in `for` first with the iterators and in `foreach` with the move to the next element. Use outside a loop is the error TK4003.

```csharp
foreach (int sample in samples) {
    if (sample < 0) continue;
    sum = sum + sample;
}
```

The IR chooses the label for continuing from the stack of loops. xPRO emits `JMP`.

[Binding of the jump](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs#L154) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L288) · [xPRO](../../src/Takt.Backend.XPro/XProEmitter.cs#L870) · [Semantic test](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs#L387) · [Integration scenario](../../tests/Integration/test_features.py)

<a id="s09"></a>

### S09 – `return` – return from a call

**Difficulty** 1 · **Usefulness** 5

`return;` ends a `void` routine. `return expression;` returns a value after an allowed implicit conversion to the return type. In a routine with a result the end of the body must not be reachable. The flow check also accepts a provably infinite loop without a `break` that could leave it.

```csharp
int Limit(int value) {
    if (value < 0) return 0;
    return value;
}
```

The IR makes `IrReturn`. xPRO loads the result to the accumulator and jumps to the common epilogue. For a string result the IR copies the contents to the return slot and passes its address.

[Grammar](../../Takt.g4#L237) · [Check of the type and flow](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs#L420) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L272) · [xPRO](../../src/Takt.Backend.XPro/XProEmitter.cs#L880) · [Error tests](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs#L285) · [Integration scenario](../../tests/Integration/test_features.py)

<a id="s10"></a>

### S10 – Expression statements

**Difficulty** 1 · **Usefulness** 5

Before a semicolon an assignment or a supported call syntax can be used as a separate expression statement. The result of an ordinary call can be discarded. The compiler rejects a separate arithmetic, comparison or other non-call expression. Some built-in operations, such as `duration` and `countof`, require a context that uses the result.

```csharp
value = Read();
Record(value);
```

The semantic analysis distinguishes an assignment and a call and passes the context of the statement to the binding of the call. The IR writes to the target or evaluates the call without storing the result.

[Grammar](../../Takt.g4#L205) · [Check of statements](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs#L185) · [Binding of a call](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1300) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L154) · [Test of ordinary calls](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L98)

## Proposals S

S11–S14 remain rejected. The alternative proposal of composing reactive expressions R12–R21 keeps the cyclic imperative model and static state; see [reactivity](cycle-and-reactivity.md#r12). It does not introduce new coroutines or a scheduler.

The examples in this part keep the original proposed syntax. The supported notation and scope are in the implementation overview above.

<a id="s11"></a>

### S11 – `state` – native state machines

**Difficulty:** 3–4 · **Usefulness:** 5

**Reason:** sequential control of gates, blinds, irrigation or technological equipment without manually declared state variables and `switch` blocks.

```csharp
initial state Idle
{
    on rising(start) goto Opening;
}

state Opening
{
    on enter BeginOpening();
    if (upperLimit) goto Opened;
    on after(30s) goto Fault;
    on exit StopMotor();
}

state Opened { }
state Fault { }
```

**Implementation:** a hidden enum / state register, selection of the active state with `switch`, and entry/exit actions. Here `goto` means a state transition, not a general jump. For the first version I propose at most one transition per call of the machine: after the decision on a transition, end the body of the old state, do `exit`, change the state, reset the time of the state and do `enter`; the running body of the new state only in the next call. At the beginning initialize the default state and its entry action. Transitions between states have an explicit order by the code. Define the reset of detectors on repeated entry to a state, especially `rising` and `after`. No hierarchical and parallel states in the first version. The sample only demonstrates the syntax, it is not a complete safe motor control.

<a id="s12"></a>

### S12 – `sequence`, `await` – non-blocking sequences

**Difficulty:** 4–5 · **Usefulness:** 5

**Reason:** a straightforward notation of sequences that run over several PLC cycles without a manual state machine. A typical example is blinking or gradual control of several devices.

```csharp
sequence Blink()
{
    while (moving)
    {
        lamp = true;
        await 500ms;
        lamp = false;
        await 500ms;
    }
    lamp = false;
}
```

**Implementation:** transform the sequence to a state machine with a hidden program counter, time states and storage of the local values live across `await`. Waiting does not block the PLC, it only ends the current execution of the sequence and resumes it in the next call after the condition is met. Define an explicit start, a periodic `Step` (or a call of the sequence from `Takt()`), end, restart and a ban on reentrance. Besides time intervals `await condition` can be supported later. Limit the number of immediate transitions within one cycle; do not allow an unlimited loop without a suspension point. In the sample, `moving` is considered again after a whole iteration is completed, not immediately during the wait – an immediate interruption needs S13.

<a id="s13"></a>

### S13 – Structured concurrency and interruption of sequences

**Difficulty:** 5 · **Usefulness:** 3

**Reason:** several non-blocking activities running at the same time and the possibility to end them deterministically; inspired by the constructs `abort` and `cobegin` from synchronous reactive languages.

```text
abort when alarm.IsActive
{
    cobegin
    {
        sequenceA();
        sequenceB();
    }
}
```

**Implementation:** separate static state for each branch, a fixed order of stepping them and a defined policy of ending (for example waiting for all branches). `abort` must have a clear priority over a step of the sequence and an explicit cleanup; merely stopping the execution must not be confused with turning off physical outputs. No OS threads and no preemptive parallel execution. The syntax is only illustrative and was not decided. Defer until S12 is stable.

<a id="s14"></a>

### S14 – `bind` – declarative derived values

**Difficulty:** 2–4 · **Usefulness:** 4

**Reason:** to declare once a continuously valid relation between variables instead of repeated assignments.

```csharp
bind heatingRequest = enabled && temperature < desiredTemperature;
```

**Implementation:** distinguish two possible models: a stateless getter recomputed on reading (already covered by L35), or a real declarative binding that updates the target variable in a given phase. If the second model is introduced, make a static graph of dependencies, reject algebraic cycles, define the order of evaluation and a ban on other writers. Inputs must be read by the chosen snapshot model. It is recommended to derive the first version from properties; introduce a separate `bind` only when a need for materialized values or automatic scheduling of dependencies arises. Do not use time state expressions in automatically recomputed bindings without a definition of their sampling.
