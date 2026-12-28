---
title: Controlling the lighting of a house
slug: rizeni-osvetleni-domu
description: From a timed sequence in ST and Takt to a complete declarative application with smart buttons, groups and a hierarchy of lights.
sidebar: { order: 80 }
related: [komponenty-a-porty, typovane-porty-a-io, casove-sekvence, casova-zakladna, rozhrani, hromadne-volani-metod, agregace-a-hromadne-operace, konfigurace-programu]
sources: [examples/handbook/house-lighting/HouseLighting.takt, examples/handbook/house-lighting/HouseLighting.st, examples/handbook/house-lighting/TimedSequence.takt, examples/handbook/house-lighting/TimedSequence.st]
---

The stairs already have a button at the bottom. Now we need to add a second one at the top. The light in the hall stays on for too short a time, and it should be possible to leave it on while cleaning. A long press of the main button in the living room should turn off the whole room. And by the entrance, an indicator would be handy that shows whether a light was left on anywhere in the house.

All this can be programmed in ST. The question is what happens when the requirements change a year from now. Will it be necessary to search all programs, function blocks and conditions, or will it be enough to change the place where the light in question is wired?

**The aim of Takt is to separate the implementation of a component's behavior from the composition of an application.** We want to declare in one place what controls a light, what it switches, how it behaves and how it relates to the other lights. It should not be necessary to add the handling of every button to the main loop.

For example, in a real installation we can wire the staircase lighting like this:

```takt verify=fragment
TimedLight stairs = {
    button = IO.StairsLowerButton || IO.StairsUpperButton,
    relay = IO.StairsLight,
    timeout = 45s,
    gracePeriod = 30s
};
```

And a single cyclic operation remains in the root program:

```takt verify=fragment
[Cycle]
void Takt() { house.Takt(); }
```

We will work our way to this step by step. It is neither a new kind of PLC process nor an automatic execution of all methods named `Takt`. The call is still explicit; its receiver is the composed application.

## What the house should do

| Area | Lighting circuits | Control |
| --- | --- | --- |
| Living room | Main, floor lamp, decorative LED | Independent toggling; a long press of the main button turns off the whole room |
| Kitchen | Main, worktop | The same group behavior |
| Hall | Ceiling light | Automatic turn-off after 60 s, a warning and a permanent mode |
| Stairs | One circuit | The same timed behavior, 45 s, a button at the bottom and at the top |
| Entrance | Indicator | Activity of any light; central turn-off of the house |

We toggle an ordinary light at the **press**, not at the release. A long press of the main button should turn off the group without turning the main light on needlessly. A timed light, in contrast, can be turned on permanently with a long press.

We regard the inputs as debounced logical signals from the PLC image. The outputs represent relay commands, not a confirmation that a lamp is physically lit. The central `AllOff` is a level command with the highest priority for as long as it is held. It is not a safety function.

## From a timer to a description of a time pattern

Let us start with a smaller, separate task, without groups and without a permanent mode. The rising edge of a button turns a light on for a minute. Then the light blinks three times as a warning: one second of darkness, two seconds of light. The last blink is followed by 30 seconds of continuous light. A new press restarts the pattern, `stop` cancels it.

The warning blinks should be slow enough to be clearly visible with ordinary LED sources. An installation can choose different times.

[![Time pattern of the normal light, three dark intervals and the grace period; the logical activity does not drop in the dark intervals.](/diagrams/house-lighting-timing.svg)](/diagrams/house-lighting-timing.svg)

### ST: timers and state

In ST there is no need to create a separate timer for every blink. One timer measures the basic time of light, another the warning and the off-delay. We derive the individual time windows from its `ET`.

```text source=examples/handbook/house-lighting/TimedSequence.st
```

The program has to maintain the state of the phase, explicitly reset the first timer on a new request and describe the windows in which the relay should be closed. The first sample of the button deliberately does not produce a fictitious edge. In this ST solution, after a restart the first timer starts measuring again in the following cycle; the light is on from the press.

### Takt: a time pattern as an expression

```takt source=examples/handbook/house-lighting/TimedSequence.takt
```

The expression describes the required pattern directly. `pulse` expresses continuous light, `delay` a dark pause, `blink` alternates phases and `repeat` limits the number of repetitions. `then` puts them one after another. `triggered` takes care of both activation and restart. When a new press and `stop` arrive in the same cycle, `until` consumes the press and the output turns off.

