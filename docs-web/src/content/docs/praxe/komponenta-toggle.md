---
title: Your own Toggle component
slug: komponenta-toggle
description: A rising edge, instance state and declarative port bindings in a small project you can test.
sidebar: { order: 12 }
related: [prvni-projekt, komponenty-a-porty, konfigurace-programu, diagnostika-taktu]
diagnostics: [TK3001]
sources: [examples/01-toggle/Toggle.takt, examples/01-toggle/Toggle.taktproj, TaktCompiler/tests/verify/Toggle.takt]
---

In the [first project](/prvni-projekt/), pressing a button toggles one lamp. A second lamp would mean copying the condition and renaming the variables in it. So move the toggling into a `Toggle` component: it remembers the state, counts presses, and only when an instance is created does it learn which button and which lamp it serves.

## Wiring and state

1. `Toggle` has a port `in bool input` for reading and a port `out bool output`, through which it can write to the bound variable.
2. `previous` holds the state of the input from the previous cycle. The condition `input && !previous` recognizes the transition `false → true`. Then `state` changes its value and `count` increases. The built-in `rising(input)` does the same; the comparison is spelled out here to show what the instance remembers.
3. `Toggle toggle = { input = button, output = lamp }` does not copy two Booleans once and for all. It connects the ports of the instance to the global variables. You can replace this pair without changing the code of the component.
4. The PLC runs the cycle of the root program. The call `toggle.Takt()` in it is **explicit**. The PLC takes no notice of the same name in the component by itself.

```takt source=examples/01-toggle/Toggle.takt
```

The component uses its own state between passes of the cycle. This does not by itself mean that the state is retained after a restart. Two instances of the same type have separate state; only their declared bindings determine which signals they read and change.

## Building and checking

Download the [source Toggle.takt](/generated/examples/Toggle.takt.txt) and the [project Toggle.taktproj](/generated/examples/Toggle.taktproj.txt) into a new folder. Remove the final `.txt` from the text copies after downloading. If you saved both projects next to each other, the editor may offer a choice when you start a check. Run:

```powershell
takt check Toggle.taktproj
takt build Toggle.taktproj
```

`out/Toggle.files` lists a single source, `Toggle.mos`. Use the procedure from the [first project](/prvni-projekt/#4-build-and-try-it-in-mosaic), but in a separate test project or as a replacement of the original `.mos`. Do not add both sources at once: each contains its own main cycle.

After a fresh start of the simulator, try this sequence. Between the steps, wait until the PLC has run a cycle.

| Step | `G_button` | `G_lamp` | `G_presses` |
|---|---:|---:|---:|
| Initial state | `false` | `false` | 0 |
| First press | `true` | `true` | 1 |
| Button held | `true` | `true` | 1 |
| Release | `false` | `true` | 1 |
| Second press | `true` | `false` | 2 |

> **Try the type check:** in a copy, delete `output = lamp` from the initializer and run `takt check` again. The compiler rejects an instance with an unbound port (error [TK3001](/diagnostika-taktu/#tk3001)). You can use one component type in several places, but every instance must have its own valid wiring.

Next step: [details about ports](/typovane-porty-a-io/) or [working in the editor and debugging](/vscode/).
