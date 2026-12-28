---
title: Interfaces and groups of components
slug: rozhrani
description: A static contract, a dynamic call through a reference and a group adapter.
implementation: [pamet-a-platformy, generovani-xpro]
sidebar: { order: 160 }
grammars: [interfaceDecl, interfaceMember, interfaceMethod, eventDecl, implementsTestDoc, aggregateAttributeDoc]
diagnostics: [TK2005, TK2006, TK2009, TK2035, TK2101, TK2102, TK2103, TK2104, TK2105, TK4009, TK9001]
related: [komponenty-a-porty, reference, konfigurace-programu, uzivatelske-udalosti, agregace-a-hromadne-operace, hromadne-volani-metod, atributy-taktu]
sources: [TaktCompiler/Takt.g4, TaktCompiler/docs/language-constructs/group-operations-and-aggregation.md, examples/03-interfaces-and-groups/Groups.takt, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Groups.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs]
---

An interface declared with `interface` determines which methods and events its implementation must provide. It contains neither their bodies nor any state of its own. `IStop` requires a method `Stop()`; a call through the reference `device` executes the implementation of the instance `pump`.

~~~takt verify=full
interface IStop
{
    void Stop();
}
~~~

~~~takt verify=fragment
ref IStop device = &pump;
device.Stop();
~~~

## Syntax

![Interface declaration](/generated/syntax/interfaceDecl.svg "Interface declaration")

![Interface member](/generated/syntax/interfaceMember.svg "Interface member")

![Interface method](/generated/syntax/interfaceMethod.svg "Interface method")

An interface contains methods and declarations of [events](/uzivatelske-udalosti/); methods write their [parameters](/metody-a-volani/) in the same way as methods of a type, but have a semicolon instead of a body.

## Contract and calls

