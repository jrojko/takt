---
title: Konstanty a statické kontroly
slug: cs/konstanty-a-staticke-podminky
description: Počítání při překladu, konstantní tabulky, static assert a static if.
---

Konstanty a statické kontroly se vyhodnocují už při překladu, nikoli při běhu na PLC. V ukázce hodnota `Channels` určuje délku pole, výsledek kontroly i výběr větve.

```takt verify=body
const int Spare = 1;
const int Channels = 3 + Spare;
bool[Channels] outputs;
static assert(Channels <= 8, "Maximum is one byte");
static if (Channels == 4)
    outputs[3] = true;
```

## Syntaxe

![Konstanta const](/generated/cs/syntax/constantDecl.svg "Konstanta const")

![Kontrola podmínky static assert](/generated/cs/syntax/staticAssert.svg "Kontrola podmínky static assert")

![Výběr větve při překladu static if](/generated/cs/syntax/staticIfStatement.svg "Výběr větve při překladu static if")

## Deklarace a vyhodnocení `const`

`const` je možné použít v souboru, jmenném prostoru, v povolených členských deklaracích i uvnitř bloku. Konstanta typu je společná všem instancím; přístup zvenčí má tvar `Light.LongPress`, nikoli `lamp.LongPress` (chyba [TK2038](/cs/diagnostika-taktu/#tk2038)). Konstantní výraz může využít literál, jiné konstanty, hodnoty výčtu nebo vyhodnotitelný operátor či převod. Konstantní je i porovnání dvou konstantních řetězců, takže lze napsat `static assert(nameof(x) == "x");`. Běžná proměnná se konstantou nestává ani při jednorázové inicializaci literálem. Překladač může určit hodnotu odkazované deklarace později v souboru, nikoli však při cyklu závislostí (chyba [TK2036](/cs/diagnostika-taktu/#tk2036)).

```takt verify=full
type Light
{
    const time LongPress = 1s;
    time timeout = 60s;
}

program
{
    Light hall = { timeout = 90s };
    Light stairs = { timeout = 45s };
    time longPress;

    void Takt() { longPress = Light.LongPress; }
}
```

`Light.LongPress` je překladová konstanta typu, společná všem instancím. `timeout` je datový člen každé instance, jehož počáteční hodnotu může inicializátor přepsat. Nejde o překladovou konstantu, i když byla nastavena konstantním výrazem.

## Konstantní tabulky

Konstantní tabulka je jednorozměrné pole od nuly uložené v paměti kódu. Tabulka deklarovaná v typu je společná všem jeho instancím; její hodnoty nezabírají datovou paměť jednotlivých instancí.

```takt verify=full
const byte[10] Segments = [
    0x3F, 0x06, 0x5B, 0x4F, 0x66,
    0x6D, 0x7D, 0x07, 0x7F, 0x6F,
];

program
{
    int digit;
    byte segments;
    void Takt()
    {
        if (digit >= 0 && digit < 10)
            segments = Segments[digit];
    }
}
```

Tabulka `Segments` obsahuje bitové masky sedmisegmentového displeje pro číslice 0 až 9 (bit 0 až 6 odpovídá segmentům a až g). Podporované prvky jsou `byte`, `sbyte`, `short`, `ushort`, `int`, `uint` a `float`. Tabulku jiného typu deklarovat nelze (chyba [TK2008](/cs/diagnostika-taktu/#tk2008)). Výraz `Segments[digit]` vrací hodnotu, nikoli zapisovatelný prvek ani adresu pro `ref` nebo `out`. Tabulka jako celek není běžná proměnná pro předávání či kopírování (chyba [TK2108](/cs/diagnostika-taktu/#tk2108)).

Počet konstantních položek musí odpovídat deklarované délce tabulky (chyba [TK2107](/cs/diagnostika-taktu/#tk2107)):

```takt verify=fragment
const byte[3] Gain = [1, 2, 3];  // OK
const byte[3] Gain = [1, 2];     // Chyba TK2107
```

## Informace známé při překladu

| Zápis | Výsledek při překladu |
| --- | --- |
| `nameof(symbol)` | Jméno podporovaného symbolu, ne jeho hodnota. |
| `countof(pole)` | Počet všech prvků pevného pole, i vícerozměrného. Délku referenčního pole určenou až za běhu poskytuje `pole.Length`. |
| `sizeof(Typ)` | Počet bajtů podporovaného typu podle rozložení v cíli. Libovolné rozložení IEC nemusí překladač znát. |
| `hodnota implements IRozhrani` | Zda statický typ implementuje rozhraní. Nejde o dynamické přetypování. |

Podporované tvary a omezení uvádí [Překladové dotazy](/cs/vestavene-funkce/#překladové-dotazy).

## Kontrola a výběr při překladu

### Ověření podmínky `static assert`

`static assert(podmínka[, "zpráva"]);` ověřuje konstantní `bool`. Výsledek `false` zastaví kompilaci (chyba [TK2034](/cs/diagnostika-taktu/#tk2034)). Běhová proměnná nebo výraz jiného typu než `bool` není platná podmínka (chyba [TK2033](/cs/diagnostika-taktu/#tk2033)). Například lze při překladu ověřit, že nastavený časový limit je delší než startovací zpoždění:

```takt verify=body
const time StartDelay = 3s;
const time Timeout = 5s;
static assert(Timeout > StartDelay, "Timeout must exceed StartDelay");
```

Při obrácení těchto hodnot kontrola selže.

### Výběr větve `static if`

`static if (podmínka) … else …` v metodě nebo funkci vybere větev při překladu. Obě větve musí být syntakticky platné, ale jen vybraná větev projde typovou analýzou a generováním. Podmínka závislá na běhu se odmítne (chyba [TK2039](/cs/diagnostika-taktu/#tk2039)). Běžné `if` typově zkontroluje obě větve, kdežto [`#if`](/cs/preprocesor/) pracuje ještě před parserem a umí skrýt i syntakticky neplatný zdroj.

### Srovnání `#if`, `static if` a `if`

| Vlastnost | `#if` | `static if` | `if` |
| --- | --- | --- | --- |
| Kdy se vybírá větev | Před parsováním | Při překladu | Při vykonání příkazu |
| Podmínka | Symboly a logické výrazy preprocesoru | Konstantní výraz typu `bool` | Výraz typu `bool`, i běhový |
| Syntaktická kontrola nevybrané větve | Ne (direktivy ano) | Ano | Ano |
| Typová kontrola nevybrané větve | Ne | Ne | Ano |

`#if` vybírá zdrojové řádky, `static if` vybírá syntakticky platný příkaz při překladu a `if` určuje průběh vykonávání programu.

Podrobnosti o vyhodnocování při překladu uvádí [implementační dokumentace](/cs/vazba-a-typova-kontrola/).
