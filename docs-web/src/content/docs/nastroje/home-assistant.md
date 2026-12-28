---
title: Integration for Home Assistant
slug: home-assistant
description: Installing and setting up the Takt integration, entities from contracts, writing values, the catalog and behavior when the program changes.
sidebar: { order: 90 }
related: [home-assistant-v-praxi, kontrakty-entit, export-web-a-ha, export-povely-a-klienti, public-a-integrace]
sources: [docs/developers/home-assistant.md, TaktHA/custom_components/takt/config_flow.py, TaktHA/custom_components/takt/export.py, TaktHA/custom_components/takt/services.yaml, TaktCompiler/docs/export-catalog.md]
---

The **Takt** integration reads the state of devices directly from the PLC and sends it commands over the local network. It downloads the list of entities from the PLC by itself. The procedure for the first connection is in the [guide](/home-assistant-v-praxi/).

## Installation and updates

Copy the folder `custom_components/takt` from the integration package (in the repository it is in `TaktHA`) to `/config/custom_components/takt` and restart Home Assistant. For an update, replace the whole folder and restart again.

The order when moving to a newer version: **the integration first, then the program**. The integration can read catalogs from older compilers, but not the other way round.

## Settings

| Field | Default | Meaning |
| --- | --- | --- |
| PLC IPv4 address | – | The address in the local network. |
| EPSNET UDP port | `61682` | The communication port of the PLC. |
| EPSNET station | `1` | The station number. |
| Polling interval | `5` s | How often the state is read. |

Add several PLCs as separate entries. Each must have a different [`homeAssistant.controllerId`](/taktproj/#web-and-home-assistant) in its project.

## Entities

The kind of entity is given by the contract on a type or variable, for example `[Light]` or `[Switch]`. The integration creates:

- lights, covers, fans, valves and thermostats,
- switches, buttons, numbers and selects,
- sensors and binary sensors,
- date and time settings.

All contracts and their members are described in [Entity contracts](/kontrakty-entit/). The entities of one component with `[Device]` share a device in Home Assistant.

| Item | Rule |
| --- | --- |
| Identity | `controllerId` and the identifier from `[Expose]`. A change of either creates a new entity. |
| Name | From `Name`; it can be changed freely. |
| Position and brightness | The limits of the property are converted to the range used by Home Assistant. |
| `Duration` | Displayed in seconds. |
| `DateTime` | Needs [`plcTimeZone`](/taktproj/#web-and-home-assistant). A time that does not exist or is ambiguous because of a clock change is unknown. |

## Writing values to the PLC

The action `takt.write_block` passes a group of values from Home Assistant to the program, such as a weather forecast, in a single write. In Takt, the block is a component exposed with `[Expose]` whose members are marked `[Input]`, see [Commands and clients](/export-povely-a-klienti/).

```yaml
action: takt.write_block
data:
  block: weather
  values:
    temperature: 21.5
    rain: false
```

| Field | Meaning |
| --- | --- |
| `block` | The identifier of the instance from `[Expose]`. |
| `values` | **All** `[Input]` fields of the block. An enumeration is written as its numeric code. |
| `config_entry_id` | Which PLC, only if several of them have a block of the same name. |

If a value is missing, unknown or out of range, nothing is written and the action ends with an error.

## Catalog and versions

| File | Where it is created | In the PLC |
| --- | --- | --- |
| The device catalog `entities.json` | `out`, after `takt mosaic-verify` also `ENTITIES.JSN` in `export.haDirectory` | `//TAKT/ENTITIES.JSN` |
| The symbol map `VAR.PUB` | Only if the project also uses [individual entities](/public-a-integrace/) such as `[HaSensor]` | `//TAKT/VAR.PUB` |

The catalog carries a `revision` number, which must match `TaktRevision` of the running program. This is how the integration recognizes a mismatch:

| Situation | Behavior |
| --- | --- |
| A new program was uploaded with a catalog | The integration downloads the catalog and reloads itself. It removes devices that are gone. |
| The PLC has a catalog from a different build | Entities are unavailable, nothing is written. The integration keeps trying until the catalog matches. |
| The catalog is newer than the integration knows | The integration rejects it. Update the integration. |
| The PLC is stopped or unavailable | Entities are unavailable and return by themselves after recovery. |
| A warm or cold restart of the PLC | The integration continues without reloading. |

## Commands

Before a command, the integration checks the RUN state and that the program matches. It sends the command once and reads the state again immediately. It does not repeat an uncertain command, so check the actual state of the device after a connection failure. A confirmation means that the PLC accepted the command, not that the device has already moved.

## Limitations

- Communication is neither encrypted nor authenticated. Use it only in a trusted network.
- Writing has been tried on a CP-1001 and in the Foxtrot 2 simulator. The K series simulator modifies the response to a write and the integration rejects it; a real K series PLC has not been tried.
- Values longer than 64 bytes are read in several parts, which may come from different PLC cycles.
- A sensor shows the value stored in the PLC. If the physical sensor stops measuring, the program has to detect it.
