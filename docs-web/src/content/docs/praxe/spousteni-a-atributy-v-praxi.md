---
title: When code runs
slug: spousteni-a-atributy-v-praxi
description: Process entry points and conditional diagnostics without side effects.
sidebar: { order: 70 }
related: [procesni-atributy, atributy-taktu, metody-a-volani, skupiny-zarizeni, preprocesor]
---

We need to load an initial state after a cold restart, control a device in the ordinary cycle, and collect debugging information in some builds only. All three tasks can use attributes, but each answers a different question.

## Who calls the method

`[ColdRestart]` marks a method for a cold restart. `[Cycle]` marks the cyclic entry point of the root program. The attribute belongs to the method that is to be the entry into a process; you do not need to mark all the methods that you call from the cyclic entry point.

~~~takt source=examples/handbook/RestartCounter.takt
~~~

The counter example shows that the ordinary cycle runs repeatedly. But do not derive seconds from the value of the counter; Takt has a [time base](/casova-zakladna/) for that.

## When a call does not appear in the build at all

If we want to add a debugging write for one target only, we can mark the debugging method with the attribute `[Conditional(FOXTROT_2)]`. When compiling for a different target in this example, not only the body of the debugging code disappears: **neither the index nor the argument is computed**.

~~~takt verify=full
type Meter
{
    int latest;

    [Conditional(FOXTROT_2)]
    void Trace(int value) { latest = value; }
}

type Room { Meter[2] meters; }

global int indexReads;
global int valueReads;

program
{
    Room[1] rooms;

    int RoomIndex() { indexReads++; return 0; }
    int Value() { valueReads++; return 42; }

    void Takt()
    {
        rooms[RoomIndex()].meters.Trace(Value());
    }
}
~~~

Therefore place a computation needed for the control itself before the conditional debugging call. If the same built programs are to differ according to a switch on a panel, use a run-time `if`. The state of the symbol used by the attribute does not change at run time.

In the [room example](/skupiny-zarizeni/) we used `[Aggregate(any)]`. It determines neither when a method runs nor whether a call is left out during compilation; it says how to put together a single answer from a group. A shared notation in square brackets is not a shared way of execution.

Reference: [overview of attributes](/atributy-taktu/), [exact mapping of process attributes](/procesni-atributy/) and [conditional calls](/metody-a-volani/#conditional-calls-conditional).
