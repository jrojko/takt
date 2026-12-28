---
title: Attributes, Public and integration
slug: atributy-a-integrace
description: The difference between a global variable and a published symbol; the ordinary export, Teco API and integration.
sidebar: { order: 240 }
grammars: [attributes, attribute, attributeArguments, globalDecl]
diagnostics: [TK5001, TK5002, TK5006, TK5007, TK5009, TK5010, TK5011, TK9001]
related: [atributy-taktu, export-web-a-ha, deklarace-a-inicializace, komponenty-a-porty, typovane-porty-a-io, spoluprace-s-iec, public-a-integrace]
implementation: [exporty-a-webove-prehledy]
sources: [TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Attributes.cs, TaktCompiler/src/Takt.Compiler/Exports/PublicExports.cs, TaktCompiler/src/Takt.Backend.XPro/XProEmitter.Public.cs]
---

A global variable is not published automatically. `global` declares a variable for Takt code; the attributes `[Public]`, `[PublicOut]` and `[PublicApi]` determine independently in which symbol catalogs Mosaic can list it and which direction of access it has in the ordinary export.

~~~takt verify=full
global int cycleCount;
[Public] global bool request;
[PublicOut] global bool active;
[PublicApi] global int apiCounter;
[Public, PublicApi] global int sharedCounter;

program
{
    void Takt()
    {
        cycleCount++;
        active = request;
        apiCounter = cycleCount;
        sharedCounter = cycleCount;
    }
}
~~~

## `global`, `[Public]`, `[PublicOut]` and `[PublicApi]`

| Notation from the example | What it means for the ordinary Mosaic export | What it means for the Teco API export |
| --- | --- | --- |
| `global int cycleCount;` | No entry on the basis of `global` alone. | No entry on the basis of `global` alone. |
| `[Public] global bool request;` | The name `request` in the ordinary `.pub`, for both reading and writing. | `[Public]` alone does not add an entry. |
| `[PublicOut] global bool active;` | The name `active` in the ordinary `.pub`, with the direction out of the program: the client reads, Takt may write. | `[PublicOut]` alone does not add an entry. |
| `[PublicApi] global int apiCounter;` | `[PublicApi]` alone does not add an entry. | The name `apiCounter` in `TecoApi.pub`. |
| `[Public, PublicApi] global int sharedCounter;` | The entry `sharedCounter` for the ordinary export. | The same value under the name `sharedCounter` in the Teco API export too. |

`global` determines the **declaration and storage in the program**. `cycleCount` can be used from various methods according to the rules of the namespace, even if it does not appear in any of these catalogs. This is a separate question from whether the value is retentive or whether a debugging tool can show it. See [declaration and initialization](/deklarace-a-inicializace/).

**From the outside** here means "through an interface working with the published symbols of the PLC". It can be, for example, an operator screen, a web visualization of the PLC or another client that looks up a value in the PLC by the catalog. It means neither from another Takt method nor automatically access from the internet. In the example, the client can write the request `request`; from it, the program computes and writes `active`, but the client only reads `active` in the ordinary export.

`[PublicApi]` selects **another symbol catalog**, not a stronger version of `[Public]` or a variant of `[PublicOut]`. If the corresponding export is enabled in Mosaic, `[Public, PublicApi]` makes the same value available under the same name for both types of clients. This alone does not turn on communication, does not determine user permissions and does not create a new API endpoint.

:::caution[Publishing is not access control]
`[PublicOut]` describes the direction in the ordinary published interface, not a general ban on changing the same memory by all other ways. Conversely, the absence of a symbol in `.pub` alone does not mean that the value is inaccessible to debugging tools or other interfaces of the PLC.
:::

### Similar notation, a different purpose

