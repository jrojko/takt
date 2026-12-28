# TaktFuzz – technical design

The [README](README.md) says what TaktFuzz is for and how to run it. This document describes how it is built and why. Numbers of handbook chapters (for example "handbook 7.2") belong to a former single-file edition of the [language reference](../docs-web/src/content/docs/reference); the sources in `taktfuzz` refer directly to the chapters. Numbers such as N-006 and R3-04 are errors of the compiler described in [FINDINGS](FINDINGS.md).

TaktFuzz is a separate tool for long-term differential, metamorphic and mutation testing of the Takt compiler:
- it is outside the build of Takt;
- it is entirely in Python;
- it shares no implementation with the compiler.

The principle is: first a simple working solution, a more advanced mechanism only by measured results. A program is an AST from the beginning, not a text, so it can be evaluated, changed and reduced.

**Principle of scope.** TaktFuzz is a tool for finding errors in the compiler, not a general framework for fuzzing languages. Its development must not compete with the development of the compiler. Every more complex method (ch. 13) is introduced only when a measurement shows that a simpler solution does not replace it.

## 1. Layers

| Layer | Represents | Is the source of truth about |
|---|---|---|
| Takt specification (`docs/`, `design-decisions.md`) | the intended semantics | what a program **should** do |
| Reference interpreter | an independent implementation of the specification | nothing; it is a second opinion |
| Compiler | the transformation to xPRO | nothing |
| Mosaic + F2 / PLC | the real execution | what a program **did** |

A difference between the layers is only an **impulse**; the error can be in any of them. Measured behaviour is never carried over to the interpreter automatically. The procedure for a difference is described by chapter 11.

## 2. Architecture

All parts are subpackages of the package `taktfuzz` (`taktfuzz/ast/`, `taktfuzz/rules/`, …), so that `ast` does not hide the module of the standard library. It is started by `python -m taktfuzz` from the directory `TaktFuzz/`.

```
TaktFuzz/
  ast/             nodes, types, annotations
  rules/           type and context rules with IDs and sources
  semantics/       evaluation rules (order, aliases, events); only the interpreter reads them
  interpreter/     evaluation of the AST over the value model, dynamic coverage
  generator/       productions, modes Valid / Invalid / Exploratory, strategies
  printer/         AST → .takt (deterministic)
  transformations/ metamorphic transformations as tested hypotheses
  dress/           rewriting of a finished batch to an equivalent program with constructs decided during compilation
  statics/         probes: small programs with a verdict of `takt check` set in advance (`python -m taktfuzz static`)
  runners/         takt, Mosaic, the F2 simulator
  coverage/        structural, dynamic and observable coverage, goals
  minimizer/       delta debugging over the AST
  mutation/        historical and manual mutants of the compiler
  daemon/          scheduler, recovery after a restart, limits, supervision of simulators
  store/           SQLite: queue, runs, coverage, findings, metrics
  corpus/          interesting programs (AST in JSON)
  findings/        findings (data)
  tests/
```

Language constructs are divided into **fragments**: a module for every place in the listing (`ast/strings.py`, `rules/strings.py`, `semantics/strings.py`, …). It is only a naming convention, not a dynamic registry (ch. 10).

The data flow of one program:

```
scheduler → generator (AST) → L0: rules, interpreter, metamorphic checks → printer → L1/L2 takt
        → placement in a batch → L3 Mosaic → L4 simulator → comparison
        → coverage to the store, interesting ones to the corpus, differences to reduction and findings
```

Dependencies: stdlib. The library `hypothesis` is allowed where it brings a real benefit (property tests of the primitives of the interpreter), but the core works without it.

## 3. Representation of the semantics and type rules

### 3.1 Typed AST

The nodes are immutable dataclasses. Expressions and places are separate classes (`IndexPlace`, `FieldPlace`, `DerefPlace`, `LocalPlace` vs. `Binary`, `Call`, `Convert`, …). Rules such as "`out` requires a place of the exact type" can therefore be written directly.

The annotations are added by the **check of the rules**, not by the generator:
- `type`: `Int(bits, signed)`, `Real(32|64)`, `Bool`, `Str(cap)`, `Struct`, `Array(elem, len|None)`, `Ref`, `Instance`, `Interface`;
- `category`: `value | place | ref_place`;
- `const`: the value by the rules of constant folding, or `None`;
- `effects`: `reads/writes(place)`, `calls(method)`, `emits(event)`.

### 3.2 Type rules as data

`rules/` contains tables and small functions:
- the matrix of implicit and explicit conversions;
- arithmetic promotion (D-030), types of operators, forbidden operations;
- adaptation of literals;
- context rules (TK4020, TK2019, TK2047, mandatory `empty:`, hiding);
- constant folding (TK2004, TK2022).

Every rule has an ID (`R-CONV-017`) and a source (`D-030`, a chapter of the specification). The interface:

```python
check(node, env) -> Ok(annotated) | Reject(code, rule_id)
candidates(ctx)  -> [Production]          # the generator in the mode Valid
```

