---
title: Sampling, edges and implicit state
slug: cyklus-a-reaktivita
description: Sampling, edges, time-controlled signals and the implicit state of an instance.
sidebar: { order: 170 }
grammars: [lifecycleHandler]
diagnostics: [TK2041, TK2044, TK2045, TK2049, TK2089, TK2090, TK2091, TK2092, TK2093, TK2094, TK2095, TK2097, TK2098, TK2099, TK2100, TK2110]
related: [prvni-cykly-plc, procesni-atributy, prikazy-rizeni, uzivatelske-udalosti, casova-zakladna, casove-sekvence, reaktivita-v-praxi, datum-a-cas, platformy-plc]
implementation: [implementace-procesu]
sources: [TaktCompiler/docs/language-constructs/cycle-and-reactivity.md, TaktCompiler/docs/language-constructs/reactivity-rules.md, TaktCompiler/Takt.g4]
---

Detectors such as `prev` or `rising` compare the current sample with the history recorded directly at the place of use. Every occurrence of a detector keeps its own history, even if it reads the same variable as another occurrence.

~~~takt verify=timing
bool oldValue = prev(input);
bool pressed = rising(input);
~~~

In the example, `oldValue` contains the previous value recorded by the expression `prev(input)`. The variable `pressed` is `true` at an observed change of `input` from `false` to `true`.

## The detectors `prev`, `rising`, `falling`, `changed`

| Notation | First sample and further steps |
| --- | --- |
| `prev(x)` | The current value the first time, then the last observed one |
| `rising(b)`, `falling(b)` | `false` the first time; then a rising or falling edge of a `bool` |
| `changed(x)` | `false` the first time; then inequality of a scalar or text with the last sample |

The results of the time detectors `duration`, `after` and `every` are described in [PLC time base](/casova-zakladna/).

## Operand and interval of a detector

Positive intervals must be constants of type `time` (error [TK2049](/diagnostika-taktu/#tk2049)).

`rising`, `falling`, `duration` and the first argument of `after` require `bool`. `prev` and `changed` accept a scalar or a string with a fixed capacity; a string sample is a copy. The arguments of detectors are positional. In the expression form, a visible user-defined name can hide the built-in name.

## Implicit state and its update

State belongs to a particular **syntactic occurrence and instance**, not to the name of a variable. A skipped sample does not change the state, but time keeps running. Every time the detector is reached, the operand is evaluated once. Implicit state is allowed in methods that are not exported; neither free functions nor types exported to IEC can use it (error [TK2041](/diagnostika-taktu/#tk2041)).

Initialization resets the hidden state. Two evaluations in one cycle use the same history and perform two steps. A skipped branch, a short-circuited `&&` or `||` and a method that is not called do not change the state; changes of the input between two samples cannot be recovered. Stateful operations are not allowed in the projection of an aggregation either, nor in a computation required already at compile time.

## One-time execution: `once`

~~~takt verify=timing
once { lamp = false; }
~~~

When the given place is reached for the first time, `once` sets a flag and only then executes the body. When the same `once` is reached again for the same instance, the body is skipped. Examples, limitations and the behavior at initialization are described in [the once statement](/prikazy-rizeni/#one-time-statement-once).

`on startup`, `on cycleStart` and `on cycleEnd` are [program hooks](/procesni-atributy/), not detectors. Detailed rules of the time constructs are in the [time base](/casova-zakladna/) and the [reference of sequences](/casove-sekvence/).

## From a detector to a synchronous event

The result of a detector can trigger an `emit` statement. The detector finds out, for example, an edge on an input, while `emit` directly calls the handlers connected in the root program. The notation and an example of the connection are described in the section [Reacting to a run-time detector](/uzivatelske-udalosti/#reacting-to-a-run-time-detector-the-on-statement).

Guide: [what happens in one cycle](/prvni-cykly-plc/) and [a press and a lasting fault](/reaktivita-v-praxi/).