`blink(2s, 1s)` starts with light and `repeat(..., 2)` ends after the second fall. That is why we put the first dark pause before it and the last pause and light after it. The last two seconds of the warning and the further thirty seconds of light form a single `pulse(32s)`. The output thus stays on the whole time, including the moment of transition from the warning to the off-delay.

The times are nominal. The `then` transitions take place only at the next evaluation, and the PLC samples time in the cycle; the ST and Takt results need not have an identical number of intermediate samples. See [time signals and sequences](/casove-sekvence/).

This simple example deliberately gives a new press a different meaning than the final component. There we will turn the light off or on permanently according to the operating mode. A time sequence is a building block, not a whole application.

## All lights have a common contract

The lighting of the house will contain simple and timed lights, but also whole rooms. From the outside we want to work with them in the same way. We need three operations:

```takt source=examples/handbook/house-lighting/HouseLighting.takt region=contract
```

`IsOn()` finds out the logical activity. `Off()` turns off. `Takt()` performs one step of the component. When an array is adapted to `ILight`, statements are distributed to the members in index order, and `[Aggregate(any)]` says that the activity of a single member is enough for a positive result of the query. The adapter creates neither copies of the instances nor its own copies of their state.

### An ordinary light

```takt source=examples/handbook/house-lighting/HouseLighting.takt region=light
```

Both the button and the relay are part of one contract of the component. An ordinary light needs neither its own timer nor a tie to a particular room. When it is used in several installations, its ports change, not its algorithm.

In this example, the value of the output port also serves as the logical state. We assume that nobody else writes to the output. The `rising` detector has its own implicit state for each instance.

## A smart main light and turning off a group

A short press of the main button should control the main light. A long press should also turn off the other lights in the room. At first glance it is enough to toggle on the rising edge and turn the group off after one second. But if the main light is off and the floor lamp is on, the main light would needlessly be on for a second during a long press.

In this single case, therefore, we decide about turning on only at the release.

| Initial state of the main light | Other lights | Press | Short release | Long press |
| --- | --- | --- | --- | --- |
| Off | All off | Turns the main light on | No change | Turns off the room |
| On | Any state | Turns the main light off | No change | Turns off the room |
| Off | Some active | Turning on is deferred | Turns the main light on | Turns off the room without turning the main light on |

The first row is a chosen compromise: in a completely dark room we want an immediate response to the edge, so a long press first turns the room on and then off. We do not wait for the release of every press just because a long press is possible.

We design the room as a component that contains the main light and a single array of references to the other lights. We do not need one list for turning off the group and another for cyclic execution. For the house, the room is also an `ILight`.

```takt source=examples/handbook/house-lighting/HouseLighting.takt region=room
```

`pending` means that we have deferred the decision to turn on. `armed` means that we have really observed the rising edge of the current press, so the long action may take place. Thanks to `duration`, we can change the length of a long press with a parameter. We evaluate the detectors in every cycle; we read the port `button` only once, because it can be connected to a computed expression.

`others` holds the actual instances, not their copies. We execute them before the main light. If a secondary button is pressed in the same cycle in which the long group turn-off occurs, the group turn-off wins. `Off()` also cancels a deferred turn-on, if any.

## A timed light that can be left on

In the hall we do not want to turn the light on permanently every time. When someone just walks through, it turns off by itself. But when we need to work in the hall, we turn it on with a long press. And if the light starts to give its warning during work, one more press is enough.

| State before the press | Meaning of the press |
| --- | --- |
| Off | Turns on immediately and starts timing; when held for the set time, switches to the permanent mode |
| Normal automatic light | Turns off |
| Warning (even in a dark phase) | Switches to permanent light |
| Grace period after the warning | Switches to permanent light |
| Permanent light | Turns off |

Introducing these rules already requires distinguishing operating modes. Takt does not aim to remove every state machine: **state that describes the behavior of the application is legitimate; state that serves only to produce a blinking signal can be left to a reactive sequence.**

```takt source=examples/handbook/house-lighting/HouseLighting.takt region=timed
```

The code has three responsibilities:

- It decides on the operating mode based on a press and its length. `armed` allows a long press only when the light is really being turned on; holding a press that turns the light off for a long time does not turn it on again.
- It measures the adjustable times `timeout` and `gracePeriod` using `Cycle.Now` and `elapsed(started)`. The built-in intervals of `pulse`, `delay` and `blink` must be positive constants of type `time`, so for freely adjustable times we do not write `pulse(timeout)`.
- It expresses the warning with a single sequence. `while` activates it on entering the `Warning` mode and ends a pattern in progress on leaving it. Natural completion shows as `warning.Completed`, and a new entry into `Warning` resets the sequence. We read the flag only in the `Warning` mode. We move on to `Grace` in the same cycle in which the last pulse ends, so the relay stays on between the phases.

