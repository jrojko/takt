---
title: Takt in practice
slug: takt-v-praxi
description: A guide to the language from the first cycle to components working together.
sidebar: { order: 1 }
related: [prvni-projekt, prvni-cykly-plc, hodnota-stav-a-metoda, reaktivita-v-praxi, casovani-v-praxi, udalosti-v-praxi, zapojeni-komponenty, skupiny-zarizeni, spousteni-a-atributy-v-praxi, rizeni-osvetleni-domu]
---

You already know how to compile and run a program. Now we will use a few ordinary tasks to show how to design one: what to find out in every cycle, what to remember, and how to let parts of a program communicate without having to know about each other.

If you do not have a running program loop yet, start with the [first project](/prvni-projekt/). Here you can read in order, or pick the problem you are solving right now.

## From an input to a reaction

1. **[What happens in one cycle](/prvni-cykly-plc/).** One button and two different requirements: keep an indicator on while the button is held, or change its state with one press.
2. **[Value, state and method](/hodnota-stav-a-metoda/).** Tell a temporary value from program memory, and a copy from a write to the original place.
3. **[A press and a persistent fault](/reaktivita-v-praxi/).** Tell a short press from a long one without a double action. Turn an indicator on only after a fault is confirmed, but record the episode just once.
4. **[Waiting without stopping the cycle](/casovani-v-praxi/).** Supervise a response, refresh a display and build a light signal while the rest of the program keeps running.

## From one component to a whole installation

5. **[Wiring a component, from the simulator to I/O](/zapojeni-komponenty/).** First connect ordinary variables and try the behavior, then change only the wiring to Mosaic aliases.
6. **[How a component announces a change](/udalosti-v-praxi/).** A sensor announces a new value to two recipients. A panel, in contrast, passes a confirmation only to the first one interested.
7. **[One command for several devices](/skupiny-zarizeni/).** Set a scene for a room, find out whether anything is on, and decide whether the room should act as a single device.

8. **[When code runs](/spousteni-a-atributy-v-praxi/).** Tell a process entry point, a run-time condition and a debugging call that can disappear during compilation from each other.

9. **[Controlling the lighting of a house](/rizeni-osvetleni-domu/).** A complete application and its ST counterpart: smart buttons, a warning sequence, a hierarchy of groups and changes of requirements without touching the main loop.

In the guide you look for **why and when**. In the [language reference](/lexikalni-stavba/) you look for **the exact notation and rules**. For example, the guide shows why to distinguish a press from a held button; the reference says exactly what `rising` returns for the first sample.
