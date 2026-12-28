---
title: Optimalizace a ověřování překladače
slug: cs/optimalizace-a-overeni
description: Které optimalizace skutečně probíhají a jak odlišit důkaz v xPRO od zkoušky na PLC.
---

Pokud potřebuješ zjistit, proč operace není ve výsledném `.mos`, začni jazykovou sémantikou, pak výstupem `takt dump-ir` a nakonec xPRO. Tyto pohledy nejsou zaměnitelné: například nedosažitelné metody mohou být přítomné v IR, ale ve výsledném xPRO chybět.

## Co kompilátor dělá

| Krok | Implementace a hranice |
| --- | --- |
| Výpočet konstant při překladu (O01) | Binder zaznamená `ConstantValue`; lowering může přenést už známý výsledek do IR. Jde o výpočet podporovaných konstantních výrazů, ne o obecné šíření známých hodnot proměnných. |
| Nedosažitelná větev a nevydaný kód (O03) | Sémantická kontrola běžného `if` prochází i větví, kterou pak IR vynechá. Nepravdivý test `for` nesmí zahodit jeho inicializaci. Backend odstraní nedosažitelné funkce, ale nemění layouty, globály, publikovaná data a skrytý stav. |
| Neutrální operátory (O04) | U `int` a `uint` například `+ 0`, `* 1` nebo posun o nulu; u `bool` např. `x && true` či `!!x`. Zbylý operand se nadále vyhodnotí se všemi účinky. Nezobecňuj to na desetinné typy ani na výrazy, které by operand vypustily. |
| Vypuštění redundantních kontrol indexu | V generovaných smyčkách pro `foreach`, hromadná volání a agregace nad pevnými poli stačí kontrola meze smyčky, je-li z ní zaručen platný index. Backend pak nevydá `RCHK` pro tento přístup. Explicitní běhové indexy v uživatelském kódu ani indexaci výřezů toto pravidlo nemění. |
| Sdílení pracovních slotů (O10) | Metody téhož typu sdílejí členy Y-rámce; dočasné hodnoty s nepřekrývající se životností a vhodným formátem lze uvnitř metody ukládat opakovaně do stejného slotu. Není to obecná recyklace všech uživatelských lokálů. |
| Dělení hlubokých výrazů (O14) | Backend odhaduje požadavky na zásobník operandů, zachytí dílčí hodnoty do pomocných slotů a přepíše pokračování výrazu. Pořadí vyhodnocování zůstává stejné; úzké celočíselné mezivýsledky nesmějí být předčasně oříznuty. |

K dosažitelnosti patří inicializace, procesní vstupy a jejich háky i metody exportovaného IEC typu. Pak se sledují přímá volání a návěští použitá pro dynamickou vazbu rozhraní. Odstranění metody nemění kód `takt dump-ir` ani pohled grafu závislostí na zdroj. Detaily patří do `XProEmitter.Reachability.cs` a `OptimizationTests.cs`.

## Volitelné optimalizace

