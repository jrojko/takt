---
title: Kompatibilita
slug: cs/kompatibilita
description: Podporované verze Windows, Mosaicu, PLC a dalších nástrojů a rozdíl mezi ověřeným a předpokládaným.
---

Tabulky rozlišují, co bylo skutečně vyzkoušené, a co jen předpokládáme. **Předpoklad** znamená, že proti němu nic nemluví, ale nikdo to nezkusil.

## Řady PLC

| Cíl v `.taktproj` | PLC | Překlad | Simulátor | Skutečné PLC |
| --- | --- | --- | --- | --- |
| `F2` | Foxtrot 2, řada I, například CP-2000 | okno Mosaicu i `MosaicL.exe` | ověřeno, samostatný `Tecomat.exe` | **předpoklad** |
| `K` | Foxtrot 1, CP-1000 | jen okno Mosaicu | ověřeno, vestavěný simulátor | **předpoklad** |
| `L` | Foxtrot 1, CP-1001 | jen okno Mosaicu | ověřeno, vestavěný simulátor | ověřeno, hardware 2.8, software B.4 |

Jiné centrální jednotky těchto řad mohou fungovat, ale vyzkoušené nejsou. Jiné řady PLC Takt nepodporuje. Rozdíly v limitech najdeš v kapitole [Cílové platformy](/cs/platformy-plc/).

## Funkce podle řady

| Funkce | F2 | K | L |
| --- | --- | --- | --- |
| Jazyk, časování, spolupráce se ST | ověřeno v simulátoru | ověřeno v simulátoru | ověřeno v simulátoru, část i na PLC |
| `retain` přes restart | ověřeno v simulátoru | předpoklad | předpoklad |
| `retain` po výpadku napájení | předpoklad | předpoklad | předpoklad |
| Data a povely pro web a Home Assistant | ověřeno v simulátoru | ověřeno v simulátoru na jednom projektu | ověřeno na PLC |
| Stránky z Web Designeru hostované na PLC | předpoklad | předpoklad | ověřeno na PLC |
| Nahrání příkazem `plc deploy` | nepodporováno | nepodporováno | ověřeno na PLC |
| Online změna programu | nepodporováno | nepodporováno | nepodporováno |

`plc deploy` vyžaduje projekt s vypnutými online změnami.

## Počítač a Mosaic

| Součást | Verze | Stav |
| --- | --- | --- |
| Windows | 11, 64 bitů | ověřeno |
| Windows | 10, 64 bitů | předpoklad |
| Linux, macOS | – | nepodporováno |
| Mosaic pro ruční překlad | 2026.1 | ověřeno |
| Mosaic s TaktBridge | 2026.1(3) | ověřeno, Bridge zná otisk jeho programu |
| Mosaic s TaktBridge | jiná verze | nepodporováno; Bridge se bez [výslovného potvrzení](/cs/takt-automation/#instalace-bridge) nenainstaluje a simulátor ovládat neumí |
| Jazyk Mosaicu | čeština, angličtina | jiné jazyky nejsou podporované u ovládání dialogů |
| Knihovna `StdLib_V23_20261021.mlb` | z Mosaicu 2026.1 | ověřeno, potřebují ji jen programy s bloky jako `TON` |

## Další předpoklady

| Nástroj | Potřebuje |
| --- | --- |
| Překladač z balíčku | nic dalšího |
| Překladač z repozitáře | .NET SDK 10 a Java 11 nebo novější |
| TaktAutomation | .NET 10 Runtime x64 |
| Takt Workbench (rozšíření) | VS Code 1.100 nebo novější |
| Web Designer | Node.js 20 nebo novější |
| Web na PLC | současný prohlížeč na počítači, tabletu nebo telefonu |
| Integrace Home Assistantu | Home Assistant; testy proběhly s verzí 2026.12, nejnižší použitelná verze není zjištěná |

## Které verze k sobě patří

- **TaktAutomation a TaktBridge** aktualizuj vždy spolu. Když jeden z nich požadovanou funkci nezná, příkaz skončí chybou a nic neprovede.
- **Takt Workbench a překladač:** rozšíření se ptá překladače na vše podstatné. Se starším překladačem mohou chybět některé nápovědy.
- **Takt Workbench a TaktAutomation:** používej obojí ze stejného vydání. Když rozšíření najde příliš starou verzi TaktAutomation, oznámí to.
- **Integrace Home Assistantu a překladač:** nejdřív aktualizuj integraci, potom nahraj program z novějšího překladače.
- **Program, web a katalog** v PLC musí být z jednoho překladu. Klienti to kontrolují a při neshodě nic nezapíšou.

## Používání na vlastní riziko

Takt je nezávislý projekt a není produktem firmy Teco a. s. Teco ho neposuzovalo ani neschválilo, nenese za něj žádnou odpovědnost a neposkytuje k němu podporu. S problémy s Taktem se na Teco prosím neobracej.

Takt je poskytován tak, jak je. V rozsahu, který dovoluje zákon, autor nedává záruku, neodpovídá za žádnou škodu způsobenou jeho používáním, včetně škod na zařízení nebo majetku a ztráty dat, a není povinen poskytovat podporu, opravy ani další verze. Závazné znění je v bodech 7 a 8 licence Apache License 2.0.

Za to, co běží v tvém PLC, odpovídáš ty. Každý program před nahráním zkontroluj a vyzkoušej a nespoléhej na Takt tam, kde by chyba mohla ohrozit lidi nebo majetek.

## Licence

Takt a jeho nástroje mají licenci Apache License 2.0. Programy, weby a další soubory, které v nich vytvoříš, můžeš používat a šířit za libovolných podmínek, i komerčně a včetně částí Taktu, které do nich vložil překladač. Totéž platí pro příklady a pro ukázky kódu v této příručce. `takt.exe` navíc obsahuje běhové prostředí .NET od Microsoftu s vlastními podmínkami. Přesné texty jsou v balíčku překladače v souborech `LICENSE`, `LICENSE-EXCEPTION.md` a `NOTICE`.

Mosaic a jeho knihovny mají vlastní licenci od firmy Teco a s Taktem se nedodávají. Předpověď počasí ve webu používá službu [Open-Meteo](https://open-meteo.com), která je zdarma jen pro nekomerční použití. Licence nástrojů a knihoven, které obsahují, jsou přiložené u jednotlivých balíčků.
