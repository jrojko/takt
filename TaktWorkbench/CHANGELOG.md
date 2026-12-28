# Changes

## 0.1.0 (not released)

The first version.

- One set of commands, settings and tasks for Mosaic projects, Takt in Mosaic and Takt alone. The project and its target are recognized by the files.
- Mosaic, TaktAutomation and the Takt compiler are found without settings. The **Tools** view shows them.
- Upload to a real PLC through TaktAutomation, with a check of the PLC and a confirmation of the address, program and restart.
- Stop and start of the program in the simulator and, after a confirmation, in a real PLC.
- A build of Foxtrot 2 projects with MosaicL when TaktAutomation is not installed.
- Structured Text: outline, **Go to Definition**, hover, completion, formatting of keywords. Highlighting of xPRO.
- A warning and a quick fix for sources that Mosaic would read wrong (LF line endings, UTF-8 without a byte order mark). Files in Windows-1250 open in the right encoding.
- The publisher is `takt-lang` and the licence Apache 2.0.
- One message for one error no matter how many tools report it. A fixed error of the last build disappears without a new build.
- Czech translation.
