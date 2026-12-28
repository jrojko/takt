---
title: Řešení problémů
slug: cs/reseni-problemu
description: Časté potíže při překladu, v Mosaicu, na PLC, na webu a v Home Assistantu a jejich ověřená řešení.
---

Najdi místo, kde se práce zastavila. Znáš-li kód `TK…`, začni v [katalogu diagnostik](/cs/diagnostika-taktu/).

## Kontrola a překlad Taktu

| Příznak | Příčina a řešení |
| --- | --- |
| Neznámý typ `TON` (chyba [TK1003](/cs/diagnostika-taktu/#tk1003)) | V projektu chybí knihovna. Přidej `StdLib_V23_20261021.mlb` do [`libraries`](/cs/taktproj/#knihovny-st-a-vstupy-s-výstupy). |
| Knihovna nenalezena (chyba [TK0100](/cs/diagnostika-taktu/#tk0100)) | Zpráva vypíše prohledané složky. Oprav jméno podle své verze Mosaicu nebo soubor zkopíruj do `LocalLib` vedle projektu. |
| Zdroj nenalezen (chyba [TK0100](/cs/diagnostika-taktu/#tk0100)) | Cesty se počítají od souboru `.taktproj`, ne od aktuální složky. |
| Jméno neexistuje, i když ho vidíš (chyba [TK1002](/cs/diagnostika-taktu/#tk1002)) | Takt rozlišuje velikost písmen: `takt` není `Takt`. |
| Nastavení projektu nemá účinek | Překladač [neohlásí překlep](/cs/taktproj/) v názvu klíče. |
| `button = a \|\| b` u portu `ref` (chyba [TK3002](/cs/diagnostika-taktu/#tk3002)) | Takový port potřebuje místo v paměti. Ulož výsledek do datového členu a navaž ten. |
| `int` a `uint` v jednom výrazu (chyba [TK2002](/cs/diagnostika-taktu/#tk2002)) | Sjednoť typy nebo jednu hodnotu [převeď](/cs/typove-konverze/). |
| Příliš hluboké volání (chyba [TK4010](/cs/diagnostika-taktu/#tk4010); varování [TK4017](/cs/diagnostika-taktu/#tk4017)) | Metody vnořených instancí volej z vyšší úrovně, malé metody slouč. |
| `check` projde, `build` ne (chyba [TK9001](/cs/diagnostika-taktu/#tk9001); chyba [TK9002](/cs/diagnostika-taktu/#tk9002)) | Jde o [omezení cílového kódu](/cs/platformy-plc/#sestavení-není-běhové-ověření). Uprav zdroj, ne vygenerovaný soubor. |

## Překlad v Mosaicu

| Příznak | Příčina a řešení |
| --- | --- |
| Neznámý symbol nebo chyba ve vygenerovaném `.mos` | Soubory nejsou v pořadí podle `<jméno>.files`, některý chybí, je z jiného sestavení, nebo v projektu Mosaicu není stejná knihovna. |
| Soubor ST se přeloží jako prázdný | Má konce řádků LF. Ulož ho s Windows konci řádků CRLF. |
| Čeština v editoru Mosaicu je poškozená | Soubor `.takt` ulož jako UTF-8 **s BOM**. |
| „Příliš mnoho definic '#module'“ | Objevilo se, když Mosaic nenašel svůj licenční klíč. Připoj klíč a Mosaic spusť znovu. |
| „Hidden window creation failed“ při startu `MosaicL.exe` | Windows vyčerpala paměť pro jména oken, obvykle po mnoha spuštěních. Odhlas se nebo restartuj počítač. |
| Hook se nespustil, překlad je zastavený | Složka projektu není [povolená](/cs/takt-automation/#překlad-taktu-v-mosaicu). |
| Překlad přes `takt.exe` používá starší chování | Mosaic volá překladač z cesty `run` v `takt.automation.json`, ne ten z `PATH`. Ověř ho pomocí `--version`. |
| Selhala kontrola po překladu (chyba [TK5021](/cs/diagnostika-taktu/#tk5021)) | Program nenahrávej. Spusť **Přeložit vše**. Pokud chyba zůstane, vypni `constantOffsets` a zkontroluj, že výstup i mapa jsou z téhož překladu. |

## Simulátor a PLC

| Příznak | Příčina a řešení |
| --- | --- |
| Proměnná není v mapě | Hledej [vygenerované jméno](/cs/nastroje-a-mosaic/#jména-ve-vygenerovaném-kódu). Mapa píše jména velkými písmeny. |
| Prvky `bool` pole ve struktuře mají v mapě podivnou adresu | Mapa Mosaicu je u nich uvádí na špatném bajtu, program je čte správně. Řiď se souborem `.pub`. |
| PLC se zastavilo | Přečti chybu v Mosaicu. Nejčastěji jde o index mimo meze pole nebo o překročený čas cyklu. |
| `E-93-80 Stack pointer overrange` | Vnořená volání mají příliš velké lokální proměnné. Přesuň je do členů. |
| Simulátor Foxtrotu 2 skončil při dělení | Dělení `int.MinValue / -1` ho ukončí. Tento případ v programu vyluč. |
| Porovnání s NaN vychází jinak než na PLC | Vestavěný simulátor K a L se tu od PLC [liší](/cs/platformy-plc/#reálná-porovnání-a-nan). |
| Hodnoty po nahrání jsou nesmyslné | Program byl spuštěný bez restartu a v paměti zůstala stará data. Použij studený restart. |

## Web a Home Assistant

| Příznak | Příčina a řešení |
| --- | --- |
| Zařízení chybí | Má instance `[Expose]` a proběhl nový překlad? |
| `.pub` nevznikl (varování [TK0101](/cs/diagnostika-taktu/#tk0101)) | Zapni v Mosaicu [export PUBLIC](/cs/public-a-integrace/#nastav-export-v-mosaicu). |
| Klient hlásí jiné sestavení | Nahraj program i `SendRoot` z jednoho překladu. |
| Další potíže | [Web](/cs/web-na-plc/#když-to-nefunguje), [Home Assistant](/cs/home-assistant-v-praxi/#když-se-zařízení-neobjeví), [VS Code](/cs/vscode/#když-to-nefunguje). |

## Co připravit pro hlášení chyby

1. Nejmenší program, na kterém se chyba projeví.
2. Soubor `.taktproj` bez jmen a adres, které nechceš zveřejnit.
3. Výstup `takt --version` a verzi Mosaicu.
4. Přesný příkaz a celé znění zprávy.
