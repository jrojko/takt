---
title: The root program and configuration
slug: konfigurace-programu
description: Composing a static tree of instances and choosing the entry process.
sidebar: { order: 5 }
grammars: [programDecl, objectInit]
diagnostics: [TK2106, TK3009, TK4011, TK4013, TK4028]
related: [komponenty-a-porty, rozhrani, procesni-atributy, spoluprace-s-iec]
implementation: [implementace-procesu]
sources: [TaktCompiler/Takt.g4, TaktCompiler/src/Takt.Compiler/ProgramProcesses.cs, TaktCompiler/docs/language-constructs/L05-program-processes.md]
---

The root program `program` composes an application: it creates component instances, determines their inputs, outputs and mutual bindings, and sets which methods the PLC executes. In the example, two instances of the same type control different lights. Each light has its own button and output; the cyclic method only calls their handling as a group.

```takt verify=full
global bool kitchenButton;
global bool hallButton;
global bool kitchenRelay;
global bool hallRelay;

interface ILight
{
    void Takt();
}

type Light : ILight
{
    in bool button;
    out bool relay;
    void Takt() { on rising(button) relay = !relay; }
}

program House
{
    Light kitchen = { button = kitchenButton, relay = kitchenRelay };
    Light hall = { button = hallButton, relay = hallRelay };

    ref ILight[] lights = [&kitchen, &hall];

    void Takt() { lights.Takt(); }
}
```

The global variables here stand in for physical inputs and outputs. A larger composition with group calls and a hierarchy is shown in [controlling the lighting of a house](/rizeni-osvetleni-domu/). The project file `.taktproj`, in contrast to the `program` declaration, determines the sources and the compilation settings.

## Syntax

![Declaration of the root program](/generated/syntax/programDecl.svg "Root program declaration")

The identifier `House` is optional. The body of the declaration has the same syntactic form as the body of a [component](/komponenty-a-porty/) (`typeMember`); however, the root has its own rules for bindings and PLC entry points.

## The root of the application and the entry into the cycle

A project has at most one `program` (error [TK4011](/diagnostika-taktu/#tk4011)). Data members are its own state, not independent `global` symbols. The main cyclic process of the PLC is called `P0`. If there is no explicit `[Cycle]`, the compiler can use the method `void Takt()` as the entry point in it. Methods of the same name in subordinate instances are not called automatically. For a configuration with native processes without P0, see [process attributes](/procesni-atributy/).

## A project without a root program

A project without a root can be a library: Takt does not define its own P0, and ST runs the blocks exported with `[IecExport]`. The initial values of their instances are set by ST. The generator may still need an initialization of globals; without a root, neither `iecPrograms` nor a web overview can be added to the Takt cycle.

## Wiring in the root

A program has no outer composer that would connect its ports. It contains no `in`, `out` or ordinary unbound `ref`. The exception is a `ref` to an interface with its own initializer: `ref ILight single = &hall;`, `ref ILight[] lights = [&kitchen, &hall];` or the corresponding fixed length. One reference to an interface can also be bound to a whole array of its implementations, for example `ref ILight group = &lights;` (see [group reference](/rozhrani/#an-array-as-a-single-component)). An initializer must not refer forward to another reference member (error [TK3009](/diagnostika-taktu/#tk3009)); the binding does not change after initialization.

## Compilation settings in `.taktproj`

The target platform, libraries, ST sources and the I/O catalog are set in the [project file `.taktproj`](/nastroje-a-mosaic/#what-belongs-in-a-takt-project), not inside the `program` declaration. A practical example of both files is in [First project](/prvni-projekt/).
