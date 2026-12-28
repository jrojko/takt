---
title: Web overview description
slug: webove-prehledy
description: The webview.json format for your own page that reads packed states and sends numeric commands.
sidebar: { order: 95 }
related: [public-a-integrace, web-designer, taktproj, kontrakty-entit]
diagnostics: [TK0100, TK5012]
sources: [TaktCompiler/docs/web-view-design.md, TaktCompiler/src/Takt.Compiler/Exports/WebView.cs, examples/06-web-view]
---

A web overview is an older way to connect your own page, for example from WebMaker. The compiler packs states into 32-bit numbers, assigns command codes and describes both in metadata. It does not create the page itself. For a new web, use [contracts](/kontrakty-entit/) and [Web Designer](/web-designer/).

Save the description as `*.webview.json` and list it in the project in the [`webViews`](/taktproj/#web-and-home-assistant) array:

```json
{
  "name": "web_ground_floor",
  "command": "web_cmd",
  "ui": { "title": "Ground floor" },
  "groups": [
    { "name": "lights", "kind": "lights", "commandBase": 4096,
      "items": [ { "symbol": "GroundFloor.hall", "ui": { "room": "hall" } }, { "symbol": "GroundFloor.kitchen" } ] },
    { "name": "windows", "kind": "bits",
      "items": [ { "symbol": "GroundFloor.windows[0]" }, { "symbol": "IO.OK101" } ] },
    { "name": "blinds", "kind": "commands", "commandBase": 0, "commandMember": "cmd",
      "items": [ { "symbol": "GroundFloor.z101", "state": "GroundFloor.z101.position", "field": "z101" } ] },
    { "name": "cycles", "kind": "field", "symbol": "GroundFloor.cycles" }
  ]
}
```

## Keys

| Key | Meaning |
| --- | --- |
| `name` | The name of the published structure and of the file `<name>.web.json`. |
| `command` | The name of the `UINT` variable to which the page writes a command code. |
| `groups[].name` | The name of the field with the state. |
| `groups[].kind` | The kind of group, see below. |
| `groups[].commandBase` | The first command code. Required for `lights` and `commands`. |
| `groups[].commandMember` | The integer member to which the command is written. Required for `commands`. |
| `items[].symbol` | An input or output `IO.<name>`, a global variable or a path from the program, for example `GroundFloor.windows[0]`. |
| `items[].state`, `items[].field` | For `commands`: a separate field with the state and its name. |
| `ui` | Any data for the page. The compiler only passes it on. |

## Kinds of groups

The position `n` of an item is counted from zero in the codes, unless stated otherwise.

| `kind` | Items | State | Commands |
| --- | --- | --- | --- |
| `bits` | `bool` | Bit `n` in the field `<group>`, after 32 items `<group>2` and so on | – |
| `lights` | A light with a `state` member or a writable `bool` | Like `bits` | For the n-th item **counted from one**: on `commandBase + n·16 + 1`, off `commandBase + n·16 + 2` |
| `commands` | A component instance | An optional field according to `state` | `commandBase + n·16` to `+ 15`; 0 to 15 is written to `commandMember` |
| `field` | One scalar value in `symbol` | The field `<group>` with the unchanged value | – |

Do not compute the codes by hand. The page should read them from the generated `<name>.web.json`, which also contains the `revision` for checking the [match with the program](/public-a-integrace/#connect-a-client-to-outputs-of-the-same-build). It contains no addresses; those are in the `.pub`.

## Behavior at run time

A command is carried out before the main method of the program, and the command variable is cleared. States are packed at the end of the cycle. Turning a light on writes the state directly, so a repeated command does not toggle the light back.

:::caution[Commands can get lost]
A command has neither a sequence number nor a confirmation. Two writes in quick succession can overwrite each other. Where this matters, use contracts.
:::

## What the compiler checks

That the symbols exist, their types and writability, name conflicts and overlapping code ranges (error [TK5012](/diagnostika-taktu/#tk5012)). Invalid JSON is reported as a project error (error [TK0100](/diagnostika-taktu/#tk0100)). The `commands` group works only with Takt components, not with function blocks from ST.
