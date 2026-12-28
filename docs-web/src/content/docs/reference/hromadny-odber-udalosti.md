---
title: Events over an array
slug: hromadny-odber-udalosti
description: Static subscription to a synchronous event from all elements of an array, and passing the index of the source instance.
implementation: [generovani-xpro]
sidebar: { order: 195 }
grammars: [arrayEventSubscription, groupIndex]
diagnostics: [TK2050]
related: [uzivatelske-udalosti, hromadne-volani-metod, agregace-a-hromadne-operace, reference, rozhrani]
sources: [TaktCompiler/Takt.g4, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Events.cs, TaktCompiler/tests/Takt.Tests/CodeGen/GroupOperationTests.cs]
---

A single `on` declaration can connect the same handler to every instance in an array. If the handler needs to know which instance raised the event, the notation `[int i]` before the event name gives it the position of that instance in the array.

~~~takt verify=fragment
on sensors.Changed(int sample) { last = sample; }
on sensors[int i].Changed(int sample) { readings[i] = sample; }
~~~

## Notation and selection of the source

![Declaration of a subscription from an array](/generated/syntax/arrayEventSubscription.svg "Subscribing to an event from an array")

![Making the source index available in a handler](/generated/syntax/groupIndex.svg "Source index in a handler")

The rules for the static path and value parameters are described in the section [Connecting a handler](/uzivatelske-udalosti/#connecting-a-handler-on). Here, the path in the diagram must denote a whole array.

| Notation of the header | What the handler is connected to | What the handler gets |
| --- | --- | --- |
| `on sensors[2].Changed(int sample)` | Only to the instance `sensors[2]` | The value `sample` |
| `on sensors.Changed(int sample)` | To every instance in the array `sensors` | The value `sample` |
| `on sensors[int i].Changed(int sample)` | To every instance in the array `sensors` | The value `sample` and, in addition, the index `i` counted from zero |

## Telling the source apart in a handler

~~~takt verify=full
type Sensor
{
    event Changed(int value);
    void Publish(int reading) { emit Changed(reading); }
}

program
{
    Sensor[3] sensors;
    int[3] readings;

    on sensors[int i].Changed(int sample) { readings[i] = sample; }

    void Takt() { sensors[2].Publish(42); }
}
~~~

The call `sensors[2].Publish(42)` runs the handler once, with `i = 2` and `sample = 42`. Only `readings[2]` changes. The notation `[int i]` is neither a selection of one element nor part of the signature of `Changed`: it introduces a parameter valid only in the handler. It has the type `int` and is at the end of the path to the source; it cannot be passed through to a further member.

## Arrays of references

The source can be an owned array of components or a statically bound array of references. For an array of references, `i` denotes the position **in the array used in the subscription**, not the position in the owned array. For example, if `panel.sensors` is bound as `[&sensors[2], &sensors[0]]`, then in `on panel.sensors[int i].Changed(…)` the handler gets the index `0` for `sensors[2]`.

An empty array connects no subscriber. One array used in an `on` declaration must not refer to the same instance twice (error [TK2050](/diagnostika-taktu/#tk2050)); two separate `on` declarations for the same instance are allowed. The subscription connects to the array itself, not to a [group adapter](/rozhrani/#group-adapter) that exposes the whole array as a single reference to an interface (error [TK2050](/diagnostika-taktu/#tk2050)).