### 3.3 Blind spots of common rules and three generation modes

The generator and the validity check read the same `rules/`. That is cheap to maintain, but it creates a blind spot:
- the specification allows a combination;
- `rules/` forbid it by mistake, so the generator in the mode Valid never produces it;
- by coincidence the compiler rejects it by mistake too.

A comparison with the compiler does not find such an error, because the combination never gets to it. That is why there are three modes:

| Mode | How it generates | Oracle |
|---|---|---|
| **Valid** | only from `candidates(ctx)` | values against the interpreter (L4) |
| **Invalid** | a valid program with one rule broken on purpose | `takt check` must reject it with the expected code |
| **Exploratory** | syntactically meaningful AST: any types, places, contexts and modifiers (`out`/`ref`/declaration) combined **without** the filter of `rules/` | the decision of `rules/` against the decision of the compiler |

In the mode Exploratory the program is sent to L1 and the result is sorted:
- **both accept:** it continues as Valid (the interpreter must be able to evaluate it);
- **both reject with the same code:** fine, only the coverage is counted;
- **a disagreement:** a finding for triage. The error can be in `rules/` (an incomplete or strict rule), in the compiler, or in the specification;
- **both reject, but the specification does not mention the combination anywhere:** a candidate for a gap in the specification. These cases are collected and from time to time presented for a decision.

Exploratory thus also checks that the rules of the generator themselves are complete and correct.

### 3.4 Evaluation semantics

`semantics/` writes the evaluation rules as named functions with an ID and a source:

| ID | Rule | Source |
|---|---|---|
| S-ORD-01 | receiver and index before arguments, from left to right | spec. of calls |
| S-OUT-01 | `out` writes directly to the target place, evaluated once before the body | spec. of `out` |
| S-AGG-02 | arguments of element calls once before the loop, for an empty array too | group operations |
| S-AGG-03 | `min`/`max` keeps the intermediate result of the projection | D-030, R3-07 |
| S-EVT-01 | handlers synchronously in the order of declaration | events |
| S-RT-01 | a dynamic index out of bounds stops the PLC (critical error) | D-0xx arrays, L26 |
| S-DIV-0 | a run-time integer division and remainder by zero gives a value determined by the target | D-097 |

The interpreter has no semantics outside these rules. Every step of the trace carries a `rule_id`.

### 3.5 Value model

- **Integers:** the exact Python `int` and `wrap(v, bits, signed)` only where a rule says so.
- **`float`:** emulation through `struct.pack('<f')` after every operation.
- **Strings:** capacity and truncation by D-050.
- **Instances and structures:** objects with an identity, so that aliases can be expressed.

## 4. Independence of the reference interpreter

1. `interpreter/`, `semantics/` and `rules/` import nothing outside `TaktFuzz/` and the stdlib (or `hypothesis` in tests).
2. The interpreter does not read outputs of the compiler (IR, `.mos`, symbol map). Only `runners/` read the symbol map.
3. The rules are written from the specification. The author (a person or a separate session of an agent) does not read the sources of the compiler while doing so. The commit of a rule gives the source in the specification.
4. A measurement on F2 or a PLC can **confirm** a rule, not create it. When the specification is silent, an item in the record of gaps arises (ch. 14) and the affected constructs are left out until a decision. Other testing continues.
5. Coverage and mutants of the compiler affect only the **choice** of programs, never the expected values.

Checks in `tests/`:
- `test_independence`: imports and forbidden paths;
- `test_rule_provenance`: every rule has an existing source;
- `test_rule_reachability`: every rule was used by at least one test and a recent run.

## 5. Verification that the interpreter is correct

1. **Cases computed by hand** from examples of the specification and from earlier probes. The values are written by hand with the steps of the computation.
2. **Double implementation of primitives:** `wrap`, conversions, `float`, truncation of strings and formatting of numbers. An arithmetic and a table or bit version are compared by a property test.
3. **Metamorphic checks at L0:** only the interpreter, in a large volume. A difference is an error of the interpreter or of the transformation; the compiler cannot cause it. The transformations themselves are verified by ch. 5.1.
4. **Differences against the compiler** are triaged (ch. 11). Every error of the interpreter gets a manual regression case. Their number is a metric of trust.
5. **Review of the rules against the specification:** a script lists every D-xxx without a rule and rules with a source that does not exist.
6. **Mutants of the interpreter** show rules whose violation never appears in the compared state (ch. 8, observable coverage).

### 5.1 Metamorphic transformations as semantic hypotheses

A wrong transformation would produce many false findings. That is why every transformation is a separate hypothesis with mandatory parts:

```python
@transformation("T-AGG-LOOP")
class AggregateToLoop:
    source = "hromadne-operace.md#A04, S-AGG-02, S-AGG-03"
    preserves = "the value of the expression and all observed places after the statement"
    def applies(self, node, env) -> bool: ...   # exact preconditions over types and effects
    def apply(self, node, env) -> Node: ...
    positive = [...]   # manual programs where it applies and the result does not change
    negative = [...]   # programs just beyond the preconditions, where it would change the result
```

