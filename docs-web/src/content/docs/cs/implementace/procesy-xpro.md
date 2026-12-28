---
title: Od procesních atributů k xPRO
slug: cs/implementace-procesu
description: Vstupní body, inicializace a nativní aktivační bity na Foxtrotu.
---

Procesní atribut nepřepisuje tělo metody. Registruje ho jako jeden z nativních vstupů Foxtrotu.

```takt verify=full
global int passes;
program Plan
{
    [Cycle] void Tick() { if (passes == 0) Tasks.Work.Enable(); }
    [Task] void Work() { passes = passes + 1; Tasks.Work.Disable(); }
}
```

Překlad pro F2 vypíše `task Work: P10 (%S25.1)`. V metodě `Tick` zapíše `bool -1` do systémového bitu, v metodě `Work` po zvýšení čítače `bool 0`. Samotný P0 pracovním tělem neprochází; zavolá jej až nativně plánovaný vstup. Z výsledného `.mos`:

```text
P     0                            ; cyclic process
 LEA  __root
 CAL  M_Plan_Tick
E     0

P     10
 LEA  __root
 CAL  M_Plan_Work
E     10
```

Obě metody mají společný kořen `__root`. Vygenerované `WR %S25.1` nastavuje plánování, nikoli novou instanci, frontu nebo paralelní vlákno. Přímé `Work()` by naopak bylo okamžité synchronní volání. Pozdější vykonání aktivní úlohy určuje PLC.

## Kdo sestaví plán

1. **Parser** zachytí tvar atributu v AST, neřeší jeho smysl.
2. **Import** přečte známou obsazenost: dvojice konfigurací `TASK ... (Number := n)` a `PROGRAM ... WITH ...` v projektových ST zdrojích a `.mcf` projektu Mosaicu. Číslo úlohy bez přiřazeného IEC programu samo o sobě proces neobsadí.
3. **Binder** kontroluje příslušnost ke kořenovému programu, bezparametrickou metodu `void`, kombinace a dostupnost vstupu. Výslovné `[Cycle]` má přednost před implicitní neanotovanou `Takt()`. Úlohy se přidělují v deklarovaném pořadí od P10 do P40 s vynecháním známých IEC slotů. Kolize pevného procesu mimo P0 je chybou. Syntetický symbol `Tasks` nese již vyřešené číslo procesu.
4. **IR a backend** drží seznam metod podle čísla procesu a pro každou v pořadí emitují `LEA __root` a `CAL`. `.mcf` překladač kvůli registraci procesů nepřepisuje. V grafu volání jsou operace s příznakem úlohy jiné než synchronní hrany volání.

Adresu systémového bitu pro proces `p` dává bajt `24 + (p - 1) / 8` a bit `(p - 1) % 8` s celočíselným dělením. Například P10 odpovídá `%S25.1`, P17 `%S26.0`, P40 `%S28.7`. Aplikační kód by měl pracovat se symbolickým `Tasks.Work`: po změně obsazení nemusí stejné jméno zůstat na původním čísle.

## P58, P0 a P64 mají různé role

| Vstup | Co vrstva kódu řeší |
| --- | --- |
| P58 | Potřebnou inicializaci statických hodnot, vazeb, instancí, případně IEC inicializátorů. Nemá uživatelský atribut. |
| P62, P63 | Aplikační metody pro teplý a studený restart. Nejsou alternativním úložištěm ani náhradou P58. |
| P0 | Záznam časové základny cyklu, je-li použit; případné zpracování vstupních příkazů webového přehledu; `[CycleStart]`, cyklické metody, `[CycleEnd]`, explicitní seznam `iecPrograms` a poté případné balení stavů pro webový přehled. |
| P64 | Samostatný nativní konec cyklu. Není synonymem obalu `[CycleEnd]` uvnitř P0. |

`Cycle.Delta` čte milisekundový čítač `%SL52` na začátku P0 a srovnává jej se vzorkem z předchozího cyklu; v prvním cyklu je rozdíl nulový. `Cycle.Count` se zvyšuje v obalu cyklu, pokud jej program používá. To není časová základna vyvozená z toho, kolikrát se konkrétní metoda sama zavolala.

Explicitní `iecPrograms` stanoví pořadí přímých volání uvnitř generovaného P0. Není to obecná kontrola pořadí vůči jinému, samostatně plánovanému IEC P0.

## Diagnostika a ověření

- Metoda cyklu nesmí mít parametry, takže `[Cycle] void Tick(int value)` překladač odmítne (chyba [TK5002](/cs/diagnostika-taktu/#tk5002)). Nepovolí ani opakování téhož atributu (chyba [TK5007](/cs/diagnostika-taktu/#tk5007)). Nativní proces nelze přidělit například při kolizi s IEC či vyčerpání rozsahu úloh (chyba [TK4028](/cs/diagnostika-taktu/#tk4028)).
- `tests/Takt.Tests/CodeGen/ProcessTests.cs` ověřuje pořadí registrace, sdílený stav, volné sloty, systémové bity a kódy chyb. `IecProcessOccupancyTests.cs` testuje získání obsazenosti z konfiguračních zdrojů.
- `TaktCompiler/tests/verify/NativeProcesses.taktproj` je cílený integrační program. [Popis L05](https://github.com/jrojko/takt/blob/main/TaktCompiler/docs/language-constructs/L05-program-processes.md) uvádí 17 běhových kontrol na F2, 13 na K a 13 na fyzickém CP1001L (HW 2.8, SW B.4, 3. 12. 2026). Běh P6–P9 a teplý restart K a L v tomto záznamu uzavřené nejsou. Ukázka Plan nahoře dokládá emisi, ne nové běhové měření.

Přehled uživatelského zápisu a doporučení k použití je v [procesních atributech](/cs/procesni-atributy/).
