---
title: How the PLC accepts commands from the web and Home Assistant
slug: export-povely-a-klienti
description: Passing and acknowledging a command, reading the state after a change and rules for custom clients.
sidebar: { order: 247 }
related: [export-web-a-ha, export-rozlozeni-a-konfigurace, spolecny-export-v-praxi]
implementation: [exporty-a-webove-prehledy]
sources: [TaktCompiler/src/Takt.Compiler/IR/IrLowering.Commands.cs, TaktCompiler/src/Takt.Compiler/Exports/ExportCatalog.cs, TaktCompiler/docs/export-catalog.md]
---

An ordinary command that just assigns a value is written by both the web and Home Assistant [directly to the variable](/kontrakty-entit/#direct-writes-from-the-web-and-home-assistant). This chapter describes the path through a mailbox. It is used by computations, conditions, calls, members with `[Checked]`, groups and devices with the older profiles.

On this path, the client does not overwrite the value from which the state is displayed. It sends a **command** to the PLC: a request to change a property with `[Control]` or to call a method with `[Command]`. The PLC checks it and executes the corresponding setter or method. For a blind, it can acknowledge the acceptance of a target position before the drive gets there.

## Passing and acknowledging a command

In `TaktCommand`, the PLC keeps a dedicated mailbox for Home Assistant and, by default, two mailboxes for the web. The project
setting `commands.webMailboxes` determines their number from one to six. The addresses and command IDs apply to the current
build. `TKBIND.JS` lists the mailboxes in `commands.mailboxes`, and `commands.protocol` has the value 2. The HA catalog
describes its own mailbox in `mailbox` with `protocol = 2`.

| Field | Use |
| --- | --- |
| `claim`, `owner` | The web writes a random nonzero token to a free mailbox. As soon as the PLC returns it in `owner`, the client may use the mailbox for one command within three seconds. |
| `boot`, `ticket` | The PLC provides the identifier of its run and the number of the expected request. After processing or after the reservation expires, it changes `ticket`. |
| `epoch`, `grant`, `token` | The client takes over `boot` and `ticket` and attaches the token. HA creates a token for its command without a reservation. |
| `rev`, `cmd`, `arg1 … argN` | The client writes the revision of the program, the ID of the command and at most six non-text arguments. |
| `seq` | The sequence number of the command is `ack + 1`. The value 65535 is followed by 1. |
| `ack`, `ackTicket`, `ackToken`, `result` | The PLC writes the sequence number, the number and the token of the processed request and its result. The client verifies all three identity fields as well as `boot`. |

After the reservation, the web writes the fields from `epoch` to `seq` with one POST to `TKCMD.XML`. HA writes the same range with one
EPSNET transfer. The PLC verifies the identity, revision, ID and arguments before execution. After processing, it releases the reservation,
clears the input fields and sets the arguments to `NaN`. A late input with an old identity does not overwrite the acknowledgment.

| `result` | Meaning |
| ---: | --- |
| 0 | No command has been processed since the start of the PLC. |
| 1 | Command accepted, setter or method called. |
| 2 | The command belongs to another build. |
| 3 | Unknown ID or a command of an instance that is not selected for this client. |
| 4 | A needed argument is missing or is not a finite number. |
| 5 | An argument is outside `Min`/`Max` of the property or outside the range of the type. |
| 6 | An argument for an integer or `bool` has a fractional part. |

If both HA and the web send a command in the same cycle, the PLC serves HA first and then the web in the order of the mailboxes.
A write of the same property from both channels therefore ends with the value from the web.

:::caution[After sending, wait for the acknowledgment of the same request]
After the loss of an acknowledgment, the command may already have been executed in the PLC. In that case, the client reports an uncertain result
and does not repeat the command automatically.
:::

## Reading the state after a command and after a restart

After a command is acknowledged, it makes sense to read the state at once, even if the [change mark](/export-rozlozeni-a-konfigurace/#segments-and-refreshing-data) has not changed. A direct reading through EPSNET can already return the new value. Until the segment is refreshed, the web server can return its earlier response, so the acknowledgment alone does not guarantee fresh data.

The transfer values are not retentive: after a restart, they are based on the state of the program after initialization. The revision does not change with a restart. The mailboxes are emptied and the identifier of the run is derived from the PLC clock. The possibility of the same identifier when time repeats has to be taken into account. After the connection is restored, the client loads the values again and does not use the earlier mark.

## Command for the position and tilt of a blind

`set_position(position[, tilt])` asks for the position and possibly the angle of the slats to be set. A separate property `[Control("tilt")]` allows Home Assistant to change the angle without giving a position. If a blind has only a two-parameter `set_position`, the integration also passes the position just read when the angle changes. If the method uses this position as a new target, it can stop a movement in progress.

## A custom web page or client

The web page loads the bindings from `TKBIND.JS` (`window.TaktExport`) and the values from the data XML templates. Before decoding values or writing a command, it must verify that it uses the bindings for the current build of the PLC. In the XML, the field `TaktRevision` has a name derived from its address; if the page does not find it by its bindings, it treats this in the same way as a different revision. Otherwise, it could read or write at wrong addresses.

For sending, it uses POST to `TKCMD.XML` with the type `application/x-www-form-urlencoded`. The names and values of the fields are encoded separately and separated by the character `&`, and numbers have a decimal point. The client has only one request in progress in one mailbox and waits for the acknowledgment before the next one.

For Home Assistant, the TaktHA integration is ready to use. A custom EPSNET client is based on the current `entities.json` version 2 and on the description in `TaktCompiler/docs/export-catalog.md`. The [practical guide](/spolecny-export-v-praxi/) shows how to connect both interfaces.

:::caution[The mailbox does not protect the whole PLC memory]
The command handling checks only the requests that actually come through the mailbox. A signed-in user of the web server can also have access to addresses that the page does not offer. Restrict access to the PLC by accounts in the Mosaic project and by the network; do not expose the communication interfaces of the PLC directly to the internet.
:::
