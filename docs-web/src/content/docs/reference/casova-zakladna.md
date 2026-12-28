---
title: PLC time base
slug: casova-zakladna
description: Sampling time, overflow, periodic work and supervising a response.
sidebar: { order: 171 }
diagnostics: [TK2049, TK2110]
related: [casovani-v-praxi, cyklus-a-reaktivita, casove-sekvence, reaktivita-v-praxi, procesni-atributy, datum-a-cas]
implementation: [implementace-procesu]
sources: [TaktCompiler/docs/language-constructs/cycle-and-reactivity.md, TaktCompiler/tests/Takt.Tests/CodeGen/CycleClockTests.cs, TaktCompiler/tests/Takt.Tests/CodeGen/TimingTests.cs]
---

The time base of Takt is the millisecond system counter of the PLC. `Cycle.Now` reads its current value; `elapsed(start)` returns the time since a previously stored sample. This is a measurement of running time, not calendar time.

~~~takt verify=timing
if (rising(request))
    startedAt = Cycle.Now;
bool expired = waiting && elapsed(startedAt) >= 2s;
~~~

## Meaning of the time operations `duration`, `after`, `every`, `elapsed`

| Notation | Result |
| --- | --- |
| `duration(active)` | The time of observed `true`; `false` resets it. The first `true` returns `0ms`. |
| `after(active, 800ms)` | `true` once when the interval is reached; it is rearmed by an observed `false`. |
| `every(250ms)` | The first `true` only after a whole period. Merges missed periods into one `true` result; keeps the original phase. |
| `elapsed(startedAt)` | The difference from the given moment in the time base `Cycle.Now`; it has no state of its own. |

The intervals of `after` and `every` must be positive constants of type `time` (error [TK2049](/diagnostika-taktu/#tk2049)). A time detector changes its result only when evaluated, not at the moment when the interval physically expires. With `every(100ms)`, after a first sample at `0ms`, for example, the samples at `115ms` and `365ms` return `true`; after `365ms`, the next boundary is still `400ms`.

## Time and cycle number: `Cycle`

| Notation | Type | Meaning |
| --- | --- | --- |
| `Cycle.Now` | `time` | The system counter `%SL52`. The counter has a step of 1 ms. |
| `Cycle.Delta` | `time` | The interval between the starts of the previous and the current cycle; `0ms` in the first cycle. |
| `Cycle.Count` | `uint` | The number of the cycle; 1 the first time, then modulo 2³². It is a counter, not a time. |
| `Cycle.First`, `firstCycle()` | `bool` | A flag of the first generated cycle after initialization. |

`Now` and `elapsed` can also be used in a library. `Delta`, `Count` and `First` need a root program (error [TK2110](/diagnostika-taktu/#tk2110)); the values are run-time values and read-only. Your own declaration named `Cycle` takes precedence. Initialization resets both `Delta` and `Count`, so in `[Startup]` they are zero. The main cycle and the restart phases are distinguished by [process attributes](/procesni-atributy/).

## Overflow and range

A comparison of absolute moments, for example `Cycle.Now >= requestedAt + 2s`, may not correspond to the order of the moments across an overflow of the counter. The comparison `elapsed(requestedAt) >= 2s` works with the difference of samples. `elapsed` handles an overflow for a time below 2³¹ ms (about 24.8 days) and saturates a larger difference within one revolution to the maximum of the type `time`. After a full revolution of the counter (about 49.7 days), the number of revolutions cannot be determined from a pair of moments. After a restart, a previously stored moment has no meaning; what belongs in retentive state is the intention, if any, not this sample of the counter. For calendar time see [date and time](/datum-a-cas/).

Guide: [a time limit and regular work](/casovani-v-praxi/).
