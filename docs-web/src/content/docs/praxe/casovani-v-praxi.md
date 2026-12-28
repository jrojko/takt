---
title: Waiting without stopping the cycle
slug: casovani-v-praxi
description: A time limit, periodic work and a light sequence while other logic runs.
sidebar: { order: 30 }
related: [reaktivita-v-praxi, casova-zakladna, casove-sekvence, cyklus-a-reaktivita, zapojeni-komponenty]
sources: [TaktCompiler/docs/language-constructs/cycle-and-reactivity.md, TaktCompiler/docs/language-constructs/reactivity-rules.md]
---

I need to wait two seconds for a confirmation. In a PLC this does not mean keeping a method open for two seconds. Such waiting would hold up the other logic too. Instead, I store the start when the request comes and take a small step in every further pass: has the answer arrived? If not, am I still waiting, or should I report an error?

## Supervising a response

On the rising edge of the request we store the moment. Then we check both the response and the time limit in every cycle. In this example, the response takes precedence if we see it in the same sample in which the limit expires. A new edge of the request starts a new wait. These are deliberate rules of the application, not the behavior of a built-in timer.

~~~takt verify=full
global bool request;
global bool acknowledged;
global bool waiting;
global bool timeout;

program
{
    time requestedAt;

    void Takt()
    {
        if (rising(request))
        {
            requestedAt = Cycle.Now;
            waiting = true;
            timeout = false;
        }

        if (waiting)
        {
            if (acknowledged)
                waiting = false;
            else if (elapsed(requestedAt) >= 2s)
            {
                timeout = true;
                waiting = false;
            }
        }
    }
}
~~~

:::caution[An old confirmation can end a new wait]
Here the confirmation is evaluated as a **level**. If it can stay set from a previous transaction, a different protocol rule is needed, such as first clearing the confirmation, or pairing the request and the response by an identifier. For parallel requests, one stored moment is not enough.
:::

## Periodic work is not the same as a time limit

A display does not need a new temperature in every cycle. It is enough to take it over about four times per second. You do not start measuring the temperature when the limit is exceeded; you only take the last available value. If the PLC misses several deadlines, you load the latest value once, not several identical values at once.

~~~takt verify=full
global int latestTemperature;
global int displayedTemperature;

program
{
    void Takt()
    {
        on every(250ms)
            displayedTemperature = latestTemperature;
    }
}
~~~

This is fine for an ordinary display. For a record in which no event may be missing, you need a counter or a queue at the source, not a computation from the missed time.

## A light sequence has several phases while it runs

We want an indicator to confirm an accepted request: it blinks three times, waits half a second and then stays on for a second. It should be possible to cancel the whole course. `then` expresses the order directly in the code, while the program keeps serving other inputs and outputs in further cycles.

We need to know not only whether the indicator should be on right now, but also whether the sequence is still running or has already finished by itself. That is why we write `signal pattern`, not `bool pattern`. It looks like a type declaration, but does not introduce a new kind of value: `pattern` itself is still a `bool`. In addition, we can read the state of the sequence from it.

~~~takt verify=full
global bool request;
global bool cancel;
global bool lamp;
global bool busy;
global bool finished;

program
{
    void Takt()
    {
        signal pattern = (repeat(blink(200ms), 3) then delay(500ms) then pulse(1s))
                         triggered rising(request)
                         until cancel;
        lamp = pattern;
        busy = pattern.Active;
        finished = rising(pattern.Completed);
    }
}
~~~

Every pass through the method takes one step of the sequence at the line `signal pattern = …`. The following three lines only read the result of this step:

- `lamp = pattern;` sets whether the indicator should be on right now.
- `busy = pattern.Active;` says whether the sequence is still running. During `delay(500ms)`, `lamp` is therefore off but `busy` stays on.
- `finished = rising(pattern.Completed);` sends a single pulse on natural completion. `pattern.Completed` itself stays true until a new start; it is not set when the sequence is canceled.

| What I see now | `lamp` | `busy` | `finished` |
| --- | :---: | :---: | :---: |
| Waiting for a request | off | no | no |
| A dark gap or a delay | off | yes | no |
| The sample in which the action ends naturally | off | no | yes |
| Cancellation during the run | off | no | no |

A new request during the run starts the sequence again; during cancellation it is not remembered. If it is to wait in a queue instead, program that queue explicitly.

This sequence controls one logical signal. A multi-step process that waits for confirmations from various devices and can return after a fault is better divided into named states with their own transition conditions.

Reference: [measuring time and counter overflow](/casova-zakladna/), [exact rules of a local `signal`](/casove-sekvence/#level-activity-and-natural-end). Next: [wiring a component](/zapojeni-komponenty/).
