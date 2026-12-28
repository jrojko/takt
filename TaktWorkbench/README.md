# Takt Workbench

Development of programs for Tecomat Foxtrot PLCs in VS Code: Mosaic projects, Structured Text, xPRO and the [Takt](https://takt.rojko.cz/) language.

- The tree of `.mpr` groups with the central unit, sources and libraries; several projects in one workspace
- Build, run in the simulator and upload to an allowed real PLC after your confirmation
- Structured Text with an outline, **Go to Definition**, completion and formatting; highlighting of xPRO
- Takt with errors while you type, completion, checks and a dependency graph
- Each error once in **Problems**, no matter which tool reports it

If you do not use Takt, you do not need its compiler. Without Mosaic you can still browse, edit and check Takt.

## Getting started

1. Install the package with **Extensions: Install from VSIX…**. VS Code 1.100 or newer is needed.
2. For builds install Mosaic and [TaktAutomation with TaktBridge](https://takt.rojko.cz/takt-automation/), for Takt [the compiler](https://takt.rojko.cz/instalace-nastroju/).
3. Open the folder with your project, trust it and use **Build** in the status bar.

The tools are found by themselves. The **Tools** view of the **PLC** panel shows which ones are used. The [handbook](https://takt.rojko.cz/vscode/) describes commands, settings, the upload to a PLC and troubleshooting.

The extension is under the Apache License 2.0; the file `THIRD-PARTY-NOTICES.md` in it lists third-party components.

**Use at your own risk.** Takt Workbench is an independent project and not a product of Teco a. s. Mosaic, Tecomat and Foxtrot are its names. Teco is not responsible for it and does not provide support for it. It is provided as is: to the extent permitted by law, the author gives no warranty, is not liable for damage and is not obliged to provide support. Check and test each program before you upload it to a PLC.

## Česky

Vývoj programů pro PLC Tecomat Foxtrot ve VS Code: projekty Mosaicu, Structured Text, xPRO a jazyk [Takt](https://takt.rojko.cz/cs/).

- Strom skupin `.mpr` s centrální jednotkou, zdroji a knihovnami; víc projektů v jednom pracovním prostoru
- Sestavení, spuštění v simulátoru a po tvém potvrzení nahrání do povoleného skutečného PLC
- Structured Text s osnovou, příkazem **Go to Definition**, doplňováním a formátováním; zvýraznění xPRO
- Takt s chybami při psaní, doplňováním, kontrolou a grafem závislostí
- Každá chyba je v panelu **Problems** jednou, ať ji hlásí kterýkoli nástroj

Pokud Takt nepoužíváš, jeho překladač nepotřebuješ. I bez Mosaicu můžeš procházet projekty, upravovat a kontrolovat Takt.

### Začínáme

1. Nainstaluj balíček příkazem **Extensions: Install from VSIX…**. Potřebuješ VS Code 1.100 nebo novější.
2. Pro sestavení nainstaluj Mosaic a [TaktAutomation s TaktBridge](https://takt.rojko.cz/cs/takt-automation/), pro Takt [překladač](https://takt.rojko.cz/cs/instalace-nastroju/).
3. Otevři složku s projektem, potvrď, že jí důvěřuješ, a ve stavovém řádku použij **Sestavit**.

Nástroje se najdou samy. Které se používají, ukazuje pohled **Nástroje** v panelu **PLC**. Příkazy, nastavení, nahrání do PLC a řešení potíží popisuje [příručka](https://takt.rojko.cz/cs/vscode/).

Rozšíření má licenci Apache License 2.0; cizí součásti uvádí přiložený soubor `THIRD-PARTY-NOTICES.md`.

**Používání na vlastní riziko.** Takt Workbench je nezávislý projekt a není produktem firmy Teco a. s. Mosaic, Tecomat a Foxtrot jsou její označení. Teco za něj nenese odpovědnost a neposkytuje k němu podporu. Je poskytován tak, jak je: v rozsahu, který dovoluje zákon, autor nedává záruku, neodpovídá za škody a není povinen poskytovat podporu. Každý program před nahráním do PLC zkontroluj a vyzkoušej.
