---
title: Čekání bez zastavení cyklu
slug: cs/casovani-v-praxi
description: Časový limit, pravidelná práce a světelná sekvence za běhu ostatní logiky.
---

Potřebuji dvě sekundy čekat na potvrzení. V PLC to neznamená držet metodu otevřenou dvě sekundy. Takové čekání by zdrželo i ostatní logiku. Místo toho si při požadavku uložím začátek a při každém dalším průchodu udělám malý krok: odpověď už přišla? Pokud ne, ještě čekám, nebo mám ohlásit chybu?

## Dohled nad odpovědí

Při náběžné hraně požadavku uložíme okamžik. Pak kontrolujeme odpověď i časový limit v každém cyklu. V tomto příkladu má odpověď přednost, pokud ji spatříme ve stejném vzorku, ve kterém vyprší lhůta. Nová hrana požadavku založí nové čekání. Jsou to záměrná pravidla aplikace, ne chování vestavěného časovače.

~~~takt verify=full
global bool request;
global bool acknowledged;
global bool waiting;
global bool timeout;

program
{
    time requestedAt;

    void Takt()
    {
        if (rising(request))
        {
            requestedAt = Cycle.Now;
            waiting = true;
            timeout = false;
        }

        if (waiting)
        {
            if (acknowledged)
                waiting = false;
            else if (elapsed(requestedAt) >= 2s)
            {
                timeout = true;
                waiting = false;
            }
        }
    }
}
~~~

:::caution[Staré potvrzení může ukončit nové čekání]
Tady se potvrzení vyhodnocuje jako **úroveň**. Pokud může zůstat nastavené z minulé transakce, je potřeba jiné pravidlo protokolu, například nejprve potvrzení shodit nebo požadavek s odpovědí párovat identifikátorem. Pro paralelní požadavky nestačí jeden uložený okamžik.
:::

## Pravidelná práce není totéž co časový limit

Displej nepotřebuje novou teplotu v každém cyklu. Stačí ji převzít přibližně čtyřikrát za sekundu. Teplotu nezačneš měřit až při překročení hranice; jen vezmeš poslední dostupnou hodnotu. Pokud PLC zmešká více termínů, načteš nejnovější hodnotu jednou, nikoli několik stejných hodnot naráz.

~~~takt verify=full
global int latestTemperature;
global int displayedTemperature;

program
{
    void Takt()
    {
        on every(250ms)
            displayedTemperature = latestTemperature;
    }
}
~~~

To je v pořádku pro běžný displej. U záznamu, v němž nesmí chybět jednotlivé události, potřebuješ čítač nebo frontu u zdroje, ne výpočet ze zmeškaného času.

## Světelná sekvence má během běhu více fází

Chceme kontrolkou potvrdit přijatý požadavek: třikrát blikne, půl sekundy počká a pak se na sekundu rozsvítí. Celý průběh má jít zrušit. `then` vyjadřuje pořadí přímo v kódu; program přitom v dalších cyklech dál obsluhuje ostatní vstupy a výstupy.

Potřebujeme vědět nejen to, jestli má kontrolka právě svítit, ale i to, jestli sekvence ještě běží nebo už sama doběhla. Proto píšeme `signal pattern`, ne `bool pattern`. Zápis vypadá jako deklarace typu, ale nezavádí nový druh hodnoty: samotné `pattern` je pořád `bool`. Navíc z něj můžeme přečíst stav sekvence.

~~~takt verify=full
global bool request;
global bool cancel;
global bool lamp;
global bool busy;
global bool finished;

program
{
    void Takt()
    {
        signal pattern = (repeat(blink(200ms), 3) then delay(500ms) then pulse(1s))
                         triggered rising(request)
                         until cancel;
        lamp = pattern;
        busy = pattern.Active;
        finished = rising(pattern.Completed);
    }
}
~~~

Každý průchod metodou udělá na řádku `signal pattern = …` jeden krok sekvence. Následující tři řádky už jen čtou výsledek tohoto kroku:

- `lamp = pattern;` nastaví, jestli má kontrolka právě svítit.
- `busy = pattern.Active;` říká, jestli sekvence ještě běží. Během `delay(500ms)` je tedy `lamp` vypnutá, ale `busy` zůstává zapnuté.
- `finished = rising(pattern.Completed);` pošle jediný impulz při přirozeném dokončení. Samotné `pattern.Completed` zůstane pravdivé až do nového spuštění; při zrušení se nenastaví.

| Co právě vidím | `lamp` | `busy` | `finished` |
| --- | :---: | :---: | :---: |
| Čekáme na požadavek | vypnuto | ne | ne |
| Tmavá mezera nebo prodleva | vypnuto | ano | ne |
| Vzorek, ve kterém akce přirozeně skončí | vypnuto | ne | ano |
| Zrušení během běhu | vypnuto | ne | ne |

Nový požadavek během běhu začne sekvenci znovu; během zrušení se nepamatuje. Pokud má místo toho čekat ve frontě, naprogramuj tuto frontu výslovně.

Tato sekvence ovládá jeden logický signál. Vícekrokovou technologii, která čeká na potvrzení různých zařízení a umí se vrátit po poruše, je lepší rozdělit na pojmenované stavy s vlastními podmínkami přechodu.

Reference: [měření času a přetečení čítače](/cs/casova-zakladna/), [přesná pravidla lokálního `signal`](/cs/casove-sekvence/#úroveň-aktivita-a-přirozený-konec). Dál: [zapojení komponenty](/cs/zapojeni-komponenty/).