- `negative` is mandatory. It shows that `applies` really guards the boundary. A test verifies that `applies` returns `False` there, and that a forced application really changes the result (by the interpreter).
- A transformation starts in the state `experimental` and runs only at L0. It may go to L4 only after N thousand programs without a difference in the interpreter.
- A difference at L4 from a transformation in the state `experimental` is not a finding about the compiler until an error of the transformation is ruled out.

Preconditions of the transformations considered (ch. 15.4 lists those that exist):

| Transformation | Preconditions |
|---|---|
| constant ↔ value from the previous cycle | an expression without effects; it keeps the **type** of the constant, not only the value (adaptation of literals differs from a variable) |
| aggregation ↔ loop | arguments of elements once before the loop, `empty:` only for a zero derived length, short circuit of `any`/`all`, accumulator of `min`/`max` in 32 bits |
| call ↔ inlined body | the body emits no event with a handler that touches the caller; no `out`/`ref` with an alias to the receiver; parameters are copied to locals |
| `x` ↔ `ref` to `x` | the target is not redirected during the use |
| `if/else` ↔ `?:` | only when both branches have the **same type** or an explicit conversion to the target type; `?:` has its own rules of the intermediate result (D-030, R3-04), so the result is first converted to the type of the target |
| `switch` ↔ chain of `if` | the selector expression is evaluated once (to a helper variable) |
| renaming | without hiding and without a collision with built-in names (`none`) |

Reordering of declarations is not on the list. The order affects the initialization and the bindings (`ref` in initializers, the order of handlers). It will return only with exactly defined preconditions.

## 6. Levels of testing

| Level | Activity | Oracle | Cost |
|---|---|---|---|
| L0 | generation, rules, interpreter, metamorphic checks | consistency of the interpreter | ms |
| L1 | `takt check` | acceptance/rejection and the TK code; a crash | tens of ms |
| L2 | `takt build` | a crash, a backend error | ~0.1 s |
| L3 | MosaicL | an error of the xPRO compilation | s |
| L4 | F2 simulator | values against the interpreter | ~8 s for a small program, 4 s of it the upload; for parallel runs see ch. 7 |
| L5 | a real PLC | the simulator against the PLC | only by hand, TaktFuzz has no such command |

- Every program goes through L0–L2.
- A program that brought new coverage, contains a risky pattern, or comes from the mutation strategy goes to L4 with priority. A small random sample goes to L4 for calibration.
- TaktFuzz itself uses only simulators at 127.0.0.1.

## 7. Batch run-time testing

### 7.1 Cost of a run

Measured on a computer with 4 logical cores. One program goes through the whole path: takt → a new project → MosaicL → Tecomat.exe on a free port → reading through VSC2M.

| Phase | Small program | 50 methods (~140 kB of code) | 200 methods (~550 kB of code) |
|---|---|---|---|
| `takt build` | 0.9 s | 2.5 s | 4.1 s |
| MosaicL | 1.4 s | 7.6 s | 23.5 s |
| start of the simulator | 0.6 s | 0.7 s | 0.6 s |
| upload of the TTR with a cold restart | **4.1 s** | 4.5 s | 4.8 s |
| state, reading, end | 0.2 s | 0.2 s | 0.2 s |

- **Batching spreads the fixed cost.** Most of it is the upload, which hardly depends on the size. The variable cost is MosaicL, about 1 s per 30 kB of code. A batch of about 1–3 thousand statements is optimal.
- **Several simulators run at the same time**, each with its own port and **its own project directory**. Runs that share an output directory fail in MosaicL. Every task therefore has a unique directory in `work/`.
- **A simulator cannot be used again.** After an upload VSC2M holds the programming channel and a further upload or restart fails. One instance serves one batch.
- **The Mosaic project is created directly in Python** with the same content as `testing/simulator/New-TestProject.ps1` for F2.

### 7.1c Number of parallel workers

The number of cores is only an upper estimate. The throughput is also limited by the disk (projects, MosaicL), the licence and other work on the computer at the same time. Therefore:
- `python -m taktfuzz bench` runs the same fixed set of batches for N = 1, 2, 4, 6, 8 (optionally another list) and measures L4 cases per hour and the share of infrastructure failures;
- the smallest N that reaches at least 95 % of the highest measured throughput without an increase of failures is chosen. A smaller N leaves a reserve for other work on the computer;
- the result is stored in `store/` with the date and the conditions of the measurement. The daemon uses it until `--workers` or a new measurement overrides it;
- the measurement is repeated after a change of the computer or of Mosaic, or when the throughput of a long run falls below 80 % of the measured one.

The batches of the measurement come from the calibration set (ch. 11.3), so the result does not depend on the state of the compiler.

### 7.1b Limits of the target

**F2 (CP-2000), simulator:**

