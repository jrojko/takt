---
title: Co se děje v jednom cyklu
slug: cs/prvni-cykly-plc
description: Rozdíl mezi úrovní vstupu, změnou a trvalým stavem programu.
---

Představ si tlačítko a kontrolku. Zadání „tlačítko ovládá kontrolku“ může znamenat dvě různé věci: kontrolka svítí **dokud držím**, nebo **každým stiskem ji přepnu**. V obou případech má program stejný vstup. Liší se otázka, kterou mu v každém cyklu položíme.

## Dokud držím: stačí aktuální hodnota

Metoda `Takt()` se v tomto programu volá v běžném cyklu. Znovu přečte tlačítko a přiřadí stav kontrolce. Nemusí si nic pamatovat. Ukázka používá globální proměnné, se kterými lze experimentovat bez zapojení fyzického tlačítka.

~~~takt verify=full
global bool button;
global bool lamp;

program
{
    void Takt()
    {
        lamp = button;
    }
}
~~~

## Každým stiskem přepnu: potřebuji změnu

Kdybys místo toho napsal `if (button) lamp = !lamp;`, kontrolka by se po dobu držení přepínala **v každém cyklu**. Počet přepnutí by závisel na délce stisku i rychlosti PLC. Hledáme proto jediný přechod z vypnuto na zapnuto, ne samotnou zapnutou úroveň.

~~~takt verify=full
global bool button;
global bool lamp;

program
{
    void Takt()
    {
        if (rising(button))
            lamp = !lamp;
    }
}
~~~

| Co PLC postupně přečte | `rising(button)` | Kontrolka v druhém programu |
| --- | :---: | --- |
| Tlačítko je uvolněné | `false` | Zůstane zhasnutá. |
| Tlačítko je stisknuté | `true` | Rozsvítí se. |
| Tlačítko je dál stisknuté | `false` | Zůstane svítit. |
| Tlačítko je uvolněné | `false` | Zůstane svítit. |
| Další stisk | `true` | Zhasne. |

Zkus i start s drženým tlačítkem: první volání `rising` si úroveň jen zapamatuje. Teprve pozorované uvolnění a další stisk vytvoří náběh. Pokud signál mezi dvěma načteními vyskočí a zase klesne, tento program ho neuvidí. Pro takové impulzy je třeba řešit jejich zachycení na straně vstupu.

## Pozorovat a jednat jsou dvě rozhodnutí

:::caution[Zkrácené vyhodnocení může přeskočit vzorek]
Představ si zákaz ovládání. Má-li program stisk při zákazu **zahodit**, ale dál sledovat tlačítko, spočítej `bool edge = rising(button);` před `if (enabled && edge)`. V zápisu `enabled && rising(button)` se při zákazu ani neobnoví historie tlačítka. Po odblokování proto může program teprve tehdy zjistit změnu, která vznikla dřív.
:::

Stejně rozliš, zda mají dvě tlačítka dávat dvě nezávislé hrany, nebo se mají chovat jako jeden společný signál. `rising(a || b)` znamená, že druhý stisk za držení prvního společnou úroveň nezmění.

Pokračuj na [hodnotu, stav a metodu](/cs/hodnota-stav-a-metoda/) nebo rovnou na [krátký a dlouhý stisk](/cs/reaktivita-v-praxi/). Pro přesné typy, první vzorek a životnost paměti viz [vzorkování a hrany](/cs/cyklus-a-reaktivita/).
