---
title: Podmíněný překlad a preprocesor
slug: cs/preprocesor
description: Výběr zdroje před parsováním, vlastní symboly a volba cíle PLC.
---

Preprocesor rozhoduje, které řádky zdroje se předají parseru. Symboly vyjadřují nastavení překladu, například cílovou platformu. V ukázce dostane každá platforma jednu deklaraci `filterWindow`.

```takt verify=body
#if FOXTROT_2
    time filterWindow = 20ms;
#elif FOXTROT_K || FOXTROT_L
    time filterWindow = 30ms;
#else
    #error Neznámý cíl překladu
#endif
```

## Syntaxe

![Podmíněný blok preprocesoru](/generated/cs/syntax/preprocessorBlock.svg "Podmíněný blok preprocesoru")

![Podmínka preprocesoru](/generated/cs/syntax/preprocessorCondition.svg "Podmínka preprocesoru")

![Logické nebo v podmínce preprocesoru](/generated/cs/syntax/ppOr.svg "Logické nebo v podmínce preprocesoru")

![Logické a v podmínce preprocesoru](/generated/cs/syntax/ppAnd.svg "Logické a v podmínce preprocesoru")

![Rovnost v podmínce preprocesoru](/generated/cs/syntax/ppEquality.svg "Rovnost v podmínce preprocesoru")

![Operand podmínky preprocesoru](/generated/cs/syntax/ppOperand.svg "Operand podmínky preprocesoru")

## Direktiva a aktivní větev

Direktiva začíná `#` jako prvním znakem řádku kromě odsazení mezerami nebo tabulátory. V aktivním kódu se `#` uvnitř komentáře či řetězce nepovažuje za začátek direktivy.

| Direktiva | Účinek |
| --- | --- |
| `#if`, `#elif`, `#else`, `#endif` | Zpracuje první splněnou větev; bloky lze vnořovat. Stavba a podmínky direktiv musí být platné i v neaktivní větvi. |
| `#define SYMBOL`, `#undef SYMBOL` | V aktivní větvi mění symboly od místa deklarace dál v **tomtéž souboru**. |
| `#error zpráva`, `#warning zpráva` | V aktivní větvi ohlásí chybu nebo varování. |
| `#region název`, `#endregion` | Označení úseku pro editor; překladač řádky vynechá a párování nekontroluje. |

## Podmínky a symboly `#if`, `#elif`

Jednoduchý operand podmínky za `#if` nebo `#elif` je `true`, `false` nebo jméno symbolu, například `TRACE` v `#if TRACE`. Pokud symbol `TRACE` pro dané místo překladu není definovaný, podmínka je nepravdivá. Stejnojmenná běhová proměnná výsledek neovlivní. Operátory od nejvyšší priority: závorky, `!`, `==` / `!=`, `&&`, `||`. Vnoření závorek je omezené na 128 úrovní. Nejde o výrazy Taktu: proměnné, běžné `const` ani typy tu nejsou dostupné.

Na začátku každého souboru platí projektové `defines` a symboly z `--define SYMBOL`. Jejich velikost písmen se rozlišuje. `TAKT` a platformní symboly `FOXTROT_2`, `FOXTROT_K`, `FOXTROT_L` jsou vyhrazené; aktuální překlad nastavuje příslušný symbol pro cíl F2, K nebo L.

V neaktivní větvi se kontrolují jen podmínky a párování `#if`, `#elif`, `#else` a `#endif`. Ostatní řádky začínající `#` se přeskočí, i kdyby obsahovaly neznámou direktivu.

Neaktivní zdroj se vynechá dřív, než jej dostane parser; řádky, sloupce a offsety aktivního kódu zůstanou zachované. Tím se `#if` liší od [`static if`](/cs/konstanty-a-staticke-podminky/#kontrola-a-výběr-při-překladu), jehož obě větve musí být syntakticky platné.

Neplatná direktiva, podmínka nebo párování zastaví překlad (chyba [TK0013](/cs/diagnostika-taktu/#tk0013)). V aktivní větvi direktiva `#error` vyžádá chybu (chyba [TK0014](/cs/diagnostika-taktu/#tk0014)) a `#warning` vyžádá varování (varování [TK0015](/cs/diagnostika-taktu/#tk0015)).

Chybějící zakončení podmíněného bloku překladač odhalí i uvnitř metody:

```takt verify=body expect=TK0013
#if TAKT
int counter = 0;
```

Zařazení této fáze do řetězce překladu ukazuje [architektura překladače](/cs/architektura-prekladace/).