:::caution[A relay that is off does not always mean a light that is off]
During a dark phase of the warning, `IsOn()` must stay `true`. Otherwise the indicator by the entrance would lie, and the group could not tell a circuit that is off from a sequence that is in progress. The method therefore reads the operating mode, not `relay`.
:::

When a press and a timed transition coincide, we first process the press according to the current mode. The central turn-off takes precedence over both actions. The flag `permanentOnLongPress` controls the long press; confirming the warning works even when it is turned off. `warningEnabled=false` turns off the whole warning off-delay, and the light turns off right after `timeout`. In this example we choose the parameters so that `timeout > longPressTime > 0ms` and `gracePeriod > 0ms`.

## Composing the whole installation

[![Hierarchy: a house with central control, a ground floor group, two rooms with their own secondary lights, and a timed hall and staircase.](/diagrams/house-lighting-hierarchy.svg)](/diagrams/house-lighting-hierarchy.svg)

At the level of the house we need to execute the lights, handle the central turn-off and update the signaling. Even this logic does not have to be in the root program. We can reuse it as a component for any composed group of lights.

```takt source=examples/handbook/house-lighting/HouseLighting.takt region=installation
```

In this design, the central turn-off is applied only after the cyclic processing of all lights. It therefore takes precedence even over a press that the PLC observes in the same cycle. All detectors are sampled nevertheless. Canceled and deferred actions do not come back by themselves after `AllOff` is released. What we judge is the final output image, not transient values inside the P0 code.

### Complete configuration of the house

For a runnable example without a hardware configuration we use the structure `HousePins`, available in the global `pins`. Its items stand in for the I/O aliases that are created in the IOConfigurator in a real installation. All are `bool`, and the inputs and outputs have the same names as the list of aliases in `IO.csv`.

```takt source=examples/handbook/house-lighting/HouseLighting.takt region=house
```

There is an important difference here. The button of the floor lamp is connected directly in the declaration of `livingLamp`. The room knows its own main button and relay, its secondary circuits and the time of a long press. The timed staircase has two physical inputs combined by an expression directly in the initializer.

