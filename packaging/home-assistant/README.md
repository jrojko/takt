# Takt for Home Assistant

[Česky](#česky)

The integration shows the devices of a Takt program in Home Assistant and controls them. It talks to the PLC over the local network.

**Requirements:** Home Assistant (tested with 2026.12) and a PLC running a program that exposes devices.

1. Copy the folder `custom_components/takt` to `/config/custom_components/takt`.
2. Restart Home Assistant.
3. Add the integration **Takt** in **Settings → Devices & services** and enter the address of the PLC.

**Update:** replace the whole folder and restart Home Assistant. Update the integration before you upload a program from a newer compiler.

**Uninstall:** remove the integration in Home Assistant, delete the folder and restart.

The details are in the handbook: <https://takt.rojko.cz/home-assistant/>.

**Use at your own risk.** Takt is an independent project and not a product of Teco a. s. Teco is not responsible for it and does not provide support for it. It is provided as is: to the extent permitted by law, the author gives no warranty, is not liable for damage and is not obliged to provide support. Check and test each program before you upload it to a PLC.

**Licence:** Apache License 2.0 (`LICENSE`, `NOTICE`). Third-party components are in `THIRD-PARTY-NOTICES.md`.

# Česky

Integrace ukáže zařízení z programu v Taktu v Home Assistantu a umožní je ovládat. Komunikuje s PLC po místní síti.

**Potřebuješ:** Home Assistant (testy proběhly s verzí 2026.12) a PLC s programem, který zařízení zveřejňuje.

1. Zkopíruj složku `custom_components/takt` do `/config/custom_components/takt`.
2. Restartuj Home Assistant.
3. V **Nastavení → Zařízení a služby → Přidat integraci** vyber **Takt** a zadej adresu PLC.

**Aktualizace:** nahraď celou složku a restartuj Home Assistant. Integraci aktualizuj dřív, než nahraješ program z novějšího překladače.

**Odinstalace:** odeber integraci v Home Assistantu, smaž složku a restartuj.

Podrobný popis je v příručce: <https://takt.rojko.cz/cs/home-assistant/>.

**Používání na vlastní riziko.** Takt je nezávislý projekt a není produktem firmy Teco a. s. Teco za něj nenese odpovědnost a neposkytuje k němu podporu. Je poskytován tak, jak je: v rozsahu, který dovoluje zákon, autor nedává záruku, neodpovídá za škody a není povinen poskytovat podporu. Každý program před nahráním do PLC zkontroluj a vyzkoušej.

**Licence:** Apache License 2.0 (`LICENSE`, `NOTICE`). Cizí součásti uvádí `THIRD-PARTY-NOTICES.md`.
