---
title: Architektura překladače
slug: cs/architektura-prekladace
description: Vstupy, mezivýsledky a hranice jednotlivých vrstev překladače.
---

Když překlad selže, nejprve zjisti, ve které vrstvě. Na malém programu lze postupně prohlédnout strom syntaxe, výsledek typové kontroly, mezireprezentaci i vygenerovaný xPRO.

```sh
takt dump-ast Sample.takt
takt check Sample.takt
takt dump-ir Sample.takt
takt build Sample.takt --target F2 -o out
```

Soubor `Sample.takt` je v kapitole [Generování xPRO](/cs/generovani-xpro/), včetně skutečných výstupů.

## Pět projektů, pět odpovědností

| Projekt | Přijímá | Vrací nebo vytváří |
| --- | --- | --- |
| `Takt.Syntax` | Text a množinu symbolů preprocesoru | Neměnný AST s pozicemi a diagnostiky. Vnitřní strom ANTLR nepřechází přes hranici vrstvy. |
| `Takt.Interop.Mosaic` | Projekt, knihovny `.mlb`, ST, katalogy a konfiguraci I/O | Zdroje, katalog IEC symbolů a informace o projektu Mosaicu. |
| `Takt.Compiler` | AST, katalog IEC a volby cíle | Symboly, typy, svázaná těla (bound tree), graf závislostí, plán procesů a IR. |
| `Takt.Backend.XPro` | IR a nastavení emise | Text xPRO, případně deklarace, ST adaptéry, PUBLIC zrcadlo a manifest rozložení. |
| `Takt.Cli` | Argumenty příkazu či požadavek editoru nebo Mosaicu | Spojí fáze, vypíše diagnostiky a zapíše výstupy v požadovaném formátu. |

`Compilation.FromSources` zavolá preprocesor a parser pro jednotlivé soubory. Syntaktická chyba v libovolném souboru zastaví analýzu celého programu, aby na chybějících deklaracích nevznikaly zavádějící sémantické chyby. Úspěšný AST neznamená typově správný program. Úspěšné `check` zase neznamená, že daná konstrukce projde backendem nebo následným překladem v Mosaicu. `build` ani `check` nic nenahrávají do PLC.

### Co projde do IR

Sémantická vrstva odliší typ, hodnotu a zapisovatelné místo. Zjednoznační symboly, zaznamená převody a přiřadí argumenty parametrům. Lowering reprezentuje tělo jako příkazy, návěští a skoky; `IrPlace` označuje místo, `IrExpr` výraz. Pozdější fáze už nemá hádat, ke kterému identifikátoru nebo variantě volání zdroj odkazoval.

Například podmíněný výraz lze vyjádřit skoky a dočasnou hodnotou. Do opačné větve se tak za běhu nevstoupí. Při volání se naopak ukládá právě to, co musí přežít vyhodnocení následujících argumentů. Podrobněji viz [vazba a typová kontrola](/cs/vazba-a-typova-kontrola/) a [generování xPRO](/cs/generovani-xpro/).

### Jak rozhodnutí ověřovat

| Úroveň | Co prokazuje | Kam se podívat |
| --- | --- | --- |
| Lexikální a syntaktické testy | Tokeny, dostupné alternativy, přesnost pozic, tvar AST | `tests/Takt.Tests/Syntax/` |
| Sémantické testy | Typový výsledek nebo konkrétní diagnostiku, vazbu jmen a graf závislostí | `tests/Takt.Tests/Semantics/` |
| Testy importu a CLI | Vstupy z Mosaicu, rozhraní příkazů a projektový formát | `tests/Takt.Tests/Interop/`, `tests/Takt.Tests/Cli/` |
| Regrese IR a xPRO | Záměrný výběr instrukcí a shodu generovaných souborů s referenčními výstupy | `tests/Takt.Tests/CodeGen/`, `tests/Takt.Tests/Golden/` |
| Integrace na cíli | Teprve průchod sestavením v Mosaicu a chování v simulátoru nebo PLC | Cílené ověřovací projekty v `TaktCompiler/tests/verify/` |

Sestavení překladače používá .NET 10 a pro generování parseru Javu; konkrétní verzi SDK předepisuje `global.json`. Běžný začátek v `TaktCompiler/` je `dotnet build Takt.slnx` a `dotnet test tests/Takt.Tests`. Podrobněji viz [optimalizace a ověření](/cs/optimalizace-a-overeni/) a [pomocný běhový kód](/cs/behove-pomocne-rutiny/). Zlaté výstupy se neaktualizují proto, aby zmizel nečekaný rozdíl. Nejdřív se musí vysvětlit, zda se změnila reprezentace, pořadí vyhodnocení nebo ABI.

## Kde hledat příčinu

- `src/Takt.Syntax/SyntaxParser.cs` a [formální gramatika](/cs/formalni-gramatika/): chyba před vznikem AST.
- `src/Takt.Compiler/Compilation.cs` a `src/Takt.Compiler/Binding/`: platný tvar s neplatným významem.
- `src/Takt.Compiler/IR/IrLowering.cs` a `src/Takt.Backend.XPro/XProBackend.cs`: rozdíl mezi kontrolou a generováním.
- `docs/design-decisions.md`: platná rozhodnutí a jejich důvody.

Odkazy na zdroj v této části používají cesty uvnitř projektového repozitáře. Pro práci s nimi otevři checkout revize uvedené v příručce. Konvence generovaného kódu popisuje `docs/xpro-backend-plan.md`, postup pro novou konstrukci `docs/developers/development.md` v kořeni repozitáře.
