# Takt Web Designer

[Česky](#česky)

An editor of web pages for the PLC. It runs on your computer and is not installed in the PLC. The user interface is in Czech and English.

**Requirements:** Windows x64, [Node.js](https://nodejs.org/) 20 or newer and the `takt` compiler from its own package.

1. Unpack the archive into a permanent folder, for example `C:\Tools\takt-web-designer`.
2. Start the Designer with the path of the compiler and of your project:

   ```powershell
   node C:\Tools\takt-web-designer\designer\server.mjs --takt C:\Tools\takt\bin\takt.exe --project C:\Projects\House\House.taktproj
   ```

3. `http://127.0.0.1:8766/designer/` opens. Stop the server with Ctrl+C. `designer\start-designer.bat` takes the same options and `designer\stop-designer.bat` stops the server. Their messages are in Czech when the environment variable `TAKT_DESIGNER_LANGUAGE` is `cs`.
4. The interface follows the language of the browser; change it in **View → Language**. The language of the web itself is set in its properties (**Web language**).

**Update:** stop the server and replace the whole folder. Your projects, the widget library and the settings are elsewhere. Use the version released together with your compiler.

The details are in the handbook: <https://takt.rojko.cz/web-designer/>.

**Use at your own risk.** Takt is an independent project and not a product of Teco a. s. Teco is not responsible for it and does not provide support for it. It is provided as is: to the extent permitted by law, the author gives no warranty, is not liable for damage and is not obliged to provide support. Check and test each program before you upload it to a PLC.

**Licence:** Apache License 2.0 (`LICENSE`, `NOTICE`). You may distribute the webs that you create under any terms (`LICENSE-EXCEPTION.md`). Third-party components are in `THIRD-PARTY-NOTICES.md`.

# Česky

Editor webových stránek pro PLC. Běží na tvém počítači, do PLC se neinstaluje.

**Potřebuješ:** Windows x64, [Node.js](https://nodejs.org/) 20 nebo novější a překladač `takt` z vlastního balíčku.

1. Rozbal archiv do trvalé složky, například `C:\Tools\takt-web-designer`.
2. Spusť Designer a uveď cestu k překladači a projektu:

   ```powershell
   node C:\Tools\takt-web-designer\designer\server.mjs --takt C:\Tools\takt\bin\takt.exe --project C:\Projekty\Dum\Dum.taktproj
   ```

3. Otevře se `http://127.0.0.1:8766/designer/`. Server ukončíš klávesami Ctrl+C.

Stejné volby přijímá i `designer\start-designer.bat`, server potom ukončí `designer\stop-designer.bat`. Jejich hlášení jsou česky, když je proměnná prostředí `TAKT_DESIGNER_LANGUAGE` nastavená na `cs`. Jazyk rozhraní změníš na kartě **Zobrazení → Jazyk**.

**Aktualizace:** ukonči server a nahraď celou složku. Projekty, knihovna widgetů ani nastavení v ní nejsou. Použij verzi vydanou společně s tvým překladačem, protože web v PLC balí obě strany.

Podrobný popis je v příručce: <https://takt.rojko.cz/cs/web-designer/>.

**Používání na vlastní riziko.** Takt je nezávislý projekt a není produktem firmy Teco a. s. Teco za něj nenese odpovědnost a neposkytuje k němu podporu. Je poskytován tak, jak je: v rozsahu, který dovoluje zákon, autor nedává záruku, neodpovídá za škody a není povinen poskytovat podporu. Každý program před nahráním do PLC zkontroluj a vyzkoušej.

**Licence:** Apache License 2.0 (`LICENSE`, `NOTICE`). Weby, které vytvoříš, můžeš šířit za libovolných podmínek (`LICENSE-EXCEPTION.md`). Cizí součásti uvádí `THIRD-PARTY-NOTICES.md`.
