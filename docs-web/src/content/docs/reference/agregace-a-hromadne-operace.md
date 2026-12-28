---
title: Aggregation of values over an array
slug: agregace-a-hromadne-operace
description: Projection of array members and their reduction to one value without copies of components.
implementation: [generovani-xpro]
sidebar: { order: 190 }
grammars: [arrayReduction]
diagnostics: [TK2019, TK2047, TK2103, TK2104, TK2105]
related: [rozhrani, prikazy-rizeni, pole, uzivatelske-udalosti, hromadne-volani-metod]
sources: [TaktCompiler/docs/language-constructs/group-operations-and-aggregation.md, examples/03-interfaces-and-groups/Groups.takt, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs]
---

An aggregation processes several values from the same array and returns one result. In the example, `any` finds out whether at least one sensor is active, and `sum` adds up the values of `power` from all meters. An aggregation is neither a [group call without a return value](/hromadne-volani-metod/) nor a copy of the elements of the array.

~~~takt verify=fragment
bool active = any(sensors.IsActive());
int total = sum(meters.power);
~~~

## Syntax

![Aggregation with a projection and an optional empty for min, max and avg](/generated/syntax/arrayReduction.svg "Aggregation call over an array")

A reduction has the call form `functionName(projection)`, or `functionName(projection, empty: defaultValue)` for reductions that support it. The argument `projection` is an expression with at least one projection from exactly one array. The argument `defaultValue` determines the result for an empty array. A projection denotes reading a member or a value call over the elements of an array, for example `meters.power` or `sensors.IsActive()`. Your own symbol of the same name can hide a built-in reduction.

## Calls and projections

A projection can read one member, call one value method or combine several values of the same element, for example in `any(sensors.IsActive())`, `sum(meters.power)` or `sum(meters.voltage * meters.current)`. The projections in one expression belong to the same current element of the same array, recognizable by the same notation of the path and indexes. A separate projection may contain a call in a dynamic index. The array and the value arguments of all projections are determined before the loop, even if a short-circuit operator then skips some calls. The projection itself and its scalar expressions are evaluated for every visited element according to the rules of the expression.

## Results

### Reductions: `any`, `all`, `none`, `count`, `sum`, `min`, `max`, `avg`

| Reduction | Result and behavior |
| --- | --- |
| `any`, `all`, `none` | `bool`; the pass can end at the first decisive value; an empty group returns `false`, `true`, `true` respectively. |
| `count` | `int`, the number of true results rather than the size of the array; 0 for empty input. |
| `sum` | Widens `byte`, `sbyte`, `short`, `ushort` to `int`, keeps the other supported types. An empty group returns zero. Run-time overflow as with `+`. |
| `min`, `max` | The type of the projection; the first element is the starting point. For real numbers, any NaN makes the result NaN. |
| `avg` | Adds up in `double` and divides by the length. |

### Default value: `empty:`

For an inferred length, `min`, `max` and `avg` require e.g. `avg(meters.Read(), empty: previousValue)`; the default value is evaluated only for an empty array. If the number is fixed and positive, `empty:` is optional. One aggregation expression must not combine projections from different arrays (error [TK2047](/diagnostika-taktu/#tk2047)).

A reactive operator can process only the result of a reduction, e.g. `rising(any(sensors.Active))`. The result of `any` changes to `true` when the first sensor becomes active. Activating a second sensor creates no new edge if the first one stayed active. Edges of individual sensors arise from separate sampling inside their components; an [event can carry information about the source](/uzivatelske-udalosti/). A projection cannot have state that is separate for every element.

## Explicit aggregation and a group reference

Direct aggregation inside a method:

```takt verify=fragment
bool active = any(lamps.IsOn());
```

Alternatively, one reference to an interface can be declared in the root program:

```takt verify=fragment
ref ILight room = &lamps;
```

And used in a method:

```takt verify=fragment
bool roomActive = room.IsOn();
```

The first expression determines the reduction directly at the place of the call. In the second case, `room` is a single reference to the interface `ILight`, bound to the whole array `lamps`. The way of reduction for `room.IsOn()` is prescribed by the attribute `[Aggregate(any)]` in the declaration of the interface method. The caller does not need to know the number of members, nor that there is an array behind the reference. The mechanism is described in [Interfaces and groups of components](/rozhrani/#an-array-as-a-single-component).

Guide: [a scene and the state of the lighting in a whole room](/skupiny-zarizeni/).
