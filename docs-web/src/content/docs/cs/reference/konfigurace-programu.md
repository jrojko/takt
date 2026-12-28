---
title: Kořenový program a konfigurace
slug: cs/konfigurace-programu
description: Sestavení statického stromu instancí a výběr vstupního procesu.
---

Kořenový program `program` sestavuje aplikaci: vytváří instance komponent, určuje jejich vstupy, výstupy a vzájemné vazby a stanoví, které metody PLC vykonává. V ukázce dvě instance téhož typu ovládají různá světla. Každé světlo má své tlačítko a výstup; cyklická metoda pouze hromadně volá jejich obsluhu.

```takt verify=full
global bool kitchenButton;
global bool hallButton;
global bool kitchenRelay;
global bool hallRelay;

interface ILight
{
    void Takt();
}

type Light : ILight
{
    in bool button;
    out bool relay;
    void Takt() { on rising(button) relay = !relay; }
}

program House
{
    Light kitchen = { button = kitchenButton, relay = kitchenRelay };
    Light hall = { button = hallButton, relay = hallRelay };

    ref ILight[] lights = [&kitchen, &hall];

    void Takt() { lights.Takt(); }
}
```

Globální proměnné zde zastupují fyzické vstupy a výstupy. Rozsáhlejší kompozici s hromadným voláním a hierarchií ukazuje [řízení osvětlení domu](/cs/rizeni-osvetleni-domu/). Projektový soubor `.taktproj` oproti deklaraci `program` určuje zdroje a nastavení překladu.

## Syntaxe

![Deklarace kořenového programu](/generated/cs/syntax/programDecl.svg "Deklarace kořenového programu")

Identifikátor `House` je volitelný. Tělo deklarace má stejný syntaktický tvar jako tělo [komponenty](/cs/komponenty-a-porty/) (`typeMember`); kořen má však vlastní pravidla pro vazby a vstupy PLC.

<span id="aplikace-a-knihovna"></span>

## Kořen aplikace a vstup do cyklu

Projekt má nejvýš jeden `program` (chyba [TK4011](/cs/diagnostika-taktu/#tk4011)). Datové členy jsou jeho vlastní stav, nikoli nezávislé `global` symboly. Hlavní cyklický proces PLC se označuje `P0`. Není-li explicitní `[Cycle]`, může v něm překladač použít metodu `void Takt()` jako vstup. Stejnojmenné metody podřízených instancí se automaticky nevolají. U konfigurace s nativními procesy bez P0 viz [procesní atributy](/cs/procesni-atributy/).

## Projekt bez kořenového programu

Projekt bez kořene může být knihovnou: Takt nedefinuje vlastní P0, ST spouští exportované bloky s `[IecExport]`. Počáteční hodnoty jejich instancí nastavuje ST. Generátor může stále potřebovat inicializaci globálů; bez kořene nelze do cyklu Taktu přidat `iecPrograms` ani webový přehled.

## Propojení v kořeni

Program nemá vnější sestavovač, který by mu napojil porty. `in`, `out` a běžný nenavázaný `ref` v něm nejsou. Výjimkou je `ref` na rozhraní s vlastním inicializátorem: `ref ILight single = &hall;`, `ref ILight[] lights = [&kitchen, &hall];` nebo odpovídající pevná délka. Jednu referenci na rozhraní lze navázat i na celé pole jeho implementací, například `ref ILight group = &lights;` (viz [skupinová reference](/cs/rozhrani/#pole-jako-jediná-komponenta)). Inicializátor se nesmí odkazovat dopředu na jiný referenční člen (chyba [TK3009](/cs/diagnostika-taktu/#tk3009)); po inicializaci se vazba nemění.

## Nastavení překladu v `.taktproj`

Cílová platforma, knihovny, zdroje ST a katalog I/O se nastavují v [souboru projektu `.taktproj`](/cs/nastroje-a-mosaic/#co-patří-do-projektu-taktu), nikoli uvnitř deklarace `program`. Praktickou ukázku obou souborů obsahuje [První projekt](/cs/prvni-projekt/).
