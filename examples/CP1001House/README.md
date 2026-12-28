# Takt house on a CP-1001

The example simulates a living room, a bedroom, a hall and a terrace. The program in the PLC processes all values and commands. The project has no physical inputs or outputs assigned.

| Area | What can be tried |
| --- | --- |
| Lighting | Two dimmable ceiling lights, a light in the hall and on the terrace, and a group command for all four lights. |
| Blinds | Opening, closing, stopping and setting the position 0–100 %. They move by 5 % every 200 ms. In strong wind, both blinds go up and the PLC blocks closing them. |
| Heating | Two thermostats with a setting of 16–24 °C, the modes heating or off, and an indication of active heating. The temperature depends on the outdoor temperature, the sun and the position of the blind. |
| Measurements | Simulated outdoor temperature, illuminance and wind. Every second, the PLC calculates the power of lighting and heating and adds up the consumption in kWh since the program started. |

## Project and deployment

1. Build [TaktHouse.taktproj](TaktHouse.taktproj) for the target `L` with `takt build TaktHouse.taktproj --target L`. Add the generated `TaktHouse.public.st` and `TaktHouse.mos` in this order to a test CP-1001 project in Mosaic and run **Build all**.
2. Run `takt mosaic-verify TaktHouse.taktproj --map <map-of-the-Mosaic-project>`. Use the map of the program just built. The addresses of the segments and of the command mailboxes must match the actual build.
3. In Takt Web Designer, open [TaktHouse.taktproj](TaktHouse.taktproj). The web project is in [web/site.json](web/site.json), the pages in `web/pages`. After saving, run the following command from the root of the repository.

   ```powershell
   node TaktWeb/runtime/pack-foxtrot-l.mjs examples/CP1001House/web examples/CP1001House/out/packed
   ```

4. In `SendRoot/WWW` of the Mosaic project, put the package from `out/packed` and the files from `out/www` next to each other. Copy `out/entities.json` to `SendRoot/TAKT` under the name `ENTITIES.JSN`. Turn on the automatic transfer of files when the program is written to the PLC, and switch the CP-1001 to RUN.
5. On the web of the PLC, open `TKLIVE.HTM`. If the web requires signing in, use an authorized account of the PLC. In the integration settings of Home Assistant, add **Takt** with the address of the test PLC. Leave the port `61682` and the station `1` unchanged. The integration gets the catalog directly from the PLC.

Details about the generated files are in the [documentation of the export catalog](../../TaktCompiler/docs/export-catalog.md) and in the [documentation of the web runtime](../../TaktWeb/runtime/README.md).

For the same overview in another instance of Home Assistant, use [home-assistant.json](home-assistant.json) as the configuration of a new dashboard in the raw configuration editor. If HA assigned other entity identifiers, change the references in the cards and the targets of the commands for all lights. HA forms the identifiers from the names of the area, the device and the entity; an installation that already had the example with its earlier Czech names keeps the old ones.

## Integration test

Run the test on the local L-series simulator from the root of the repository. It requires Mosaic with the tools listed in the test script.

```powershell
TaktCompiler/tests/Integration/Run-Integration.ps1 `
  -Project examples/CP1001House/TaktHouse.taktproj -Target L `
  -Test TaktCompiler/tests/Integration/test_takt_house.py -Plc 127.0.0.1:61682
```

On a test CP-1001, the same test is available with the option `--physical`. It checks that the catalog in the PLC exactly matches the verified `entities.json` from the given output folder. The test changes simulated values and restores the settings of the controlled devices when it ends.

```powershell
python TaktCompiler/tests/Integration/test_takt_house.py 192.0.2.22:61682 <folder-with-entities.json> --physical
```
