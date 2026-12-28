---
title: Takt attributes
slug: atributy-taktu
description: The common notation and a guide to the attributes by the declaration they belong to.
implementation: [vazba-a-typova-kontrola, exporty-a-webove-prehledy]
sidebar: { order: 59 }
grammars: [attributes, attribute, attributeArguments, attributeArgument]
diagnostics: [TK5001, TK5002, TK5007]
related: [procesni-atributy, metody-a-volani, rozhrani, atributy-a-integrace, export-web-a-ha, json-funkce, vycty-a-aliasy, spoluprace-s-iec]
sources: [TaktCompiler/Takt.ebnf, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Attributes.cs]
---

An attribute attaches a rule to a particular **declaration**. For example, `[PublicOut]` on a global variable says that the value may be read from the outside but not changed. The notation in square brackets is common; for the rules of the individual attributes, the overview links to the corresponding chapter.

~~~takt verify=full
[PublicOut] global bool running;
~~~

## Syntax

![Attributes in square brackets](/generated/syntax/attributes.svg "Attributes in square brackets")

![Notation of one attribute](/generated/syntax/attribute.svg "Notation of one attribute")

![Arguments of an attribute](/generated/syntax/attributeArguments.svg "Arguments of an attribute")

![Positional and named argument of an attribute](/generated/syntax/attributeArgument.svg "Positional and named argument of an attribute")

The name of an attribute is case-sensitive. It is written before the declaration, for example `[PublicOut] global bool running;`. Several attributes can have their own brackets or be separated by a comma inside one pair. An argument can be positional, for example `[Aggregate(any)]`, or named, for example `Name = "Running"` for a Home Assistant attribute. The compiler checks the validity of the target, the arguments and the combinations. Custom attributes cannot be declared as in C#. The name of a contract can, however, be used as an attribute if the contract is provided by a [project library](/kontrakty-entit/#your-own-library).

## Which attribute belongs where

| Attributes | Declaration | Effect |
| --- | --- | --- |
| `[Conditional(SYMBOL)]` | A free function or an ordinary `void` method, not an automatic entry point or an interface method | [Leaving out a call at compile time](/metody-a-volani/#conditional-calls-conditional) including the evaluation of the receiver and the arguments. |
| `[Aggregate(any)]`, `[Aggregate(all)]`, `[Aggregate(sum)]`, `[Aggregate(min)]`, `[Aggregate(max)]` | A value method of an **interface** | [The result of an interface method when a reference is bound to a whole array](/rozhrani/#return-values-of-a-group-implementation-aggregate). |
| `[Cycle]`, `[Phase1]` to `[Phase4]`, `[Every400ms]`, `[Every3200ms]`, `[Every25600ms]`, `[Every204800ms]`, `[Every1638400ms]`, `[Task]`, `[WarmRestart]`, `[ColdRestart]`, `[EndCycle]` | A parameterless `void` method of the root program | [A native Foxtrot process](/procesni-atributy/). |
| `[Startup]`, `[CycleStart]`, `[CycleEnd]` | A parameterless `void` method of the root program | [Initialization and cycle hooks](/procesni-atributy/#initialization-and-the-envelope-of-p0-startup-cyclestart-cycleend), not separate native processes. |
| `[Public]`, `[PublicOut]`, `[PublicApi]` | A supported global, data member or member of a structure; a composite public root has special rules | [Publishing values and the direction of access](/atributy-a-integrace/). `PublicOut` restricts writing from the outside, not writing from the program. |
| `[NotPublic]` | A member of a structure | [Leaving a member out of the published mirror](/atributy-a-integrace/#publishing-a-structure-public-notpublic). |
| `[HaLight(...)]` | A data member of a supported instance type | [Publishing a light entity](/atributy-a-integrace/#home-assistant-entities). |
| `[HaSwitch(...)]`, `[HaButton(...)]`, `[HaBinarySensor(...)]`, `[HaSensor(...)]` | A supported global or data member | [Publishing an entity for Home Assistant](/atributy-a-integrace/#home-assistant-entities). |
| `[Light]`, `[Sensor]`, `[Temperature]` and other contracts | A component type or an individual value, depending on the contract | [The kind of entity and the meaning of its values](/kontrakty-entit/). |
| `[Device]` without arguments, `[Entity]`, `[Bind(...)]` | A type grouping entities, a member representing an entity, or a member providing its value or command | [Devices, entities and member bindings](/kontrakty-entit/#entity-device-and-member-bindings). |
| `[Expose]`, `[Full]`, `[Split]`, `[Fast]`, `[Slow]` | An exposed instance or value; the reading rate can also be set on a member | [Selection of instances, layout and reading rate](/kontrakty-entit/#selecting-instances-and-values-for-reading). |
| `[Input]`, `[InputMark]` | A numeric or enumeration data member of a component and its `byte` counter | [Values from Home Assistant](/kontrakty-entit/#values-from-home-assistant). |
| `[Checked]` | A method, property, data member, global, instance or type with commands | [The command is always processed and checked by the PLC](/kontrakty-entit/#direct-writes-from-the-web-and-home-assistant). |
| `[Device("light")]` with the name of a profile | A `type` declaration | [Older notation with a device profile](/export-web-a-ha/#attributes-of-a-type). |
| `[Status("property")]`, `[Control("property")]`, `[Command("command")]` | A property, or a `void` method, of a type with a profile | [Properties and commands of a device](/export-web-a-ha/#attributes-of-a-type). |
| `[Web(...)]`, `[HaLight(...)]` and `[HaCover(...)]` on an instance of a type with a profile | An instance of a type with a profile | [Selecting an instance for the web and Home Assistant](/export-web-a-ha/#selecting-instances). |
| `[JsonName("key")]`, `[JsonFormat("F2")]`, `[JsonIgnore]` | A member of a structure | [Mapping a key, the format of a real number and leaving out in JSON](/json-funkce/); does not affect every use of the member in Takt. |
| `[Flags]` | An enumeration declaration | [An enumeration as combinable flags](/vycty-a-aliasy/). |
| `[IecExport]` | The declaration of a component type | [Output of the component as an IEC function block](/spoluprace-s-iec/), not the export of a free function. |

Correct square brackets are not enough. The compiler rejects an unknown name (error [TK5001](/diagnostika-taktu/#tk5001)), a target or signature that is not allowed (error [TK5002](/diagnostika-taktu/#tk5002)), and also invalid arguments, a duplicate or a forbidden combination (error [TK5007](/diagnostika-taktu/#tk5007)).
