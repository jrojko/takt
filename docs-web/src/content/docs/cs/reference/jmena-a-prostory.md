---
title: Jmenné prostory, using a hledání jmen
slug: cs/jmena-a-prostory
description: Deklarace jmenných prostorů, dosah using a pořadí vyhledávání jmen.
---

Jmenný prostor seskupuje deklarace pod společným jménem. V ukázce členy s předponou `Building.Heating` zpřístupňuje direktiva `using`, takže kód může použít prosté `Comfort`.

```takt verify=full
using Building.Heating;

namespace Building.Heating
{
    const int Comfort = 22;
}

program
{
    int measured;
    bool demand;
    void Takt() { demand = measured < Comfort; }
}
```

## Syntaxe

![Deklarace jmenného prostoru `namespace`](/generated/cs/syntax/namespaceDecl.svg "Deklarace jmenného prostoru `namespace`")

![Direktiva `using`](/generated/cs/syntax/usingDirective.svg "Direktiva `using`")

![Jméno složené z částí oddělených tečkou](/generated/cs/syntax/qualifiedName.svg "Kvalifikované jméno")

<span id="deklarace-a-viditelnost"></span>

## Jmenný prostor `namespace`

Deklarace se stejnou cestou jmenného prostoru patří do téhož prostoru i v různých souborech. Například dva bloky `namespace Building.Heating { … }` se ve výsledku doplňují. Cesta může mít více částí oddělených tečkou. Blok `namespace` stojí na nejvyšší úrovni souboru a neobsahuje další blok `namespace`. Deklarace mimo takový blok patří do globálního jmenného prostoru.

## Kvalifikované jméno a direktiva `using`

Zvenčí lze na konstantu z ukázky odkázat jménem `Building.Heating.Comfort`. Direktiva `using Building.Heating;` zpřístupní přímé členy prostoru, například `Comfort`, pod jejich prostým jménem. `using` na nejvyšší úrovni platí pro celý soubor, včetně jeho bloků `namespace`. Uvnitř bloku platí jen v daném bloku, ne v jiném bloku téhož prostoru.

Cílem `using` může být také už připojená [knihovna IEC](/cs/spoluprace-s-iec/). Direktiva sama nepřidává soubor ani knihovnu do projektu. Pokud jmenný prostor ani knihovna neexistují, překladač direktivu odmítne (chyba [TK1005](/cs/diagnostika-taktu/#tk1005)).

## Jak se jméno hledá

1. Lokální proměnné a parametry.
2. Členy aktuální instance.
3. Jmenný prostor od vnitřního k vnějšímu.
4. Prostory zpřístupněné direktivou `using`.
5. Ostatní importované symboly IEC.

Překladač se zastaví na první úrovni, na níž najde kandidáty; na pořadí direktiv `using` nezáleží. Pravidla pro pořadí lokálních deklarací popisují [Proměnné a inicializace](/cs/deklarace-a-inicializace/).

Jméno nelze ve stejném oboru deklarovat dvakrát (chyba [TK1001](/cs/diagnostika-taktu/#tk1001)) ani je použít v kolizi se jmenným prostorem (chyba [TK1010](/cs/diagnostika-taktu/#tk1010)). Překladač rozlišuje nenalezené jméno (chyba [TK1002](/cs/diagnostika-taktu/#tk1002)), neznámý typ (chyba [TK1003](/cs/diagnostika-taktu/#tk1003)) a více stejně použitelných kandidátů (chyba [TK1004](/cs/diagnostika-taktu/#tk1004)). Jednotlivé kandidáty rozliší kvalifikované jméno.

### Kvalifikované jméno uvnitř prostoru

U zápisu s tečkami se podle pořadí výše hledá jen jeho **první část** a platí nejbližší nález. Uvnitř `namespace A` proto `B.x` označuje `A.B.x`, pokud prostor `A.B` existuje. Když v něm `x` chybí, překladač jméno odmítne (chyba [TK1007](/cs/diagnostika-taktu/#tk1007)) a ve vzdálenějším prostoru `B` už nehledá.

Direktiva `using A;` zpřístupní deklarace z `A`, ne vnořené prostory: prostor `A.B` pod jménem `B` nenajde (chyba [TK1002](/cs/diagnostika-taktu/#tk1002)).

## Jména z IEC

U importovaných IEC globálů, POU, struktur a symbolů I/O se porovnávají jména bez rozlišení velikosti písmen. `TON`, `Ton` a `ton` tedy označují stejný IEC symbol; stejně pojmenovaný symbol Taktu má přednost. I/O symboly jsou přístupné pod kořenem `IO`: pod aliasem či cestou dle importovaného katalogu. Jestliže se jméno IEC parametru kryje s rezervovaným slovem Taktu, lze použít jinou velikost písmen, např. `IN:`.

Při exportu se velikost písmen nerozlišuje: vygenerované externí jméno IEC nesmí kolidovat s jiným jménem (chyba [TK5005](/cs/diagnostika-taktu/#tk5005)). Stejně se posuzují kolize jmen PUBLIC (chyba [TK5006](/cs/diagnostika-taktu/#tk5006)).

Překladač neslučuje stejnojmenné globály v témže jmenném prostoru:

```takt verify=full expect=TK1001
namespace Controls { global int state; }
namespace Controls { global int state; }
```

Implementaci vyhledávání a slučování deklarací popisuje [vazba a typová kontrola](/cs/vazba-a-typova-kontrola/).
