---
title: Příkazy a řízení toku
slug: cs/prikazy-rizeni
description: Podmínky, cykly, větvení a předčasné ukončení.
---

Příkazy řízení toku určují, které části metody nebo funkce se provedou a kolikrát. Zápisy `=`, `+=` a další mění hodnotu; jejich přehled je v kapitole [Příkazy přiřazení](/cs/prikazy-prirazeni/).

<span id="syntaxe"></span>

<span id="větvení"></span>

## Větvení `if`, `else` a `switch`

### Podmíněný příkaz `if`

![Podmínka a nepovinná větev else](/generated/cs/syntax/ifStmt.svg "Podmíněný příkaz if")

| Tvar | Pravidlo |
| --- | --- |
| `{ … }` | Blok vytváří obor lokálních jmen. |
| `if (c) s; else t;` | `c` je `bool`, větev `else` náleží nejbližšímu nezakončenému `if`. |
| `static if (c) … else …` | `c` je konstantní `bool` (chyba [TK2039](/cs/diagnostika-taktu/#tk2039)); obě větve se parsují, typově se kontroluje a generuje jen vybraná. Tento zápis patří do těla metody nebo funkce. [Diagram `static if`](/cs/konstanty-a-staticke-podminky/#syntaxe) je u statických kontrol. |

### Výběr větve `switch`

![Selektor a větve příkazu switch](/generated/cs/syntax/switchStmt.svg "Větvení switch")
![Popisek case nebo default](/generated/cs/syntax/switchLabel.svg "Popisek větve switch")

| Tvar | Pravidlo |
| --- | --- |
| `switch (x) { case k: … break; default: … break; }` | Selektor se vyhodnotí jednou, `case` je převoditelná konstanta; `default` je nepovinný. |

Více popisků může sdílet jednu větev `switch`, každá skupina má vlastní obor. Duplicitní hodnoty po převodu na typ selektoru jsou chyba. Větev nesmí jen tak doběhnout do další: pokud její konec zůstane dosažitelný a chybí příkaz k ukončení nebo přechodu, překladač ji odmítne (chyba [TK4025](/cs/diagnostika-taktu/#tk4025)). Výběr hodnoty místo příkazu umožňuje [výraz `switch`](/cs/vyrazy-operatori/).

### Přechod do další větve pomocí `nobreak`

`break;` ukončí příkaz `switch`. Naproti tomu `nobreak;` spustí **tělo následující větve v pořadí zápisu**, i když její `case` neodpovídá hodnotě selektoru. Selektor se znovu nevyhodnotí a další popisek už se netestuje. Není to totéž co další průchod smyčky ani přeskok na libovolné `case`.

V příkladu větev pro `mode == 0` vynuluje počitadlo a naváže zápisem do `displayed` ve druhé větvi. Při `mode == 1` se provede jen zápis.

~~~takt verify=body
int mode = 0;
int total = 5;
int displayed = -1;

switch (mode)
{
    case 0:
        total = 0;
        nobreak;
    case 1:
        displayed = total;
        break;
    default:
        break;
}
~~~

![Příkaz nobreak](/generated/cs/syntax/nobreakDoc.svg "Přechod do další větve")

| Hodnota `mode` | Provedené větve | Výsledek `displayed` |
| --- | --- | --- |
| `0` | `case 0` vynuluje `total`; `nobreak` pokračuje v `case 1`. | `0` |
| `1` | Pouze `case 1`. | `5` |
| Jiná hodnota | Pouze `default`, bez přiřazení. | `-1` |

`nobreak;` smí být jen posledním příkazem přímo ve větvi, za níž následuje další větev. Nejde ho schovat dovnitř `if` ani použít v poslední větvi (chyba [TK4026](/cs/diagnostika-taktu/#tk4026)). Následníkem může být i větev `default`. Lokální proměnné předchozí větve nejsou v následující větvi vidět.

Společné popisky `case 0: case 1:` označují jediné tělo, zatímco `nobreak;` spojuje dvě různá těla. Protože `nobreak;` přechází do následující větve podle pořadí zápisu, přeuspořádání větví může změnit chování.

## Smyčky a ukončení

### Smyčky `while` a `do … while`

~~~takt verify=body
int requested = 2;
int steps = 0;
do { steps++; } while (steps < requested);
~~~

![Podmínka před tělem](/generated/cs/syntax/whileStmt.svg "Cyklus while")
![Tělo před podmínkou](/generated/cs/syntax/doWhileStmt.svg "Cyklus do … while")

V `while` se podmínka zkouší před vstupem do těla; to se nemusí provést ani jednou. V `do … while` je podmínka až za tělem. Podmínka musí mít typ `bool` (chyba [TK2013](/cs/diagnostika-taktu/#tk2013)). Žádná z těchto smyček sama nečeká na další cyklus PLC. Dlouhá nebo nekonečná smyčka může překročit dobu cyklu a vyvolat zásah watchdogu.

### Přehled smyček

| Zápis | Kdy proběhne tělo | Kam vede `continue` |
| --- | --- | --- |
| `while (c) …` | Po každém pravdivém testu | Na test |
| `do … while (c);` | Alespoň jednou | Na test za tělem |
| [`for (init; c; iter) …`](/cs/cyklus-for/) | Po inicializaci a pravdivém testu nebo bez testu | Na iterační část |
| [`foreach (T item in values) …`](/cs/cyklus-foreach/) | Jednou na prvek, pole se určí předem | Na následující prvek |
| [`foreach (ref T item in references) …`](/cs/cyklus-foreach/#průchod-polem-referencí) | Jednou na cíl referenčního pole | Na následující cíl |

Přesné typy, pořadí a práci s původním prvkem popisuje [cyklus `foreach`](/cs/cyklus-foreach/).

### Ukončení smyčky a další průchod

![Ukončení konstrukce nebo pokračování smyčky](/generated/cs/syntax/loopControlDoc.svg "Příkazy break a continue")

`break;` ukončí nejbližší smyčku či `switch`, `continue;` hledá nejbližší smyčku i skrz `switch`. Mimo přípustný kontext překladač `break` nebo `continue` odmítne (chyba [TK4003](/cs/diagnostika-taktu/#tk4003)).

### Návrat z metody nebo funkce `return`

![Návrat s nepovinnou hodnotou](/generated/cs/syntax/returnStmt.svg "Návrat z metody nebo funkce")

`return;` ukončí metodu nebo funkci `void`; ostatní musí vrátit kompatibilní hodnotu na všech dosažitelných cestách (chyba [TK4001](/cs/diagnostika-taktu/#tk4001)). Samotný výraz obecně není příkaz. Typické příkazy s výrazem jsou přiřazení, inkrementace a volání, které smí být jako příkaz (chyba [TK4004](/cs/diagnostika-taktu/#tk4004)).

### Jednorázový příkaz `once`

Blok `once { … }` se vykoná **při prvním dosažení daného místa v konkrétní instanci**. Neznamená „v prvním cyklu PLC“ ani „jednou při každém volání metody“. Je-li blok ve větvi `if`, počká, až se tato větev poprvé skutečně provede.

~~~takt verify=full
type Meter
{
    int starts;

    void Takt(bool enabled)
    {
        if (enabled)
            once { starts++; }
    }
}

program
{
    Meter inlet;
    Meter outlet;
    bool inletEnabled;
    bool outletEnabled;

    void Takt()
    {
        inlet.Takt(inletEnabled);
        outlet.Takt(outletEnabled);
    }
}
~~~

![Jednorázový příkaz s povinným blokem](/generated/cs/syntax/onceStatementDoc.svg "Jednorázový příkaz once")

V příkladu mají `inlet` a `outlet` vlastní stav, i když obě instance volají stejnou metodu. Po inicializaci začíná `starts` u obou na nule.

| Dosažení příkazu | Co se stane |
| --- | --- |
| `inletEnabled` je zatím `false`. | Blok `once` v `inlet` se ještě nedosáhne. |
| `inletEnabled` je poprvé `true`. | `inlet.starts` se zvýší na 1. Na `outlet` to nemá vliv. |
| `inletEnabled` klesne na `false` a později je opět `true`. | `inlet.starts` zůstane 1. Vynechání větve neruší stav `once`. |
| `outletEnabled` je poprvé `true`. | `outlet.starts` se zvýší na 1 nezávisle na tom, kdy se spustil `inlet`. |

Každý výskyt `once` má vlastní příznak v každé instanci. Ani v těle smyčky se tentýž výskyt neprovede znovu při dalším průchodu. Příznak se vynuluje při inicializaci instance; není remanentní. Po restartu záleží na tom, zda se inicializace znovu provede. `once` patří do metod komponenty nebo kořenového programu. Volná funkce nemá vlastní instanci a komponenta s `[IecExport]` tento stav nepodporuje (chyba [TK2041](/cs/diagnostika-taktu/#tk2041)).

:::caution[Po předčasném návratu se tělo nezkusí znovu]
Příznak se nastaví **před vstupem do těla**. Pokud `return` tělo ukončí dřív, další volání je už přeskočí. Podmínka, která má spuštění pouze odložit, proto patří před `once`, jako `if (enabled)` v ukázce.
:::

| Konstrukce | K čemu se vztahuje |
| --- | --- |
| `once { … }` | K prvnímu dosažení konkrétního místa v instanci po inicializaci. |
| [`firstCycle()`](/cs/casova-zakladna/) | K prvnímu cyklu po inicializaci. V něm může vrátit `true` při více vyhodnoceních; při pozdějším prvním volání už je `false`. |
| [`[Startup]` nebo `on startup`](/cs/procesni-atributy/) | K fázi spuštění programu; nečeká se na první použití konkrétní metody. |