| Notation | What it solves |
| --- | --- |
| `extern int ExistingCounter;` | Takt connects to an already existing IEC global variable. It neither creates a new one nor publishes it by this notation. See [interoperability with IEC](/spoluprace-s-iec/#external-global-symbols-extern). |
| `in bool request;`, `out bool active;` | They determine the way a component accesses bound data. A port alone does not add anything to a catalog. See [typed ports](/typovane-porty-a-io/). |
| `[IecExport] type Counter { … }` | Prepares a type as a function block for use from IEC. It is not publishing a value under a name in `.pub`. See [exporting a function block](/spoluprace-s-iec/#exporting-a-function-block-iecexport). |

## Syntax

![Attributes in square brackets](/generated/syntax/attributes.svg "Attributes in square brackets")

The publishing attributes use the [general notation and arguments of attributes](/atributy-taktu/#syntax). The name is case-sensitive. An unknown name (error [TK5001](/diagnostika-taktu/#tk5001)), a target that is not allowed (error [TK5002](/diagnostika-taktu/#tk5002)) and incompatible attributes are different errors. For example, `[Public, PublicOut]` on the same declaration is not a valid combination (error [TK5007](/diagnostika-taktu/#tk5007)); `[Public, PublicApi]` in the introductory example is valid.

## What can be published and under what name

A supported scalar value or a plain `string[N]` can be published both as a global and as a data member of an instance. For publishing a whole array or structure, the supported root is a global. The compiler rejects an unsuitable target or an unsupported type of value (error [TK5009](/diagnostika-taktu/#tk5009)).

~~~takt verify=full
type Room { [PublicOut] short temperature = 20; }

program House
{
    Room[2] rooms;
    void Takt() { rooms[1].temperature = 21; }
}
~~~

`temperature` is not `global`: every instance of `Room` has its own value. An attribute on a member of a type applies to both instances and creates the separate paths `House.rooms[0].temperature` and `House.rooms[1].temperature`. For a global in a namespace, the namespace is also part of the path, for example `Home.away`. Letter case in a published name is kept, but it is not distinguished when checking collisions (error [TK5006](/diagnostika-taktu/#tk5006)). The path `TaktRevision` is reserved.

### Publishing a structure: `[Public]`, `[NotPublic]`

~~~takt verify=full
struct PanelState
{
    bool request;
    [PublicOut] bool active;
    [NotPublic] int internalCount;
}

[Public] global PanelState panel;

program
{
    void Takt()
    {
        panel.active = panel.request;
        panel.internalCount++;
    }
}
~~~

`[Public]` on a global provides the default rule for the members. In the example, `panel.request` is readable and writable from the outside, `panel.active` is read-only for the client and `panel.internalCount` is not published. `[NotPublic]` does not remove the member from the structure: the program can still write to it.

### Publishing an array: `Names`

| Notation | Public names |
| --- | --- |
| `[Public] global int[2] samples;` | The elements stay in the array: `samples[0]` and `samples[1]`. |
| `[Public("p1", "p2")] global int[2] samples;` | Every element gets a separate root name: `p1` and `p2`. |
| `[Public("meters", Names = MeterId)] global int[2] samples;` | One root `meters` and members named by the enumeration `MeterId`, for example `meters.Hall` and `meters.Office`. |

The number of names must correspond to the length of the array, and with `Names`, the values of the enumeration members must correspond to the indexes of the array (error [TK5007](/diagnostika-taktu/#tk5007)). The names serve for the export; the notation `samples[0]` in Takt does not change.

## How published symbols are created

Takt creates a file `<name>.public.st` with declarations in the ST language for Mosaic. For example, `[Public] global bool request;` gives rise to a declaration with the directive `{PUBLIC}`. For `[PublicOut]` Takt uses `{PUBLIC_OUT}` and for `[PublicApi]` it uses `{PUBLIC_API}`. With the export turned on, Mosaic then adds a catalog of names and addresses: the ordinary `.pub` or `TecoApi.pub`.

In the implementation, this generated ST file is called a *mirror*. It reflects the names and structure of Takt declarations, **it does not contain a second copy of the values**. Takt code and the client use the same data place in the PLC. There is no need to copy `request` from a helper variable or to synchronize the two sides by hand.

If a whole structure is marked as an output, Takt can place `{PUBLIC_OUT}` on the root. Mosaic then still lists the individual members in `.pub` as `PUB_INOUT`. The direction of these members cannot be determined just from their line in `.pub`; it is carried by the description `.pux` V3.

### Layout and passing of published data

A published structure at a sufficiently definite address can be passed through `ref` without a copy. An element of a published array with a run-time index cannot be passed in this way; the limitations also concern some successive dynamic indexes. A public global with `retain`, a tracked string in some published structures or a computed source of an assignment to a published structure can exceed the capabilities of the target generator (error [TK9001](/diagnostika-taktu/#tk9001)).

The option `"constantOffsets": true` replaces the dynamic computation of offsets with the expected Mosaic layout. This layout is compared by the step `takt mosaic-verify` after the Mosaic compilation, between `layout.json` and the resulting Mosaic map; TaktAutomation runs it by itself. If there is a deviation, the generated program must not be uploaded. Details are in the chapter [Publishing symbols and web overviews](/exporty-a-webove-prehledy/).

## Home Assistant entities

`HaLight` marks an instance member with `bool state` or `out bool state`. `HaSwitch`, `HaButton` and `HaBinarySensor` have a logical value. `HaSensor` supports the prescribed integer and real values as well as a plain string; a text entity accepts only `Name` and `Id`. One value carries at most one HA attribute. The named strings `Name` and `Id` are required; the identifier may use lowercase letters, digits, `_` and `-`; the unification of hyphens into underscores can reveal a collision (error [TK5010](/diagnostika-taktu/#tk5010)). The attribute also publishes the value. For the particular procedure of setting up the integration, see the [practical guide](/public-a-integrace/).

How to make the state and control of a light or a blind available is described in [access to PLC values from the web and Home Assistant](/export-web-a-ha/). The common notation and links to further attributes are in the [overview of Takt attributes](/atributy-taktu/).
