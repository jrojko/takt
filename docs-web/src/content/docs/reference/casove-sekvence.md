---
title: Time signals and sequences
slug: casove-sekvence
description: Expressions for a pulse, delay, blinking and off-delay. Composing phases, start conditions and reading the state.
sidebar: { order: 172 }
grammars: [reactiveModifier, thenOperand, timedDeclaration, timedConstruction, timedCall, timedSequence, timedFinitePhase, timedFiniteSequence, timedLastPhase, timedControl]
diagnostics: [TK2008, TK2013, TK2041, TK2049, TK2089, TK2090, TK2091, TK2092, TK2093, TK2094, TK2095, TK2096, TK2097, TK2098, TK2099, TK2100]
related: [casovani-v-praxi, cyklus-a-reaktivita, casova-zakladna, reaktivita-v-praxi, uzivatelske-udalosti]
implementation: [behove-pomocne-rutiny]
sources: [TaktCompiler/Takt.g4, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Reactive.cs, TaktCompiler/src/Takt.Compiler/IR/FunctionLowering.Reactive.cs, TaktCompiler/tests/Takt.Tests/CodeGen/ReactiveTests.cs]
---

A time expression returns a value of type `bool` whose course depends on time and possibly on the values of inputs. For example, `pulse(1s)` returns `true` for one second from the first evaluation, then `false`. A time sequence joins several such expressions into phases: the next phase starts to be evaluated only after the previous one has completed.

Evaluation does not wait for the interval to pass. Every time the expression is reached, one step is performed: the expression updates its state according to the current sample and the program continues. That is why the value `false` alone does not mean the end. It can mean, for example, that a delay is in progress. A time call or a sequence can be written in a local declaration after both `bool` and `signal`. The following notations are two alternatives for the same name `output`:

~~~takt verify=timing
bool output = pulse(1s) triggered rising(request);
~~~

~~~takt verify=timing
signal output = pulse(1s) triggered rising(request);
~~~

In both cases, `output` is read as a `bool`. Only the `signal` declaration also makes `output.Active` and `output.Completed` available: the running state and the flag of natural completion. The same declaration can also name a whole sequence:

~~~takt verify=timing
signal pattern = (pulse(1s) then delay(500ms)) triggered rising(request) until stop;
~~~

The variables `request` and `stop` are of type `bool`. An observed change of `request` from `false` to `true` starts the sequence. The first phase gives a one-second pulse, the second keeps the output `false` for half a second. The value `stop == true` cancels the run. The name `pattern` denotes the output value; `pattern.Active` and `pattern.Completed` describe the state of the same step.

## Syntax

![A time call or a sequence after bool or signal](/generated/syntax/timedDeclaration.svg "A time call or a sequence in a local declaration")

The diagram compares two notations of the same construct, not all ways of initializing a variable of type `bool`. The choice of `bool` or `signal` in these notations does not change the right-hand side, but the information available through the declared name.

![Time construct: a time call or a sequence with optional modifiers; the whole construct can be enclosed in parentheses](/generated/syntax/timedConstruction.svg "A time call or a sequence")

The argument `duration` is a positive constant of type `time`, the arguments `condition` and `source` are expressions of type `bool`, and the argument `count` is a non-negative integer constant up to 2,147,483,647.

![Time calls: pulse and delay with one time, blink with one or two times, hold with a condition and a time, repeat with a source and a count](/generated/syntax/timedCall.svg "Time calls")

At the position `timedFinitePhase` there can be `pulse`, `delay`, `repeat` or a nested finite sequence. At the position `timedLastPhase` there can be any time call, a detector or a timer, or a nested sequence. A nested sequence is in parentheses.

![Sequence: one or more pairs of a finite phase and then, followed by the last phase](/generated/syntax/timedSequence.svg "Composing phases with then")

![Pulse, delay, repeat or a finite sequence in parentheses](/generated/syntax/timedFinitePhase.svg "Expressions that end by themselves")

![Two or more finite phases joined by then](/generated/syntax/timedFiniteSequence.svg "A sequence that ends by itself")

![A time call, a detector or timer, or a sequence in parentheses](/generated/syntax/timedLastPhase.svg "The last expression of a sequence")

