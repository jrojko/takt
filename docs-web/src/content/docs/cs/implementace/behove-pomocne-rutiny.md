---
title: Vestavěné operace a pomocný běhový kód
slug: cs/behove-pomocne-rutiny
description: Katalog typovaných členů, lowering řetězců a reaktivity a sdílené rutiny v Taktu.
---

Vestavěná operace nemusí znamenat jedinou instrukci PLC. Tato metoda má krátký zápis, ale překladač k ní doplní čtení zprávy, hledání klíče, validaci a zápis:

```takt verify=full
global string[80] message;
global int position;
global bool valid;
program
{
    void Takt()
    {
        valid = json.parse(message, { "position": out position });
    }
}
```

## Čtyři způsoby implementace

| Mechanismus | Příklad a důsledek |
| --- | --- |
| Konstantní hodnota | `int.MaxValue` nevyžaduje čtení z instance. Binder rozpozná vestavěný člen a typ určuje konkrétní hodnotu. |
| Snížení konstrukce do běžného IR | Řetězcový `Substring` omezí pozici a délku na aktuální text, zachová pořadí vyhodnocení a uvnitř může použít nízkoúrovňovou operaci Mosaicu. Instrukce pojmenovaná podle IEC neznamená veřejnou IEC funkci Taktu. |
| Skrytý stav instance | Pro výskyty reaktivních konstrukcí (například `rising`, `changed`, `prev`) přidělí binder vlastní sloty. Lowering je aktualizuje při skutečném dosažení výrazu; nepřečtený výraz ve vynechané větvi se neaktualizuje. Nejde o globální službu, která by sama sledovala všechny proměnné PLC. |
| Sdílená rutina ze zdroje Taktu | Při potřebě čtení JSON, části kalendáře nebo tangensu překladač doplní interní kompilační jednotku. Volání z ní jsou běžnou součástí analýzy a emise, nikoli nová runtime instrukční sada. |

Jednotný katalog vestavěných **členů** je `BuiltinMembers.cs` (jméno, druh, signatura, typ příjemce, dostupnost a text). Stejné položky využívá binder i [editor](/cs/implementace-vscode/). Některé jazykové konstrukce a volné funkce mají vlastní analýzu mimo tento katalog; výpis `takt builtin-members` proto sám o sobě není seznamem všech možností Taktu.

### Dva průchody JSON

`SemanticAnalyzer.Json` zkontroluje mapu, cíle, typy hodnot a konstantní cesty. `FunctionLowering.Json` zachytí cílové adresy (včetně indexů), zkopíruje zprávu do vstupu scanneru a v prvním průchodu ověří hodnoty bez zápisu. Teprve po úspěchu zopakuje převody a zapisuje; nemusí držet mezikopii všech výsledků. „Všechno, nebo nic“ se týká chyb v datech jednoho čtení, nikoliv souběhu několika procesů.

Scanner `JsonRuntime.takt` pracuje bez DOM a dynamické alokace. Limit vstupu je 255 bajtů a vnoření 32 úrovní. Buffery vstupu, klíče a textu jsou sdílené; nepoužívej čtení z více procesů, které se mohou přerušit. Podporovaný režim UTF-8 nevytváří druhou překódovanou kopii zprávy. Čas a zásobník je nutné měřit zvlášť na cíli; krátký zápis není důkaz malé ceny za cyklus. Záznam `docs/language-constructs/json.md` odlišuje simulátor F2 od dosud neověřeného běhu nového režimu na K a fyzickém PLC.

Serializace používá jinou cestu: z tvaru hodnoty vzniká typovaná JSON šablona. Nevolá scanner jen proto, že v názvu operace je JSON. Při čtení i zápisu se vyplatí testovat mez kapacity v **bajtech** a sledovat, jak se zachová sledovaný řetězec.

### Proč tangens má dvě interní funkce

`TangentRuntime.cs` specializuje stejnou šablonu pro `float` a `double`. Výpočet sdílí tabulku pro redukci argumentu; nemusí se vložit do každého volajícího místa. Běžné analýzy dosahu a hloubky počítají s jeho voláním stejně jako s voláním zdrojové funkce. Při kontrole numerických hran je užitečné odlišit konstantní výpočet v kompilátoru, instrukce Mosaicu a tyto emitované rutiny. Regrese jsou v `MathFunctionTests.cs`, pro kalendář v `CalendarPartsTests.cs`, pro řetězce v `StringMethodTests.cs` a `TrackedStringTests.cs`.
