---
title: Access to PLC values from the web and Home Assistant
slug: export-web-a-ha
description: How to select properties, commands and instances for the web and Home Assistant, and how both clients read the state from the PLC.
sidebar: { order: 245 }
grammars: [attributes, attribute, attributeArguments]
diagnostics: [TK5010, TK5011, TK5013, TK5014, TK5015, TK5016, TK5017]
related: [kontrakty-entit, atributy-a-integrace, atributy-taktu, public-a-integrace, komponenty-a-porty, export-rozlozeni-a-konfigurace, export-povely-a-klienti, spolecny-export-v-praxi]
implementation: [exporty-a-webove-prehledy]
sources: [TaktCompiler/src/Takt.Compiler/Exports/DeviceProfiles.cs, TaktCompiler/src/Takt.Compiler/Exports/DeviceExports.cs, TaktCompiler/src/Takt.Compiler/IR/IrLowering.Export.cs, TaktCompiler/src/Takt.Compiler/IR/IrLowering.Commands.cs, TaktCompiler/src/Takt.Compiler/Exports/ExportCatalog.cs, TaktCompiler/src/Takt.Interop.Mosaic/ExportVerification.cs, TaktCompiler/docs/export-catalog.md]
---

A web page on Foxtrot and Home Assistant are both to show whether a light is on and make it possible to turn it on. The actual state is known to the program in the PLC. Both interfaces therefore read it from the PLC. When the user presses a button, the interface sends a request and the program in the PLC decides how to carry it out. The web and Home Assistant do not communicate with each other directly.

In a new project, a light is described by [entity contracts](/kontrakty-entit/): `[Light]` determines what the light can do and `[Expose]` selects a particular instance. This chapter explains the **older notation with profiles**, which can be found, for example, in the project `ExportPilot`.

| Purpose | Contract | Profile |
|---|---|---|
| Describe a light | `[Light]` | `[Device("light")]` |
| Make both the state and control available | The property `IsOn` or the binding `[Bind("IsOn")]` | `[Control("on")]` |
| Select an instance | `[Expose]` | `[Web]` for the web, `[HaLight]` for Home Assistant |

In both cases, Takt prepares a place in the PLC memory, the handling of requests, and files by which the clients find the values. Takt does not generate the look of the web page, and the PLC does not send the state by itself.

In the example, `On` is a Takt property. The name `"on"` gives it the meaning "the light is on", by which both interfaces recognize it. `[Web]` and `[HaLight]` then select the particular light `kitchen`.

~~~takt verify=full
[Device("light")]
type Light
{
    bool state;

    [Control("on")]
    bool On { get => state; set => state = value; }
}

program House
{
    [Web, HaLight(Name = "Kitchen", Id = "kitchen")]
    Light kitchen;
}
~~~

## Attributes of a type

A **device profile** is a set of names of properties and commands with a given meaning and type. `[Device("light")]` selects the profile of a light. According to it, the compiler checks, for example, that the type has a writable property `on` of type `bool`. The name of the property in the source code can be different; in the introductory example it is `On`.

The attributes use the [general notation of Takt attributes](/atributy-taktu/). For a profile, the first argument of the attribute `[Device("light")]` selects the profile; for `[Status]`, `[Control]` and `[Command]` it selects a name from the profile. Further arguments are written by name. **`[Device]` alone without an argument has a different meaning:** it groups entities described by contracts and does not select any profile.

| Notation | Where it belongs | What it makes possible |
| --- | --- | --- |
| `[Device("light")]` | A `type` declaration | Determines which names and types of properties and commands the device uses. |
| `[Status("position")]` | A property with a getter | Makes reading a value available. For example, `Position` returns the actual position of a blind. |
| `[Control("on")]` | A property with both a getter and a setter | Makes both reading and a request for a change available. The getter provides the value for reading; after receiving a request, the PLC calls the setter. |
| `[Command("set_position")]` | A `void` method with value parameters | Makes an action available. The parameters of the method are the arguments of the command. The command alone does not provide a state for reading. |

Controlling a blind illustrates the difference between a state and a request: `Position` returns the position that the blind has actually reached. The command `set_position` can just set a target. Until the drive reaches the target, the position read differs from the requested one.