| Limit | Value | Effect when exceeded | Source |
|---|---|---|---|
| code | 1 048 572 B (`ProgMemSize`) | MosaicL: `program code is too long` (370 methods = 1 020 900 B passed, 385 methods did not) | measured; TDD `2000_CP-2000.tdd` |
| registers R (Takt data) | 327 680 B (`NoteRSize`) | MosaicL: `operand out of range` (319 kB passed, 321 kB did not) | measured; TDD |
| retain | 49 152 B | not measured | TDD |
| databox | 131 072 B (TDD), the listing shows 512 kB free | Takt does not use the databox | TDD, listing |
| cycle time | watchdog `MaxCycleTime = 250` ms from the project (`New-TestProject.ps1`); the target allows up to 1200 ms; warning `AlarmTime = 150` ms | `E-95 Runtime error: Maximum cycle time exceeded`, the PLC goes to HALT (a mean of 152 ms runs, 236 ms no longer) | measured |
| base cycle of the simulator | ~16 ms also for an empty program (granularity of the Windows timer) | | measured |
| speed of the simulator | ~100–115 ns per iteration of the loop `a = (a * 3 + i) % 1000003` | | measured |

For batches it follows that:
- **The time budget** for one cycle of a batch is up to ~100 ms, with a reserve below the warning of 150 ms. That corresponds to about a million simple operations per cycle, so the cycle time practically does not limit a batch. A case with a long loop is spread over more cycles.
- **The code is the limit**, because it makes MosaicL more expensive before it reaches 1 MiB.
- Data up to 320 kB are enough.

`takt build` does not check the limits of the target. A program above them is rejected only by MosaicL, by a message without a link to the Takt source.

**K and L (CP-1000, CP-1001)** are not measured. MosaicL does not compile them, so TaktFuzz runs only on F2.

### 7.2 Format of a batch

```
type Case17 { ...state of the case...; void Step(int k) { ... } }  // own state, nothing shared
program Batch {
    Case0 c0; ... Case17 c17; ...
    int[N][K] obsI; real[N][K] obsF; ...                            // reserved area of results
    int[N] reached;                                                 // last finished step of the case
    void Takt() { step scheduler: every cycle moves the cases by one step }
}
```

- A case writes only to its own row of results. The interpreter computes the same snapshots.
- The results are read in several contiguous blocks (`read_array`).
- Program handlers, initialization and root constructs are tested by separate small batches.
- The format takes steps and cycles into account from the beginning, so later controlled time and inputs are only an extension.

### 7.3 Isolation and failures

**Run-time errors by the specification and a probe:**

| Situation | Specification | Note |
|---|---|---|
| dynamic index out of bounds | **stops the PLC** (critical error, like ST; `design-decisions.md`, arrays with bounds, L26) | verified on a PLC |
| constant index out of bounds | TK2018 during compilation | |
| integer division and remainder by zero, **constant** | TK2022 during compilation | |
| integer division and remainder by zero **at run time** | **native behaviour of the target, without checks by Takt** (D-097) | a probe on F2: the program runs on, `100 / 0` = −1, `100 % 0` = −1; that is information, not a rule |
| integer overflow | wraps like the operator (`sum` like `+`, T04) | |
| assignment of a longer string | truncation to the capacity of the target (D-050) | |
| real NaN and infinities | no run-time check, rules D-053 and A06 | |

A run-time division by zero is decided by D-097: the target determines the result, the language does not prescribe it. For TaktFuzz it follows that:
- Instead of the result the interpreter returns the value **"determined by the target"** (`TargetDefined`) with the rule `S-DIV-0`. The value spreads as taint: every result that arose from it by a data or control dependency is determined by the target too.
- A snapshot with such a value is not compared. The other snapshots of the same case are compared; this verifies that the division by zero does not damage the surrounding state.
- A case where a value determined by the target decides an index, the number of iterations or a write outside its own row of results is discarded by the generator and produced again. Such a value could stop or damage the whole batch.
- The generator discards a statement after which a value determined by the target stays in some field of the case, or when such a value decides a branch. An intermediate result overwritten by the same statement passes: F2 then really performs the division by zero and the batch verifies that the program runs on and the rest of the state is correct.
- The values measured on F2 are not carried over to the interpreter.

Indexes are masked, or generated within bounds, because one case out of bounds would stop the whole batch.

Further rules of batches:
- Only a case that passed L1–L2 separately goes into a batch.
- A failure of a whole batch at L3 or L4 (MosaicL, a stopped PLC, a stuck simulator) is solved by bisection.
- Every difference from a batch is repeated in a batch with a single case. A different result means an interaction of cases: either a finding (a shared temp, allocation), or an error of the batch format.
- The size of a batch follows the estimate from L2 (instructions, data) and the measured limits of F2.

## 8. Adaptive generation by coverage

### 8.1 Three kinds of coverage

