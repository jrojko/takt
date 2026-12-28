---
title: Structures and copying of values
slug: struktury
description: Compound data without instance identity, initializers and PLC layout.
sidebar: { order: 15 }
grammars: [structDecl, fieldDecl, objectInit]
diagnostics: [TK2002, TK2008, TK2011, TK2028, TK3014]
related: [hodnota-stav-a-metoda, pole, reference, deklarace-a-inicializace]
implementation: [pamet-a-platformy]
sources: [TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs, TaktCompiler/tests/Takt.Tests/Semantics/SizeofLayoutTests.cs]
---

A structure is a named value type. It combines several data members that are stored and copied as one value. `Reading` in the example contains a measured value and a validity flag.

~~~takt verify=full
struct Reading
{
    short tenths = 200;
    bool valid;
}
~~~

## Syntax

![Declaration of a structure struct](/generated/syntax/structDecl.svg "Structure declaration struct")

![Declaration of a data member](/generated/syntax/fieldDecl.svg "Declaration of data members")

![Structure initializer](/generated/syntax/objectInit.svg "Instance initializer")

## Data members and their default values

```takt verify=full
struct Reading
{
    short tenths = 200;
    bool valid;
}

global Reading ready = { valid = true };
```

The initializer sets `ready.valid` to `true`. The member `ready.tenths` keeps its default value `200`.

`struct` groups values: scalars, enumerations, strings, other structures and arrays of such values. Methods, ports, components and interfaces are not data members of a structure (error [TK2028](/diagnostika-taktu/#tk2028)). A structure must not contain itself, not even indirectly (error [TK2011](/diagnostika-taktu/#tk2011)). The default value of a member can be given in the declaration by a constant expression or a suitable initializer. An object initializer overrides only the members it names; the others take their default values.

## Copying, passing and comparing

An assignment and passing by a value parameter create a copy of the data. A [reference](/reference/) or a `ref`/`out` parameter, in contrast, makes it possible to change the original storage. The operator `==` is not defined for whole structures; individual members are compared according to the rules of their types. A member can be written only through a writable path; through an `in` port it is read-only.

```takt verify=full
struct Reading
{
    short tenths;
    bool valid;
}

program
{
    Reading current;
    Reading snapshot;

    void Takt()
    {
        current.tenths = 200;
        snapshot = current;
        current.tenths = 215; // snapshot.tenths stays 200
    }
}
```

A structure can be a member, a global, a local, a supported array element, a parameter, a port or `extern`. In the xPRO profile a structure is not returned by value; the result can be passed through an `out` parameter. A local structure without an object initializer can be declared; the profile does not support a local `Reading r = { … };` or local arrays of structures (error [TK2008](/diagnostika-taktu/#tk2008)). The values of a local structure can be set by assignments to the individual data members. An array of structures can be a part of the permanent state of the program.

## Memory and IEC

The layout of structures passed to Mosaic depends on the target type; logical and nested arrays are especially sensitive. An imported IEC structure behaves at the boundary of the compiler like a structure with data members; it does not create a component instance. The rules for bit packing of whole arrays are in the chapter [Arrays](/pole/#storage-of-a-bool-array).

Details about alignment and the limits of the guaranteed layout are in the chapter [Memory and platforms](/pamet-a-platformy/).

Guide: [value, state and method](/hodnota-stav-a-metoda/).
