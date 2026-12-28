---
title: Synchronous events
slug: uzivatelske-udalosti
description: Declaring and raising void and bool events, subscribing to instances and arrays, and events in interfaces.
implementation: [generovani-xpro]
sidebar: { order: 180 }
grammars: [eventDeclaration, eventParameters, eventParameter, eventEmission, eventArgument, eventSubscription, eventSourcePath, detectorStatement, detectorCall]
diagnostics: [TK2015, TK2050, TK2096, TK2101, TK2102, TK4009]
related: [hromadny-odber-udalosti, casove-sekvence, udalosti-v-praxi, rozhrani, komponenty-a-porty, cyklus-a-reaktivita, reaktivita-v-praxi, procesni-atributy, agregace-a-hromadne-operace]
sources: [TaktCompiler/Takt.g4, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Events.cs, TaktCompiler/docs/language-constructs/events.md]
---

A synchronous event connects an instance that announces something or asks for processing with one or more handlers in the root program. The instance does not have to know its subscribers. As soon as its method executes `emit`, the corresponding handlers are called, and only then does the method continue. The event is neither stored for later nor does it wait for the next PLC cycle.

## Declaring an event: `event`

The declaration determines the name of the event, the types of the values passed and whether handlers are to return a result.

~~~takt verify=members
event Changed(int value);
event bool Confirm;
~~~

![Declaration of a synchronous event](/generated/syntax/eventDeclaration.svg "Declaration of a synchronous event")
![Value parameters of an event or a handler](/generated/syntax/eventParameters.svg "Parameters of an event or a handler")
![One value parameter](/generated/syntax/eventParameter.svg "Value parameter of an event or a handler")

| Notation | Result of a handler | Which handlers are called | Result of `emit` |
| --- | --- | --- | --- |
| `event Changed(int value);` or `event void Changed(int value);` | No value | All subscribed handlers in the order of declaration | No value |
| `event bool Confirm;` | `bool` | In the order of declaration up to the first handler that returns `true` | `true` if a handler returned `true`; otherwise `false` |

