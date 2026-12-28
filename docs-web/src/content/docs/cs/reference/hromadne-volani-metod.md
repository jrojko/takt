---
title: Hromadné volání metod nad polem
slug: cs/hromadne-volani-metod
description: Jeden příkaz pro více komponent, společné argumenty a skupiny různých typů.
---

Volání metody nad jednorozměrným polem vykoná tutéž metodu na každém původním prvku, nikoli na kopii. V ukázce je přijímač `lights` pole světel a hodnota `level` se předá každému světlu. Příkaz nevrací souhrnný výsledek.

~~~takt verify=fragment
lights.SetBrightness(level);
~~~

## Syntaxe

![Přístupy k členům, indexace a volání](/generated/cs/syntax/postfix.svg "Přístupy k členům, indexace a volání")

![Argumenty volání](/generated/cs/syntax/arguments.svg "Argumenty volání")

Hromadné volání používá stejný zápis `přijímač.Metoda(argumenty);` jako obyčejný [příkaz volání](/cs/metody-a-volani/); význam se liší podle typu přijímače. Metoda prvku musí vracet `void` a nesmí mít parametry `ref` ani `out` (chyba [TK2046](/cs/diagnostika-taktu/#tk2046)). Přijímačem může být pole instancí nebo pole referencí, včetně referencí na rozhraní.

## Pořadí a společné argumenty

1. Překladač zachytí pole. U příkazu typu `rooms[NextRoom()].lights.SetBrightness(GetLevel())` se `NextRoom()` zavolá nejvýš jednou, v tomto přímém zápisu před `GetLevel()`.
2. Hodnotové argumenty vyhodnotí jednou v pořadí **zápisu**. To platí i u pojmenovaných argumentů; jejich pořadí v signatuře určuje, do kterých parametrů hodnoty přijdou, nikoli pořadí jejich výpočtu.
3. Na původních prvcích zavolá metodu ve vzestupném pořadí indexů. Použije stejné zachycené hodnoty v každém volání. Opakovaná reference znamená opakované volání, nikoli odstranění duplicity.

:::caution[Prázdné pole nevynechá výpočet argumentů]
U prázdného pole s odvozenou délkou se žádná metoda prvku nezavolá, **ale hodnotové argumenty se vyhodnotí i tak**. To platí i v případě, že výpočet argumentu mění stav.
:::

## Jedna skupina, různé typy

`devices.Stop();` nad `ref IStoppable[] devices` používá implementaci rozhraní jednotlivých prvků. Průchod je postupný, nikoli paralelní. Všechny metody se vykonávají ve volajícím procesu a zabírají jeho čas.

## Příkaz, agregace, nebo adaptér?

| Zápis | Význam |
| --- | --- |
| `lights.SetBrightness(30);` | Přímý hromadný příkaz. |
| [`foreach (Light light in lights) …`](/cs/cyklus-foreach/) | Vlastní výpočet a rozhodování pro každý prvek. |
| `lights[0].IsOn()` | Hodnotová metoda jediného prvku. |
| `lights.IsOn()` | Nepovolené přímé hodnotové volání nad polem (chyba [TK2046](/cs/diagnostika-taktu/#tk2046)). |
| `any(lights.IsOn())` | [Agregace](/cs/agregace-a-hromadne-operace/), která může skončit při prvním `true`. |
| `room.IsOn()` | Pokud je `room` jediná reference na rozhraní navázaná na celé pole, použije se [redukce rozhraní](/cs/rozhrani/#pole-jako-jediná-komponenta). |

Návod: [jeden povel pro místnost a volba mezi polem a adaptérem](/cs/skupiny-zarizeni/).
