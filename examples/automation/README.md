# Sample settings for TaktAutomation

Copy the files to the places given below and change the path to `TaktAutomation.exe` in them.

| File | Where it belongs | Purpose |
| --- | --- | --- |
| [`vscode/README.md`](../vscode/README.md) | — | a build from VS Code through the extension [Takt Workbench](../../TaktWorkbench/README.md), errors in the Problems panel |
| [`vscode/tasks.json`](../vscode/tasks.json) | `<folder with the .mpr group>\.vscode\tasks.json` | a minimal task over the CLI with a `problemMatcher`, for an environment without the extension |
| [`vscode/mcp.json`](../vscode/mcp.json) | `<folder>\.vscode\mcp.json` | an MCP server for an agent in VS Code (Copilot Chat, Agent mode) |
| [`claude-code/.mcp.json`](claude-code/.mcp.json) | the root of the project Claude Code works with | an MCP server for Claude Code (project configuration) |
| [`settings.json`](settings.json) | `%LOCALAPPDATA%\TaktAutomation\settings.json` | user settings including `mcp.allowedRoots` |

The handbook describes the tools, results and rules in [Tools for agents (MCP)](../../docs-web/src/content/docs/nastroje/takt-automation.md#tools-for-agents-mcp) and the procedure with a simulator in [Simulator](../../docs-web/src/content/docs/nastroje/takt-automation.md#simulator).

## Claude Code

Copy [`claude-code/.mcp.json`](claude-code/.mcp.json) to the root of the project (on first use, Claude Code asks you to
approve the project server). Alternatively, for one user:

```powershell
claude mcp add mosaic -- C:\Takt\TaktAutomation\out\publish\TaktAutomation.exe mcp
```

## VS Code

Copy [`vscode/mcp.json`](../vscode/mcp.json) to `.vscode\mcp.json` of the working folder. The server starts from the view
MCP Servers or when a tool is first used in Chat (Agent mode).

## Allowing changes

In `%LOCALAPPDATA%\TaktAutomation\settings.json`, add the folder with your projects (sample [`settings.json`](settings.json)):

```json
{ "schemaVersion": 1, "mcp": { "allowedRoots": ["C:\\Projects"] } }
```

The path must be absolute. The group `C:\Projects\K\K_group.mpr` is allowed, `C:\Projects2\…` is not.
