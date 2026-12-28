---
title: Jak komponenta oznámí změnu
slug: cs/udalosti-v-praxi
description: Předání měření více příjemcům a předání potvrzení právě jedné obsluze.
---

Senzor má zjistit změnu hodnoty. Displej ji chce ukázat a diagnostika chce počítat změny. Senzor ale nemusí znát ani displej, ani diagnostiku. Stačí, když oznámí, co zjistil; o příjemcích rozhodne kořenový program při zapojení.

| Otázka | Nástroj | Co se skutečně děje |
| --- | --- | --- |
| Změnil se právě sledovaný vstup? | `changed` nebo `rising` | Běžící metoda porovná dva pozorované vzorky. |
| Komu mám sdělit, co jsem zjistil? | `event` a `emit` | Běžící metoda rovnou zavolá přihlášené obsluhy. |
| Kdo spustí samotnou metodu? | Například `[Cycle]` | Vstup do procesu určuje PLC. |

## Změna nesmí svázat čidlo s displejem

Detektor zjistí změnu místní hodnoty. Událost z ní udělá veřejný výsledek komponenty a předá jednu hodnotu bez toho, aby komponenta znala příjemce. První vzorek pouze založí historii. Přidání druhého odběratele nemění detektor ani jeho stav.

~~~takt verify=full
global int sensorInput;
global int lastReading;
global int updates;

type Sensor
{
    in int reading;
    event ReadingChanged(int value);

    void Sample()
    {
        if (changed(reading))
            emit ReadingChanged(reading);
    }
}

program
{
    Sensor sensor = { reading = sensorInput };
    void Takt() { sensor.Sample(); }

    on sensor.ReadingChanged(int value) { lastReading = value; }
    on sensor.ReadingChanged(int value) { updates++; }
}
~~~

V tomto příkladu se při `emit` nejprve uloží nová hodnota a pak zvýší počitadlo. Obojí se stane dřív, než `Sample` vrátí řízení. Kdyby `Sample` neběžel, změnu nikdo nehledá ani zpětně nedopočítává.

| Krok | Vstup | Obsluha |
| --- | ---: | --- |
| První volání | 10 | Nic se nevyšle. |
| Druhé volání | 10 | Nic se nevyšle. |
| Třetí volání | 14 | `lastReading = 14`, pak `updates++`. |

Pokud údaj během jednoho cyklu přepíšeš několikrát a emituješ vícekrát, obsluhy se volají vícekrát. Opačně, změny před načtením se nerozbalí na více událostí. Na fyzický impuls kratší než vzorkování použij vhodný vstupní mechanismus, ne pouhý `emit`.

## Konzumace: kdo obslouží potvrzení?

Když potvrzení má převzít právě jeden příjemce, hodí se `event bool`. Pořadí odběrů je v příkladu současně prioritou: aktivní alarm dostane potvrzení dřív než stránka s hlášením.

~~~takt verify=full
global bool key;
global bool alarmPending;
global bool pagePending;
global bool accepted;

type Panel
{
    event bool Confirm;
    bool Send() { return emit Confirm(); }
}

program
{
    Panel panel;
    void Takt()
    {
        if (rising(key))
            accepted = panel.Send();
    }

    on panel.Confirm()
    {
        if (!alarmPending) return false;
        alarmPending = false;
        return true;
    }

    on panel.Confirm()
    {
        if (!pagePending) return false;
        pagePending = false;
        return true;
    }
}
~~~

| Stav při stisku | Výsledek `Send` | Co se změní |
| --- | :---: | --- |
| Čeká alarm i stránka | true | Potvrdí se jen alarm. |
| Čeká jen stránka | true | První obsluha vrátí `false`; potvrdí se stránka. |
| Nečeká nic | false | Nic se nepotvrdí. |

`false` není chyba, pouze předání příležitosti dalšímu odběrateli. Nevrací zpět vedlejší účinky dřívější obsluhy. Má-li být zpráva doručena všem, použij nekonzumovatelnou událost, ne řetězec s návratem `true`.

:::caution[Obsluha události nečeká na další cyklus]
Obě ukázky jsou **synchronní**: čas práce odběratelů se počítá do času procesu, ve kterém běží emitent. Pro skutečně odloženou práci předej požadavek přes stav nebo frontu podle toho, zda je dovoleno požadavky slučovat.
:::

Reference: [deklarace, cesty odběru a pořadí obsluh](/cs/uzivatelske-udalosti/). Dál: [ovládání skupin zařízení](/cs/skupiny-zarizeni/).
