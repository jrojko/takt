---
title: What happens in one cycle
slug: prvni-cykly-plc
description: The difference between an input level, a change and a lasting state of the program.
sidebar: { order: 10 }
related: [prvni-projekt, cyklus-a-reaktivita, reaktivita-v-praxi, procesni-atributy]
sources: [TaktCompiler/docs/language-constructs/cycle-and-reactivity.md]
---

Imagine a button and an indicator. The requirement "the button controls the indicator" can mean two different things: the indicator is on **while I hold the button**, or I **toggle it with every press**. In both cases the program has the same input. What differs is the question we ask it in every cycle.

## While held: the current value is enough

In this program, the `Takt()` method is called in the ordinary cycle. It reads the button again and assigns its state to the indicator. It does not have to remember anything. The example uses global variables, so you can experiment without wiring a physical button.

~~~takt verify=full
global bool button;
global bool lamp;

program
{
    void Takt()
    {
        lamp = button;
    }
}
~~~

## Toggle with every press: I need a change

If you wrote `if (button) lamp = !lamp;` instead, the indicator would toggle **in every cycle** while the button is held. The number of toggles would depend on how long the press lasts and how fast the PLC is. We are therefore looking for a single transition from off to on, not for the "on" level itself.

~~~takt verify=full
global bool button;
global bool lamp;

program
{
    void Takt()
    {
        if (rising(button))
            lamp = !lamp;
    }
}
~~~

| What the PLC reads in turn | `rising(button)` | Indicator in the second program |
| --- | :---: | --- |
| The button is released | `false` | Stays off. |
| The button is pressed | `true` | Turns on. |
| The button is still pressed | `false` | Stays on. |
| The button is released | `false` | Stays on. |
| Another press | `true` | Turns off. |

Also try starting with the button held: the first call of `rising` only remembers the level. Only an observed release and another press create a rising edge. If the signal goes up and down again between two readings, this program does not see it. Such pulses have to be captured on the input side.

## Observing and acting are two decisions

:::caution[Short-circuit evaluation can skip a sample]
Imagine that control is disabled at times. If the program is to **discard** a press while disabled but keep observing the button, compute `bool edge = rising(button);` before `if (enabled && edge)`. With `enabled && rising(button)`, the history of the button is not even updated while disabled. After control is enabled again, the program may then detect a change that happened earlier.
:::

Likewise, decide whether two buttons should give two independent edges or behave as one common signal. `rising(a || b)` means that a second press while the first button is held does not change the common level.

Continue with [value, state and method](/hodnota-stav-a-metoda/) or go straight to [short and long presses](/reaktivita-v-praxi/). For the exact types, the first sample and the lifetime of the memory, see [sampling and edges](/cyklus-a-reaktivita/).
