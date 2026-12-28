---
title: Události nad polem
slug: cs/hromadny-odber-udalosti
description: Statický odběr synchronní události ze všech prvků pole a předání indexu zdrojové instance.
---

Jedna deklarace `on` může připojit stejnou obsluhu ke každé instanci v poli. Pokud obsluha potřebuje rozlišit, která instance událost vyvolala, zápis `[int i]` před jménem události jí zpřístupní pozici této instance v poli.

~~~takt verify=fragment
on sensors.Changed(int sample) { last = sample; }
on sensors[int i].Changed(int sample) { readings[i] = sample; }
~~~

## Zápis a výběr zdroje

![Deklarace odběru z pole](/generated/cs/syntax/arrayEventSubscription.svg "Odběr události z pole")

![Zpřístupnění indexu zdroje v obsluze](/generated/cs/syntax/groupIndex.svg "Index zdroje v obsluze")

Pravidla pro statickou cestu a hodnotové parametry popisuje oddíl [Připojení obsluhy](/cs/uzivatelske-udalosti/#připojení-obsluhy-on). Cesta v diagramu zde musí označovat celé pole.

| Zápis hlavičky | K čemu se obsluha připojí | Co obsluha dostane |
| --- | --- | --- |
| `on sensors[2].Changed(int sample)` | Pouze k instanci `sensors[2]` | Hodnotu `sample` |
| `on sensors.Changed(int sample)` | Ke každé instanci v poli `sensors` | Hodnotu `sample` |
| `on sensors[int i].Changed(int sample)` | Ke každé instanci v poli `sensors` | Hodnotu `sample` a navíc index `i` od nuly |

## Rozlišení zdroje v obsluze

~~~takt verify=full
type Sensor
{
    event Changed(int value);
    void Publish(int reading) { emit Changed(reading); }
}

program
{
    Sensor[3] sensors;
    int[3] readings;

    on sensors[int i].Changed(int sample) { readings[i] = sample; }

    void Takt() { sensors[2].Publish(42); }
}
~~~

Volání `sensors[2].Publish(42)` spustí obsluhu jednou, s `i = 2` a `sample = 42`. Změní se pouze `readings[2]`. Zápis `[int i]` není výběr jednoho prvku ani součást podpisu `Changed`: zavádí parametr platný pouze v obsluze. Má typ `int` a stojí na konci cesty ke zdroji; nelze jím projít do dalšího členu.

## Pole referencí

Zdrojem může být vlastněné pole komponent nebo staticky svázané pole referencí. U pole referencí označuje `i` pozici **v poli použitém v odběru**, nikoli pozici ve vlastněném poli. Je-li například `panel.sensors` navázáno jako `[&sensors[2], &sensors[0]]`, při `on panel.sensors[int i].Changed(…)` dostane obsluha pro `sensors[2]` index `0`.

Prázdné pole nepřipojí žádného odběratele. Jedno pole použité v deklaraci `on` nesmí odkazovat na tutéž instanci dvakrát (chyba [TK2050](/cs/diagnostika-taktu/#tk2050)); dvě samostatné deklarace `on` pro tutéž instanci jsou povolené. Odběr se připojuje k poli samotnému, nikoli ke [skupinovému adaptéru](/cs/rozhrani/#skupinový-adaptér), který celé pole vystavuje jako jedinou referenci na rozhraní (chyba [TK2050](/cs/diagnostika-taktu/#tk2050)).
