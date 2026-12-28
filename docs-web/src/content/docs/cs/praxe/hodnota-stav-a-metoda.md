---
title: Hodnota, stav a metoda
slug: cs/hodnota-stav-a-metoda
description: Kdy se hodnota kopíruje a kam patří údaje mezi kroky programu.
---

V PLC často čteš hodnotu z čidla, zpracuješ ji a uložíš výsledek pro další cyklus. Zkus si u každého údaje položit dvě otázky: **má přežít další volání?** a **má případná změna platit i pro původní hodnotu?** Odpovědi rozhodují o tom, kam údaj zapíšeš a jak ho předáš.

## Ulož hodnotu jen na tak dlouho, jak ji potřebuješ

Je-li pokojová teplota uložená v desetinách stupně, číslo `215` znamená 21,5 °C. Rozpracovaný mezivýsledek dej do lokální proměnné. Poslední hodnotu, k níž se chce program vrátit i v dalším cyklu, ulož do datového členu programu. Více hodnot, které patří k sobě, například teplotu a příznak její platnosti, seskup do `struct`.

```takt verify=full
struct Reading
{
    short tenths = 200;
    bool valid;
}

global Reading fallback = { valid = true };
global Reading last;

program
{
    void Takt()
    {
        last = fallback;
        last.tenths = 215;      // fallback se tím nezmění.
    }
}
```

`fallback` je šablona, `last` její kopie. Změna `last.tenths` nepozmění šablonu. Při dalším průchodu se v této ukázce kopie záměrně vytvoří znovu. Kdybys chtěl držet poslední skutečné měření, příkaz k jeho aktualizaci by patřil jen pod podmínku, že nové měření dorazilo.

## Typ určuje, které hodnoty se vejdou

Pro počet v rozsahu 0 až 255 můžeš použít `byte`. Pokud potřebuješ jeho nejvyšší hodnotu, napiš `byte.MaxValue`. Je to totéž číslo jako 255 a má typ `byte`. Zápis pomáhá, když se chceš v kódu odvolat na hranici typu místo záměrně zvoleného limitu zařízení. Naproti tomu `reading.IsFinite` testuje konkrétní naměřenou hodnotu typu `float` nebo `double`. V prvním zápisu je před tečkou jméno **typu**, ve druhém hodnota, kterou chceš otestovat. Podrobnosti jsou v [číselných konstantách a testech](/cs/skalarni-typy/#číselné-konstanty-a-testy).

## Neměnné tabulky nedávej do stavu každé instance

Převod číslice na bitovou masku displeje nebo jiný pevný převod můžeš zapsat jako [konstantní tabulku](/cs/konstanty-a-staticke-podminky/#konstantní-tabulky). Její obsah leží v paměti kódu a tabulka deklarovaná v typu je společná všem instancím. Do stavu komponenty patří až konkrétní vstupní hodnota a případný výsledek. Pokud se má obsah tabulky za běhu měnit (například kalibrační body nastavované obsluhou), použij běžné datové pole.

## Výpočet odděl od místa, kam výsledek ukládáš

`Scale` bere číslo a vrací vypočtený výsledek. Nepotřebuje znát konkrétní čidlo ani globální proměnnou. `ScaleInto` naopak zapisuje do určené proměnné přes `out`. Pro jediný jednoduchý výsledek obvykle stačí `return`; zápis přes `out` se hodí například tehdy, když kromě výsledku vracíš příznak úspěchu.

```takt verify=full
int Scale(int sample, int gain = 2) { return sample * gain; }

program
{
    int value;
    int result;

    void Takt()
    {
        result = Scale(value);
        ScaleInto(value, out int triple);
        result += triple;
    }

    void ScaleInto(int sample, out int result) { result = Scale(sample, gain: 3); }
}
```

Nastav si pro představu `value = 10`: funkce nejprve vrátí `20`, metoda uloží `30` do lokálního `triple` a dohromady je `result` roven `50`. Kdybys číslo označil jako běžný parametr místo `out`, metoda by měnila jen vlastní kopii.

Jakmile potřebuješ vlastní stav **každého zařízení** a vlastní metody, používej komponentu (`type`), ne strukturu s kopírováním dat. Jedna místnost a druhá místnost mohou mít stejný typ, ale jejich stav, porty a paměť hran jsou samostatné. To uvidíš při [zapojení komponenty](/cs/zapojeni-komponenty/).

Reference: [struktury a kopírování](/cs/struktury/), [parametry a volání](/cs/metody-a-volani/). Pokračuj na [stisk a trvající poruchu](/cs/reaktivita-v-praxi/).
