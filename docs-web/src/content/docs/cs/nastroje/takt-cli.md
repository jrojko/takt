---
title: Příkazová řádka takt
slug: cs/takt-cli
description: Všechny příkazy, volby, výstupy a návratové kódy překladače.
---

```powershell
takt check FirstCycle.taktproj
takt build FirstCycle.taktproj -o out
```

Příkaz je vždy první argument, na pořadí ostatních nezáleží. Volby i příkazy rozlišují velikost písmen.

## Příkazy

| Příkaz | Co udělá | Zapisuje soubory |
| --- | --- | --- |
| `takt check <vstup>` | Zkontroluje zápis a význam programu. | ne |
| `takt build <vstup>` | Zkontroluje program a vytvoří [soubory pro Mosaic](/cs/nastroje-a-mosaic/#výstupy-ručního-sestavení). Odhalí i omezení cílového kódu, která `check` nevidí. | ano |
| `takt mosaic-verify <projekt>` | Po překladu v Mosaicu porovná rozložení paměti s mapou, doplní adresy do katalogů a zabalí web. | ano |
| `takt io <projekt nebo složka IOConfiguratoru>` | Vypíše importované vstupy a výstupy. | ne |
| `takt dump-ir <vstup>` | Vypíše mezikód. | ne |
| `takt dump-ast <soubor.takt>` | Vypíše syntaktický strom jednoho souboru. | ne |
| `takt --version` | Vypíše verzi, označení jazyka a otisk sestavení. | ne |
| `takt --help`, `-h`, `help` | Vypíše nápovědu. | ne |

Další příkazy volají nástroje, ne člověk:

| Příkaz | Kdo ho používá |
| --- | --- |
| `takt mosaic-frontend <projekt>` | TaktBridge při překladu v Mosaicu. Samostatně nefunguje, potřebuje prostředí hooku. |
| `takt editor-inactive`, `takt editor-members`, `takt editor-projects` | Rozšíření VS Code. Čtou JSON ze standardního vstupu. |
| `takt builtin-members` | Rozšíření VS Code. Vypíše katalog vestavěných členů jako JSON. |

## Vstup

Vstupem příkazů `check`, `build` a `dump-ir` je buď **jeden projekt** `.taktproj`, nebo **jeden či více souborů** `.takt`, které dohromady tvoří jeden program. Projekt s dalšími vstupy kombinovat nelze.

## Volby pro `check`, `build` a `dump-ir`

| Volba | Bez projektu | S projektem |
| --- | --- | --- |
| `--target F2`, `K` nebo `L` | Cílová řada, výchozí `F2`. | **Nahradí** `target`. |
| `--name <jméno>` | Jméno výstupu, výchozí podle prvního souboru. | **Nahradí** `name`. |
| `-o <složka>`, `--output <složka>` | Kam zapíše `build`, výchozí `out` vedle prvního souboru. | **Nahradí** `output`. |
| `--lib <soubor.mlb>` | Knihovna Mosaicu. | **Přidá** se k `libraries`. |
| `--symbols <soubor.symbols.json>` | [Katalog symbolů](/cs/symboly-a-io/#katalog-symbolů). | **Přidá** se k `symbols`. |
| `--define <symbol>` | Symbol [preprocesoru](/cs/preprocesor/). | **Přidá** se k `defines`. |
| `--absolute-diagnostics` | Diagnostiky s absolutními cestami. | Stejně. |
| `--dependency-graph <soubor>` | Zapíše graf závislostí jako JSON. Jen `check` a `build`. | Stejně. |
| `--optimization-report <soubor>` | Zapíše [zprávu o optimalizacích](/cs/optimalizace-a-overeni/#co-průchody-udělaly). Jen `build`. | **Nahradí** `optimizationReport`. |

`--lib`, `--symbols` a `--define` lze zadat opakovaně. Z ostatních platí poslední. Hodnota je vždy samostatný argument, tvar `--target=K` překladač nezná.

Relativní cesty z příkazové řádky se počítají od **aktuální složky**. Cesty uvnitř projektu se počítají od **složky projektu**. Příklad střetu nastavení ukazuje kapitola [Soubor .taktproj](/cs/taktproj/#přednost-příkazové-řádky).

## Volby pro `mosaic-verify`

| Volba | Význam |
| --- | --- |
| `--map <soubor.map>` | Mapa z překladu Mosaicem. Bez ní se použije mapa projektu, který právě překládá Mosaic. |
| `--listing <soubor.lst>` | Výpis překladu pro kontrolu revize programu. Bez ní se použije výpis vedle mapy. Když žádný není, vezme se revize ze zdrojů, které Mosaic přeložil (`Sysgen\*.mas`), a hledá se i v souboru `.prg`. |
| `-o <složka>`, `--output <složka>` | Složka s výsledkem `takt build`, výchozí `output` projektu. |
| `--name <jméno>` | Jméno výstupu, výchozí `name` projektu. |
| `--web-bindings compact` nebo `full` | Podoba `TKBIND.JS`, nahradí `export.webBindings`. |
| `--require-catalog` | Selže, když katalog exportu chybí. |
| `--require-layout` | Selže, když soubor s rozložením chybí. |

Příkaz přijímá jediný vstup, projekt `.taktproj`. Při chybě (chyba [TK5021](/cs/diagnostika-taktu/#tk5021)) program do PLC nenahrávej.

## Volba pro `dump-ast`

`--no-spans` vynechá polohy ve zdroji.

## Výstup

Diagnostiky a závěrečný stav vypisují příkazy na **standardní chybový výstup**, i když vše proběhlo dobře:

```text
FirstCycle.takt(10,13): error TK1002: the name 'Lamp' does not exist in the current context
check: 1 error(s)
```

Tvar je `soubor(řádek,sloupec): závažnost kód: zpráva`. Závažnost je `error` nebo `warning`. Na **standardní výstup** jde jen to, o co sis řekl: výpis z `io`, `dump-ir`, `dump-ast`, `builtin-members`, verze a nápověda.

`build` s chybou nevytvoří nové soubory, ale staré ze složky nesmaže. Při úspěchu přepíše stejnojmenné soubory a cizí nechá být. Stejný vstup dá vždy bajtově stejné soubory.

## Návratové kódy

| Kód | Význam |
| --- | --- |
| `0` | Úspěch. Varování úspěch neruší. |
| `1` | Chyba v programu, projektu (chyba [TK0100](/cs/diagnostika-taktu/#tk0100)) nebo jeho souborech. U `mosaic-verify` sestavení neprošlo kontrolou. |
| `2` | Chybné použití: žádný nebo neznámý příkaz, neznámá volba, chybějící vstup, projekt spolu s dalšími soubory. |

```powershell
takt build FirstCycle.taktproj
if ($LASTEXITCODE -ne 0) { throw 'Takt build failed' }
```
