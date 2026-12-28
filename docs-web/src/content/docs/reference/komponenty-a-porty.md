---
title: Components
slug: komponenty-a-porty
description: The type and instance of a component, its data members, properties, methods and arrays of instances.
implementation: [pamet-a-platformy, generovani-xpro]
sidebar: { order: 140 }
grammars: [typeDecl, typeMember, fieldDecl, variableDeclarator, propertyDecl, methodDecl, objectInit, memberInit, arrayInit, componentPropertyDoc, componentGetterDoc, componentSetterDoc, componentInstanceDoc, componentInstanceDeclaratorDoc, componentArrayDoc, componentArrayDeclaratorDoc, componentArrayInitDoc]
diagnostics: [TK2008, TK2011, TK2014, TK2048, TK3001, TK3005, TK3006, TK3007, TK3008, TK3009, TK3014]
related: [deklarace-a-inicializace, konfigurace-programu, rozhrani, metody-a-volani, spoluprace-s-iec, typovane-porty-a-io, pole, reference]
sources: [TaktCompiler/Takt.g4, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs]
---

A `type` declaration is Takt's counterpart of a class in C#: it gives the type a name and combines its **state and behavior**. The declaration `Channel north` creates a concrete **instance** of the type `Channel`. If the program declared a second instance, it would have its own `lastSample` and its own port bindings, but would use the same definition of the method `Takt()`.

~~~takt verify=full
type Channel
{
    in int sample;
    out bool alarm;
    readonly int threshold = 50;
    int lastSample;
    bool IsAlarm => alarm;

    void Takt()
    {
        lastSample = sample;
        alarm = lastSample >= threshold;
    }
}

global int northInput;
global bool northAlarm;
global int southInput;
global bool southAlarm;

program
{
    Channel north = {
        sample = northInput,
        alarm = northAlarm,
        threshold = 60,
    }, south = {
        sample = southInput,
        alarm = southAlarm,
        threshold = 45,
    };

    void Takt()
    {
        north.Takt();
        south.Takt();
    }
}
~~~

`north.Takt()` reads the value `northInput`, stores it in the data member `north.lastSample` and writes the result of the comparison to `northAlarm`. Reading `north.IsAlarm` returns the current value of the output port.

## Declaration of a type and its members

![Component declaration](/generated/syntax/typeDecl.svg "Component declaration")

![Member of a component declaration](/generated/syntax/typeMember.svg "Member of a component declaration")

| Kind of member | Notation in the example | What it represents |
| --- | --- | --- |
| Data member (*field*) | `int lastSample;` | The stored state of the instance itself. It can also be an array or a nested component. |
| Property | `bool IsAlarm => alarm;` | A value available through `north.IsAlarm`. Reading it runs code. |
| Method | `void Takt() { … }` | An operation on the instance, called here as `north.Takt()`. |
| [Typed port](/typovane-porty-a-io/) | `in int sample;`, `out bool alarm;` | A place through which the instance reads or writes a value outside its own state. The binding is determined by the initializer of the instance. |

The list after the colon names the implemented [interfaces](/rozhrani/), not a parent class. The body can also declare [constants and static checks](/konstanty-a-staticke-podminky/), [aliases](/vycty-a-aliasy/), [events and their handlers](/uzivatelske-udalosti/) and [handlers of cycle phases](/procesni-atributy/).

## Data members

~~~takt verify=members
int lastSample, peak;
int[4] history;
readonly int threshold = 50, minSample = 0;
~~~

![Declaration of data members](/generated/syntax/fieldDecl.svg "Declaration of data members")

![Name and optional initializer](/generated/syntax/variableDeclarator.svg "Name and optional initializer")

The notation `north.lastSample = 12;` changes the stored value of the instance `north`. A data member can also be an [array](/pole/), such as `history`; every instance has its own elements of this array. In the same way, a [structure](/struktury/), another component or an [imported IEC function block](/spoluprace-s-iec/) can be declared as a member.