| Optional argument | Where | Meaning |
| --- | --- | --- |
| `Min = 1, Max = 100` | `[Status]` or `[Control]` | The range of the value for the interface; for a write through `[Control]`, the PLC checks it before calling the setter. |
| `Unit = "%"` | `[Status]` or `[Control]` | The text of the unit for display. For `bool`, no unit is given. |
| `Strategy = "split"` | `[Device]` | Overrides the project option of whether the whole block of the instance (`full`) or only selected values (`split`) are prepared for reading. |
| `Segment = "slow"` | `[Device]`, `[Status]` or `[Control]` | Selects the group of values read as one block. Its name and period are determined by the [project configuration](/export-rozlozeni-a-konfigurace/#project-configuration). |

The limits are numeric literals in the range of the type of the property. The compiler rejects a limit outside the type, a fraction for an integer property or a `Min` greater than `Max` (error [TK5015](/diagnostika-taktu/#tk5015)).

### Device profiles

| Profile | Name | Notation on the member and meaning |
| --- | --- | --- |
| `light` | `on` | A required `bool` property with `[Control]`. On or off. |
| `light` | `brightness` | An optional integer property with `[Control]`. Adds brightness control. |
| `cover` | `position` | A required numeric property with `[Status]` or `[Control]`. The upper limit means open. |
| `cover` | `tilt` | An optional numeric property with `[Status]` or `[Control]`. The tilt of the slats. |
| `cover` | `open`, `close`, `stop` | Optional commands without parameters. |
| `cover` | `set_position(position[, tilt])` | An optional command with a numeric position and possibly a numeric tilt. It takes over the limits from the corresponding properties. |

The compiler rejects an unknown profile or a missing required property or command (error [TK5013](/diagnostika-taktu/#tk5013)). It also rejects a name of a property or command outside the profile, a duplicate property, a wrong type, a missing setter for `[Control]`, `[Status]` instead of a required `[Control]`, a unit for `bool` or a method with a signature that is not allowed (error [TK5014](/diagnostika-taktu/#tk5014)).

## Selecting instances

The declaration of a profile alone does not make any instance available. This makes it possible to describe all lights with the same type and select, say, only one for the web and two for Home Assistant. An **entity** is an item in Home Assistant through which a particular light or blind is displayed and controlled.

| Notation | Result |
| --- | --- |
| `[Web]` | The web can use the instance of a type with a profile. Its default web ID is the path of the instance in the program. |
| `[Web(Name = "Garden", Id = "garden", Segment = "slow")]` | Determines the displayed name, the ID used by the web page and the group of values in which the instance is read. |
| `[HaLight(Name = "Kitchen", Id = "kitchen")]` | From an instance with the profile `light`, the integration creates a light entity. |
| `[HaCover(Name = "Blinds", Id = "blinds", DeviceClass = "blind")]` | From an instance with the profile `cover`, the integration creates a cover entity; `DeviceClass` marks it as a blind in HA. |

~~~takt verify=fragment
[Web, HaLight(Name = "Kitchen", Id = "kitchen")] Light kitchen;
[Web(Name = "Garden")] Light garden;
Light pantry;
~~~

The light `kitchen` is available in both interfaces, `garden` only on the web and `pantry` in neither. For the kitchen, the web and Home Assistant read the same data. Each sends its own requests for a change; there is no need to synchronize two copies of the state. `[Public]` is not needed for this. `[HaLight]` without `[Device]` remains the [older notation bound to `bool state`](/atributy-a-integrace/#home-assistant-entities).

`[Web]` can also be used on a nested component or a fixed array. For example, `[Web] Blind[4] blinds;` makes every element available separately and uses the path with the index as its web ID. The compiler rejects an explicit `Id` on an array, identical web IDs or `[Web]` on a type without `[Device]` (error [TK5016](/diagnostika-taktu/#tk5016)). It also rejects identical entity IDs including older HA entities (error [TK5010](/diagnostika-taktu/#tk5010)) and an HA attribute on an unsuitable target, for example on a whole array (error [TK5011](/diagnostika-taktu/#tk5011)).

`Segment` can also be given for `[HaLight]` and `[HaCover]`. If both the attribute for the web and the attribute for HA have it on one instance, their values must match (error [TK5016](/diagnostika-taktu/#tk5016)). The segment is selected in the order **property → instance → type → first segment of the project**. The compiler rejects an unknown segment name (error [TK5017](/diagnostika-taktu/#tk5017)). In the mode `full`, one property cannot be moved out of the block of the instance separately (error [TK5014](/diagnostika-taktu/#tk5014)).

## How the values get to the screen

The web page asks the Foxtrot web server for the values. The Home Assistant integration reads the corresponding range of PLC memory by the EPSNET protocol. The compiler supplies the addresses to both in files created during the build; they do not have to be written by hand in the program or on the page.

A request for a change goes to a reserved place in the PLC. The handling in the PLC checks it and calls the setter or method of the component. The user interface then reads the current state again. This path directs the writes of supported clients; it does not protect the whole memory of the PLC from another client with access to its communication interfaces.

The procedure from a program to working control is shown in the [practical guide](/spolecny-export-v-praxi/). The following chapters explain [where the values are in the PLC](/export-rozlozeni-a-konfigurace/) and [how a command is passed and acknowledged](/export-povely-a-klienti/).
