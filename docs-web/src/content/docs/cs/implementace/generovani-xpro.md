---
title: Generování xPRO
slug: cs/generovani-xpro
description: Skutečný výstup jedné metody, volací konvence a struktura generovaných souborů.
---

Následující program při každém vykonání P0 přepne globální bit. Ulož ho jako `Sample.takt`.

```takt verify=full
global bool signal;

program
{
    [Cycle]
    void Takt()
    {
        signal = !signal;
    }
}
```

```sh
takt dump-ir Sample.takt --target F2
takt build Sample.takt --target F2 --name Sample -o out
```

### Dva skutečné výstupy

Výňatek z `dump-ir`. Globál a zápis jsou ještě vyjádřeny jazykem IR, bez registrů a instrukcí Mosaicu.

```text
global bool signal

struct <program>

method <program>.Takt() : void
  # 8: signal = !signal;
  signal = (not signal)
```

Výňatky z výsledného `out/Sample.mos` pro F2:

```text
#reg bool G_signal
```

```text
P     61
M_program_Takt:
 LINK 0                         ; X = this
; signal = !signal;
 LD   G_signal
 NEG                            ; logical not (bool = all bits)
 WR   G_signal
M_program_Takt_end:
 ULNK
RET
E     61
```

```text
#reg P_program __root

P     0                            ; cyclic process
 LEA  __root
 CAL  M_program_Takt
E     0
```

`P 61` zde obaluje tělo podprogramu a není pravidelným vstupním bodem aplikace. Nativní vstup P0 připraví adresu jediné kořenové instance a zavolá metodu; `NEG` odpovídá reprezentaci `bool` (pravda má všechny bity nastavené). Příklad byl přeložen kompilátorem, nikoliv spuštěn v PLC v rámci této příručky.

## Co rozhodne překladač před generováním xPRO

Složitější příkazy rozepíše `FunctionLowering.cs` na jednoduché operace v mezikódu (IR). Hledá-li se například důvod, proč setter dostal určitou hodnotu, rozhoduje pořadí už v této fázi.

| Konstrukce | Kde a jak vzniká mezikód |
| --- | --- |
| [Řetězené přiřazení](/cs/prikazy-prirazeni/) | `LowerChainedAssignment` zachytí cíle zleva doprava a hodnotu pravé strany jen jednou. Zprava doleva vloží přímé zápisy nebo volání setterů se stejnou hodnotou. |
| [Hromadné volání](/cs/hromadne-volani-metod/) | `LowerArrayCall` zachytí pole a hodnotové argumenty před smyčkou. Do těla `LowerArrayLoop` vloží volání pro právě zpracovávaný prvek. |
| [Agregace](/cs/agregace-a-hromadne-operace/) | `LowerArrayAggregate` volí podle operace logickou nebo číselnou redukci. Podmínka předčasného ukončení patří do smyčky, nikoliv do kódu následujícího po ní. |
| [Synchronní událost](/cs/uzivatelske-udalosti/) | `LowerEmit` pro každý odběr porovná adresu zdroje s adresou vysílající instance. U [odběru pole](/cs/hromadny-odber-udalosti/) předřadí argumentům index prvku. Vrátí-li obsluha události `bool` hodnotu `true`, skok na konec vynechá zbývající obsluhy. |

## Co emitor musí zachovat

- **Jména:** `XProNames` přidává předpony podle role (např. `G_` globál, `M_` metoda), řeší kolize po porovnání bez velikosti písmen (`_c<n>`). Ve ST jménech nesmějí vzniknout zakázané podoby s `__`.
- **Volání:** metoda dostává `this` v A0, `LINK` jej přenese do báze X. Při dalším volání vlastní metody se adresa znovu získá z X (`LEAX byte %X0`); A0 už nemusí držet původní adresu. `ULNK` vyváží rámec. Rozhraní používá adresu instance a čísla návěští místo druhého dědičného objektového modelu; viz [paměť a platformy](/cs/pamet-a-platformy/).
- **Pořadí:** závislé `#defpou` a `#pou` se řadí s ohledem na assembler. Ten nerozliší některé dopředné odkazy (např. `__indx`), a už vůbec ne odkazy mezi soubory v libovolném pořadí.
- **Výrazy:** krátké vyhodnocení `&&`, `||` a větvení `?:` nesmí zavolat vynechanou větev. Při dělení příliš hlubokých výrazů je třeba zachovat pořadí argumentů, příjemce i adresy cíle; výsledek má být ekvivalentní, ne pouze kratší. `RemoveUnreachable` nevypouští data ani nemění layout.
- **Dohledatelnost:** komentáře s řádkem Taktu pomáhají porovnat zdroj s xPRO. Jsou diagnostickou pomůckou a samy o sobě nezajišťují krokování přímo v Taktu. Při chybě překladu nebo nepodporované emisi má přednost diagnostika před nejistým výstupem.

### Výstupní soubory a pořadí

Samostatné `takt build` vypisuje pořadí zdrojů pro Mosaic v `<jméno>.files`. Pokud vzniknou všechny volitelné soubory, pořadí je:

1. `<jméno>.public.st`: ST zrcadlo zveřejněných hodnot.
2. `<jméno>.decl.mos`: deklarace potřebné pro adaptér.
3. `<jméno>.iec.st`: ST adaptéry exportovaných komponent.
4. Projektové soubory ST uvedené v `iecSources`.
5. `<jméno>.mos`: hlavní xPRO včetně použitých procesů.

Zdroje pro Mosaic se ukládají ve Windows-1250, generované assembly používá CRLF. `*.layout.json`, `entities.json` a `*.web.json` jsou metadata, nikoli zdroje, které se mají přidat do seznamu Mosaicu. Integrovaný build předává hlavní xPRO hooku a řeší vytvořené ST soubory podle [integrace Mosaicu](/cs/integrace-mosaicu/).

### Ověření nového způsobu emise

Porovnej `dump-ir`, xPRO a příslušný test v `tests/Takt.Tests/CodeGen/`. Pokud změna potřebuje dosud neověřenou instrukci nebo ABI, nejdřív porovnej výstup ST překladače Mosaicu (experiment X0). Kde ST ekvivalent není, použij krátký měřitelný experiment a ověř jej na dotčených cílech. Změnu referenčního výstupu pak odůvodni v kontextu testu, ne pouze počtem změněných řádků. Další příklady uvádí kapitola [optimalizace a ověření](/cs/optimalizace-a-overeni/).
