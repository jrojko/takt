---
title: Variables and initialization
slug: deklarace-a-inicializace
description: Globals, extern, retention, locals, var and initial values.
sidebar: { order: 18 }
grammars: [globalDecl, externDecl, variableStmt, variableInit, variableDeclarator, initializer, memberInit]
diagnostics: [TK1009, TK1011, TK2008, TK2060, TK2061, TK3005, TK3006, TK3007, TK3008, TK9001]
related: [jmena-a-prostory, reference, struktury, pole, konstanty-a-staticke-podminky]
implementation: [generovani-xpro]
sources: [TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs]
---

The declaration of a variable determines its name, type, lifetime and possibly its initial value. In the example, `total` and `threshold` are shared by all cycles of the program, whereas `overLimit` and `allow` come into being every time the declaration in the method `Takt` is executed.

```takt verify=full
global retain uint total;
global short threshold = 250;

program
{
    void Takt()
    {
        var overLimit = total > (uint)threshold;
        bool allow = !overLimit;
    }
}
```

## Syntax

![Global variable global](/generated/syntax/globalDecl.svg "Global variable global")

![External variable extern](/generated/syntax/externDecl.svg "External declaration of an IEC symbol")

![Declaration of a local variable](/generated/syntax/variableStmt.svg "Declaration of a local variable")

![Type and list of local variables](/generated/syntax/variableInit.svg "Type and list of local variables")

![Name and optional initializer](/generated/syntax/variableDeclarator.svg "Name and optional initializer")

![Form of an initializer](/generated/syntax/initializer.svg "Form of an initializer")

## Several variables in one declaration

~~~takt verify=body
int a = 1, b = 2, c = 3;
int next = c + 1, following = next + 1, spare;
~~~

The type is written once before the list of names. Every name can be followed by its own initializer; without one, the variable gets the default value of the type, so `spare` in the example gets `0`. The notation behaves like separate declarations from left to right. The value of the already declared variable `next` can therefore be used when initializing `following`.

A comma can separate local variables, global variables (`global int min = 5, max = 10;`) and data members. Within the list, the same rules apply as for each name separately, including common modifiers and attributes where the declaration allows them. Every `ref` local must have its own target. For an inferred `var`, the type is determined from the initializer of each name separately. The notations `extern` and `const` and port declarations stay with one name each.

## Kinds of storage

A global and a data member persist between PLC cycles; a local comes into being every time the declaration is executed. `extern` denotes already existing IEC storage.

| Notation | When it comes into being and when it is initialized |
| --- | --- |
| `global T name = …;` | Project storage. The default or constant initial value is prepared before the first cycle. |
| `global retain T name;` | A retentive global in PLC memory. In the xPRO profile it has no initial value from an initializer. |
| `extern T name;` | A reference to an already existing IEC global of the same name and a compatible type; the name is looked up without regard to letter case. |
| `T name = …;` inside a block | The local is set from the expression, or to the default value, when the declaration is executed. It is valid until the end of the block. |
| `var name = …;` inside a block | A local with a fixed type inferred from a typed expression. |

Data (scalars, enumerations, strings, structures and supported arrays) can be declared globally, but not component instances. Those belong to the state of a program or type. An IEC global named in an `extern` declaration must exist (error [TK1009](/diagnostika-taktu/#tk1009)). A local, constant or parameter must not repeat a name in the same or an enclosing block (error [TK1011](/diagnostika-taktu/#tk1011)).

### State between cycles and the lifetime of a local

```takt verify=full
program
{
    int counter;
    void Takt()
    {
        int localCounter = 0;
        counter++;
        localCounter++;
    }
}
```

| Cycle | `counter` after the increment | `localCounter` after the increment |
| --- | ---: | ---: |
| 1 | 1 | 1 |
| 2 | 2 | 1 |
| 3 | 3 | 1 |

`counter` is a data member of the program and keeps its value between cycles. `localCounter` is initialized every time the declaration is executed. Keeping a value between cycles does not in itself mean retention: that is expressed by `retain` and governed by the rules of the target PLC.

## Retention in the xPRO profile

The xPRO profile restricts the initialization and publishing of retentive storage. During `build` it rejects an explicit initializer of a retentive scalar, structure or array, default values of members inside a retentive structure/array, and publishing a `retain` global (error [TK9001](/diagnostika-taktu/#tk9001)).

| Event | Value of `retain` |
| --- | --- |
| Warm restart | Remains. |
| Cold restart | Is reset to zero. |
| Uploading a program with changed declarations | Do not rely on it. Mosaic can place the variables differently. |
| Power failure | Not verified on a real PLC. |

The behavior on restart was verified in the Foxtrot 2 simulator. On other series, try it out first. Because `retain` has no initial value, recognize the first start in the program, for example by a value outside the valid range.

## Initializers and inference

### Initialization with an expression

An expression such as `220 + 30` initializes a value. A global or member data initializer must be constant (error [TK3007](/diagnostika-taktu/#tk3007)); a local scalar expression can depend on run time. Without an initializer, the compiler uses the default value of the type.
### Structure or instance initializer: `{ … }`

`{ low = 10, high = 30 }` sets the named members of a [structure](/struktury/). For a component instance it also serves to bind ports and to override initial values of members. An initializer must name neither an unknown member (error [TK3006](/diagnostika-taktu/#tk3006)) nor the same member twice (error [TK3005](/diagnostika-taktu/#tk3005)).
### Array initialization: `[ … ]`

`[10, 20, 30]` determines the values of an [array](/pole/). The exact number must correspond to the length; for several dimensions, nested lists are used. A local array is set again every time the declaration is executed, not only the first time.
### Type inference: `var`

`var` infers the type from an expression whose type is known by itself, typically a scalar, an enumeration, a string or a supported structure. The contextual `{ … }`, `[ … ]`, arrays and references require an explicit type. If a type or type alias named `var` is visible, it takes precedence over inference. An initializer without a type of its own is not enough for `var` (error [TK2060](/diagnostika-taktu/#tk2060)). Nor does an expression of a known but unsupported type give rise to a local `var` value (error [TK2061](/diagnostika-taktu/#tk2061)).

How the initialization code is put together is outlined in [xPRO generation](/generovani-xpro/).