An interface declares signatures of methods and [events](/uzivatelske-udalosti/), not stored data. `type T : IA, IB { … }` must declare the interfaces **explicitly** and supply the corresponding methods (return type, parameter types and modes) and events (return type and sequence of parameter types). The names of event parameters can differ. Matching method names alone do not replace a declaration of the implementation. The compiler distinguishes a missing method (error [TK2005](/diagnostika-taktu/#tk2005)) from a method with a different signature (error [TK2006](/diagnostika-taktu/#tk2006)). The same applies to a missing event (error [TK2101](/diagnostika-taktu/#tk2101)) and an event with a different signature (error [TK2102](/diagnostika-taktu/#tk2102)).

`IStop` is admissible through references and arrays of them, not as a data value created by a declaration. One instance in several groups does not get new copies of its state. In a call through an interface, default parameter values follow its declaration. The xPRO profile rejects one method that implements matching methods of two different interfaces (error [TK9001](/diagnostika-taktu/#tk9001)).

## Testing a static type: `implements`

An `implements` expression finds out at compile time whether the **declared type** guarantees the given interface. It does not find out which concrete instance a reference points to.

~~~takt verify=full
interface IStop { void Stop(); }
interface IReset { void Reset(); }

type Pump : IStop, IReset
{
    void Stop() {}
    void Reset() {}
}

program
{
    Pump pump;
    Pump[2] pumps;
    int index;
    ref IStop device = &pump;

    void Takt()
    {
        static assert(Pump implements IReset);
        static assert(implements(pump, IReset));
        static assert(pumps[index++] implements IReset); // index does not change
        static assert(device implements IStop);
        static assert(!(device implements IReset));
    }
}
~~~

![Two forms of the static test of an interface implementation](/generated/syntax/implementsTestDoc.svg "Testing a static type")

| Notation | What can be tested |
| --- | --- |
| `Pump implements IReset` | A type name or an expression with a value. The result comes from the type of the expression; the expression is not evaluated even once at run time. |
| `implements(pump, IReset)` | Two positional arguments. The first is a type name or a path to a variable or data member, for example `station.pump`. It is not a general expression, so neither a call nor indexing belongs here. |

In the diagram, `shift` is the level of expression to which the infix test binds; a comparison with the other operators is in the [table of precedence](/vyrazy-operatori/#operator-precedence). The name on the right (or the second argument) must denote an interface. The compiler rejects an inadmissible form of the argument or a symbol of another kind (error [TK2035](/diagnostika-taktu/#tk2035)). The result of both forms is a constant `bool`. The call form `implements(…)` can be hidden by your own symbol of the same name; this does not affect the infix form.

:::caution[The static type is not the type of the target instance]
In the example, `device implements IReset` is `false` even though `device` points to `pump` and `Pump` implements both interfaces. The declaration `ref IStop device` implies only `IStop`. Likewise, a group reference does not reveal the types of its members.
:::

## An array as a single component

One reference to an interface can be bound to a concrete component **or to a whole array** of components implementing the same interface. `single` and `group` below both have the type `ref ILight`; the expressions `single.Off()` and `group.Off()` are therefore written in the same way.

~~~takt verify=full
interface ILight
{
    void Off();
    [Aggregate(any)] bool IsOn();
    [Aggregate(sum)] int Power();
}

type Light : ILight
{
    bool running;
    int watts;
    void Off() { running = false; }
    bool IsOn() { return running; }
    int Power() { return running ? watts : 0; }
}

program
{
    Light lamp = { running = true, watts = 5 };
    Light[3] lamps = [
        { running = false, watts = 12 },
        { running = true, watts = 17 },
        { running = true, watts = 23 }
    ];

    ref ILight single = &lamp;
    ref ILight group = &lamps;
    bool groupOn;
    int groupPower;

    void Takt()
    {
        groupOn = group.IsOn();     // true on the first call
        groupPower = group.Power(); // 40 on the first call
        single.Off();              // Turns off lamp.
        group.Off();               // Turns off all elements of lamps.
    }
}
~~~

### Group adapter

A **group adapter** is an implementation of an interface that the compiler creates when one reference is bound to a whole array. A call through `group` therefore first selects the method of the adapter, and only that one calls the actual methods of the individual components. The adapter works directly with the bound array: it does not copy components, create a second array or store a summary state.

| Binding in the example | What happens in a call |
| --- | --- |
| `single = &lamp` | `single.Off()` calls the implementation of `Off()` of the instance `lamp` directly. |
| `group = &lamps` | `group.Off()` calls `lamps[0].Off()`, `lamps[1].Off()` and `lamps[2].Off()` through the adapter, in this order. |
| `group = &lamps` | `group.IsOn()` reads `lamps[0].IsOn()` → `false` through the adapter, then `lamps[1].IsOn()` → `true`. Thanks to `any` it no longer calls `lamps[2].IsOn()`. |

A whole array of references is bound in the same way. In the following notation, `members` can contain two different types of lights if both implement `ILight`. It is an **array of references**, whereas `room` is still **one reference**:

~~~takt verify=fragment
ref ILight[] members = [&lamp, &led];
ref ILight room = &members;
~~~

Composition can be repeated: an element of a reference array can also be a reference to another group. A nested group is processed at the place of its element. A group is not a set: the same instance listed twice gets two calls in a complete pass. The adapter adds another call level; if a group calls itself again through its members, it is recursion (error [TK4009](/diagnostika-taktu/#tk4009)).

A [direct group call](/hromadne-volani-metod/) such as `lamps.Off()` needs no adapter. The difference is that an adapter makes it possible to connect a **whole group to a place that expects a single reference**, such as a port of a light controller. The rules of notation are summarized in the section [One reference to an interface and an array of references](/reference/#one-reference-to-an-interface-and-an-array-of-references).

### Return values of a group implementation: `[Aggregate]`

For the method `void Off()`, the adapter calls all members; it does not put together any result. For a value method, the attribute `[Aggregate(…)]` in the **declaration of the interface method** determines how the adapter should obtain a single value from the results of the members. The attribute has no effect on the implementation of an individual light itself.

~~~takt verify=fragment
bool lampOn = single.IsOn(); // The result of the single light.
bool roomOn = group.IsOn();  // At least one light is on.
int watts = group.Power();  // The sum of the power of all lights.
~~~

![The Aggregate attribute and the allowed reductions](/generated/syntax/aggregateAttributeDoc.svg "The Aggregate attribute on an interface method")

| Attribute | Return type of the method | Result for a group | Empty group |
| --- | --- | --- | --- |
| `[Aggregate(any)]` | `bool` | `true` if at least one member returns `true`. | `false` |
| `[Aggregate(all)]` | `bool` | `true` if all members return `true`. | `true` |
| `[Aggregate(sum)]` | `int`, `uint`, `float`, `double` | The sum of the values in the order of the pass. | `0` of the given type |
| `[Aggregate(min)]` | `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `float`, `double` | The smallest value. | Not allowed. |
| `[Aggregate(max)]` | `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `float`, `double` | The largest value. | Not allowed. |

The meaning of the reductions corresponds to [direct aggregation](/agregace-a-hromadne-operace/). For example, `group.IsOn()` bound to `lamps` corresponds to `any(lamps.IsOn())`. The difference is where the decision is placed: with an adapter, `any` is part of the contract of the interface, not of the place of the call.

:::caution[any and all do not have to call all members]
`any` ends at the first `true`, `all` at the first `false`. If all components are to be updated regardless of the result, the change of state is separated into a `void` method and finding out the summary state into a value method.
:::

The attribute cannot be used on a `void` method, with another reduction or with a return type that does not match (error [TK2103](/diagnostika-taktu/#tk2103)). When binding to a group, **every** value method of the interface must have its attribute and no method may have a `ref` or `out` parameter (error [TK2104](/diagnostika-taktu/#tk2104)). A single method that does not comply is enough, even if the program never calls it. `min` and `max` make a binding to an empty group impossible (error [TK2105](/diagnostika-taktu/#tk2105)).

A complete scenario with a controller and a group of lights is in the [guide for groups of devices](/skupiny-zarizeni/#pass-a-room-as-a-single-light).
