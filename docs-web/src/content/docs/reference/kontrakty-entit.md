---
title: Entity contracts
slug: kontrakty-entit
description: How to declare entities, connect a library of contracts and display the result in Web Designer.
sidebar: { order: 244 }
grammars: [attributes, attribute, attributeArguments]
diagnostics: [TK0100, TK5001, TK5002, TK5007, TK5014, TK5015]
related: [export-web-a-ha, export-rozlozeni-a-konfigurace, export-povely-a-klienti, atributy-taktu, vscode]
implementation: [exporty-a-webove-prehledy]
sources: [TaktCompiler/docs/takt-contract-specification.md, examples/contracts/ContractDemo.taktproj, TaktCompiler/src/Takt.Compiler/Exports/EntityContracts.cs, TaktCompiler/src/Takt.Compiler/Exports/ContractBindings.cs, TaktCompiler/src/Takt.Compiler/Exports/ContractCatalog.cs]
---

There can be several identical lights in a house, but only the one in the kitchen is to be seen on the web and in Home Assistant. The user needs to find out whether it is on, and to be able to turn it on or off. They do not need to know the name of the variable that controls the relay in the PLC.

Such a separately controllable light is an **entity**. Its **contract** determines which values can be read and which commands the light is to accept. The attribute `[Light]` assigns the contract to a component type. Only `[Expose]` determines which particular instance is to be made available.

~~~takt verify=full
[Light]
type RelayLight
{
    bool relay;
    bool IsOn { get => relay; set => relay = value; }
}

program P
{
    [Expose("kitchen", Name = "Kitchen light"), Split]
    RelayLight kitchen;
    RelayLight workshop;

    void Takt() { }
}
~~~

Both instances have the same property `IsOn`. But the clients see only `kitchen` under the name "Kitchen light". The getter returns the state of the relay. The command `TurnOn` passes `true` to the setter, `TurnOff` passes `false`. Separate methods for these commands are therefore not needed. If the setter changed only the requested state, the actual state would still be determined by the getter.

## Entity, device and member bindings

One component can provide several entities. For example, a thermostat controls the temperature and can at the same time offer a separate humidity measurement. A **device** groups these entities in Home Assistant. Every entity has its own contract; to tell apart the entities inside one instance, the compiler uses their **keys**.

The name of a member can correspond directly to a name in the contract, like `IsOn` in the example. If it differs, the attribute `[Bind]` assigns the corresponding item of the contract to the member.

| Notation | Meaning |
|---|---|
| `[Device]` | On a type, groups the entities of an exposed instance under one device. It neither selects a profile nor makes an instance available. |
| `[Cover]`, `[Light]` | On a type, determines a composite entity with several values or commands. The main entity has the key `main`; a positional text determines the key of a further entity. |
| `[Sensor]`, `[Temperature]`, `[Number]`, `[Button]` | Creates an entity from the marked value or method. The default key is the name of the member. |
| `[Bind("Position")]` | The member provides the item `Position` of the main entity. `[Bind("vent.Percentage")]` refers to the item `Percentage` of the entity with the key `vent`. |
| `[Entity]` | On a member of a component type, takes over the main entity of the nested component. A particular contract, for example `[Light]` instead of `[Entity]`, selects the only corresponding entity of the nested type. |

For the contract `Sensor`, the type of the value determines the variant of the sensor. `bool` selects a binary sensor. A number, a string and an enumeration have variants of their own. The limits `Min`, `Max` and the step `Step` belong to a simple numeric contract or in `[Bind]` for a member of a composite entity. The limits from the declaration can narrow the range given by the contract. In addition, a writable value respects the range of its Takt type.

## Selecting instances and values for reading

| Notation | Meaning |
|---|---|
| `[Expose]` | Makes an instance in the program, a separate value with a contract or a group of references in the program available. |
| `[Full]`, `[Split]` | Together with `[Expose]`, they determine whether the block of the whole instance or separate values are read. Without the attribute, the [project setting](/export-rozlozeni-a-konfigurace/) applies. |
| `[Fast]`, `[Slow]` | They select the group of values `fast` or `slow`. The choice on a member takes precedence over the choice on the instance. |

`[Expose("kitchen")]` and `[Expose(Id = "kitchen")]` write the same identifier. Without an argument, the full path in the program is used. `Name` determines the displayed name, `Area` the location, and the elements of an array have an index in the identifier. One explicit identifier can be given on the declaration of a single variable.

## Values from Home Assistant

Values whose source is Home Assistant are written to the PLC by the integration in blocks. The data members marked `[Input]` and the counter `[InputMark]` are next to each other in memory, so the whole block arrives in one write between two cycles.

| Notation | Meaning |
|---|---|
| `[Input]` | A numeric or enumeration data member of a component. It accepts `Name`, `Description`, `DeviceClass`, `Unit`, `Min`, `Max` and `Step`. |
| `[InputMark]` | A single `byte` data member of the same type. The integration changes it at every write; from it, the program recognizes fresh data. |

A block is written by the action `takt.write_block` with the name of the instance from `[Expose]` and all values. If a value is missing, unknown or not allowed, nothing is written. The range is checked by the integration, not by the PLC. The web reads the values as sensors; in Home Assistant, no entities are created for them. A block has at most 246 bytes and the instance cannot have `[Full]`.

