---
title: Typed ports and bindings to I/O
slug: typovane-porty-a-io
description: Declaring and wiring in, out and ref ports, including bindings to Mosaic I/O.
sidebar: { order: 145 }
grammars: [portDecl, componentPortDoc]
diagnostics: [TK0100, TK1012, TK2106, TK3001, TK3002, TK3003, TK3004, TK3008, TK3011, TK3014, TK4009, TK4010, TK5004]
related: [zapojeni-komponenty, komponenty-a-porty, konfigurace-programu, spoluprace-s-iec, cyklus-a-reaktivita, procesni-atributy, komponenta-toggle]
implementation: [implementace-procesu]
sources: [TaktCompiler/Takt.ebnf, TaktCompiler/docs/io-import.md, examples/08-io-from-ioconfigurator/IoImport.taktproj, examples/08-io-from-ioconfigurator/IoImport.takt, TaktCompiler/src/Takt.Interop.Mosaic/IoConfiguratorReader.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs]
---

A port is a member of a component whose source or target is determined only by the wiring of a particular instance. It can lead to an ordinary variable, to another component or to a PLC channel. The general form of the initializer is described in the section [Instances and the initializer](/komponenty-a-porty/#instances-and-the-initializer). This chapter determines what can be given on the right-hand side of a port item.

## Access and type of a port: `in`, `out`, `ref`

~~~takt verify=members
in bool button;
out bool relay;
ref int presses;
~~~

![Port declaration inside a type](/generated/syntax/componentPortDoc.svg "Port declaration inside a type")

| Declaration | Access | What the binding represents |
| --- | --- | --- |
| `in bool button;` | Read-only. | A data place or a computed value. |
| `out bool relay;` | Reading and writing. | A writable data place to which the component passes a result. |
| `ref int presses;` | Reading and writing; for a component or an interface, access to members. | A shared writable place, a component instance or an implementation of an interface. |

Initializer items name the port on the left and its binding on the right. All ports of an instance must be wired (error [TK3001](/diagnostika-taktu/#tk3001)).

A data target can be a scalar, an enumeration, a string or a structure. A reference to a component or an interface requires `ref`. A port can also be a one-dimensional array from zero, for example `in bool[2] buttons;` or `ref Signal[] panels;`. An array of ports neither stores copies of the bound data nor creates instances; the individual items are wired separately. If the declaration gives a length, the number of items must match (error [TK3008](/diagnostika-taktu/#tk3008)); with `[]`, the binding determines the length. Instances stored in an array of instances cannot have a port with a reference array of inferred length. For details see [arrays of references](/reference/#arrays-of-references).

In the declaration of a port inside a `type`, `= initializer` cannot be added. A special form with the initializer directly in the declaration is reserved for a `ref` port to an interface in the [root program](/konfigurace-programu/) (error [TK2106](/diagnostika-taktu/#tk2106)).

## Direct and computed bindings

~~~takt verify=fragment
Signal north = { button = northButton, relay = northRelay, presses = northTotal };
Signal south = { button = southButton && enabled, relay = southRelay, presses = southTotal };
~~~

With the direct binding `button = northButton`, the same data place `northButton` is read. With the computed binding `button = southButton && enabled`, the expression is evaluated in the context in which the instance is wired, and **at every read of the port**, not at initialization. Passing a computed binding on to another `in` port does not change the original context.

A computed binding is available for scalar and string `in` ports, including elements of their port arrays. It follows the usual implicit conversions. A structure requires a direct binding. A computed port is not addressable: an explicit `&` creates no cell (error [TK3011](/diagnostika-taktu/#tk3011)). A cycle of dependencies between computed ports or methods is recursion (error [TK4009](/diagnostika-taktu/#tk4009)); a long chain can exceed the call limit (error [TK4010](/diagnostika-taktu/#tk4010)). The `[IecExport]` adapter does not support computed inputs (error [TK5004](/diagnostika-taktu/#tk5004)).

For `out` and `ref`, a direct binding is the only option. The target is, for example, a variable, a data member or an array element with a constant index, not the result of an expression (error [TK3002](/diagnostika-taktu/#tk3002)). The type must match exactly, for a string also in capacity and mode (error [TK3004](/diagnostika-taktu/#tk3004)); a `ref` to an interface can be bound to its implementation. In a simple direct binding `&` is optional; in a list of references the notation `[&a, &b]` is used. The binding cannot be redirected at run time.

:::caution[An out port does not manage an output variable of its own]
A write to `relay` changes `northRelay` directly. The port does not guarantee that the component is the only writer, and `out` does not require a first assignment like the C# parameter of the same name. An `in` port cannot be written (error [TK3014](/diagnostika-taktu/#tk3014)) and an I/O input cannot be bound to a writable port (error [TK3003](/diagnostika-taktu/#tk3003)).
:::

## Importing `IO` aliases and setting `ioConfig`

A physical input and output are connected with the same notation as variables. In this variant, the instance `panel` reads the button and writes to the output image, but still shares the counter with the ordinary variable `total`.

~~~takt verify=fragment
Signal panel = { button = IO.Button, relay = IO.Lamp, presses = total };
~~~

An alias gets its type from the saved `config.xml` and the device descriptions `.tdd` and `.tod`. Imported names are not case-sensitive. The flags `public` and `publicAPI` from the Mosaic files do not change the direction.

`ioConfig` in the `.taktproj` accepts the IOConfigurator folder or a path to `config.xml`; a relative path starts from the project folder. `takt io` lists the catalog without writing to the PLC.

An unreadable configuration or an invalid path can cause an error on loading (error [TK0100](/diagnostika-taktu/#tk0100)). An alias can appear in the catalog, but the compiler rejects its unsupported IEC type when it is used (error [TK1012](/diagnostika-taktu/#tk1012)).

## Access to the I/O image

The ordinary cycle works with the I/O image. A write to the output image is neither a confirmation of the physical state nor a way to force an immediate transfer. The binding itself ensures neither exclusive access nor atomicity between processes.

Practical example: [Wiring a component, from the simulator to I/O](/zapojeni-komponenty/).
