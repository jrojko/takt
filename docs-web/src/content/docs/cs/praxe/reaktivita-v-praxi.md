---
title: Stisk a trvající porucha
slug: cs/reaktivita-v-praxi
description: Krátký a dlouhý stisk, filtrovaná porucha a jak zvolit správný model reakce.
---

Dobré zadání reakce má tři části: **který vzorek ji spouští**, **jak dlouho má trvat** a **co ji ukončí nebo znovu odjistí**. Příklad „po chvíli upozorni“ je neúplný, dokud nevíme, zda má upozornění proběhnout jednou, platit až do odstranění podmínky, nebo se opakovat.

## Krátký a dlouhý stisk bez dvojité akce

Dlouhý stisk poznáme jednou po 800 ms. Krátký poznáme až při uvolnění, a jen pokud dlouhý stisk ještě neproběhl. Dva samostatné zápisy `rising` a `falling` mají vlastní historii; oba proto vzorkujeme bez podmínky v každém průchodu.

~~~takt verify=full
global bool button;
global int shortPresses;
global int longPresses;

program
{
    bool handledLong;
    bool pressed;

    void Takt()
    {
        if (rising(button))
        {
            pressed = true;
            handledLong = false;
        }

        if (after(button, 800ms) && pressed)
        {
            longPresses++;
            handledLong = true;
        }

        if (falling(button))
        {
            if (pressed && !handledLong)
                shortPresses++;

            pressed = false;
        }
    }
}
~~~

Příklad ignoruje tlačítko držené už při zapnutí, dokud nepřijde první pozorovaný náběh. Počítá s už odfiltrovaným vstupem; mechanické zákmity by jinak mohly vytvořit další hrany. Pokud se uvolnění poprvé načte až po 800 ms, ale PLC mezitím žádný vzorek `true` po překročení hranice nevidělo, dlouhý stisk v tomto programu nezjistí. Je-li rozhodnutí na hranici důležité, specifikuj, zda se klasifikace dělá podle vzorku při stisku, podle vzorku při uvolnění, nebo podle časové značky od zařízení.

## Přetrvávající odchylka: signalizace versus záznam

Stejný vstup může vyžadovat dva jiné výsledky. Kontrolka má zůstat rozsvícená po celou potvrzenou poruchu. Počitadlo má zvýšit hodnotu pouze jednou. Zápis `duration(fault) >= 2s` dává úroveň; `after(fault, 2s)` dává jednorázový impulz. Následující příklad oba důsledky odvodí z jedné filtrované úrovně.

~~~takt verify=full
global bool faultInput;
global bool faultLamp;
global int faultEpisodes;

program
{
    void Takt()
    {
        bool confirmedFault = duration(faultInput) >= 2s;
        faultLamp = confirmedFault;
        if (rising(confirmedFault))
            faultEpisodes++;
    }
}
~~~

| Pozorovaný průběh | Kontrolka | Počitadlo |
| --- | --- | --- |
| Krátká odchylka a návrat | Zůstane zhasnutá. | Beze změny. |
| První pravdivý vzorek po překročení dvou sekund | Rozsvítí se. | Přičte jednu epizodu. |
| Stav trvá dál | Zůstane svítit. | Už nepřičítá. |
| PLC poprvé pozoruje návrat | Zhasne. | Připraví se na další epizodu. |

Pokud má porucha přetrvat až do potvrzení obsluhou, přidej samostatnou paměť poruchy a popiš, zda ji potvrzení může smazat i za stále aktivní příčiny. Impulz nebo zhasnutí vstupu samo o sobě není potvrzení.

## Co zkusit v simulátoru

U krátkého a dlouhého stisku zkus uvolnit tlačítko těsně před hranicí 800 ms a pak jej držet až přes první vzorek za hranicí. U poruchy ověř, že po jednom přičtení zůstane kontrolka svítit, ale počitadlo se dál nemění. Nakonec poruchu ukonči a vyvolej znovu: tím si ověříš odjištění.

Pokračuj na [čekání bez zastavení cyklu](/cs/casovani-v-praxi/). Přesná pravidla pro [hrany](/cs/cyklus-a-reaktivita/) a [měření trvání](/cs/casova-zakladna/) jsou v referenci.