| Coverage | Meaning | Source |
|---|---|---|
| **Structural** | the construct occurs in the program | features from the annotated AST |
| **Dynamic** | the construct really ran (and with what values) | the interpreter: a counter on the node and the rule, classes of values (negative, out of range of a narrow type, boundary) |
| **Observable** | the result of the construct could affect the compared state | the interpreter: a data dependency from the node to the written snapshot; verified by mutants of the interpreter |

An example: `if (c) result = (short)(a * b);` with `c` always `false`. Structurally the conversion is covered, dynamically not, observably not either.

Dynamic coverage from the interpreter does not prove that the compiled program took the same path. For the choice of cases, however, it is cheap and sufficient. Observability is computed approximately: for every value the interpreter keeps the set of nodes from which it arose (taint) and marks them when a snapshot is written. Rules and features that are never observed in this way are targeted with priority.

The taint includes **data and control dependencies**:
- Data: the result of an operation carries the taint of the operands and of its own node.
- Control: the interpreter keeps a stack of the taint of conditions (`pc`). A condition of `if`, `while`, `?:`, `&&`/`||` and the selection of a `switch` adds its taint to it at the entry to the branch. Every write inside the branch carries the taint of the write and the whole `pc`. At the end of the branch the taint is taken off the stack.
- That is why in `if (a * b > 0) x = 1;` the multiplication is observed also through the condition, even though a constant is written. The same with a loop: the number of iterations affects the state, so the loop condition is observed through the writes in the body.
- An indirect flow through a branch that was **not executed** (a write that did not happen because the condition was false) is captured only approximately: places written in the branch that was not executed get the taint of the condition when it is skipped. The interpreter knows the list of places from the structural `effects`.
- Division by zero (`TargetDefined`) uses the same taint (ch. 7.3).

The approximation is verified by mutants of the interpreter (ch. 5, point 6): a mutant of a rule whose node the taint marked as observed must show in the snapshots. The opposite cases show where the taint overestimates.

**Dynamic and observable coverage at L4 decides.** Structural coverage serves only for diagnostics of the generator.

### 8.2 Features and combinations

- features of the individual constructs (node × types × context);
- **pair** coverage of pairs of features in one data flow (not only in the same program);
- **manually listed risky patterns of a higher order** as predicates over the AST. Sources: [earlier errors](FINDINGS.md), rules of the evaluation order, surviving mutants.

Not all combinations are recorded.

### 8.3 Targeting

The generator can create more candidates than a batch needs (`--pool N`, `coverage/targets.py`). It then greedily chooses those with the largest gain `Σ risk(f) / √(seen(f) + 1)` over the observable features that the batch does not have yet. The counts survive a restart and the choice is deterministic.

The default is `--pool 1`, that is no targeting. In the measurement by mutants it brought nothing in the same budget and cost a third of the throughput. It is meant for long runs, where the counts get saturated.

Templates in the generator create the shapes that chance produces rarely: a shift of a narrow type used in a wider one, a copy of a string to itself and a string method deep in an expression.

### 8.4 Coverage of optimization rules (O13)

The optional passes of the compiler (O02, O05–O09, O11, O12, O15, O16) are turned on by the project JSON. Without the option TaktFuzz compiles the source of a batch directly, that is without them. `python -m taktfuzz run --optimizations all` (or a list, for example `O02,O12`; default `none`) compiles the batch through a generated `batch.taktproj` with the set `optimizations`. The other settings stay the same as in a direct compilation; the generated code differs only by the path in the header comment. The set is in the configuration of the run, so `resume`, `replay` and `minimize` of a finding use it too.

Every compilation writes the report `takt build --optimization-report` (TaktCompiler, `optimizations.md`, O13). For a generated batch the daemon stores the counts by `pass/rule` in the column `batches.optimization`; a repeated compilation of the same batch overwrites them. The report of a run (`python -m taktfuzz report`) then lists for every rule of the enabled passes how many generated programs used it and the total number of applications. It also gives rules with zero and names them at the end. Only a batch of the type `gen` that the compiler compiled is counted; partial batches of bisection and confirmation are not included. Calibration uses the stored output of the compiler, so it has no report.

A rule with zero means that the generator does not create the shape of a program to which the pass reacts. A campaign then cannot find its errors, whether the pass ran or not.

Every rule of the enabled passes is triggered by generated programs except `derived-bindings` of O15, which needs an export. The worlds `lamps` and `banks` (ch. 15.1) exist for this purpose.

## 9. Measurement of effectiveness by mutations of the compiler

### 9.1 Sets

| Set | Content |
|---|---|
| **H** – historical | the smallest changes of the current code that return the errors R3-01 to R3-09, N-001 to N-005 and the behaviour before D-098 |
| **S** – semantic | manual mutants in the lowering and the emitter: signed/unsigned, width of a temp, evaluation order, omitted copy, `Lt`↔`Le`, omitted truncation, exchange of EXT* |
| **A** – automatic | Stryker.NET over `IR` and `Backend.XPro`; deferred (ch. 13) |

