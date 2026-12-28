# TaktAutomation and TaktBridge

[Česky](#česky)

Control of Mosaic from the command line, VS Code and MCP, and a plugin that lets Mosaic build `.takt` sources.

**Requirements:** Windows x64, [.NET 10 Runtime x64](https://dotnet.microsoft.com/download/dotnet/10.0), Mosaic 2026.1(3). The installer refuses other versions of Mosaic.

## Installation

1. Unpack the archive into a permanent folder, for example `C:\Tools\TaktAutomation`. Bridge remembers its path.
2. Close Mosaic and install the plugin:

   ```powershell
   .\TaktAutomation.exe bridge install --mosaic "C:\Program Files (x86)\Teco\Mosaic 2026.1\Application"
   ```

3. Allow the folder with your projects. Every project in it may run a program during a build, so do not put files of others there.

   ```powershell
   .\TaktAutomation.exe allow-root C:\Projects
   ```

4. Check the result. Exit code 0 means that everything is in order.

   ```powershell
   .\TaktAutomation.exe doctor --mosaic "C:\Program Files (x86)\Teco\Mosaic 2026.1\Application"
   ```

**Update:** close Mosaic, replace both files in the same folder and repeat step 2. The EXE and the DLL belong together.

**Uninstall:** `.\TaktAutomation.exe bridge uninstall --mosaic <folder>`. The settings stay in `%LOCALAPPDATA%\TaktAutomation`.

The details are in the handbook: <https://takt.rojko.cz/takt-automation/>.

**Use at your own risk.** Takt is an independent project and not a product of Teco a. s. Teco is not responsible for it and does not provide support for it. It is provided as is: to the extent permitted by law, the author gives no warranty, is not liable for damage and is not obliged to provide support. Check and test each program before you upload it to a PLC.

**Licence:** Apache License 2.0 (`LICENSE`, `NOTICE`). Third-party components are in `THIRD-PARTY-NOTICES.md`.

# Česky

Ovládání Mosaicu z příkazové řádky, z VS Code a přes MCP a plugin, se kterým Mosaic překládá zdroje `.takt`.

**Potřebuješ:** Windows x64, [.NET 10 Runtime x64](https://dotnet.microsoft.com/download/dotnet/10.0), Mosaic 2026.1(3). Jinou verzi Mosaicu instalátor odmítne.

## Instalace

1. Rozbal archiv do trvalé složky, například `C:\Tools\TaktAutomation`. Bridge si pamatuje její cestu.
2. Zavři Mosaic a nainstaluj plugin:

   ```powershell
   .\TaktAutomation.exe bridge install --mosaic "C:\Program Files (x86)\Teco\Mosaic 2026.1\Application"
   ```

3. Povol složku se svými projekty. Každý projekt v ní může při překladu spustit program, proto do ní nedávej cizí soubory.

   ```powershell
   .\TaktAutomation.exe allow-root C:\Projekty
   ```

4. Ověř výsledek. Kód 0 znamená, že je vše v pořádku.

   ```powershell
   .\TaktAutomation.exe doctor --mosaic "C:\Program Files (x86)\Teco\Mosaic 2026.1\Application"
   ```

**Aktualizace:** zavři Mosaic, nahraď oba soubory ve stejné složce a zopakuj krok 2. EXE a DLL patří vždy k sobě, nemíchej je z různých balíčků.

**Odinstalace:** `.\TaktAutomation.exe bridge uninstall --mosaic <složka>`. Nastavení zůstává v `%LOCALAPPDATA%\TaktAutomation`.

Podrobný popis je v příručce: <https://takt.rojko.cz/cs/takt-automation/>.

**Používání na vlastní riziko.** Takt je nezávislý projekt a není produktem firmy Teco a. s. Teco za něj nenese odpovědnost a neposkytuje k němu podporu. Je poskytován tak, jak je: v rozsahu, který dovoluje zákon, autor nedává záruku, neodpovídá za škody a není povinen poskytovat podporu. Každý program před nahráním do PLC zkontroluj a vyzkoušej.

**Licence:** Apache License 2.0 (`LICENSE`, `NOTICE`). Cizí součásti uvádí `THIRD-PARTY-NOTICES.md`.