The modifier `readonly` means that the value is chosen at initialization and cannot be changed at run time. It applies to all names in the declaration, as do any attributes. In the example, `north.threshold` has the value `60`; an instance without an explicit setting would take `50`. If the member is an array or a structure, the ban on writing also applies to an element or an inner member (error [TK3014](/diagnostika-taktu/#tk3014)).

## Properties: `get` and `set`

~~~takt verify=full
type Settings
{
    int limit = 50;

    int Limit
    {
        get => limit;
        set { limit = value < 0 ? 0 : value; }
    }

    bool IsEnabled => limit > 0;
}

program
{
    Settings settings;

    void Takt()
    {
        settings.Limit = -5;
        int actual = settings.Limit; // 0
    }
}
~~~

![Component property](/generated/syntax/componentPropertyDoc.svg "Component property")

![Reading block get](/generated/syntax/componentGetterDoc.svg "Reading block get")

![Writing block set](/generated/syntax/componentSetterDoc.svg "Writing block set")

| Notation | When it runs |
| --- | --- |
| `bool IsEnabled => limit > 0;` | A shortened notation of a read-only property. The expression is evaluated at every read of `settings.IsEnabled`. |
| `get => limit;` | Reading `settings.Limit`. The block variant `get { return limit; }` returns the value through `return`. |
| `set { limit = value < 0 ? 0 : value; }` | Writing `settings.Limit = -5;`. The implicit parameter `value` has the type of the property. The setter can adjust the value or store it elsewhere. An expression variant is, for example, `set => limit = value;`. |

A property has a scalar or string type. It requires exactly one `get`; `set` is optional and can also be placed before `get`. A property without a setter cannot be assigned (error [TK2048](/diagnostika-taktu/#tk2048)). Compound assignment and `++` or `--` use both reading and writing. The string `+=` requires a stored variable, not a property.

:::caution[A property is not a data member]
A property itself has no address. It can be used neither as the target of an `out` or `ref` port nor as the address of an `out` or `ref` argument. The value read from it can be used in a computed binding of an `in` port.
:::

## Methods of an instance

~~~takt verify=fragment
north.Takt();
~~~

![Method declaration](/generated/syntax/methodDecl.svg "Method · Declaration")

Inside `Takt()`, the unqualified names `lastSample`, `sample` and `alarm` mean the members of the instance on which the method is called. A port needs no explicit dereference for reading or writing. Parameters and the return value are described in the chapter [Methods, functions and parameters](/metody-a-volani/).

Ordinary component methods run when they are called explicitly. The name `Takt()` alone does not make a component method an entry into the PLC cycle; it is the [root program](/konfigurace-programu/) that has an automatic entry point by name. The [export of a component to IEC](/spoluprace-s-iec/) has special rules too.

The separate chapter [Typed ports and bindings to I/O](/typovane-porty-a-io/) describes the declaration and wiring of ports, including bindings to an expression, a variable and Mosaic I/O.

## Instances and the initializer

~~~takt verify=fragment
Channel north = { sample = northInput, alarm = northAlarm, threshold = 60 },
        south = { sample = southInput, alarm = southAlarm, threshold = 45 };
~~~

![Declaration of component instances](/generated/syntax/componentInstanceDoc.svg "Declaration of component instances")

![Instance name and optional initializer](/generated/syntax/componentInstanceDeclaratorDoc.svg "Instance name and optional initializer")

![Instance initializer](/generated/syntax/objectInit.svg "Instance initializer")

![Item of an instance initializer](/generated/syntax/memberInit.svg "Initializer item")

One declaration can create several separate instances of the same type. `north` and `south` have their own state and each has its own initializer. If the type does not require an initializer, it can be left out:

~~~takt verify=full
type Light
{
    bool isOn;
}

program
{
    Light kitchen, livingRoom, bedroom;

    void Takt() { kitchen.isOn = true; }
}
~~~

An initializer gives the name of a port or data member on the left, and its binding or initial value on the right. If a component has ports, the declaration of the instance must bind all of them (error [TK3001](/diagnostika-taktu/#tk3001)). The other data members take their values from the type declaration unless they are set explicitly in the initializer. The scalar initial value of a data member must be constant (error [TK3007](/diagnostika-taktu/#tk3007)); a property is not an item of an initializer (error [TK3006](/diagnostika-taktu/#tk3006)). Every member can be given at most once (error [TK3005](/diagnostika-taktu/#tk3005)).

Takt creates instances statically as members of a `program` or `type`, not at run time with a `new` expression. An instance has an identity; the assignment `south = north;` can neither copy nor replace it (error [TK2014](/diagnostika-taktu/#tk2014)). A type cannot contain an instance of itself, directly or indirectly (error [TK2011](/diagnostika-taktu/#tk2011)); this is not the same as a reference to an existing instance through a `ref` port.

Initialization first wires the ports, then initializes nested instances and finally applies the explicit values that override the defaults. A sibling used in a binding (e.g. `b = { input = a.output }`) must be declared earlier (error [TK3009](/diagnostika-taktu/#tk3009)). In a common declaration, `a` must therefore be to the left of `b`. The ports of a nested instance are wired in the type that declares it; the initializer of the parent instance cannot set its members from the outside (error [TK2008](/diagnostika-taktu/#tk2008)). A value from the outside can be passed through a port of the parent component and bound to a port of the nested instance. An imported IEC function block receives its inputs in the [FB call](/spoluprace-s-iec/), not through this initializer.

## Arrays of instances

~~~takt verify=fragment
Channel[2] channels = [
    { sample = northInput, alarm = northAlarm },
    { sample = southInput, alarm = southAlarm }
];
~~~

~~~takt verify=fragment
channels[0].Takt();
~~~

![Declaration of one or more arrays of instances](/generated/syntax/componentArrayDoc.svg "Declaration of one or more arrays of instances")

![Array name and optional initializer](/generated/syntax/componentArrayDeclaratorDoc.svg "Array name and optional initializer")

![Initializer of an array of instances](/generated/syntax/componentArrayInitDoc.svg "Initializer of an array of instances")

Every declared array of type `Channel[2]` contains two separate instances. `channels[0].lastSample` and `channels[1].lastSample` are different data places. An array of instances is one-dimensional, indexed from zero and has a constant length. If a list of initializers is given, there is exactly one for each element (error [TK3008](/diagnostika-taktu/#tk3008)). An array can be declared without a list only if the type requires no wiring of ports.

In contrast, `ref Channel[2] channels;` is a port to **already existing** instances. A method can be called on an individual element; a [group call](/hromadne-volani-metod/) makes it possible to call a method of type `void` on all elements.

Practical examples: [Wiring a component, from the simulator to I/O](/zapojeni-komponenty/) and [controlling the lighting of a house](/rizeni-osvetleni-domu/).