**Tuning and validation part.** Every set is divided into two parts when a mutant is included:
- **tuning** (about two thirds): the generator, the risky patterns, the weights of targeting and the strategies may be adjusted by it. A surviving tuning mutant may get a risky pattern;
- **validation** (about one third): it serves only for measurement. Its survivors are not looked at during the development of the generator, no patterns arise from them and they do not affect the choice of programs.

The division is deterministic by the hash of the ID of the mutant and is stored in the manifest `mutation/`. A later change of the division is visible in git. The effectiveness of the generator is reported separately for both parts. The difference of tuning against validation shows overfitting to known errors. When a validation mutant is looked at (for example when the infrastructure is debugged), it moves to the tuning part with a record and the validation part is supplemented with new mutants.

### 9.2 Procedure

1. The mutant is applied to a **copy** of the sources in a temporary directory (`git archive` and a patch). Not to the working copy, a branch or a worktree. The default revision is HEAD; `TAKTFUZZ_REV` fixes it when somebody else commits to the compiler during a campaign.
2. A build to its own directory of binaries.
3. The xUnit suite runs once for comparison.
4. The fuzzer runs with a fixed time budget and fixed seeds. Mutants of constructs decided during compilation are measured by probes (`--static-batches`); a phase with a zero budget is left out. It is recorded whether and when the mutant was killed and at which level.
5. Equivalent mutants are marked and excluded. Survivors get a risky pattern and are measured again.

### 9.3 Metrics

| Metric | Meaning |
|---|---|
| mutation score of H and S separately | ability to detect errors |
| median time to a kill | efficiency of the generator |
| kills by level | whether L4 is needed |
| benefit against xUnit | mutants killed only by the fuzzer and vice versa |
| programs and cases per hour by level | throughput |
| dynamic and observable coverage, new coverage per hour | breadth, depth and benefit of a further run |
| errors of the interpreter and wrong transformations per period | trust in the verification |
| success rate of reduction | practical usability of findings |
| reproducibility of findings | reliability of the infrastructure |

### 9.4 Results

Measured with a budget of 100 batches of 40 cases for a mutant and 10 workers. Each part is the tuning or the validation one from ch. 9.1.

| Set | Tuning | Validation |
|---|---|---|
| H | 10 of 10, median 69 s | 5 of 5, median 63 s |
| S, expressions | 9 of 9, median 58 s | 5 of 5, median 58 s |
| S, date, time and reactivity | 12 of 12 | 4 of 6 |
| S, declarations and events | 12 of 12 | 4 of 6 |
| S, JSON and strings | 16 of 16 | 6 of 8 |

- Nearly all mutants fall at L4, that is by a difference of values. `takt check` does not see errors in the generated code, so runs in the simulator are necessary.
- The unit tests of the compiler and TaktFuzz complement each other: each finds mutants that the other one misses. The unit tests killed only 1 of the 24 mutants of JSON and strings.
- With the templates from ch. 8.3 the tuning mutants fell sooner, but one validation mutant of H survived. The cause is not known. That is what the division into two parts is meant to show.

## 10. Gradual extension

A fragment is a **convention**, not a plug-in. To add a construct means to add a file of the same name to `ast/`, `rules/`, `semantics/`, `generator/`, `printer/` and `tests/`. Optionally also coverage patterns, transformations and mutants of the set S. The list of fragments is an ordinary dictionary in the configuration.

Rules:
- A node without semantics in the interpreter is detected by a test at the start.
- A fragment has the state `static` (only L0–L2) or `runtime` (L4 too). It switches to `runtime` after the manual cases from ch. 5.
- The core changes only because of a new **ability of the run**. These are known in advance: `cycles`, `clock`, `inputs`, `plc`. The format of a batch takes them into account.

The fragments are 1 scalars and conversions, 2 real numbers, 3 strings, 4 structures, 5 instances, calls and `emit`, 6 references, interfaces and aggregations, 7 `out`, arrays of instances and group subscriptions, and the later constructs from ch. 15. Control flow (`flow.py`) has no generator of its own: the generators of all fragments use its productions.

## 11. Findings, triage and unattended operation

### 11.1 Grouping instead of merging

Two different errors can have the same signature and one error many signatures. That is why nothing is merged definitively:
- **Group** = (oracle, the first different quantity, the set of features of the minimal case). It serves only for sorting and an overview.
- **Several representatives** are kept in a group. A new finding is added as a representative if it differs from the existing ones by the structure of the minimal case (another risky pattern, other types) or by the nature of the difference (another class of the value, another level). The others are only counted, but their seeds stay stored.
- A group can be split or joined manually. A fixed finding is verified on **all** representatives, not only on the first one.

### 11.2 Triage by layers

1. Compare with the rules in the trace of the interpreter. A rule that does not match the specification is an error of the interpreter.
2. The specification does not decide → a gap, it goes to the record of gaps.
3. The interpreter matches the specification and the IR does not → the compiler (lowering).
4. The IR matches and `.mos` does not → the backend.
5. `.mos` matches and F2 does not → L5 (turned on manually), then Mosaic or the simulator.

