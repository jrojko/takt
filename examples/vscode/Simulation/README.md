# First build and run of a Foxtrot in VS Code

The example `Simulation` is a self-contained project for the built-in K-series simulator in Mosaic 2026.1. Every program cycle increases the variable `DemoCount`. The whole program is in the file [lib.ST](Simulation/Simulation/lib.ST); it needs no external libraries and no physical PLC.

## 1. Prepare the tools

Use Windows, VS Code 1.100+, Mosaic 2026.1, TaktAutomation and TaktBridge. TaktAutomation needs the **.NET 10 Runtime x64**. Work with an installation of Mosaic intended for the simulator. Run Mosaic and VS Code under the same account without elevated rights.

1. Install `takt-workbench-<version>.vsix` with the command **Extensions: Install from VSIX…** in VS Code. The package can be made from the root of the repository with `npm ci` and `npm run package`. The example uses only ST, so the Takt compiler is not needed.
2. Close the test Mosaic. From the root of the repository, install Bridge to the test installation. Change `$mosaic` to the actual path of your folder with `Mosaic.exe`.

   ```powershell
   $automation = (Resolve-Path '.\TaktAutomation\out\publish\TaktAutomation.exe').Path
   $bridge = (Resolve-Path '.\TaktBridge\out\Release\TaktBridge.dll').Path
   $mosaic = 'C:\Program Files (x86)\Teco\Mosaic 2026.1\Application'
   & $automation bridge install --mosaic $mosaic --dll $bridge
   & $automation bridge status --mosaic $mosaic
   ```

3. The extension finds Mosaic and TaktAutomation by this installation. For a Mosaic outside `Program Files`, open **Preferences: Open User Settings (JSON)** and add the path. In JSON, a backslash is written twice.

   ```json
   {
     "taktWorkbench.mosaic.path": "D:\\Test\\Mosaic 2026.1\\Application"
   }
   ```

## 2. Build and run the example

If you want a new main window of Mosaic on a secondary monitor, enter `secondary` or `2` in the setting `taktWorkbench.mosaic.startupMonitor`. The value `primary` or `1` selects the primary monitor. The extension has its own order: the primary monitor first, then the others from left to right and, at the same horizontal position, from top to bottom. For an exact choice, you can also enter a name such as `DISPLAY162`. To find the names in PowerShell, run `Add-Type -AssemblyName System.Windows.Forms` and then `[System.Windows.Forms.Screen]::AllScreens | Select-Object DeviceName, Primary, Bounds`. If the monitor is missing, Mosaic finishes starting in its usual place and writes a message to **PLC: Show Output**.

1. Open [Simulation.code-workspace](Simulation.code-workspace) in VS Code and confirm Workspace Trust. For changes of your own, you can first copy the whole folder `Simulation` to a working folder.
2. In the **PLC** panel, expand `Simulation.mpr → Simulation → Sources` and open `lib.ST`.
3. In the status bar, choose **Build** to build the project, or **Run in Simulator** to build it and run it in the simulator. **Build** can also be started with **Ctrl+Shift+B**. **PLC: Open in Mosaic** only opens it. All the commands start Mosaic and open the example when needed. In a new instance, the automation handles the known startup windows by itself.
4. Errors are in the **Problems** panel, the result of the build in the terminal of the task. **PLC: Show Output** shows the details of the build, the connection, the upload and the confirmed state `RUN`. If Mosaic waits for you, the extension asks Windows to bring the dialog to the front. When the command ends, the original VS Code window returns above Mosaic. Mosaic stays open with the same size and position.

The command uses the standard full upload and a cold restart. The values in the simulator start again from their initial state. You can change `cycles := cycles + 1;` to `cycles := cycles + 2;` and run the same command again. Edit the example in VS Code. During a build, the saved changes of the sources are loaded from the disk into the Mosaic editor.

## 3. Check the value and stop the run

**PLC: Show Simulator or PLC State** shows the state. In the PowerShell window where the variable `$automation` is set, you can read the value twice with a pause between. First enter the right path to `Simulation.mpr`.

```powershell
$group = (Resolve-Path 'C:\Takt\examples\vscode\Simulation\Simulation.mpr').Path
& $automation simulator read DemoCount --group $group
Start-Sleep -Seconds 1
& $automation simulator read DemoCount --group $group
& $automation simulator halt --group $group
```

The second value should be higher. **PLC: Stop Simulator (HALT)** does the same. If the operation is still running in Mosaic and the CLI reports that waiting has timed out, the message gives an ID. Check the state with `& $automation simulator status --group $group --operation <ID>`, with the ID filled in. After the timeout, the operation can keep running, so do not start it again until you know the result.

If the status bar does not show **Run in Simulator**, check the active project, the trust of the workspace and the **Tools** view. Then run **PLC: Refresh Projects and Tools**. For an initialization error, use `& $automation doctor --mosaic $mosaic --group $group`. The upload requires a simulator configuration in the project and a check of its identity by the backend. Next steps: [VS Code](../../../docs-web/src/content/docs/nastroje/vscode.md#when-it-does-not-work).
