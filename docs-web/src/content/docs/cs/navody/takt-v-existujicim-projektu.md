---
title: Takt v existujícím projektu Mosaicu
slug: cs/takt-v-existujicim-projektu
description: Jak přidat Takt k hotovému programu v ST a převádět ho po částech, aniž přestane fungovat.
---

Fungující program v ST nemusíš přepisovat najednou. Takt a ST mohou v jednom projektu běžet vedle sebe a převést můžeš třeba jen jeden funkční blok. Automatický převod ze ST do Taktu neexistuje, každou část přepíšeš sám.

## Vyber způsob

Rozhodni se podle toho, kdo řídí cyklus.

| Způsob | Cyklus řídí | Hodí se, když |
| --- | --- | --- |
| **A. Knihovna:** ST volá komponenty Taktu | dosavadní ST program | Začínáš. Změna je malá a jde snadno vrátit. |
| **B. Aplikace:** Takt volá dosavadní ST programy | Takt | Většina logiky už je v Taktu a zbytek má zůstat v ST. |
| **C. Jen Takt** | Takt | ST už není potřeba. |

Běžný postup je A → B → C. Ze způsobu A lze kdykoli couvnout tím, že ST začne zase volat původní blok.

V obou smíšených režimech mohou Takt používat [knihovní bloky IEC](/cs/spoluprace-s-iec/), například `TON`, a globální proměnné ze ST.

## Předpoklady

- Záloha celého projektu a program, který jde v současné podobě přeložit bez chyb.
- Seznam vstupů, výstupů a chování části, kterou převádíš. Bez něj nepoznáš, jestli nová verze dělá totéž.
- [Nástroje z instalace](/cs/instalace-nastroju/), nejlépe i s TaktBridge.

## A. Komponenta Taktu volaná ze ST

Tento typ počítá náběžné hrany po dvou a zastaví se na deseti. Atribut `[IecExport]` z něj udělá funkční blok pro ST:

```takt verify=full
[IecExport]
type EdgeCounter
{
    in bool pulse;
    out int count;
    int step = 2;
    bool last;

    void Takt()
    {
        if (pulse && !last && count < 10)
            count += step;
        last = pulse;
    }
}
```

V ST ho použiješ jako každý jiný blok:

```text
PROGRAM prgUser
  VAR
    fbCounter : EdgeCounter;
  END_VAR
  fbCounter(pulse := gPulse);
  gCount := fbCounter.count;
END_PROGRAM
```

Postup:

1. Založ `.taktproj` bez jakéhokoli `program`. Takový projekt je knihovna a cyklus v něm Takt nevytváří.
2. Spusť `takt build`. Vzniknou `<jméno>.decl.mos` a `<jméno>.iec.st` s deklarací bloku.
3. Zařaď je do projektu Mosaicu **před** soubory ST, které blok používají. `<jméno>.mos` nebo zdroje `.takt` patří za ně.
4. V ST vyměň volání jednoho původního bloku za nový. Konfiguraci úloh `.mcf` neměň.
5. Přelož, vyzkoušej v simulátoru a porovnej s původním chováním.

**Očekávaný výsledek:** program běží v původní úloze a ostatní ST se nezměnilo. Kompletní příklady jsou v repozitáři v `examples/09-library-for-st` a `examples/CP1001Projects/Project1TaktLib`.

| Omezení | Důsledek |
| --- | --- |
| Porty jen `in` a `out` vestavěných typů. | Strukturu předej po členech. |
| V exportovaném typu nesmí být jiná komponenta Taktu ani metoda s lokálním polem. | Překladač ho odmítne (chyba [TK9001](/cs/diagnostika-taktu/#tk9001)). Pomocné funkce volat smíš. |
| Exportovaný typ volej jen z jedné úlohy. | Dvě úlohy by si přepisovaly společnou paměť pro parametry. Překladač to nepozná. |
| Do hloubky volání se počítá i ST. | Takt připočte jednu úroveň. Těsně pod limitem upozorní (varování [TK4018](/cs/diagnostika-taktu/#tk4018)), nad ním sestavení odmítne (chyba [TK4010](/cs/diagnostika-taktu/#tk4010)). |
| Projekt nemá `program`. | Nelze použít `iecPrograms` (chyba [TK0100](/cs/diagnostika-taktu/#tk0100)) ani `webViews` (chyba [TK5012](/cs/diagnostika-taktu/#tk5012)). |
| `rising` ani jiné detektory změn a času v exportovaném typu použít nelze. | Překladač je odmítne (chyba [TK2041](/cs/diagnostika-taktu/#tk2041)). Předchozí stav si pamatuj sám, jako tady v `last`, na čas použij `TON`. |

## B. Takt řídí cyklus a volá ST

Když `.taktproj` obsahuje `program`, vytváří hlavní proces `P 0` Takt. Zbylé programy v ST uveď v projektu:

```json
"iecSources": ["Old.st"],
"iecPrograms": ["prgOld"]
```

1. V konfiguraci úloh `.mcf` odeber programy, které teď volá Takt. Jinak by hlavní cyklus vznikl dvakrát nebo by program běžel dvakrát za cyklus.
2. Každý program z `iecPrograms` musí být deklarovaný v některém souboru z `iecSources`.
3. Přelož a zkontroluj pořadí: v každém cyklu se nejdřív vykoná program Taktu a po něm programy ST v uvedeném pořadí.

Z `iecSources` zná Takt i globální proměnné, struktury a funkční bloky ST. Proměnné můžeš číst a měnit přímo jménem a z bloku vytvořit instanci stejně jako z knihovního. ST naopak nevidí proměnné Taktu; předej mu je přes globální proměnnou deklarovanou v ST.

Příklad je v `examples/07-mixed-takt-st`.

## Postupný převod

1. **Začni na okraji.** Vyber blok s jasnými vstupy a výstupy a bez vazby na zbytek programu.
2. **Přepiš ho jako komponentu** a zapoj způsobem A. Vstupy a výstupy zatím nech na ST.
3. **Porovnej obě verze.** V simulátoru nech běžet starý i nový blok na stejných vstupech a sleduj, jestli se výstupy neliší. Na výstup PLC smí zapisovat jen jeden.
4. **Smaž starý blok** až po ověření na PLC.
5. **Opakuj**, dokud v ST nezůstane jen volání komponent. Pak přejdi na způsob B: zapojení přesuň do `program` a z ST nech jen to, co převádět nechceš.
6. **Vstupy a výstupy** nahraď jmény z [IOConfiguratoru](/cs/symboly-a-io/). Zapojení pak kontroluje překladač.

Na co si při přepisu dát pozor:

- ST převádí mezi číselnými typy volněji. V Taktu zúžení i změnu znaménka napiš [výslovně](/cs/typove-konverze/).
- Pozice v řetězcích se v ST počítají od jedné, v Taktu [od nuly](/cs/retezce-kodovani/#přepis-ze-st).
- `retain` proměnné nepřenášej mezi ST a Taktem za provozu. Změna deklarací může zničit uložené hodnoty.
- Časy si nepočítej cykly. Použij [časové funkce](/cs/casovani-v-praxi/).

## Jak ověřit, že převod nic nerozbil

Porovnej chování na stejném seznamu situací jako na začátku a přidej ty, na které se zapomíná: start s drženým tlačítkem, teplý restart a výpadek čidla. Potom postupuj podle [návodu k nasazení](/cs/nasazeni-na-plc/) a zálohu původního projektu si nech.
