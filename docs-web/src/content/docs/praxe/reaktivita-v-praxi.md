---
title: A press and a persistent fault
slug: reaktivita-v-praxi
description: Short and long presses, a filtered fault and how to choose the right model of a reaction.
sidebar: { order: 20 }
related: [prvni-cykly-plc, casovani-v-praxi, cyklus-a-reaktivita, casova-zakladna, casove-sekvence, uzivatelske-udalosti]
---

A good specification of a reaction has three parts: **which sample triggers it**, **how long it should last** and **what ends it or arms it again**. "Give a warning after a while" is incomplete until we know whether the warning should happen once, hold until the condition is removed, or repeat.

## Short and long presses without a double action

We recognize a long press once, after 800 ms. We recognize a short one only at the release, and only if a long press has not taken place yet. The two separate calls `rising` and `falling` have their own history, so we sample both unconditionally in every pass.

~~~takt verify=full
global bool button;
global int shortPresses;
global int longPresses;

program
{
    bool handledLong;
    bool pressed;

    void Takt()
    {
        if (rising(button))
        {
            pressed = true;
            handledLong = false;
        }

        if (after(button, 800ms) && pressed)
        {
            longPresses++;
            handledLong = true;
        }

        if (falling(button))
        {
            if (pressed && !handledLong)
                shortPresses++;

            pressed = false;
        }
    }
}
~~~

The example ignores a button that is already held at power-on until the first observed rising edge arrives. It assumes an input that is already filtered; mechanical bounce could otherwise create further edges. If the release is first read after 800 ms, but the PLC has seen no `true` sample past the limit in the meantime, this program does not detect a long press. If the decision at the limit matters, specify whether the classification is based on the sample during the press, the sample at the release, or a timestamp from the device.

## A persisting deviation: signaling versus recording

The same input may require two different results. An indicator is to stay on throughout a confirmed fault. A counter is to increase just once. `duration(fault) >= 2s` gives a level; `after(fault, 2s)` gives a one-time pulse. The following example derives both consequences from one filtered level.

~~~takt verify=full
global bool faultInput;
global bool faultLamp;
global int faultEpisodes;

program
{
    void Takt()
    {
        bool confirmedFault = duration(faultInput) >= 2s;
        faultLamp = confirmedFault;
        if (rising(confirmedFault))
            faultEpisodes++;
    }
}
~~~

| Observed course | Indicator | Counter |
| --- | --- | --- |
| A short deviation and a return | Stays off. | No change. |
| The first true sample after two seconds have been exceeded | Turns on. | Adds one episode. |
| The state continues | Stays on. | No longer adds. |
| The PLC observes the return for the first time | Turns off. | Gets ready for the next episode. |

If a fault is to persist until an operator confirms it, add a separate fault memory and describe whether the confirmation may clear it while the cause is still active. A pulse or the input turning off is not in itself a confirmation.

## What to try in the simulator

For the short and long press, try releasing the button just before the 800 ms limit and then holding it past the first sample beyond the limit. For the fault, check that after one increment the indicator stays on but the counter no longer changes. Finally, end the fault and cause it again: this verifies the re-arming.

Continue with [waiting without stopping the cycle](/casovani-v-praxi/). The exact rules for [edges](/cyklus-a-reaktivita/) and [measuring duration](/casova-zakladna/) are in the reference.
