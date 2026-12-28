# Mosaic projects in VS Code

For a first build, upload and run in the simulator, use the [Simulation example](Simulation/README.md).

[Takt toggle](TaktToggle/README.md) shows how to build Takt, upload it and run it in the simulator.
[Lighting zones in Takt](TaktZones/README.md) continue from it with an interface, an array of references to components and a state machine.

The recommended way is the extension [Takt Workbench](../../TaktWorkbench/README.md): open the folder of an example and use **Build** or
**Run in Simulator** in the status bar. Errors are in the **Problems** panel. No `tasks.json` is needed; the examples have one only so that
Ctrl+Shift+B builds the project without a choice. The [handbook](../../docs-web/src/content/docs/nastroje/vscode.md) describes the use.

## A task without the extension

[`tasks.json`](tasks.json) is a minimal task over the same CLI for an environment without the extension. Copy it to
`<folder with the group>\.vscode\tasks.json`, change `command` and press Ctrl+Shift+B. With several instances of Mosaic, add the selection
`"--group", "${workspaceFolder}\\K_group.mpr"` to `args`. The exit code of the task is the exit code of the CLI (0 success, 4 compile error,
5 rejected by a hook, 6 integration error, 10 Mosaic is waiting for the user).

The `problemMatcher` reads lines of the human CLI output in the form `[source] file(line[,column]): severity [code]: message`:

```text
  [hook] C:\Projects\K\K_group\K_D2_TON\src\main.takt(12,5): error T0102: Unknown symbol 'x'
```

A diagnostic without a file (for example `[hook] error: …`) is not in Problems, only in the output of the task.

## MCP in VS Code

[`mcp.json`](mcp.json) registers `TaktAutomation.exe mcp` for an agent in VS Code (copy it to `.vscode\mcp.json`).
Takt Workbench does not register an MCP server by itself.
