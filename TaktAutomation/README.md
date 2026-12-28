# TaktAutomation

A Windows program that controls Mosaic from outside: it opens a project, builds it, uploads it to the simulator or an allowed PLC and lists the errors. It also contains the installer of the [TaktBridge](../TaktBridge/README.md) plugin and an MCP server for agents. It needs .NET 10 Runtime x64.

| I want | Where |
| --- | --- |
| To install the tool and the plugin, to compile Takt in Mosaic | [TaktBridge and TaktAutomation](../docs-web/src/content/docs/nastroje/takt-automation.md) |
| To find a command, a setting or an exit code | [Commands](../docs-web/src/content/docs/nastroje/takt-automation.md#commands) |
| To connect an agent | [Tools for agents (MCP)](../docs-web/src/content/docs/nastroje/takt-automation.md#tools-for-agents-mcp), [examples](../examples/automation/README.md) |
| To change the program | [internals](../docs/developers/takt-automation.md) |

```powershell
TaktAutomation.exe doctor
```

The `doctor` command checks the installation and the settings. `TaktAutomation.exe` without parameters lists all commands.
