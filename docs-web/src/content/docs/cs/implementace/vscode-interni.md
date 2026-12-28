---
title: Jak rozšíření VS Code používá překladač
slug: cs/implementace-vscode
description: Datové rozhraní editoru a statický graf závislostí nezávislý na běhu PLC.
---

Statický graf lze získat i bez editoru a bez připojeného PLC:

```sh
takt check MyProject.taktproj --dependency-graph dependencies.json
```

Rozšíření překládá data překladače na navigaci a vizualizaci, nikoliv zdroj Taktu na vlastní konkurenční symbolový model. Graf se dá vygenerovat i volbou `--dependency-graph` u `takt build`.

## Dva druhy dat editoru

**Dynamický dotaz na zdroj.** Tokenové zvýraznění má vlastní TextMate gramatiku, ale sémantické členy, typy a podmíněně neaktivní rozsahy může editor získat z kompilátoru. Příkazy `editor-projects`, `editor-members` a `editor-inactive` čtou požadavek JSON ze standardního vstupu. Dotaz může nést neuložený text; výsledek odkazuje na zjištěný projekt a nastavení. Samostatný `builtin-members` exportuje katalog, který používá i binder. V nejednoznačném kontextu nemá editor svévolně vybrat jiný projekt a ukazovat jeho podmínky preprocesoru.

**Graf pro konkrétní analýzu.** CLI zapíše verzované JSON atomicky. Známá rekurze nebo překročení limitu nevylučuje uložení grafu, pokud byl sestaven. Pokud se analýza nedostane dost daleko, uvede důvod nedostupnosti. Rozšíření může výsledek zneplatnit po změně některého vstupu; dokud nesedí obsah otevřeného zdroje, nemá používat staré pozice.

## Kontrakt grafu (schéma 1)

| Pole | Co použití vyžaduje |
| --- | --- |
| `schemaVersion`, `projectId`, `revision` | Zkontrolovat verzi schématu. ID určuje projekt, revize je otisk obsahu analýzy; není to `TaktRevision` běžící v PLC. |
| `files`, `projectFiles`, `configurationFiles` | Zpracovat zdrojové a projektové vstupy. Textové otisky slouží k porovnání zdrojů, ne jako identifikátor binárního sestavení. |
| `nodes`, `edges` | Rozlišovat deklaraci a její jednotlivé instance. Hrana má svůj druh, zdroj, příznak synchronnosti a u alternativ případně společný identifikátor místa. |
| `entryPoints`, `cycles`, `depthResults`, `diagnostics` | Interpretovat zjištěnou hloubku ve vazbě na konkrétní vstup a cíl; neznámé části neměnit na nulovou hloubku. |
| `sequenceBodies` | Volitelná uspořádaná reprezentace těla pro statický sekvenční pohled. Podmínka je popisek, ne zaznamenaná hodnota při běhu. |

Zdrojové rozsahy v exportu používají nulově indexovaný řádek a sloupec v UTF-16, s exkluzivním koncem. CLI diagnostika ve formátu `soubor(řádek,sloupec)` je naopak určena člověku a používá pozice od jedné.

### Kdy výsledek není úplný

Nepřímé volání může odkazovat na více možných instancí. Tělo externího IEC volání může být neprůhledné. Graf pak stále může obsahovat užitečné známé vztahy nebo cyklus, ale nedokazuje úplnou absenci synchronní rekurze v neznámé části. `Tasks.Work.Enable()` vytváří nesynchronní vztah k úloze; není hranou pro výpočet hloubky synchronního volání.

Sekvenční pohled zobrazuje strukturu podmínek, smyček, argumentů a událostí. Nevypovídá o počtu průchodů smyčkou ani o zvolené větvi v určitém cyklu PLC. Vykreslení závislostí, analýza dosahu a navigace fungují nad statickým grafem; runtime trasování je v původním plánu vedeno samostatně jako odložený bod E09.9.

Podrobnosti schématu, kontrol a pohledů jsou v `docs/language-constructs/E09-vscode-dependency-graph.md`, § 15. V implementaci jsou autoritativní `Compilation.Dependencies` a `Takt.Cli/DependencyExport.cs`; frontend řeší načtení, kontrolu verze, filtrování a vykreslení v `TaktWorkbench/src/takt/graph*.ts` a `TaktWorkbench/src/webview/`.
