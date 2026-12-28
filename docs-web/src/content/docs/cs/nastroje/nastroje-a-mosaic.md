---
title: Překladač, projekt a Mosaic
slug: cs/nastroje-a-mosaic
description: Jak spolu nástroje souvisejí, výstupy překladače a ruční i přímé sestavení v Mosaicu.
---

Překladač Taktu nevytváří program pro PLC sám. Vygeneruje zdrojové soubory a zbytek udělá Mosaic:

```text
.takt  →  překladač Taktu  →  xPRO a ST  →  Mosaic  →  simulátor nebo PLC
```

Podle toho poznáš, kde hledat chybu: hlášení `TK…` patří Taktu, ostatní Mosaicu, a co se projeví až za běhu, hledej v ladění.

## Který nástroj použít

| Chci | Nástroj |
| --- | --- |
| Zkontrolovat nebo přeložit Takt | [`takt`](/cs/takt-cli/) |
| Nastavit projekt | [`.taktproj`](/cs/taktproj/) |
| Psát Takt s nápovědou | [Takt Workbench](/cs/vscode/) |
| Překládat Takt přímo v Mosaicu | [TaktBridge](/cs/takt-automation/) |
| Ovládat Mosaic z příkazové řádky nebo agentem | [TaktAutomation](/cs/takt-automation/) |
| Ovládat Mosaic z VS Code, nahrávat do simulátoru nebo PLC | [Takt Workbench](/cs/vscode/) |
| Navrhnout web | [Web Designer](/cs/web-designer/) |
| Připojit Home Assistant | [Integrace Takt](/cs/home-assistant/) |

## Sestavení překladače

Postup je v návodu [Instalace nástrojů](/cs/instalace-nastroju/). Kterou verzi používáš, zjistíš příkazem `takt --version`.

## Příkazy a volby

Všechny příkazy a volby uvádí [Příkazová řádka takt](/cs/takt-cli/).

## Co patří do projektu Taktu

Klíče a jejich výchozí hodnoty uvádí [Soubor .taktproj](/cs/taktproj/). Typ centrální jednotky, konfiguraci modulů a adresu PLC nastavuješ v projektu Mosaicu.

## Výstupy ručního sestavení

`takt build` zapíše do složky `output` tyto soubory. Do projektu Mosaicu zařaď ty z první tabulky v uvedeném pořadí; stejné pořadí je v souboru `<jméno>.files`.

| Pořadí | Soubor | Kdy vznikne |
| --- | --- | --- |
| 1 | `<jméno>.public.st` | Program něco zveřejňuje nebo exportuje. |
| 2 | `<jméno>.decl.mos` | Některý typ má `[IecExport]`. |
| 3 | `<jméno>.iec.st` | Některý typ má `[IecExport]`. |
| 4 | Soubory z `iecSources` | Projekt je uvádí. Zkopírují se s konci řádků CRLF. |
| 5 | `<jméno>.mos` | Vždy. |