V [projektovém souboru](/cs/nastroje-a-mosaic/#co-patří-do-projektu-taktu) můžeš zapnout vybrané průchody. Tady jsou zapnuté všechny dostupné volitelné průchody:

```json
{
  "optimizations": ["O02", "O05", "O06", "O07", "O08", "O09", "O11", "O12", "O15"]
}
```

Bez klíče nebo s `"optimizations": []` jsou aktivní pouze základní průchody. Základní optimalizace z předchozího oddílu zůstávají aktivní. Kódy lze vybírat nezávisle; nejde o stupně optimalizace. Takt pro ně nemá klíčové slovo `inline` ani přepínače typu `-O2`.

| Volba | Co se může změnit ve vygenerovaném kódu | Kde je hranice |
| --- | --- | --- |
| `O02` | Známé konstantní hodnoty lokálů se propagují grafem toku řízení a zjednodušují větve. | Lokály bez uniklé adresy a prověřené skalární operace. |
| `O05` | Místo volání se vloží tělo krátké skalární funkce či přímé metody, malé pomocné metody se stejnou instancí nebo jednoduchého nastavovače. | Argumenty se stále vyhodnotí jednou a ve stejném pořadí. Volání přes rozhraní se tímto průchodem nevkládají. |
| `O06` | Hromadná volání a krátké `foreach` nad pevnými poli lze rozvinout. | Omezená velikost pole a těla, zachování `break` a `continue`. |
| `O07` | Prokázaný cíl rozhraní nebo počítaného vstupu umožní přímý `CAL`. Shodné gettery lze sdílet. | Důkaz neměnné vazby, případně úplná množina možných cílů. |
| `O08` | U prokazatelně neměnné vazby může čtení nebo zápis skalárního portu použít přímo cílovou adresu. Opakované bitové přístupy k neměnnému portu struktury mohou sdílet jednou vypočtenou bázi. | Obecné dynamické či předávané vazby se nepřepisují; úložiště reference se neodstraňuje. |
| `O09` | Přímé bezparametrové metody mohou sdílet variantu podle známé počáteční konfigurace nebo podle přímé či počítané vazby portu. Skutečně konstantní počítaný vstup může být nahrazen hodnotou. | Samotné `readonly` konstantní hodnotu nedokazuje. Nemění se rozložení instance ani identita jejího stavu. Více variant může zvětšit kód. |
| `O11` | Opakovaný čistý výraz nad skalárními lokály se může vyhodnotit jednou. | Zneplatnění po změně operandů a kontrola uniklých adres. |
| `O12` | Skládání celočíselných konstant s xPRO instrukcí a zjednodušování skoků. | Strukturované instrukce, zachování efektu na zásobníku a návěští. |
| `O15` | Prvky pole instancí se stejnými vazbami nastaví po startu jedna společná rutina. | Pořadí vazeb a počátečních hodnot se nemění, rutina vznikne jen při odhadnuté úspoře. |

Při srovnání velikosti programu a doby cyklu sestav stejný zdroj se stejným cílem, měň jen seznam optimalizací a měř na stejném PLC za stejných podmínek. Počet instrukcí sám o sobě dobu cyklu neurčuje.

### Co průchody udělaly

Položka `"optimizationReport": "out/optimization-report.json"` v souboru `.taktproj` zapne zápis reportu při sestavení z příkazové řádky i z Mosaicu. Relativní cesta se počítá od adresáře projektu. Při `takt check` se report nezapisuje.

Při jednorázovém sestavení má `takt build projekt.taktproj --optimization-report report.json` přednost před projektovou cestou. Relativní cesta z příkazové řádky se počítá od pracovního adresáře. Sestavení vypíše souhrn a zapíše JSON s počtem uplatnění jednotlivých pravidel zapnutých průchodů:

```text
Takt optimization report
  O05  Single-return calls inlined                   76
  O09  Calls of specialized variants                 61
  O12  Constants folded into immediate operands     217
  ...
```

Pravidla zapnutého průchodu jsou v reportu i s nulou. Nula znamená, že průchod v programu toto pravidlo nepoužil. Počty jsou místa v kódu, ne vykonání za cyklus. Report vygenerovaný kód nemění. U `O12` report uvádí také počet instrukcí v tělech funkcí před průchodem a po něm.

## Jakou otázku zodpoví který test

1. **Parser a binder:** přijme se zápis, je platný typově a kterou diagnostiku vrací? Ověř v `tests/Takt.Tests/Syntax` a `Semantics`.
2. **IR a vygenerovaný xPRO:** zůstane pořadí vyhodnocení, přesnost mezivýsledků a rozložení rámců? Kontroluj `tests/Takt.Tests/CodeGen`, zejména `OptimizationTests.cs`, `FrameSizeTests.cs` a `CompilerReviewTests.cs`. Zelený test textu instrukcí ještě netestuje běh PLC.
3. **Mosaic a simulátor:** zkus, zda vygenerované soubory do projektu zapadají a hodnoty odpovídají očekávání. Auditní scénáře jsou v `TaktCompiler/tests/review` s vlastním README. Spouštěj je v izolovaném projektu a podle požadavků konkrétního scénáře.
4. **Konkrétní CPU:** provozní časování, chování při restartu a mezní hodnoty ověř na cílovém hardwaru. Záznam výsledku má uvádět rodinu CPU, firmware a konkrétní scénář. Výsledek F2 nelze automaticky přenést na K nebo L.

Při rozdílu mezi těmito vrstvami neoslabuj test očekávání naslepo: nejprve zjisti, zda jde o zdroj, překladač, integraci Mosaicu, nebo běh na cíli.
