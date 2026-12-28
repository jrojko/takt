# Takt Web Designer

A graphical editor of web pages for Foxtrot PLCs. It opens a `.taktproj` project, offers the devices from the program and saves the pages next to it. It runs on your computer and is not installed in the PLC.

```powershell
node TaktWeb/designer/server.mjs --project C:\Projects\House
```

On Windows a double click on `start-designer.bat` is enough; `stop-designer.bat` stops the server. Their messages are in Czech when the environment variable `TAKT_DESIGNER_LANGUAGE` is `cs`. It needs Node.js 20 or newer.

| I want | Where |
| --- | --- |
| To create a first page and get it to the PLC | [Your own web on the PLC](../../docs-web/src/content/docs/navody/web-na-plc.md) |
| Controls, options and limits | [Web Designer](../../docs-web/src/content/docs/nastroje/web-designer.md) |
| To change the Designer | [internals](../../docs/developers/web-designer.md) |
