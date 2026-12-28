# Reactivity R12–R21: common rules

[← PLC cycle and reactive constructs](cycle-and-reactivity.md#r12)

Binding rules for `pulse`, `blink`, `delay`, `hold`, `repeat`, `then`, `signal` and the modifiers `triggered`, `until`, `while`. Where the text at a single construct differs from them, this document holds. Tests of the compiler and of TaktFuzz refer to the numbers of the rules P and of the timelines T.

## 1. Basis: detectors and timers

| Construct | First evaluation | Later |
|---|---|---|
| `rising`, `falling` | `false`, even when the input is `true` | comparison with the previous sample |
| `changed` / `prev` | `false` / the current value | comparison / the previous sample |
| `duration` | `0` | `false` clears it, it stops at `2147483647ms` |
| `after` | `false`, starts measuring | `true` once when `elapsed >= interval`, again only after an observed `false` |
| `every` | `false`, starts measuring | `true` when `>= interval`, at most once per evaluation, the rest is carried over |
| `once` | executes the body | nothing |

- State belongs to the place in the source and the instance. It changes only when the place is really evaluated.
- `&&`, `||`, `?:` and a `switch` expression do not evaluate the part that was not chosen. In `rising(a) || rising(b)`, `b` is not sampled when both edges come at once, and its edge is reported only next time. If the edge of the common signal is meant, write `rising(a || b)`.
- Only a method with an instance may have state (TK2041), not a type with `[IecExport]` or a projection of an aggregation. Reading a property is a call too, each one advances the state.

## 2. Terms

A **reactive node** is `pulse`, `blink`, `delay`, `hold`, `repeat`, `then`, an expression with a modifier, and a detector or timer used as their operand. A **root** is a node that is not a direct operand of another node. An **evaluation** is one actual reaching of the root. The rules apply to an evaluation, not to a PLC cycle.

| State of a node | Meaning | `Active` | `Completed` | Value |
|---|---|---|---|---|
| Fresh | not started, also while waiting for the first start | no | no | `false` |
| Active | running | yes | no | by the node, **may be `false`** (the gap of `blink`, `delay`) |
| Completed | ended by itself | no | yes | `false`; in the evaluation of the completion the node determines it |
| Cancelled | ended by control | no | no | `false` |

- An **activation** returns the subtree to the fresh state and immediately makes the first step, in the same evaluation.
- A **completion** holds until a new activation. A **cancellation** is not a completion.

## 3. Rules

### P1 – Activation without control

A node without `triggered` and `while` is activated once, when it is first reached. So `x = pulse(2s);` inside an `if` starts at the first entry to the branch and never again. A finite root without control in conditional code reports a warning.

### P2 – Starting with `triggered`

Every evaluation in which the trigger is `true` activates. The trigger must be an **event**: `rising`, `falling`, `changed`, `after`, `every`, `repeat` over an event and their combinations `event || event`, `event && condition`, `condition && event`. A level (a variable, `!event`, a method call, `firstCycle()`, `then`) is an error, because it would restart the node in every evaluation and the output would stay in the first phase.

A button held at the start does not trigger, because the first sample of `rising` is `false`.

### P3 – A new start while running

The node starts again. An output that is `true` stays `true`, so no new edge appears outside. There is no queue of starts.

### P4 – What an activation clears

The boundary is **lexical**: all hidden state written inside the controlled operand, including detectors in the input of `hold` and the source of `repeat`. Expressions after `triggered`, `until`, `while` and state inside called methods are not cleared. A detector inside the operand takes its first sample after the activation, so an event simultaneous with the activation is not counted. Methods in the operand are not called while the node is inactive.

### P5 – Modifiers only at the top

The operand of a modifier, `then`, the source of `repeat` and the input of `hold` must not contain `triggered`, `until` or `while`. A nested trigger would stop being sampled after a cancellation and the node would stay cancelled forever. A control condition is an ordinary expression, and a reactive expression in it is a separate root.

### P6 – Order within one evaluation

1. Control expressions are evaluated from left to right, each exactly once and **always**, in the inactive state too.
2. Then the order **`until` > invalid `while` > new activation > step > completion** decides:

```text
rise = while && !prevWhile;   prevWhile = while          // prevWhile starts as false
1. until            → fresh or active is cancelled, completed stays; value false; end
2. !while           → the same
3. trigger | rise   → activation
4. without triggered and while, and fresh → activation
5. active           → exactly one step; otherwise the value false
```

| Coincidence | Result |
|---|---|
| `until` and a start | cancelled, the start is not remembered |
| `until` and a completion | cancelled, `Completed` does not arise |
| a start and a completion | starts again, the completion is not reported |
| `until` ends, `while` still holds | does not start, `while` must go through `false` |
| `until`, a node without `triggered` and `while` | cancelled until a PLC restart |

### P7 – `while`

The first `true` and every transition from `false` to `true` activate from the beginning. `false` cancels, it is not a pause. A completed node does not start again while the condition holds permanently. Each modifier may be used once on one level, `triggered` and `while` not together.

### P8 – Time

- The root reads the time once and the nodes inside share it. A phase ends in the first evaluation with `elapsed >= interval`.
- An interval is a positive `time` constant (TK2049), for `delay` too.
- **At most one phase transition per evaluation**, a delay is not caught up. The next phase of `blink` is measured from the evaluation that saw the transition. A phase is therefore not shorter than given, but the period grows and two blinks drift apart.
- Less than 49.7 days must elapse between two evaluations of an active node.

### P9 – Nodes

| Node | Finite | At activation | Completion and value |
|---|---|---|---|
| `pulse(T)` | yes | `true` | at `>= T`: `false`, completed |
| `delay(T)` | yes | `false` | at `>= T`: `false`, completed |
| `blink(on, off = on)` | no | `true` | never |
| `hold(input, T)` | no | the value of the input | never; the off-delay starts with the first `false` after `true`, ends at `>= T`, a new `true` cancels it |
| detectors and timers | no | by chapter 1 | never |
| `repeat`, `then` | P10, P11 | | |

### P10 – `repeat(source, N)`

- `N` is a constant 0 to 2147483647. Zero completes the node at once and the source is not evaluated.
- **An event:** it lets N events through, in neighbouring evaluations too. At the N-th the value is `true` and the node completed.
- **A level:** it counts the beginnings of pulses, also a `true` in the first sample. It completes when it sees `false` after the N-th pulse.
- A source that is itself finite (`pulse`, `delay`, `then`, `repeat`) is an error, because it never renews. `hold(pulse(1s), 2s)` is allowed.

### P11 – `a then b`

- All parts except the last must be finite (`pulse`, `delay`, `repeat`, a finite `then`). At most 255 phases.
- Only the current phase runs and **the next one starts only in the following evaluation**. The last value of the left phase is therefore visible, but `pulse(1s) then pulse(1s)` has one evaluation of `false` between the pulses.
- The control of the root applies to the whole and a restart begins with the first phase.

### P12 – An expression not evaluated and evaluated repeatedly

- An expression that is not reached changes nothing and does not see events, but time runs. Use `while` to cancel.
- Two calls of a method in a cycle are two evaluations. Only the first sees the edge.
- A loop shares one state and the compiler warns. An array of instances gives a state for each element.
- There must be no reactive nodes inside a projection of an aggregation; an aggregation as a condition is allowed.

### P13 – PLC restart

The state is not retentive. After a restart nodes without control start again, **a one-time `pulse` too**; `triggered` waits and `while` with a true condition activates. The behaviour at an online change is [not verified](../../../docs/developers/open-points.md#others). A reactive expression does not replace a hardware interlock.

## 4. Syntax

```text
reactive := thenExpr ['triggered' cond] ['until' cond] ['while' cond]
thenExpr := cond ('then' cond)*
```

- Ordinary operators including `?:` bind more tightly than `then`, and it more tightly than the modifiers. `until stop || limit` takes the whole condition. A reactive expression as an operand of an ordinary operator needs parentheses.
- The order of modifiers is fixed. `triggered`, `until`, `then` and the names of nodes are not reserved words.
- The header `on` accepts only `rising`, `falling`, `changed`, `after`, `every` and `repeat` over an event, without modifiers. Write a modified source as `if (every(1s) while x) …`.

### R21 – observing the course

`signal w = reactive expression;` is a local variable. The expression is evaluated once at the place of the declaration; `w` is the value, `w.Active` and `w.Completed` the state. It is read-only, cannot be passed by `ref` or declared in the header of `for`. A detector or timer alone as the initializer is TK2100. `rising(w.Completed)` does not catch a completion in the very first evaluation.

## 5. Timelines

`1`/`0` is the value; A active, D completed (done), X cancelled, F fresh. The time in ms is the moment of the evaluation.

**T1 – `pulse(2s) triggered rising(b)`, restart**

| t | 0 | 10 | 1500 (new edge) | 2010 | 3500 | 3510 |
|---|---|---|---|---|---|---|
| value/state | 0 F | 1 A | 1 A, restart | 1 A | 0 D | 0 D |

**T2 – `repeat(blink(300ms), 3) triggered rising(r)`**

| t | 0 (edge) | 300 | 600 | 900 | 1200 | 1500 | 1600 |
|---|---|---|---|---|---|---|---|
| value/state | 1 A | 0 A (gap) | 1 A | 0 A | 1 A | 0 D | 0 D |

**T3 – a long and irregular cycle, `blink(300ms)`, variant A**

| t | 0 | 1000 | 1100 | 1300 |
|---|---|---|---|---|
| value | 1 | 0 (only one transition) | 0 | 1 |

**T4 – an evaluation not reached:** `pulse(2s)` activated at t=0 (1), the method is then called only at t=5000: 0 D.

**T5 – coincidence, `pulse(1s) triggered rising(s) until x`**

| t | 0 (s) | 1000 (x, new edge of s, expiry) | 1010 (x=0) | 1020 (new edge of s) |
|---|---|---|---|---|
| value/state | 1 A | 0 X | 0 X | 1 A |

Without `x` the edge at t=1000 would restart it (1 A) and the completion would not be reported.

**T6 – `pulse(1s) while c`**

| t | 0 (c=1) | 1000 | 1200 (c=1) | 1500 (c=0) | 2000 (c=1) | 2500 (c=0) | 2600 (c=1) |
|---|---|---|---|---|---|---|---|
| value/state | 1 A | 0 D | 0 D | 0 D | 1 A | 0 X | 1 A, from the beginning |

**T7 – `blink(1s) until u while c`:** `c=1` → 1 A; `u=1` → 0 X; `u=0`, `c=1` → 0 X; `c=0` → 0 X; `c=1` → 1 A.

**T8 – `repeat(every(1s), 2) then pulse(500ms)`, cycle 10 ms**

| t | 0 | 1000 | 2000 | 2010 | 2510 |
|---|---|---|---|---|---|
| value | 0 A | 1 A | 1 A (the second event, phase 1 done) | 1 A (start of `pulse`) | 0 D |

**T9 – the seam of `pulse(1s) then pulse(1s)`:** t=0 → 1; 990 → 1; 1000 → **0** (phase 1 done); 1010 → 1; 2010 → 0 D.

**T10 – `hold(req, 1s)`:** req `1` at t=0 → 1; req `0` at t=100 → 1 (beginning of the off-delay); `1` at t=600 → 1; `0` at t=700 → 1; t=1700 → 0, still A.

**T11 – edge cases:** `repeat(blink(1s), 0)` → 0 D at activation. `repeat(changed(v), 1)` activated in an evaluation where `v` has just changed does not count this change. Two calls in a cycle with an edge of the trigger: the first activates, the second does not see the edge and only steps. PLC restart: state F by P13.

## 6. Size

Numbers of instructions from the generated xPRO, the same for F2 and K. Bytes by the layout rule, not from Mosaic.

| Notation | Instructions | Frame, B | State, B |
|---|---|---|---|
| `pulse(T)` | 41 | 9 | 9 |
| `pulse(T) triggered rising(a)` | 71 | 9 | 10 |
| `delay(T)` | 35 | 8 | 9 |
| `hold(a, T)` | 52 | 10 | 9 |
| `(pulse then pulse) triggered rising(a)` | 138 | 10 | 20 |
| `(repeat(blink, 3) then delay then pulse) triggered rising(a)` | 216 | 10 | 33 |

Nodes are inserted in the body of the method, so the call depth does not grow, but the code grows with every occurrence. `hold` and `duration` can share one routine with the option [O16](optimizations.md#o16).
