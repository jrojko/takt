# Takt – překladač pro Tecomat Foxtrot

Takt je malý, staticky typovaný jazyk pro PLC se syntaxí blízkou C#: komponenty se stavem, porty a metodami,
deklarativní zapojení, explicitní vykonávání. Překladač `takt` z Takt projektu vytvoří **zdrojové soubory projektu
Mosaicu** (xPRO a pomocné ST), které přeloží Mosaic – program pak běží v PLC Tecomat Foxtrot. Navíc umí exportovat typy
do ST, zveřejňovat proměnné (PUBLIC / PUBLIC_API), popsat entity pro Home Assistant (`entities.json`) a webové přehledy.

[English](README.md)

**Hlavní příručka:** otevřete [prirucka/README.md](prirucka/README.md) v prohlížeči Markdownu, například v náhledu VS Code. Odtud vedou odkazy na první projekt, výklad jazyka, referenci, diagnostiky i implementaci. Kapitoly, ukázky a diagramy jsou součástí balíčku. Ke čtení nepotřebujete internet, webový server ani Node.js.

Soubory v `docs` slouží jako doplňkové technické podklady v angličtině. Některé odkazy v nich vedou na testy a zdroje, které jsou jen v repozitáři.

## Obsah balíčku

| Cesta | Obsah |
|---|---|
| `bin\takt.exe` | překladač – samostatný spustitelný soubor pro Windows x64, **nevyžaduje .NET** |
| `prirucka\README.md` | obsah hlavní příručky, kapitoly v `markdown\`, syntaktické diagramy v `syntax\` |
| `handbook\` | tatáž příručka anglicky |
| `prirucka\temata.json` | strojový index témat s cestami k souborům v tomto balíčku |
| `docs\design-decisions.md` | platná návrhová rozhodnutí a jejich důvody |
| `docs\xpro-backend-plan.md` | konvence vygenerovaného xPRO: soubory, jména, volání, rozložení |
| `docs\mosaicl-and-simulator.md` | překlad v MosaicL, simulátor `Tecomat.exe`, nahrání přes VSC2M, kontrola přes EPSNET, řada K v GUI |
| `docs\diagnostics.md`, `docs\io-import.md`, `docs\web-view-design.md` | referenční dokumenty |
| `Takt.g4`, `Takt.ebnf` | gramatika jazyka (ANTLR4 a strukturální EBNF) |
| `examples\` | 9 příkladů, každý s `README.md` (anglicky) |
| `CHANGELOG.md` | změny (anglicky) |
| `LICENSE`, `LICENSE-EXCEPTION.md`, `NOTICE` | licence Taktu, výjimka pro vygenerované programy a příklady, poznámka k .NET v `takt.exe` |
| `THIRD-PARTY-NOTICES.md`, `licenses\` | licence přibalených komponent |
| `BUILDINFO.txt` | verze, commit, SHA-256 `takt.exe` |

## Požadavky

* **Windows x64.**
* **Mosaic 2026.1** (Teco) – k překladu vygenerovaných souborů a ke knihovnám. Příklady s časovači používají
  `StdLib_V23_20261021.mlb`; `takt` ho najde v `C:\Program Files (x86)\Teco\Mosaic*\LIB`.
* Cílové PLC Foxtrot 2 (`F2`), CP-1000 (`K`) nebo CP-1001 (`L`). Co je na které řadě ověřené, uvádí
  [Kompatibilita](prirucka/markdown/kompatibilita.md).

## Rychlý start

```powershell
# 1. bin do PATH (nebo volejte takt.exe s plnou cestou)
$env:PATH = "$PWD\bin;$env:PATH"
takt --version

# 2. první příklad
cd examples\01-toggle
takt check Toggle.taktproj
takt build Toggle.taktproj        # -> out\Toggle.mos, out\Toggle.files
```

3. Soubory z `out\` zařaďte do projektu Mosaicu **v pořadí uvedeném v `<name>.files`**, přeložte a spusťte
   ([Překladač, projekt a Mosaic](prirucka/markdown/nastroje-a-mosaic.md)).

## Aktualizace

Rozbal novou verzi do nové složky a změň cestu v `PATH`, v nastavení `taktWorkbench.takt.compilerPath` a v `takt.automation.json`.
Potom projekty znovu přelož: nová verze změní `TaktRevision`, takže program, web a katalog je nutné nahrát společně.
Nekompatibilní změny a postup převodu jsou v `CHANGELOG.md`.

## Příklady

| Složka | Co ukazuje |
|---|---|
| `01-toggle` | nejmenší program: komponenta, porty `in`/`out`, hrana, program |
| `02-light-with-timer` | `TON` ze StdLib, časové literály, jmenný prostor, metody |
| `03-interfaces-and-groups` | rozhraní, pole referencí, sdílené instance, polymorfní volání |
| `04-arrays-and-loops` | pole hodnot, instancí a FB, `foreach`, cykly, lokální pole, funkce, `ref` parametry |
| `05-public-home-assistant` | `[Public]`, `[PublicApi]`, HA atributy, `entities.json`, `TaktRevision` |
| `06-web-view` | `*.webview.json`: bitová pole, povely, `web.json` |
| `07-mixed-takt-st` | `[IecExport]` → ST function block, ST program v Takt projektu |
| `08-io-from-ioconfigurator` | I/O aliasy z IOConfiguratoru (`IO.<alias>`), `takt io` |
| `09-library-for-st` | knihovna bez Takt programu: `[IecExport]` typy pro ST program s vlastní konfigurací úloh (bez `P 0`) |

## Používání na vlastní riziko

Takt je nezávislý projekt a není produktem firmy Teco a. s. Teco za něj nenese odpovědnost a neposkytuje k němu podporu. Je poskytován tak, jak je: v rozsahu, který dovoluje zákon, autor nedává záruku, neodpovídá za škody a není povinen poskytovat podporu. Každý program před nahráním do PLC zkontroluj a vyzkoušej.

## Licence

Takt má licenci Apache License 2.0 (`LICENSE`). Programy, které v něm vytvoříš, můžeš používat a šířit za libovolných podmínek i s částmi,
které do nich vložil překladač. Totéž platí pro příklady a ukázky v příručce (`LICENSE-EXCEPTION.md`).

`takt.exe` obsahuje běhové prostředí .NET od Microsoftu, na které se licence Taktu nevztahuje. Používáním nebo šířením `takt.exe` přijímáš podmínky
platné pro tuto část (`NOTICE`). Licence přibalených částí (.NET, ANTLR 4) uvádí `THIRD-PARTY-NOTICES.md`. Texty licencí jsou anglicky.
