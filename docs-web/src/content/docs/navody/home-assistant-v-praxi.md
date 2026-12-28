---
title: Devices in Home Assistant
slug: home-assistant-v-praxi
description: Connecting the lamp from the first project to Home Assistant and checking that its state matches the PLC.
sidebar: { order: 60 }
related: [web-na-plc, home-assistant, kontrakty-entit, export-povely-a-klienti, spolecny-export-v-praxi]
sources: [examples/handbook/web-and-ha/FirstCycle.takt, examples/handbook/web-and-ha/FirstCycle.taktproj, docs/developers/home-assistant.md, TaktHA/custom_components/takt/config_flow.py]
---

The same attribute that offered the lamp to the [web](/web-na-plc/) also offers it to Home Assistant. You do not copy addresses or a list of entities into it: the integration downloads the catalog directly from the PLC and refreshes it after every change of the program.

## Prerequisites

- The program with the lamp marked `[Expose]` and the project from the guide [Your own web on the PLC](/web-na-plc/). You do not need the pages themselves for Home Assistant.
- A Home Assistant to which you may add a custom integration and which can reach the PLC over the network. Communication uses UDP; the default port is `61682`.
- A backup of Home Assistant.

## 1. Set up the catalog

Two items in `.taktproj` are important:

```json
"homeAssistant": { "controllerId": "first_cycle", "name": "First cycle" },
"export": { "haDirectory": "SendRoot/TAKT" }
```

`controllerId` distinguishes one PLC from another and, together with the device identifier, forms the permanent identity of an entity. Choose it once. After a change, Home Assistant would create new entities, and the history and automations would stay with the old ones.

Build the project in Mosaic. **Expected result:** after a successful `takt mosaic-verify`, the file `ENTITIES.JSN` is in `SendRoot\TAKT`.

**Neither Home Assistant nor the PLC changes yet.**

## 2. Upload the program and the catalog

Upload the program together with `SendRoot` according to the [upload guide](/nasazeni-na-plc/#5-upload). The PLC must contain the file `//TAKT/ENTITIES.JSN` from the same build as the running program.

## 3. Install the integration

1. Copy the folder `custom_components/takt` from the integration package (in the repository it is in `TaktHA`) into `custom_components` in the configuration folder of Home Assistant, usually `/config/custom_components/takt`.
2. Restart Home Assistant. No automation runs during the restart.

For a later update, replace the whole folder and restart again. Update the integration first, and only then upload a program built with a newer compiler: an older integration may not be able to read the new catalog, and the entities would be unavailable.

## 4. Add the PLC

In **Settings → Devices & services → Add integration**, choose **Takt** and enter the IPv4 address of the PLC. Leave the port `61682`, the station `1` and the polling interval of `5` seconds unless you have a reason for a different setting.

**Expected result:** a switch named **Kitchen lamp** appears with the actual state of the lamp.

## 5. Verify

1. Toggle the lamp in Home Assistant. `G_lamp` changes in the Mosaic debugger, and the web shows the change too.
2. Press the button. Home Assistant shows the change no later than after the polling interval.
3. Stop the PLC. The entity must be unavailable.
4. Change the name in the program to `Lamp above the table`, build and upload. The name changes in Home Assistant without a restart and the entity stays the same.

## When the device does not appear

| Symptom | What to check |
| --- | --- |
| The PLC does not have the file `//TAKT/ENTITIES.JSN` | Was `SendRoot` transferred? Does the project have `export.haDirectory`? |
| The catalog belongs to a different build | Upload the program and the catalog from one build. |
| Cannot connect | Address, port and station; may Home Assistant send UDP to the PLC? Is the PLC in RUN? |
| The integration is not in the list | Are the files directly in `custom_components/takt`, and did the restart take place? |
| The entity is unavailable after a program upload | Wait for the next poll. If it persists, the PLC has a catalog from a different build. |

:::caution[Home Assistant is not a safety device]
A command can arrive at any time, even repeatedly or when the device should not obey it. Handle limits, interlocks and behavior during a connection failure in the PLC program.
:::

The formats, all kinds of entities and writing values to the PLC are described in the [reference chapter of the integration](/home-assistant/).