Modifiers attach to the whole operand. `triggered` is followed by a [`triggerSource`](#counting-pulses-repeat), `until` and `while` by a `condition` of type `bool`. `triggered` and `while` cannot be combined.

![Modifiers: triggered event with an optional until, until condition with an optional while, or while condition alone](/generated/syntax/timedControl.svg "Starting and canceling")

The forms of the detectors and timers used as a part of time constructs are described in the [reference of sampling](/cyklus-a-reaktivita/#the-detectors-prev-rising-falling-changed).

## Basic time expressions: `pulse`, `delay`, `blink`, `hold`

`pulse` creates a pulse, `delay` represents a delay, `blink` alternates an on phase and an off phase, and `hold` extends the state `true` after the input falls.

Arguments are passed by position. The arguments `duration`, `onDuration` and `offDuration` must be positive constants of type `time`; an invalid number of arguments or an invalid interval leads to a diagnostic of the time construct (error [TK2049](/diagnostika-taktu/#tk2049)).

| Notation | Value when evaluated | Natural completion |
| --- | --- | --- |
| `pulse(duration)` | `true` from the first step. From the first step that finds that the interval `duration` has elapsed, it returns `false`. | On finding that the interval `duration` has elapsed. |
| `delay(duration)` | Always `false`, even while waiting. | On finding that the interval `duration` has elapsed since the first step. |
| `blink(duration)` or `blink(onDuration, offDuration)` | Alternates `true` and `false`, starting with `true`. With one argument, both phases have the same length; with two, `onDuration` determines the time of `true` and `offDuration` the time of `false`. | None. |
| `hold(condition, duration)` | If `condition` is true, returns `true`. From the first observed change of the condition to `false`, it keeps the output `true` for a further `duration`. A new `true` ends the off-delay and the output stays `true`. If `condition` has not been observed as `true` yet, there is no off-delay. | None. |

The argument `condition` in the call `hold(condition, duration)` must have the type `bool`; no other type is allowed (error [TK2013](/diagnostika-taktu/#tk2013)). With `blink`, a single step can change the phase at most once, even if several intervals have elapsed since the last evaluation. The time of the new phase is measured from the step in which the switch actually occurred.

## Counting pulses: `repeat`

`repeat(source, count)` watches pulses on the input `source` and ends after counting the given number. The exact moment of completion depends on whether `source` is an event or a level.

| Notation | Value when evaluated | Natural completion |
| --- | --- | --- |
| `repeat(source, count)` | Returns the value of the argument `source`, including the completing step. In further steps, or when `count` is zero, it returns `false`. | For an event, at the last counted pulse. For a level, at its following fall. If `count` is zero, it completes at once. |

The argument `source` is an expression of type `bool`; the compiler rejects another type (error [TK2013](/diagnostika-taktu/#tk2013)). The argument `count` is an integer constant from 0 to 2,147,483,647. A non-constant value, another type or a value out of range is not allowed (error [TK2095](/diagnostika-taktu/#tk2095)). The way of counting depends on whether `source` is an event or a level.

An **event** expresses an occurrence in one evaluation. `rising`, `falling`, `changed`, `after`, `every` and a `repeat` over an event count as events. In `a || b`, both operands must be events; in `a && b`, at least one. Neither a negation, nor a plain variable of type `bool`, nor a `then` sequence is an event. `repeat` counts every `true`, even in two consecutive evaluations. It completes directly in the step with the last event and still returns `true` in this step.

A **level** can stay `true` for several evaluations. `repeat` counts observed changes from `false` to `true`; it also counts a `true` at the first evaluation of the source. It completes only in the first step with `false` after the last counted pulse. If this fall does not occur, the expression keeps running.

After completion, `source` is no longer evaluated. If `count` is zero, `source` is not evaluated even once. `pulse`, `delay`, another `repeat` or a finite `then` sequence must not be used directly as `source` (error [TK2094](/diagnostika-taktu/#tk2094)). The check of the direct source does not guarantee that a composed logical expression will actually supply the required number of pulses. The statement `on repeat(...)` allows only the repetition of an event, not of a level (error [TK2096](/diagnostika-taktu/#tk2096)).

## Composing phases with `then`

~~~takt verify=timing
bool output = pulse(1s) then delay(500ms) then blink(250ms);
~~~

Every phase can be one of the basic time expressions, `repeat`, a sequence in parentheses or one of the detectors and timers `rising`, `falling`, `changed`, `after`, `every`. A mere value of type `bool` is not enough as a phase (error [TK2090](/diagnostika-taktu/#tk2090)).

Every phase except the last must be able to end naturally. Before the last phase, only `pulse`, `delay`, `repeat` or a sequence whose last phase is itself finite is therefore allowed. The compiler rejects an infinite expression at this position (error [TK2099](/diagnostika-taktu/#tk2099)). A detector may be the last, but its event does not complete the whole sequence. Nested sequences are expanded into one series. More than 255 phases after expansion are not allowed (error [TK2008](/diagnostika-taktu/#tk2008)).

In every step, exactly the current phase is evaluated. The completing step still returns the result of this phase; the next phase is evaluated only when the sequence is reached again, and only then does it start to measure its own interval. For example, `pulse(1s) then pulse(1s)` returns `false` once at the boundary of the phases, even though the second pulse starts in the following step.

## Starting, restarting and canceling

~~~takt verify=timing
bool flash = pulse(1s) triggered rising(request) until stop;
bool lamp = blink(250ms) until stop while enabled;
~~~

The operand can be the same kind of expression as a phase of `then`, or a whole sequence. `then` binds more tightly than the modifiers, so in `a then b until stop`, `until` applies to the whole sequence. Parentheses around this sequence are not necessary. The conditional operator `?:` and the operators in its operands bind more tightly than `then` and the modifiers.

Without `triggered` and `while`, the start occurs when the expression is reached for the first time. A finite expression does not start again by itself when reached again. For a finite expression in conditionally executed code, the compiler points out this one-time run (warning [TK2097](/diagnostika-taktu/#tk2097)).

## Starting by an event: `triggered`

The notation `triggered triggerSource` starts or restarts the operand at every occurrence of the event. A restart occurs even if the run so far would end naturally in the same step. A level is not enough as a trigger (error [TK2089](/diagnostika-taktu/#tk2089)).

## Canceling when a condition is met: `until`

The notation `until condition` cancels both a run in progress and a start in the same step if `condition` is true. If both `triggered` and `while` are missing, it also cancels the only implicit start, even if the condition were true already when the expression is reached for the first time.

## A run controlled by a condition: `while`

The notation `while condition` starts the operand if `condition` is true already at the first evaluation or later changes from `false` to `true`. With the value `false`, it cancels the run, it does not pause it. After completion or canceling through `until`, a lasting `true` does not start it again.

## Common rules of the modifiers

Conditions of `until` and `while` of a type other than `bool` are not allowed (error [TK2013](/diagnostika-taktu/#tk2013)). Repeating a modifier or an order other than the notation shows is not allowed (error [TK2093](/diagnostika-taktu/#tk2093)). The modifiers `triggered` and `while` cannot be combined (error [TK2092](/diagnostika-taktu/#tk2092)). A modified expression must not be nested in the operand of another reactive construct, for example as an individual phase of `then` or as the source of `repeat` (error [TK2091](/diagnostika-taktu/#tk2091)).

Every time the expression is reached, the conditions are evaluated once and in the order in which they are written, even if the operand is not running. Only then is the result decided: a true `until` takes precedence, then a false `while`, then a start or restart. If the operand is running after this decision, one step of it is performed and natural completion is recorded if it occurs. When canceled or in an inactive state, the operand is not evaluated and the expression returns `false`. A restart resets the state of expressions written inside the operand, not the state of the conditions of the modifiers or the state inside called methods.

## Local `signal` declaration

~~~takt verify=timing
signal held = hold(request, 300ms);
~~~

`signal` is written in the place of a type, but does not denote a separate data type. The name declared by this notation has the type `bool`; what is special is the way of its declaration and the availability of two further values. The initializer is required: it must be directly `pulse`, `delay`, `blink`, `hold`, `repeat`, a `then` sequence or an expression with a reactive modifier. Neither a separate detector, for example `rising(request)`, nor a logical combination, for example `!blink(1s)`, is enough as an initializer (error [TK2100](/diagnostika-taktu/#tk2100)).

The built-in notation applies only to a local declaration in a block, not in the header of a `for`, as a member of a type, the type of a parameter, a return type or the type of an array element (error [TK2100](/diagnostika-taktu/#tk2100)). If a user-defined type or type alias named `signal` is visible at the given place, it takes precedence.

### Level, activity and natural end

Every execution of the declaration evaluates the initializer once and stores three values of type `bool`:

- `pattern` is the output value of the expression in this step.
- `pattern.Active` determines whether the expression is running after the step. It is `true` even during a `delay` or the off phase of a `blink`, but not in a step that records the natural end or cancels the run.
- `pattern.Completed` is `true` from the step of natural completion and stays true until a new start. Canceling neither sets the flag nor clears a completion already recorded. An expression without a natural end never sets it.

All three values are read-only, and reading them does not evaluate the initializer again. They cannot be passed by reference. In an assignment to an ordinary variable of type `bool` or in passing by value, only the value read is transferred, not the state of the expression.

| Step in the introductory example | `pattern` | `pattern.Active` | `pattern.Completed` |
| --- | :---: | :---: | :---: |
| Before the first start | false | false | false |
| During the pulse | true | true | false |
| On completion of the pulse and during the delay | false | true | false |
| On natural completion of the delay and then until a new start | false | false | true |
| On canceling a running sequence before completion | false | false | false |

The last event from a `repeat` over an event is an example of a step in which both the output and `.Completed` can be `true` at the same time, while `.Active` is already `false`.

## Where the state is kept

State belongs to every occurrence of a time expression and to every instance separately. The construct requires a run-time instance method of a Takt type or program without `[IecExport]`; in a free function, this state is not available (error [TK2041](/diagnostika-taktu/#tk2041)). In a loop, all iterations of the same occurrence share one state (warning [TK2098](/diagnostika-taktu/#tk2098)).

If the expression is not evaluated, for example in a skipped branch, its state does not move, but time keeps running. The end of the interval shows only at some later evaluation. Two passes through the same place of the program in one PLC cycle, on the other hand, mean two steps over the same state.

Related: [sampling and edge detectors](/cyklus-a-reaktivita/), [PLC time base](/casova-zakladna/), [a light sequence in practice](/casovani-v-praxi/#a-light-sequence-has-several-phases-while-it-runs).
