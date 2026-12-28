---
title: Soubor .taktproj
slug: cs/taktproj
description: Všechny klíče projektu, jejich typy a výchozí hodnoty, výklad cest a přednost příkazové řádky.
---

Projekt říká, které soubory tvoří program a pro které PLC se překládá. Je to JSON, ve kterém smíš psát komentáře a čárku za poslední položkou.

```json source=examples/handbook/FirstCycle.taktproj
```

Žádný klíč není povinný. I prázdný objekt `{}` je platný projekt: přeloží všechny soubory `.takt` ve složce a podsložkách pro Foxtrot 2.

:::caution[Překlep v názvu klíče se neohlásí]
Překladač neznámé klíče ignoruje a rozlišuje velikost písmen. Po zápisu `"Target": "K"` se bez varování přeloží program pro výchozí `F2`. Když nastavení nemá účinek, zkontroluj nejdřív jméno klíče.
:::

## Program a zdroje

| Klíč | Typ | Výchozí | Význam |
| --- | --- | --- | --- |
| `name` | text | jméno souboru projektu | Předpona všech výstupních souborů. |
| `target` | `"F2"`, `"K"`, `"L"` | `"F2"` | [Cílová řada](/cs/platformy-plc/). `"I"` je jiný zápis pro `"F2"`. Na velikosti písmen hodnoty nezáleží. |
| `sources` | pole cest | `["**/*.takt"]` | Zdroje. `*` zastupuje část jména, `**` libovolné podsložky. Vzory přeskakují složky `bin`, `obj` a `out`. Soubor uvedený jménem musí existovat. |
| `defines` | pole jmen | `[]` | Symboly [preprocesoru](/cs/preprocesor/). Symbol cílové řady přidává překladač. |
| `output` | cesta | `"out"` | Složka výstupů. |

## Knihovny, ST a vstupy s výstupy

