---
title: Symboly a I/O z Mosaicu
slug: cs/symboly-a-io
description: Jména vstupů a výstupů z IOConfiguratoru a ruční katalog symbolů pro ostatní globální proměnné.
---

Program v Taktu nikdy nepoužívá fyzické adresy. Ke vstupům, výstupům a proměnným projektu Mosaicu přistupuje jménem a překladač kontroluje jejich typ a směr.

## Vstupy a výstupy z IOConfiguratoru

V `.taktproj` uveď složku IOConfiguratoru:

```json
"ioConfig": "../MyProject/IOConfigurator"
```

Každé jméno (alias), které má vstup nebo výstup v IOConfiguratoru, je v Taktu dostupné jako `IO.<jméno>`:

```takt verify=fragment
IO.Relay = IO.Button;
temperature = IO.OutdoorTemperature;
```

Ve [vazbách portů](/cs/typovane-porty-a-io/) komponent se používá stejně.

| Pravidlo | Podrobnosti |
| --- | --- |
| Zdroj | Čte se `config.xml` a popisy modulů `*.tdd` a `*.tod` ze stejné složky. `CONFIG.ST` se nečte, může být starší. Takt do projektu Mosaicu nic nezapisuje. |
| Jména | Jsou plochá a na velikosti písmen v nich nezáleží. |
| Směr | Vstupy jsou jen ke čtení. Výstupy lze číst i měnit. |
| Vypnutá zařízení | Jejich jména se nepřevezmou. |
| Obraz celého modulu a jiné nepodporované typy | Jméno se převezme, ale jeho použití překladač odmítne (chyba [TK1012](/cs/diagnostika-taktu/#tk1012)). |
| Chybějící popis modulu, neznámý objekt nebo dvojí jméno | Projekt nelze přeložit (chyba [TK0100](/cs/diagnostika-taktu/#tk0100)). |

Co překladač načetl, vypíše příkaz:

```powershell
takt io House.taktproj
```

Každý řádek obsahuje jméno `IO.<alias>`, typ, směr `in` nebo `out` a původní cestu v modulu.

## Globální proměnné ze ST

Proměnné `VAR_GLOBAL` a struktury ze souborů uvedených v `iecSources` zná Takt bez další práce. Stejně tak rozhraní z knihoven v `libraries`. Víc v kapitole [Spolupráce s IEC](/cs/spoluprace-s-iec/).

## Katalog symbolů

Proměnné, které Takt nemá odkud přečíst, popiš v souboru `*.symbols.json`. Typicky jde o projekt bez IOConfiguratoru nebo o ST, jehož zdroj nechceš do `iecSources` přidat.

```json
{
  "globals": [
    { "name": "EXISTINGALARMSTATE", "type": "BOOL", "access": "readwrite" }
  ],
  "io": [
    { "path": "Study.MainButton", "symbol": "r1_p3_DI1", "type": "BOOL", "access": "read" }
  ]
}
```

V projektu soubor uveď v `"symbols": ["muj.symbols.json"]`, na příkazové řádce volbou `--symbols`.

| Klíč | Význam | Výchozí |
| --- | --- | --- |
| `globals[].name` | Jméno proměnné. V Taktu ho píšeš přímo nebo po deklaraci `extern`. | povinný |
| `io[].path` | Jméno pod `IO.`, může mít více částí: `IO.Study.MainButton`. | povinný |
| `symbol` | Skutečné jméno v projektu Mosaicu. | `name`, u I/O poslední část `path` |
| `type` | Typ IEC, například `BOOL`, `INT`, `REAL`. | povinný |
| `access` | `read` (totéž je `readonly` a `input`) nebo `readwrite` (totéž je `write` a `output`). | `readwrite` pro `globals`, `read` pro `io` |

Katalog překladač nemá s čím porovnat. Špatné jméno nebo typ proto ohlásí až Mosaic, nebo se projeví za běhu. Když je stejné jméno I/O v katalogu i v IOConfiguratoru, projekt nelze přeložit (chyba [TK0100](/cs/diagnostika-taktu/#tk0100)).
