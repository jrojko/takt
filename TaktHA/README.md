# Takt for Home Assistant

The integration `takt` shows devices from a Takt program in Home Assistant and lets you control them. It downloads the list of devices directly from the PLC and communicates over the local network.

1. Copy `custom_components/takt` to `/config/custom_components/takt` and restart Home Assistant.
2. In **Settings → Devices & services → Add integration** choose **Takt** and enter the address of the PLC.

| I want | Where |
| --- | --- |
| To go through the whole procedure from the program | [Devices in Home Assistant](../docs-web/src/content/docs/navody/home-assistant-v-praxi.md) |
| Settings, writing values, versions and limits | [Home Assistant integration](../docs-web/src/content/docs/nastroje/home-assistant.md) |
| To change the integration and run the tests | [internals](../docs/developers/home-assistant.md) |