The expression `pins.StairsLowerButton || pins.StairsUpperButton` is evaluated at every read of the `in` port. Short-circuit evaluation of `||` applies, so while the lower button is pressed, the upper input no longer affects the result. If we hold one button and press the other, the resulting level does not change and no new edge arises. See [direct and computed bindings](/typovane-porty-a-io/#direct-and-computed-bindings).

The arrays `groundLights` and `houseLights` contain various lights and groups. The adapter to `ILight` allows a whole array to be passed as a single component. `house.Takt()` thus explicitly triggers the processing of the whole hierarchy. `Off()` and `IsOn()` use the same structure, not further lists of particular outputs. A cold restart calls `house.Off()`.

**The root program contains no algorithm for handling individual buttons.** The names of physical inputs and outputs do not appear in the bodies of the executed methods. Adding a circuit means creating a component and putting it into its group, not adding more handling to `Takt()`.

:::caution[Membership and a functional relationship are not always the same]
In the example, `Room.others` expresses membership in a room, common execution and common turn-off. Every light may have exactly one place in the execution hierarchy. If a light also belongs to another functional group (such as an evening scene), it can be in a group for commands, but `Takt()` must not be called on it again from there. In general, the compiler does not remove duplicate references in an array. See [calling methods on groups](/hromadne-volani-metod/) and [interfaces and groups](/rozhrani/).
:::

## The same solution in classic ST

In ST we use ordinary function blocks `fbLight`, `fbGroupLight`, `fbGesture` and `fbTimedLight`. `fbGesture` shares the detection of edges and long presses among the blocks; simple lights need no timer. `fbLight` and `fbGroupLight` use `VAR_IN_OUT` to work with the shared state of the relay. The group block returns the command `GroupOff`, which the main program distributes to the other lights.

The final timed function block uses named inputs and three standard `TON` timers. Instead of an artificially complex state machine for the individual blinks, it uses windows of the `ET` of the second timer.

```text source=examples/handbook/house-lighting/HouseLighting.st region=timed
```

The root ST program composes the same circuits. The order is chosen so that the group turn-off takes precedence over a secondary edge. `AllOff` is passed to all blocks as an interlock. The resulting state of the signaling is computed from the logical activity of the timed circuits and the values of the ordinary lights.

```text source=examples/handbook/house-lighting/HouseLighting.st region=house
```

In the ST version, the function blocks separate the behavior of the lights and accept expressions when called, such as the common level of the staircase buttons. The root program determines which blocks to call, which outputs to turn off together and which values to include in the expression for the indicator. When we add a secondary circuit, we change all three places in this wiring.

Object-oriented ST implementations can use interfaces and their own group components. For the same wiring, Takt offers typed bindings, computed inputs, reactive sequences and group adapters directly in the language.

## When requirements change

Changing an application after it is finished is the best test of its architecture. Here are several common requirements that can be dealt with directly in the configuration:

| Requirement | Change in Takt |
| --- | --- |
| The hall should stay lit for two minutes | In the initializer of `hall`, set `timeout = 120s` |
| After the warning we should have a minute to confirm | Change `gracePeriod = 60s` |
| The light in the hall should not blink as a warning | Add `warningEnabled = false` |
| A long press in the kitchen should take two seconds | In `kitchen`, set `longPressTime = 2s` |
| The stairs will have a third button | Extend the `button` expression with another `\|\|` |
| Another decorative circuit in the living room | Declare a `Light` with its own ports and add its reference to `livingRoom.others` |

The last case is especially important. The new light gets its own declaration (here for real aliases):

```takt verify=fragment
Light decoration = {
    button = IO.DecorationButton,
    relay = IO.DecorationLight
};
```

We place the declaration before the room and extend its existing list:

```takt verify=fragment
Room livingRoom = {
    button = IO.LivingMainButton,
    relay = IO.LivingMainLight,
    others = [&livingLamp, &livingLed, &decoration]
};
```

This includes the new circuit in the cyclic processing, the group turn-off of the room, the hierarchy of the ground floor and the house, and the signaling by the entrance. There is no need to add another member to a special `controls` list, a new logical term to the computation of the indicator, or another line to the executing loop.

The situation would be different if the kitchen button were also to turn off the hall, but the hall were still to belong directly to the ground floor. Then it is appropriate to extend the component with a separate functional binding for the turn-off command, not to add the hall to two groups that both execute it. Such an extension is another task in the design of a library component, not a reason to scatter I/O handling across the main program again.

In the current component, changing the character of the blinking means changing the library sequence, because its phases use constant intervals. If each circuit is to have a different pattern, a further parameterization or a variant of the component has to be designed; we do not pretend that any time expression can be put into `pulse` or `blink`.

## Try the whole project

The source blocks in this chapter are inserted directly from the complete source files; they are not separately maintained copies. For a simulation, download the source and the corresponding project. On the web, code files are provided with the extension `.txt`; remove it when saving.

| File | Contents |
| --- | --- |
| [HouseLighting.takt](/generated/examples/house-lighting/HouseLighting.takt.txt) | All types, simulated I/O and the root program |
| [HouseLighting.taktproj](/generated/examples/house-lighting/HouseLighting.taktproj.txt) | The project for compiling for the F2 target |
| [HouseLighting.st](/generated/examples/house-lighting/HouseLighting.st.txt) | The complete ST counterpart including all function blocks |
| [FakeIO.st](/generated/examples/house-lighting/FakeIO.st.txt) | Global symbols for the ST simulation |
| [TimedSequence.takt](/generated/examples/house-lighting/TimedSequence.takt.txt) · [TimedSequence.st](/generated/examples/house-lighting/TimedSequence.st.txt) | Separate smaller examples of the time sequence |
| [IO.csv](/generated/examples/house-lighting/IO.csv.txt) | The list of required aliases and directions |
| [README.md](/generated/examples/house-lighting/README.md.txt) | Exact rules, the connection procedure and test scenarios |

In the folder with the files `HouseLighting.takt` and `HouseLighting.taktproj`, run an up-to-date compiler:

```sh
takt build HouseLighting.taktproj -o out
```

For a real connection, we replace the simulated structure with the actual `IO.` aliases and set `ioConfig` in the project. Neither the library components nor the cyclic program change. The import and mapping procedure is in [wiring a component](/zapojeni-komponenty/) and [typed ports and I/O](/typovane-porty-a-io/).

When testing in the simulator, first let the program process a cycle with all inputs off. Toggle the buttons, try a long press and observe the actual course of the outputs. In particular, verify the dark phase of the warning, the overlap of both staircase buttons and the central turn-off during a deferred turn-on. The prepared test scenarios also cover time limits and repeated starts.

The point of the resulting application is not the shortest possible source code. It is the possibility of changing the behavior of the house at the place where the component in question is wired, without having to study the algorithms of the rest of the application again.