An event can be a member of a component or of the root program. A declaration without parameters can be with or without empty parentheses: `event Changed();` and `event Changed;` are equivalent. The parameters have the same type rules as [value parameters of methods](/metody-a-volani/), but they must be neither `ref` nor `out` and must not have a default value (error [TK2050](/diagnostika-taktu/#tk2050)).

## Raising an event: `emit`

~~~takt verify=fragment
emit Changed(value: reading);
bool handled = emit Confirm();
~~~

![Raising a synchronous event](/generated/syntax/eventEmission.svg "Raising a synchronous event")
![Positional and named event argument](/generated/syntax/eventArgument.svg "Event argument")

`emit` raises an event declared in the type of the instance that is currently running, not an event of another instance (error [TK2050](/diagnostika-taktu/#tk2050)). The parentheses are required even without arguments. Positional arguments correspond to the order of the parameters. Named arguments, for example `value: reading`, follow the names in the declaration of the event; after the first named argument, all the following ones must also be named.

All arguments are evaluated once in the order in which they are written, even if no handler is called. Every handler that is called gets the same captured values. If the first handler changes the variable `reading`, the second still gets the original value of the argument `value`.

The separate statement `emit Confirm();` keeps the rule of ending after the first `true`, it only discards the result. Raising a `void` event cannot be used where a value is expected (error [TK2015](/diagnostika-taktu/#tk2015)).

## Connecting a handler: `on`

The declaration `on sensor.Changed(int sample)` connects the handler only to the event `Changed` of the instance `sensor`. Another instance of the same type does not get it.

~~~takt verify=fragment
on sensor.Changed(int sample) { last = sample; }
on racks[1].sensor.Changed(int sample) { backup = sample; }
~~~

![Declaration of a handler of a synchronous event](/generated/syntax/eventSubscription.svg "Declaration of a handler of a synchronous event")
![Static path to the source of an event](/generated/syntax/eventSourcePath.svg "Static path to the source of an event")

A handler is declared among the members of the root program. It is not a statement that would turn a subscription on at run time. The path starts with a member of the root program and can continue through owned instances, statically bound `ref` references and array elements selected by constant indexes. Neither computing an index at run time nor a local reference belongs in this path. An instance of a component with the attribute `[IecExport]` cannot be the source of a subscription (error [TK2050](/diagnostika-taktu/#tk2050)).

The body of a handler is a single statement or a block. The number and types of the value parameters correspond to the declaration of the event (error [TK2050](/diagnostika-taktu/#tk2050)); the names can differ. In the example, the event parameter is named `value`, while the handler uses `sample`. The handlers of the same instance are called in the order in which the `on` declarations appear, even if differently written paths lead to it, for example one directly and another through a `ref`.

The same handler can be connected to all instances in an array. The handler can also get the index of the instance that raised the event. The notation and an example are in the chapter [Events over an array](/hromadny-odber-udalosti/).

A synchronous chain must not recursively return to the same code. For example, if the handler of `sensor.Changed` calls the method emitting this event again, a cycle of calls arises (error [TK4009](/diagnostika-taktu/#tk4009)).

## Notifying all subscribers: `event void`

~~~takt verify=full
type Sensor
{
    event Changed(int value);
    void Publish(int reading) { emit Changed(reading); }
}

program
{
    Sensor sensor;
    int last;
    int updates;

    on sensor.Changed(int sample) { last = sample; }
    on sensor.Changed(int sample) { updates++; }

    void Takt() { sensor.Publish(42); }
}
~~~

On every call of `sensor.Publish(42)`, `42` is first stored in `last` and then `updates` is increased. Both handlers run before the return from `Publish`. A handler can end its body with the statement `return;`, but that does not skip the next handler.

## Passing a request to the first successful handler: `event bool`

~~~takt verify=full
type Panel
{
    event bool Confirm;
    bool Send() { return emit Confirm(); }
}

program
{
    Panel panel;
    bool pending = true;
    bool handled;
    int fallbackCalls;

    on panel.Confirm
    {
        if (!pending) return false;
        pending = false;
        return true;
    }

    on panel.Confirm
    {
        fallbackCalls++;
        return false;
    }

    void Takt() { handled = panel.Send(); }
}
~~~

A handler that returns `false` passes the opportunity to the next handler. As soon as one returns `true`, the remaining ones do not run for this raising. They are not disconnected from the event, however: the next `emit` starts again from the first handler. In the example, at the first call of `Send`, the first handler clears `pending`, the second is not executed and `handled` gets `true`. At the next call, the first returns `false`, the second increases `fallbackCalls` and `handled` gets `false`. Without subscribers, `emit` also returns `false`.

:::caution[`false` does not undo changes already made]
The second handler increases `fallbackCalls` even though it returns `false`. The return value decides whether the chain continues, not whether the changes made in the handler are kept. For a notification that all subscribers are to get, a `void` event is intended.
:::

## An event in an interface

An interface can declare an event with the same notation as a component. Through a statically bound reference to this interface, the handler connects to a particular instance, not to all components that implement the interface.

~~~takt verify=full
interface ISource { event Changed(int value); }

type Sensor : ISource
{
    event Changed(int reading);
    void Publish(int reading) { emit Changed(reading); }
}

program
{
    Sensor sensor;
    ref ISource source = &sensor;
    int last;

    on source.Changed(int sample) { last = sample; }

    void Takt() { sensor.Publish(42); }
}
~~~

The implementing type must declare the event itself (error [TK2101](/diagnostika-taktu/#tk2101)). Both the type of the result (`void` or `bool`) and the types of the parameters in the given order must correspond to the interface (error [TK2102](/diagnostika-taktu/#tk2102)). The names of the parameters do not have to: in the example, `value` belongs to the interface, `reading` to the component and `sample` to the handler. The raising always belongs to the emitting instance; the reference `source` only serves to determine the source of the subscription.

[Synchronous events in practice](/udalosti-v-praxi/) show how to pass a change to several receivers or give one of them priority.

## Reacting to a run-time detector: the `on` statement

The same word `on` also denotes a statement inside a method. Unlike the declaration `on sensor.Changed`, this statement does not subscribe to anything. When the method reaches it, it evaluates the detector and, if the result is `true`, executes the body. For example, `on rising(button) Press();` has the same effect as `if (rising(button)) Press();`.

~~~takt verify=fragment
on rising(button) Press();
on repeat(every(10s), 3) { ticks++; }
~~~

![The on statement in the body of a method](/generated/syntax/detectorStatement.svg "The on statement with a run-time detector")
![Detectors that can be used in the header of on](/generated/syntax/detectorCall.svg "Detector in the header of on")

| Header | When the body is executed |
| --- | --- |
| `on rising(button)` | At an observed change of `button` from `false` to `true`. |
| `on falling(button)` | At an observed change of `button` from `true` to `false`. |
| `on changed(reading)` | When the new sample of `reading` differs from the previous one. |
| `on after(active, 800ms)` | Once, at the first evaluation after the interval is reached; again only after an observed `false` and a further duration of `true`. |
| `on every(10s)` | At the first evaluation after the period has elapsed; several missed periods do not cause several executions at once. |
| `on repeat(every(10s), 3)` | At each of the first three `true` results of the detector `every(10s)`. |

The arguments are positional. The header uses a built-in detector directly and accepts none of the modifiers `triggered`, `until` and `while`; a modified expression can be in the condition of an `if`. The argument `eventExpression` of `repeat` must describe individual occurrences, not just a logical level such as the variable `button` alone (error [TK2096](/diagnostika-taktu/#tk2096)). The allowed expressions and the rules for `count` are in the section [Counting pulses](/casove-sekvence/#counting-pulses-repeat).

### A detector as the trigger of a synchronous event

A detector finds out **when** a change occurred on an input. Its reaction can contain an `emit`, which calls the **connected handlers**. In the example, an observed rising edge of `button.down` raises `Pressed`. The handler in the program increases `presses` even before the return from `button.Sample()`.

~~~takt verify=full
type Button
{
    bool down;
    event Pressed;

    void Sample()
    {
        on rising(down) emit Pressed();
    }
}

program
{
    Button button;
    bool input;
    int presses;

    on button.Pressed { presses++; }

    void Takt()
    {
        button.down = input;
        button.Sample();
    }
}
~~~

:::caution[Without a sample there is nothing to announce]
If `Sample()` is not executed, the detector does not read the input. Nor does a first sample with the value `true` create a rising edge by itself. Details are in the chapter [Sampling, edges and implicit state](/cyklus-a-reaktivita/).
:::
