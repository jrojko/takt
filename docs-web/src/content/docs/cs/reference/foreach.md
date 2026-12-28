---
title: Cyklus foreach
slug: cs/cyklus-foreach
description: Průchod polem hodnot, instancí nebo referencí bez vlastního čítače.
---

Cyklus `foreach` postupně zpřístupňuje prvky pole. V hlavičce je uveden typ a jméno pro aktuální prvek a za `in` následuje zdrojové pole. Index spravuje smyčka a její tělo k němu nemá samostatný přístup.

~~~takt verify=body
int[3] samples = [4, 8, 15];
int total = 0;
foreach (int sample in samples)
    total += sample;
~~~

V příkladu má `sample` postupně hodnoty 4, 8 a 15; `total` nakonec obsahuje 27.

## Syntaxe

![Foreach s nepovinným ref, typem a jménem prvku, zdrojovým polem a tělem](/generated/cs/syntax/foreachStmt.svg "Cyklus foreach · Průchod polem")

## Co znamená proměnná v těle

| Zdroj | Zápis | Přístup k prvku |
| --- | --- | --- |
| Pole obyčejných hodnot včetně řetězců a struktur | `foreach (int sample in samples)` | Čtení aktuálního prvku i jeho členů. Zápis přes proměnnou průchodu není povolen. |
| Pole vlastněných komponent | `foreach (Lamp lamp in lamps)` | Volání metod původní instance a přístup k jejím členům podle běžných pravidel. Instance se nekopíruje. |
| Pole již svázaných referencí | `foreach (ref int value in values)`, `foreach (ref ILamp lamp in group)` | Přístup k původnímu cíli. Přiřazení do zapisovatelného cíle mění jeho hodnotu, nikoli vazbu reference. |

Typ musí přesně odpovídat typu prvku, včetně kapacity řetězce. Překladač neodvodí typ z `var` jako C#: hledá deklarovaný typ tohoto jména, který běžně neexistuje (chyba [TK1003](/cs/diagnostika-taktu/#tk1003)). Neplatí ani implicitní rozšiřování, takže `foreach (int item in …)` není platný zápis pro pole `short`. Neodpovídající typ, jiný zdroj než pole nebo nesprávné použití `ref` překladač odmítne (chyba [TK2019](/cs/diagnostika-taktu/#tk2019)).

:::caution[Jen pro čtení neznamená zmrazená kopie]
Při průchodu polem hodnot jméno `sample` zpřístupňuje aktuální prvek pro čtení. Totéž platí pro čtení členů struktury. Pokud se v těle změní právě procházený prvek jinou cestou, další čtení přes proměnnou průchodu může vrátit novou hodnotu. Samostatná lokální kopie si naopak zachová původní vzorek. Přímý zápis přes proměnnou průchodu překladač odmítne (chyba [TK3014](/cs/diagnostika-taktu/#tk3014)).
:::

## Pořadí a ukončení

- Pole se vybere jednou při vstupu do smyčky. U zdroje jako `zones[GetZone()].readings` se `GetZone()` nevolá pro každý prvek.
- Jednorozměrné pole se prochází od **své dolní meze** nahoru. Pole s vlastními mezemi tedy nezačíná nutně indexem nula. U vícerozměrného pole se nejrychleji mění poslední index: například pole `int[2, 1..3]` má pořadí `[0, 1]`, `[0, 2]`, `[0, 3]`, `[1, 1]`, `[1, 2]`, `[1, 3]`.
- Prázdné pole referencí s odvozenou délkou tělo vůbec nespustí. Je-li stejná reference v poli dvakrát, tentýž cíl se navštíví dvakrát.
- `continue;` přeskočí zbytek těla a přejde na další prvek. `break;` ukončí nejbližší smyčku či vnořený `switch`, `return` celou metodu nebo funkci.
- Konstantní tabulku deklarovanou jako `const T[N]` překladač v `foreach` nepřijme (chyba [TK2108](/cs/diagnostika-taktu/#tk2108)). Prvky konstantní tabulky jsou dostupné přes index, například v [cyklu `for`](/cs/cyklus-for/).

## Průchod polem referencí

~~~takt verify=full
type ResetGroup
{
    ref int[] counters;

    void Clear()
    {
        foreach (ref int counter in counters)
            counter = 0;
    }
}

program
{
    int north;
    int south;
    ResetGroup group = { counters = [&north, &south] };

    void Takt() { group.Clear(); }
}
~~~

`counter = 0;` postupně vynuluje `north` a `south`. `ref` tady neznamená „udělej obyčejný prvek pole zapisovatelný“, ale „projdi existující pole referencí“. V poli referencí na rozhraní se přes proměnnou smyčky volá metoda skutečné instance, například `foreach (ref ILamp lamp in group) lamp.SwitchOff();`.

## Kdy dát přednost jinému zápisu

| Zápis | Co umožňuje |
| --- | --- |
| `foreach` | Vlastní výpočet, podmínku nebo ukončení pro každý prvek. Výraz v těle se vyhodnotí v každé iteraci, která k němu dojde. |
| [`for`](/cs/cyklus-for/) | Přístup k indexu, vlastní pořadí nebo krok a zápis do pole hodnot přes index, například `samples[i]`. |
| [`lamps.SetBrightness(level);`](/cs/hromadne-volani-metod/) | Stejný příkaz pro všechny instance; hodnotové argumenty se vyhodnotí jednou před průchodem. |
| [`any(lamps.IsOn())`](/cs/agregace-a-hromadne-operace/) | Jediný souhrnný výsledek, bez vlastního těla smyčky. |

Stejně jako `for` běží celý průchod uvnitř jednoho volání metody. Neposune jeden prvek do každého dalšího cyklu PLC. V těle smyčky má jeden zápis stavové konstrukce, například `rising(...)`, společnou historii napříč iteracemi; samostatnou historii každého zařízení lze uchovávat v jeho instanci. U reaktivních výrazů jako `pulse(...)` překladač na sdílený stav ve smyčce upozorní (varování [TK2098](/cs/diagnostika-taktu/#tk2098)). Příklady ovládání více zařízení najdeš v [Taktu v praxi](/cs/skupiny-zarizeni/).
