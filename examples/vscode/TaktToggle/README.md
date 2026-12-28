# A toggle switch in Takt for the Mosaic simulator

The example for the Foxtrot K contains a [Mosaic group](TaktToggle.mpr), a [Takt project](TaktToggle.taktproj) and two sources listed directly in the `.mak`. On a rising edge of `button`, the program toggles `lamp` and increases `presses`. The counter `DemoCycles` grows with every cycle in the built-in simulator **Mosaic PLC**. [TaktToggle.takt](TaktToggle/TaktToggle/TaktToggle.takt) · [Toggle.takt](TaktToggle/TaktToggle/Toggle.takt)

## Prepare the tools

1. Prepare Mosaic 2026.1, TaktBridge, TaktAutomation and Takt Workbench by [Preparing the simulator](../Simulation/README.md#1-prepare-the-tools). The extension takes the Takt compiler from [takt.automation.json](takt.automation.json) of the example.
2. In the root of the repository, build the tools you need. Then install the newly built Bridge to the test installation of Mosaic with the `TaktAutomation.exe` published here; the extension uses it too. Hooks run only from a folder allowed in `hooks.allowedRoots` (`allow-root`, none by default). Allow only folders with your own projects. If you move the example out of the repository, set the field `run` in [takt.automation.json](takt.automation.json) to the absolute path of the current `takt.exe` and allow the new folder.

```powershell
dotnet build .\TaktCompiler\Takt.slnx
cmd /c .\TaktBridge\build.cmd
dotnet publish .\TaktAutomation\src\TaktAutomation\TaktAutomation.csproj -c Release -o .\TaktAutomation\out\takt-frontend
$automation = (Resolve-Path '.\TaktAutomation\out\takt-frontend\TaktAutomation.exe').Path
& $automation allow-root (Resolve-Path '.\examples\vscode\TaktToggle').Path
```

## Open the project and run it

1. Open [TaktToggle.code-workspace](TaktToggle.code-workspace) in VS Code and confirm Workspace Trust. In the panel **PLC → Projects → TaktToggle.mpr → TaktToggle → Sources**, open `TaktToggle.takt`. In the status bar, use **Run in Simulator**.
2. The extension opens the group in Mosaic. The hook `takt mosaic-frontend` compiles both sources together. Mosaic asks for them through `CompileFile`, and Bridge returns the common xPRO once, when `TaktToggle.takt` is processed. After a successful build, it does a standard upload to the verified simulator with a cold restart and confirms **RUN**. **Ctrl+Shift+B** does a Mosaic build with the same hook.
3. Use **PLC: Show Simulator or PLC State**, or read the symbol `G_DemoCycles` twice with a pause between. The second value must be higher. To stop the run, use **PLC: Stop Simulator (HALT)** or `simulator halt`.

```powershell
$group = (Resolve-Path '.\examples\vscode\TaktToggle\TaktToggle.mpr').Path
& $automation simulator read G_DemoCycles --group $group
Start-Sleep -Seconds 1
& $automation simulator read G_DemoCycles --group $group
& $automation simulator halt --group $group
```

As an experiment, change the call `toggle.Takt(button)` to `toggle.Missing(button)` and run **Run in Simulator** again. The error of the Takt compiler stops the build before Mosaic compiles anything, and it links to the Takt source in the **Problems** panel. To check the saved Takt separately, use **PLC: Check Takt Project**.

In the native mode, all sources selected in the `.taktproj` must lie in the folder of the Mosaic project and be listed in its `.mak`. If Mosaic does not ask for all of them during a build, Bridge does not accept the result and suggests **Build all** in the diagnostic. The PUBLIC mirror and the IEC adapters that the program needs must be listed in the `.mak` as files before the `.takt`; the compiler writes them during the build ([description](../../../docs-web/src/content/docs/nastroje/nastroje-a-mosaic.md#direct-builds-with-taktbridge)).
