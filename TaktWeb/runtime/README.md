# Takt web runtime

Scripts that render the pages from the [Web Designer](../designer/README.md) in a browser, read values from the PLC and send commands. `takt mosaic-verify` packs them with the web of the project during a build.

| I want | Where |
| --- | --- |
| To get the web to the PLC | [Your own web on the PLC](../../docs-web/src/content/docs/navody/web-na-plc.md) |
| Page elements, expressions and the format of the files | [Web elements and files](../../docs-web/src/content/docs/nastroje/web-runtime.md) |
| To change the runtime | [internals](../../docs/developers/web-runtime.md) |

After you change files in this folder, run `node TaktWeb/runtime/build-runtime.mjs` and build the compiler again.
