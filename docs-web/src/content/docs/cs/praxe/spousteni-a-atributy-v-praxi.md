---
title: Kdy se kód spustí
slug: cs/spousteni-a-atributy-v-praxi
description: Procesní vstupy a podmíněná diagnostika bez vedlejších účinků.
---

Potřebujeme načíst počáteční stav po studeném restartu, v běžném cyklu řídit zařízení a jen v některých sestaveních sbírat ladicí informace. Všechny tři úlohy mohou používat atributy, ale každá odpovídá na jinou otázku.

## Kdo volá metodu

`[ColdRestart]` označí metodu pro studený restart. `[Cycle]` označí cyklický vstup kořenového programu. Atribut patří metodě, která má být vstupem do procesu; není třeba jím označit všechny metody, které z cyklického vstupu zavoláš.

~~~takt source=examples/handbook/RestartCounter.takt
~~~

Příklad čítačem ukazuje, že běžný cyklus běží opakovaně. Z hodnoty čítače ale neodvozuj sekundy; pro to má Takt [časovou základnu](/cs/casova-zakladna/).

## Kdy volání v sestavení vůbec nevznikne

Chceme-li přidat ladicí zápis jen pro jeden cíl, můžeme označit ladicí metodu atributem `[Conditional(FOXTROT_2)]`. Při překladu pro jiný cíl v tomto příkladu nezmizí jen tělo ladění: **nevypočítá se ani index ani argument**.

~~~takt verify=full
type Meter
{
    int latest;

    [Conditional(FOXTROT_2)]
    void Trace(int value) { latest = value; }
}

type Room { Meter[2] meters; }

global int indexReads;
global int valueReads;

program
{
    Room[1] rooms;

    int RoomIndex() { indexReads++; return 0; }
    int Value() { valueReads++; return 42; }

    void Takt()
    {
        rooms[RoomIndex()].meters.Trace(Value());
    }
}
~~~

Výpočet nutný pro vlastní řízení proto umísti před podmíněné ladicí volání. Mají-li se stejné sestavené programy lišit podle spínače na panelu, použij běhové `if`. Stav symbolu použitého atributem se za běhu nezmění.

V [příkladu s místností](/cs/skupiny-zarizeni/) jsme použili `[Aggregate(any)]`. Ten neurčuje spuštění metody ani vypuštění volání při překladu; říká, jak sestavit jedinou odpověď ze skupiny. Společný zápis v hranatých závorkách není společný způsob vykonání.

Reference: [přehled atributů](/cs/atributy-taktu/), [přesné mapování procesních atributů](/cs/procesni-atributy/) a [podmíněné volání](/cs/metody-a-volani/#podmíněné-volání).