| Další výstup | Účel |
| --- | --- |
| `<jméno>.files` | Seznam a pořadí souborů pro Mosaic. |
| `<jméno>.layout.json` | Podklad pro kontrolu rozložení paměti. |
| `<jméno>.export.json`, `<jméno>.export.txt` | [Katalog zpřístupněných zařízení](/cs/export-rozlozeni-a-konfigurace/#sestavení-a-kontrola-po-mosaicu) a jeho přehled. |
| `entities.json`, `<přehled>.web.json` | Metadata pro [Home Assistant](/cs/home-assistant/) a [webové přehledy](/cs/webove-prehledy/). |

Vygenerované soubory neupravuj, při dalším sestavení se přepíšou. Soubory z různých sestavení nemíchej. Chybu cílového kódu (chyba [TK9001](/cs/diagnostika-taktu/#tk9001)) oprav ve zdroji Taktu. Po překladu v Mosaicu spusť `takt mosaic-verify` a program nahraj, jen když projde (chyba [TK5021](/cs/diagnostika-taktu/#tk5021)).

## Přímé sestavení s TaktBridge

S pluginem [TaktBridge](/cs/takt-automation/) jsou soubory `.takt` přímo zdroji projektu Mosaicu. Překlad spouštíš tlačítkem Mosaicu, chyby Taktu vidíš mezi jeho zprávami a následná kontrola proběhne sama.

1. [Nainstaluj Bridge](/cs/takt-automation/#instalace-bridge).
2. Do složky projektu Mosaicu dej `.taktproj` a [`takt.automation.json`](/cs/takt-automation/#překlad-taktu-v-mosaicu) a složku povol.
3. Soubory `.takt` ulož jako **UTF-8 s BOM**, jinak editor Mosaicu poškodí češtinu.
4. Zařaď soubory do projektu v pořadí `<jméno>.public.st`, `<jméno>.decl.mos`, `<jméno>.iec.st`, soubory ST, zdroje `.takt`, konfigurace úloh `.mcf`. První tři jen tehdy, když je projekt potřebuje.
5. Použij **Přeložit vše**.

| Rozdíl | Ruční sestavení | S Bridge |
| --- | --- | --- |
| Hlavní soubor v projektu | `<jméno>.mos` | zdroje `.takt` |
| Soubory z `iecSources` | kopie ve složce výstupu | původní soubory projektu |
| `takt mosaic-verify` | spouštíš sám | spustí se po překladu |

Nikdy nezařazuj `<jméno>.mos` a `.takt` zároveň. Když soubor chybí nebo stojí na špatném místě, zpráva překladače uvede správné pořadí. Doprovodný soubor, který už není potřeba, zůstane v projektu prázdný, aby odkaz na něj platil.

## Simulátor a skutečné PLC

| Cíl | Překlad | Simulátor |
| --- | --- | --- |
| `F2` | okno Mosaicu nebo `MosaicL.exe` | samostatný `Tecomat.exe` |
| `K`, `L` | jen okno Mosaicu | vestavěný v Mosaicu |

Postupy jsou v návodech [Simulátor a hledání chyb](/cs/simulator-a-hledani-chyb/) a [Příprava a nasazení na PLC](/cs/nasazeni-na-plc/). Pokud Takt upozorní na chybějící nastavení projektu Mosaicu (varování [TK0101](/cs/diagnostika-taktu/#tk0101)), pomůže [nastavení exportu](/cs/public-a-integrace/#nastav-export-v-mosaicu).

## Jména ve vygenerovaném kódu

Mosaic nerozlišuje velikost písmen, Takt ano. Proměnné proto v mapě a ladění hledej pod těmito jmény:

| Takt | V Mosaicu | Příklad |
| --- | --- | --- |
| Globální proměnná | `G_<jméno>` | `G_button`, ve jmenném prostoru `G_Demo_allOff` |
| Člen programu | `__root~<člen>` | `__root~counter` |
| Člen vnořené instance | `__root~<instance>~<člen>` | `__root~toggle~count` |
| Typ a program | `T_<jméno>`, `P_<jméno>` | `T_Toggle`, `P_Main` |
| Metoda | `M_<typ>_<metoda>` | `M_Toggle_Takt` |
| Volná funkce | `F_<jméno>` | `F_Limit` |
| Struktura | `T_<jméno>` | `T_Range` |
| Jména lišící se jen velikostí písmen | přípona `_c<číslo>` | `G_state`, `G_State_c1` |
| Typ s `[IecExport]` | beze změny | `EdgeCounter` |
| Zveřejněná proměnná | cesta v souboru `.pub` | `House.rooms[1].temperature` |

Mapa píše všechna jména velkými písmeny. Stabilní jsou jen zveřejněná jména; ostatní se mohou s novou verzí překladače změnit, takže na ně neodkazuj z jiných programů.

## Když se práce zastaví

Časté potíže a jejich řešení shrnuje kapitola [Řešení problémů](/cs/reseni-problemu/).
