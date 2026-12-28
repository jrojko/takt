---
title: Struktury a kopírování hodnot
slug: cs/struktury
description: Složená data bez identity instance, inicializátory a rozložení PLC.
---

Struktura je pojmenovaný hodnotový typ. Sdružuje několik datových členů, které se ukládají a kopírují jako jedna hodnota. `Reading` v ukázce obsahuje měřenou hodnotu a příznak platnosti.

~~~takt verify=full
struct Reading
{
    short tenths = 200;
    bool valid;
}
~~~

## Syntaxe

![Deklarace struktury struct](/generated/cs/syntax/structDecl.svg "Deklarace struktury struct")

![Deklarace datového členu](/generated/cs/syntax/fieldDecl.svg "Deklarace datových členů")

![Inicializátor struktury](/generated/cs/syntax/objectInit.svg "Inicializátor instance")

<span id="pole-a-jejich-výchozí-hodnoty"></span>

## Datové členy a jejich výchozí hodnoty

```takt verify=full
struct Reading
{
    short tenths = 200;
    bool valid;
}

global Reading ready = { valid = true };
```

Inicializátor nastaví `ready.valid` na `true`. Člen `ready.tenths` si ponechá výchozí hodnotu `200`.

`struct` seskupuje hodnoty: skaláry, výčty, řetězce, jiné struktury a pole takových hodnot. Metody, porty, komponenty ani rozhraní nejsou datovými členy struktury (chyba [TK2028](/cs/diagnostika-taktu/#tk2028)). Struktura nesmí obsahovat sama sebe, ani nepřímo (chyba [TK2011](/cs/diagnostika-taktu/#tk2011)). Výchozí hodnotu členu lze v deklaraci zadat konstantním výrazem nebo vhodným inicializátorem. Objektový inicializátor přepisuje jen jmenované členy, ostatní převezmou výchozí hodnoty.

## Kopírování, předávání a porovnávání

Přiřazení a předání hodnotovým parametrem vytvářejí kopii dat. [Reference](/cs/reference/) nebo parametr `ref`/`out` naopak umožňuje měnit původní úložiště. Operátor `==` není pro celé struktury definován; jednotlivé členy se porovnávají podle pravidel svých typů. Do členu lze zapsat jen přes zapisovatelnou cestu; přes port `in` je pouze čitelný.

```takt verify=full
struct Reading
{
    short tenths;
    bool valid;
}

program
{
    Reading current;
    Reading snapshot;

    void Takt()
    {
        current.tenths = 200;
        snapshot = current;
        current.tenths = 215; // snapshot.tenths zůstane 200
    }
}
```

Struktura může být člen, globál, lokál, podporovaný prvek pole, parametr, port nebo `extern`. V profilu xPRO se struktura nevrací hodnotou; výsledek lze předat parametrem `out`. Lokální strukturu bez objektového inicializátoru deklarovat lze; lokální `Reading r = { … };` a lokální pole struktur nepodporuje profil (chyba [TK2008](/cs/diagnostika-taktu/#tk2008)). U lokální struktury lze hodnoty nastavit přiřazením do jednotlivých polí. Pole struktur může být součástí trvalého stavu programu.

## Paměť a IEC

Rozložení struktur přenášených do Mosaicu závisí na cílovém typu; citlivé jsou zejména logická a vnořená pole. Importovaná IEC struktura se na hranici kompilátoru chová jako struktura s poli; nevytváří instanci komponenty. Pravidla pro bitové balení celých polí uvádí kapitola [Pole](/cs/pole/#uložení-pole-bool).

Podrobnosti o zarovnání a hranicích zaručeného layoutu uvádí kapitola [Paměť a platformy](/cs/pamet-a-platformy/).

Návod: [hodnota, stav a metoda](/cs/hodnota-stav-a-metoda/).
