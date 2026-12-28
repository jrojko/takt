# Deploying contracts on a CP‑1001

`ContractDemo.taktproj` shows reads and commands for lights, blinds, thermostats, time values and the custom contract `WaterTank`. The example changes values inside the PLC. To run it on a physical CP‑1001, use the configuration of your own Mosaic project for the **L** series and a connection to the right test PLC.

## Build and transfer in Mosaic

1. Add the source `ContractDemo.takt` and the contract libraries listed in the [example project](ContractDemo.taktproj). In the `.taktproj` for the CP‑1001, set `target` to `L` and the path `mosaicProject` to the folder of your Mosaic project. In `export`, add `"webDirectory": "SendRoot/WWW"` and `"haDirectory": "SendRoot/TAKT"`. The paths are relative to the `.taktproj`. For `DateTime`, set `homeAssistant.plcTimeZone` to the time zone of the PLC, for example `Europe/Prague`.
2. With TaktBridge, use **Build all**. For a manual build, run `takt build Project.taktproj --target L`, add the generated sources to the Mosaic project in the order given by `<name>.files` and build it. Then run `takt mosaic-verify Project.taktproj --map <Mosaic-map>`; if you used `-o` for the build, pass the same output folder. Continue after the map has been checked successfully.
3. Check `ENTITIES.JSN` in `SendRoot/TAKT`. `VAR.PUB` is needed if the catalog also contains older entities with addresses from `.pub`. `SendRoot/WWW` holds the generated `TKBIND.JS`, `TKD*.XML`, `TKCMD.XML` and possibly `TKDATA.XML`. Thanks to the entry `"web": "web"`, `mosaic-verify` also packs the web pages there (`TKLIVE.HTM` and others).

4. In Mosaic, turn on the automatic transfer of `SendRoot` (`autofiletransfer=1`). If the project sends `.pub`, `.pux` or `.exp`, set a name for sending of at most eight characters. Upload the program and the files of the same build to the CP‑1001 and check the RUN mode. After an update, check that the catalog in `//TAKT/ENTITIES.JSN` and the bindings in `//WWW/TKBIND.JS` really reached the PLC too.
5. Open `TKLIVE.HTM` on the PLC. If the web of the PLC requires signing in, use an account from WebMaker. Try the button **Set the limit to 25** and wait until the PLC confirms it and the new value is read.

## Connecting Home Assistant

1. Copy `TaktHA/custom_components/takt` to `custom_components` in the HA configuration folder and restart Home Assistant so that it loads the new code.
2. In **Settings → Devices & services → Add integration → Takt**, enter the IP address of the CP‑1001. The defaults are UDP port `61682`, station `1` and a reading interval of `5 s`. The integration downloads `//TAKT/ENTITIES.JSN` over EPSNET and compares the revision with the running program.
3. In the **ContractDemo** entry, check that the entities are available and look at the attribute `catalog_revision`. Change the numeric limit in HA and check that it appears on the web. Then change the limit on the web and watch HA take over the new value.

If the same PLC is already used by the test entry **Export pilot** with an older catalog, disable that entry before loading the `ContractDemo` example. Disabling keeps its settings in the HA registry.