A finding contains:
- the AST, the text and the seed;
- the version of the generator, the commit of the compiler, the versions of Mosaic and F2;
- the level, the expected and the measured values;
- the trace with the IDs of rules.

**Reproduction independent of the generator and the scheduler.** The seed alone is not enough: after a change of the generator, the weights or the state of the coverage the same seed would give a different program. That is why for every batch with a difference (and for every batch of an infrastructure failure) a whole **replay package** is stored in `findings/<id>/`:
- the exact `.takt` text of the whole batch and of the individual cases, and the AST in JSON;
- the composition and the order of cases in the batch, the layout of the result area and the symbols read;
- the expected values from the interpreter, the measured values and the list of observations that were not compared (`TargetDefined`);
- the path, the version and the SHA-256 of the `takt.exe` used, the commit of the sources if known, the version of Mosaic, the target and the options of `takt build`;
- the version of TaktFuzz (the commit and a flag of uncommitted changes) and the settings of the worker.

`python -m taktfuzz replay findings/<id>` compiles the batch again and runs it only from these files. It uses neither the generator nor the scheduler. Optionally it runs it with another `takt.exe` (verification of a fix).

Reduction is delta debugging over the AST that keeps the group.

### 11.3 Unattended operation

- **State in SQLite** (the queue of tasks, batches in progress, coverage, findings) is written transactionally after every step. After a crash or a restart the `daemon` continues from the last finished task. Tasks in progress return to the queue.
- **A time limit** applies to every operation: takt, MosaicL, the start of the simulator, the upload, the run and reading. When it expires, the process is ended by the PID that the runner stored (only its own processes) and the task is repeated or bisected.
- **Supervision of the simulator:**
  - an instance that stops responding or returns a nonsensical state (`reached` does not grow) is ended and replaced;
  - a repeated failure of the same batch is bisected;
  - a repeated failure of different batches suspends the pool and writes an infrastructure report, not a finding.
- **Safe interruption:** Ctrl+C or the file `STOP` finishes the batches in progress (up to a limit), stores the state and ends the simulators. The cleanup of `work/` removes only finished tasks.
- **Calibration:** an occasional run of known cases with a known result. Its failure means the infrastructure, not the compiler. For that to hold, the calibration is **independent of the tested version of the compiler**:
  - the calibration set is a stored **output of `takt build`** (ST/xPRO sources and the file of sources for the project), created once by a fixed version of the compiler, with the expected values in `corpus/calibration/`;
  - a calibration run creates a project, starts MosaicL, the simulator and reading, but does not call `takt`;
  - the expected values were verified on F2 when the set was created; the set changes only on purpose, with a commit;
  - the calibration runs at the start of the daemon, after every N batches and after every infrastructure failure. A failure of the calibration suspends the pool.

## 12. Scope

### 12.1 Record of language constructs

**The record** is in `taktfuzz/coverage/constructs.py`. Every ID from the catalog `TaktCompiler/docs/language-constructs/README.md` has one scope:

| Scope | Meaning |
|---|---|
| `runtime` | the behaviour on the target decides; it is covered when a snapshot compared at L4 depended on the construct |
| `static` | it is decided during compilation; L1 or a match of the code with an equivalent program is enough, without a simulator |
| `out` | out of scope, with a reason (integration P07–P27, optimizations O, rejected and deferred items) |

An item gives the coverage features that document it and the number of the block that adds the rest. Features together with a block mean partial coverage and the note says what is missing. `tests/test_constructs.py` fails when:
- an ID is missing in the catalog or in the record;
- a deferred or rejected item is not out of scope;
- the generator does not create an observable feature that the record gives.

The features of static items `Static:<ID>:…` (probes) and `Dress:…` (dressings) are guarded in the same way by `tests/test_f16.py`.

`python -m taktfuzz report` prints a summary and the covered items that the given run did not observe at L4. The whole table with counts is given by `python -m taktfuzz constructs [--run ID]`.

**Blocks** group the constructs in the record. All are done:

| Block | Content |
|---|---|
| 1 | control flow S03–S08, `return` from a loop (S09), `switch` as an expression (L52) |
| 2 | bits and sets (L45–L50, V02, V04), enumerations, array bounds and dimensions, V15, L55, precedence (V11) |
| 3 | date and time (T), reactivity (R), detectors over a group (A18) |
| 4 | declarations, properties, ports, events, groups |
| 5 | JSON (J) and the rest of strings |
| 6 | constructs decided during compilation |

A new block adds cases computed by hand and S mutants from the same code of the compiler. Otherwise the score would keep measuring only expressions.

## 13. Deferred until a proven need

These parts stay in the long-term design, but they are implemented only when a measurement shows that a simpler solution is not enough:
- choice of strategies by a bandit (UCB1);
- automatic Stryker.NET mutants (set A);
- instrumented coverage of the compiler;
- pruning of the corpus to a minimal subset;
- a dynamic registry of fragments;
- an automatic run on a PLC.