| Klíč | Typ | Výchozí | Význam |
| --- | --- | --- | --- |
| `libraries` | pole | `[]` | Knihovny Mosaicu `.mlb`, jménem nebo cestou. [Jak se hledají](#hledání-knihoven). |
| `libraryPaths` | pole cest | `[]` | Složky, ve kterých se knihovny hledají nejdřív. |
| `symbols` | pole cest | `[]` | [Katalogy symbolů](/cs/symboly-a-io/#katalog-symbolů). |
| `ioConfig` | cesta | – | Složka IOConfiguratoru nebo její `config.xml`. |
| `mosaicProject` | cesta | složka nad `ioConfig` | Projekt Mosaicu nebo jeho soubor `.PLC`. Překladač v něm kontroluje nastavení a nic nemění (varování [TK0101](/cs/diagnostika-taktu/#tk0101)). |
| `iecSources` | pole cest | `[]` | Soubory ST, ze kterých Takt čte deklarace a které patří do sestavení. |
| `iecPrograms` | pole jmen | `[]` | Programy ST, které hlavní cyklus zavolá po programu Taktu v uvedeném pořadí. Musí být deklarované v `iecSources`. |
| `contracts` | pole cest | `[]` | [Knihovny kontraktů](/cs/kontrakty-entit/#vlastní-knihovna): soubory `*.contract.json` nebo složky, které je obsahují. |

## Překlad a optimalizace

| Klíč | Typ | Výchozí | Význam |
| --- | --- | --- | --- |
| `stringLiteralEncoding` | text | `"windows-1250"` | [Kódování řetězcových literálů](/cs/retezce-kodovani/#kódování-literálů) bez prefixu. `"utf-8"` nebo jednobajtové kódování kompatibilní s ASCII. |
| `realComparisons` | `"ieee"`, `"platform"` | `"ieee"` | Chování porovnání [s hodnotou NaN](/cs/platformy-plc/#reálná-porovnání-a-nan). |
| `optimizations` | pole | `[]` | [Volitelné optimalizace](/cs/optimalizace-a-overeni/#volitelné-optimalizace): `O02`, `O05`, `O06`, `O07`, `O08`, `O09`, `O11`, `O12`, `O15`, `O16`. Základní optimalizace běží vždy. |
| `optimizationReport` | cesta | – | Kam zapsat zprávu o provedených optimalizacích. |
| `constantOffsets` | `true`, `false` | `false` | Adresuje členy přes konstantní offsety. Po každém překladu pak musí projít `takt mosaic-verify`, jinak program nenahrávej. |

## Web a Home Assistant

| Klíč | Typ | Výchozí | Význam |
| --- | --- | --- | --- |
| `web` | cesta | – | Složka se stránkami z [Web Designeru](/cs/web-designer/). |
| `webShared` | cesta | `shared` ve složce webu | Sdílené knihovny widgetů. |
| `webViews` | pole cest | `[]` | Popisy [webových přehledů](/cs/webove-prehledy/). |
| `homeAssistant.controllerId` | text | podle `name` | Trvalá identita PLC v Home Assistantu. |
| `homeAssistant.name` | text | podle `name` | Zobrazované jméno PLC. |
| `homeAssistant.plcTimeZone` | text | – | Časové pásmo hodin PLC, například `"Europe/Prague"`. Potřebují ho entity s datem a časem. |
| `export.strategy` | `"full"`, `"split"` | `"full"` | [Rozložení exportovaných dat](/cs/export-rozlozeni-a-konfigurace/#strategie-split-a-full). |
| `export.segments` | pole objektů | `fast` 100 ms, `slow` 1000 ms | Skupiny dat: `name` a `period` v rozsahu 0 až 3 600 000 ms. Bez `period` platí 100 ms. |
| `export.webDirectory` | cesta | – | Kam zapsat soubory pro web, obvykle `"SendRoot/WWW"`. |
| `export.webBindings` | `"compact"`, `"full"` | `"compact"` | Podoba souboru `TKBIND.JS`. `full` je čitelný a slouží k ladění. |
| `export.haDirectory` | cesta | – | Kam zapsat katalog pro Home Assistant, obvykle `"SendRoot/TAKT"`. |
| `commands.webMailboxes` | 1 až 6 | `2` | Kolik webových oken může současně čekat na potvrzení povelu, který jde [schránkou](/cs/export-povely-a-klienti/). |

## Vzájemné vazby

- `iecPrograms` a `webViews` potřebují `program`. [Knihovna pro ST](/cs/takt-v-existujicim-projektu/) je použít nemůže (chyba [TK0100](/cs/diagnostika-taktu/#tk0100)), u přehledů (chyba [TK5012](/cs/diagnostika-taktu/#tk5012)).
- `web` se zabalí jen spolu s `export.webDirectory`.
- `mosaicProject` je potřeba uvést, pokud projekt Mosaicu neleží nad složkou `ioConfig` a chceš jeho nastavení kontrolovat.
- Při překladu přímo v Mosaicu musí `output` i zdroje ležet ve složce projektu Mosaicu.
- Typ centrální jednotky, paměť ani hardware do projektu nepatří. Určuje je projekt Mosaicu.

## Cesty

Relativní cesta v projektu se počítá od složky souboru `.taktproj`, ať příkaz spustíš odkudkoli. Lomítka mohou být obyčejná; zpětné lomítko musíš v JSON zdvojit. Diakritika a mezery ve jménech složek nevadí.

## Hledání knihoven

Knihovnu uvedenou jménem hledá překladač v tomto pořadí a použije první nalezenou:

1. složky z `libraryPaths`,
2. složka projektu Taktu,
3. její podsložka `LocalLib`,
4. složky `LIB` nainstalovaných verzí Mosaicu, novější dřív.

Když ji nenajde, vypíše všechny prohledané složky (chyba [TK0100](/cs/diagnostika-taktu/#tk0100)). Stejnou knihovnu ve stejné verzi zařaď i do projektu Mosaicu. `SysLib_V54_20261015.mlb` navíc potřebuje, aby před ní byla uvedená `StdLib_V23_20261021.mlb`, jinak překlad v Mosaicu selže.

## Přednost příkazové řádky

[Volby příkazu](/cs/takt-cli/#volby-pro-check-build-a-dump-ir) mají přednost před projektem. Jednotlivé hodnoty nahradí, seznamy rozšíří. Projekt `C:\House\House.taktproj` obsahuje:

```json
{
  "target": "K",
  "output": "out",
  "defines": ["DEMO"],
  "libraries": ["StdLib_V23_20261021.mlb"]
}
```

Příkaz spustíš ze složky `C:\Work`:

```powershell
takt build C:\House\House.taktproj --target L --define SERVICE --lib My.mlb -o result
```

| Nastavení | Výsledek | Proč |
| --- | --- | --- |
| cíl | `L` | Volba nahradila hodnotu `K`. |
| symboly | `DEMO`, `SERVICE`, `FOXTROT_L` a další vestavěné | Volba se přidala. Symbol řady odpovídá skutečnému cíli. |
| knihovny | `StdLib_V23_20261021.mlb` a `C:\Work\My.mlb` | Volba se přidala. Její cesta platí od aktuální složky. |
| výstup | `C:\Work\result` | Volba nahradila `C:\House\out`. Její cesta platí od aktuální složky. |
| jméno souborů | `House` | Nikdo ho neurčil, platí jméno projektu. |

## Úplnější příklad

```json
{
  "name": "House",
  "target": "L",
  "sources": ["src/**/*.takt"],
  "libraries": ["StdLib_V23_20261021.mlb"],
  "ioConfig": "IOConfigurator",
  "mosaicProject": ".",
  "iecSources": ["st/Other.st"],
  "iecPrograms": ["prgOther"],
  "homeAssistant": { "controllerId": "house", "name": "House", "plcTimeZone": "Europe/Prague" },
  "web": "web",
  "export": {
    "webDirectory": "SendRoot/WWW",
    "haDirectory": "SendRoot/TAKT"
  }
}
```