## Direct writes from the web and Home Assistant

A command that just assigns constants or parameters is written by both the web and the integration straight to the variable. It does not use the mailbox. The compiler decides according to the body of the method or setter. Several assignments pass only if the variables are directly next to each other in memory.

| Body of the command | Path of the command |
|---|---|
| `command = Cmd.Up;` | Direct write. |
| `setPoint = position; command = Cmd.SetPosition;` | Direct write if both data members are next to each other. |
| A computation, condition, call or index known only at run time | Command mailbox. |
| Anything with the attribute `[Checked]` | Command mailbox. |

`[Checked]` has no arguments and belongs on a member, an instance or a whole type. In a direct write, only the client checks the range, so use the attribute where the PLC is to guard the value. The path of every command and the reason are given in the export listing.

A direct command has no extra code in the PLC. Before writing, the client verifies that the PLC is running and has the program to which its addresses belong. If the address of a target is missing after the Mosaic compilation, for example for an output without `{PUBLIC}`, the build ends with an error.

## Common commands of a group

All the lights in a house can be turned off by a single request. A group is formed by an array of references in the root program. The targets of the references must be known at compile time, and every referenced instance must itself be made available with `[Expose]`.

~~~takt verify=full
interface ILighting { void Reset(); }

[Light]
type RelayLight : ILighting
{
    [Bind("IsOn")] bool relay;
    void Reset() { relay = false; }
}

program House
{
    [Expose, Split] RelayLight kitchen;
    [Expose, Split] RelayLight garden;

    [Expose("allLights")]
    ref ILighting[] lights = [&kitchen, &garden];

    void Takt() { }
}
~~~

The group `allLights` offers two commands: `TurnOn` and `TurnOff`. They are determined by the contract of the light, not by the list of methods of the interface `ILighting`. The mere presence of the method `Reset` in the interface does not make it a command. For one `TurnOff` request, after checking the arguments, the PLC performs the write first for `kitchen` and then for `garden`. It processes a repeated reference at every occurrence.

A command is common if all members have the same contract identifier, entity key and command name. An argument must suit all members. For example, the limits 10 to 30 and 15 to 35 give the range 15 to 30. For a choice of options, only the common codes remain; for a string, the smallest capacity decides. If the intersection of the ranges or options is empty, the group does not offer the given command.

## Your own library

The project `ContractDemo.taktproj` uses two libraries: `WaterTank.contract.json` for a tank and `Message.contract.json` for a text message. The field `contracts` accepts paths to `*.contract.json` files or to directories with libraries. The paths are evaluated relative to the project file.

~~~json source=examples/contracts/ContractDemo.taktproj
~~~

~~~takt source=examples/contracts/ContractDemo.takt region=tank
~~~

The compiler reads the definitions in UTF-8. A definition contains `schemaVersion: 1`, a unique `id`, the name of the attribute `attribute` and at least one item in `properties` or `commands` (error [TK0100](/diagnostika-taktu/#tk0100)). The attribute of your own contract is also offered in VS Code. If a required member or one of the bindings necessary for supporting a certain feature is missing, the compiler marks the attribute of the contract (error [TK5007](/diagnostika-taktu/#tk5007)).

## Standard library

| Area | Attributes |
|---|---|
| Values | `Sensor`, `Number`, `Select`, `Button` |
| Control | `Light`, `Cover`, `Climate`, `Switch`, `Fan`, `Valve` |
| Measurement | `Temperature`, `Humidity`, `Pressure`, `WindSpeed`, `Illuminance`, `BatteryLevel`, `Voltage`, `Current`, `Power`, `Energy` |
| Time | `Time`, `Duration`, `Date`, `DateTime` |

## Catalog, web and Home Assistant

The **catalog** is a file with a description of the exposed instances, their values and commands. It does not contain the current state of the lights. The command `takt build ContractDemo.taktproj` creates `out/ContractDemo.export.json`. The part `contractCatalog` has the contracts used, the identities of instances, entities with bindings and groups with common commands. This is enough for Web Designer to select a suitable control by the contract identifier and offer it the members of a particular entity.

After the Mosaic compilation, `takt mosaic-verify` verifies the layout and adds addresses to the catalog. It creates the data templates `TKD*.XML`, the bindings `TKBIND.JS`, the command template `TKCMD.XML` if needed and, for entities with a Home Assistant domain, also `entities.json`. The project can specify the target folders in `export.webDirectory` and `export.haDirectory`. Details are in the chapter [Layout of the export](/export-rozlozeni-a-konfigurace/).

The build and transfer for a CP-1001 are described in the [practical procedure](/spolecny-export-v-praxi/).

Both the web and Home Assistant read the state from the PLC. They [write ordinary commands directly](#direct-writes-from-the-web-and-home-assistant) and send the others [to the mailbox](/export-povely-a-klienti/). If the build number of the program and of the catalog do not match, the client blocks the write.

Home Assistant displays `Duration` in seconds. The command to the PLC transfers whole milliseconds. For `DateTime`, the time zone of the PLC is determined by the item `homeAssistant.plcTimeZone`, for example `Europe/Prague`. An ambiguous or nonexistent local time at the change to or from daylight saving time is displayed as unknown.
