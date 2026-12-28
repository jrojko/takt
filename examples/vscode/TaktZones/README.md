# Lighting zones in Takt for the Mosaic simulator

The program controls lights in a hall, a store and a passage. In the automatic mode, the hall and the store light up when somebody is present and it is dark enough. After people leave, they go off with different delays. The passage is controlled only by the illuminance. The service mode turns on all zones.

- [Zones.takt](TaktZones/TaktZones/Zones.takt) shows the namespace `Lighting`, enums, a configuration struct and a state machine. Two components implement the interface `IZone`. `LightingGroup` serves them through an array of references and `foreach`. The configuration comes in through `in`, the light output is connected through `out`.
- [Demo.takt](TaktZones/TaktZones/Demo.takt) connects the components, generates the inputs from a structured array of scenarios and compares the results with what is expected. The example works without physical inputs and outputs.

## Running it

Use the same tools and settings as for the [toggle example](../TaktToggle/README.md). From the root of the repository, allow the folder of the example for hooks (unless a parent folder is already allowed). The commands assume the standard output of the TaktAutomation publish script.

```powershell
$automation = (Resolve-Path '.\TaktAutomation\out\publish\TaktAutomation.exe').Path
& $automation allow-root (Resolve-Path '.\examples\vscode\TaktZones').Path
```

Open [TaktZones.code-workspace](TaktZones.code-workspace) in VS Code and run **PLC: Run in Simulator**. Under **PLC → Projects → TaktZones.mpr → TaktZones → Sources**, you will see both `.takt` sources. **Ctrl+Shift+B** only builds. Bridge uses one common output of the Takt compiler for both sources.

## What to watch in the simulator

`G_LastStep` shows the last evaluated step. In the mask `G_LightMask`, the hall has the value 1, the store 2 and the passage 4. The state of the individual lights can be watched in `G_HallOn`, `G_StoreOn` and `G_GuideOn`.

| Step | Simulated situation | Lit zones | Mask |
| --- | --- | --- | ---: |
| 1 | Off | none | 0 |
| 2 | Dark, somebody in the hall and in the store | hall, store, passage | 7 |
| 3 | People leave, the delay starts | hall, store, passage | 7 |
| 4 | The store goes off | hall, passage | 5 |
| 5 | The hall goes off | passage | 4 |
| 6 | Illuminance 70 lx, somebody in both zones | hall | 1 |
| 7 | Service mode | hall, store, passage | 7 |
| 8 | Automatic mode in bright light | none | 0 |

The scenario runs in a loop and every step takes 250 PLC cycles. After every pass, `G_CompletedRuns` grows. `G_Mismatches` should stay zero.

```powershell
$group = (Resolve-Path '.\examples\vscode\TaktZones\TaktZones.mpr').Path
& $automation simulator read G_LastStep G_LightMask G_ExpectedMask G_CompletedRuns G_Mismatches --group $group
```