## 14. Open questions

- **Limits of K and L** are not measured (ch. 7.1b).
- **A gap in the specification** is recorded as a rule `GAP-*` with a source in `rules/`. The affected constructs are not generated until a decision; other testing continues. The only open one is GAP-PROP-01, the value of `++p.X` and `p.X++` in an expression when the setter adjusts the value.

## 15. What is modelled

### 15.1 Worlds of components

A case with components lies directly in the program of the batch, because handlers can be declared only in a program. Its component types and their methods form a **world**, written as an AST and run by the interpreter in the same way as the steps of a case.

| World | What it exercises |
|---|---|
| `nodes` | three instances calling each other in a circle, default arguments, an event with two handlers, a cascade of events |
| `units` | an interface with two implementations, references to a variable, an element and a member, arrays of references, `foreach`, aggregations, a group call |
| `cells` | an array of instances, `out` parameters, group subscriptions, an aggregation that raises an event |
| `lamps` | shapes for the optimization rules, `return`, `break` and `continue` inside loops |
| `banks` | arrays of 6–20 instances with different initial values and bindings |
| random (`generator/plants.py`) | a world created for the case: an interface, components, structures, functions, globals, properties, events and references |

### 15.2 Cycles and time

On F2 `Cycle.Now` is constant during a whole cycle. The program therefore records it in every cycle and `Batch.given(observed)` computes the expected values from the record after the run. The clock of the simulator is not controlled. A step that depends on cycles takes 8 cycles.

### 15.3 Constructs decided during compilation

- **Probes** (`statics/`, `python -m taktfuzz static`): small programs with the acceptance, or the error code and its line, determined in advance. Values are verified by `static assert`.
- **Dressings** (`dress/`): a finished batch is rewritten to an equivalent program with constants, aliases, `static if`, namespaces, directives, another order of declarations and more files. Without optimizations the generated code must be the same except for numbering and order. `--dress` gives the share of such batches.
- The manual program `HAND` in `tests/test_f16.py` verifies the run-time side of these constructs on F2.

### 15.4 Transformations and reduction

- **Transformations** (`transformations/`): T-COMMUTE, T-IF-TERN, T-TERN-IF, T-CONST-FIELD and T-RENAME. One may go to L1–L4 only after 2000 uses at L0 without a difference. `--metamorphic p` replaces the share *p* of the cases of a batch with variants.
- **Reduction** (`minimizer/`) works over the stored replay package, not over the generator. A candidate must pass the rules and the interpreter, and the finding must stay in the same group. Candidates go to F2 in batches.
- **Invalid** (`generator/invalid.py`) changes one node of a valid case. **Exploratory** (`generator/explore.py`) inserts an unfiltered statement or expression. A whole batch goes through one `takt check` and the line of an error determines the case. Remaining differences of codes are mostly double violations, where the compiler reports only one.

### 15.5 Risky patterns

The interpreter evaluates them during the run as features `Risk:*` (`coverage/patterns.py`): `self-append`, `self-copy`, `narrow-left-before-effects`, `narrow-shift-wide`, `right-effects`, `later-arg-effects` and `deep-string-operand`. The report shows which of them were observed at L4.

### 15.6 Known problems of the platform

`taktfuzz/known.py` lists them. A case that triggers one runs in a separate batch, so that it does not stop the others, and does not become a finding.

- `int.MinValue / -1` and `int.MinValue % -1` at run time crash the F2 simulator ([platform](../docs/developers/platform.md#integer-division)).
- MosaicL reports `Hidden window creation failed` when the table of atoms of the Windows session is full, which happens after thousands of runs. It counts as a failure of the infrastructure. Logging off from Windows or a restart releases the table.

### 15.7 Not modelled and not tested

- **Control flow:** a `switch` expression with a constant selector, the labels NaN and −0.0, a relational label for `bool`, an interpolation hole with more than one level of nested parentheses.
- **Date, time and reactivity:** `time * uint`, which the compiler rejects; `prev` and `changed` over a narrow intermediate result, a constant or a string expression; the limits after 24 and 49 days of running.
- **Declarations and processes:** the values of `++p.X` and `p.X++`, the analysis of `return` in all branches (TK4001), an array of instances with a port `ref T[]`, `[Every400ms]` and longer, warm and cold restarts, `retain`.
- **JSON and strings:** errors of the attributes (TK2083) only by hand; the text of `(string)` for a real number, a time and a bit type, which Mosaic determines; the order of errors in a document with more of them.
- **Decided during compilation:** the warning TK4017 for an IEC call, the depth of the initialization chain, TK5003 and the attributes of the export, Home Assistant and the web, a `bool` array in a structure at an odd byte.
- **Integration:** exports, IEC blocks, Home Assistant and the web.

A result of a batch is limited to 58 000 bytes, because the protocol addresses only 64 KiB.
