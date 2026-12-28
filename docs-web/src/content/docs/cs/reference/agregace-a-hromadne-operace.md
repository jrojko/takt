---
title: Agregace hodnot nad polem
slug: cs/agregace-a-hromadne-operace
description: Projekce členů pole a jejich redukce do jedné hodnoty bez kopií komponent.
---

Agregace zpracuje několik hodnot z téhož pole a vrátí jeden výsledek. `any` v ukázce zjišťuje, zda je alespoň jeden snímač aktivní, a `sum` sčítá hodnoty `power` ze všech měřidel. Agregace není [hromadné volání bez návratové hodnoty](/cs/hromadne-volani-metod/) ani kopie prvků pole.

~~~takt verify=fragment
bool active = any(sensors.IsActive());
int total = sum(meters.power);
~~~

## Syntaxe

![Agregace s projekcí a volitelným empty u min, max a avg](/generated/cs/syntax/arrayReduction.svg "Agregační volání nad polem")

Redukce má volací tvar `functionName(projection)`, případně `functionName(projection, empty: defaultValue)` u podporovaných redukcí. Argument `projection` je výraz s alespoň jednou projekcí z právě jednoho pole. Argument `defaultValue` určuje výsledek pro prázdné pole. Projekce označuje čtení členu nebo hodnotové volání nad prvky pole, například `meters.power` nebo `sensors.IsActive()`. Vlastní symbol stejného jména může vestavěnou redukci zastínit.

## Volání a projekce

Projekce může číst jeden člen, volat jednu hodnotovou metodu nebo složit více hodnot téhož prvku, například v `any(sensors.IsActive())`, `sum(meters.power)` nebo `sum(meters.voltage * meters.current)`. Projekce v jednom výrazu patří témuž aktuálnímu prvku téhož pole, rozpoznatelnému stejným zápisem cesty a indexů. Samostatná projekce smí obsahovat volání v dynamickém indexu. Pole a hodnotové argumenty všech projekcí se určí před smyčkou, i když některá volání potom zkratový operátor přeskočí. Vlastní projekce a její skalární výrazy se vyhodnocují pro každý navštívený prvek podle pravidel výrazu.

## Výsledky

### Redukce `any`, `all`, `none`, `count`, `sum`, `min`, `max`, `avg`

| Redukce | Výsledek a chování |
| --- | --- |
| `any`, `all`, `none` | `bool`, průchod může skončit první rozhodující hodnotou; prázdná skupina vrací postupně `false`, `true`, `true`. |
| `count` | `int`, počet pravdivých výsledků místo velikosti pole; při prázdném vstupu 0. |
| `sum` | `byte`, `sbyte`, `short`, `ushort` rozšíří na `int`, ostatní podporované typy ponechá. Prázdná skupina vrací nulu. Běhové přetečení jako při `+`. |
| `min`, `max` | Typ projekce, výchozí je první prvek. U reálných čísel kterýkoli NaN způsobí výsledek NaN. |
| `avg` | Sčítá v `double` a dělí délkou. |

### Výchozí hodnota `empty:`

U odvozené délky `min`, `max` a `avg` vyžadují např. `avg(meters.Read(), empty: previousValue)`; výchozí hodnota se vyhodnotí pouze pro prázdné pole. Pokud je počet pevný a kladný, je `empty:` volitelný. Jeden agregační výraz nesmí kombinovat projekce z různých polí (chyba [TK2047](/cs/diagnostika-taktu/#tk2047)).

Reaktivní operátor může zpracovat až výsledek redukce, např. `rising(any(sensors.Active))`. Výsledek `any` přejde na `true`, když se aktivuje první snímač. Aktivace druhého snímače novou hranu nevytvoří, pokud první zůstal aktivní. Hrany jednotlivých snímačů vznikají samostatným vzorkováním uvnitř jejich komponent; [událost může nést údaj o zdroji](/cs/uzivatelske-udalosti/). V projekci nelze mít stav samostatný pro každý prvek.

## Explicitní agregace a skupinová reference

Přímá agregace uvnitř metody:

```takt verify=fragment
bool active = any(lamps.IsOn());
```

Alternativně lze v kořenovém programu deklarovat jednu referenci na rozhraní:

```takt verify=fragment
ref ILight room = &lamps;
```

A v metodě ji použít:

```takt verify=fragment
bool roomActive = room.IsOn();
```

První výraz určuje redukci přímo v místě volání. Ve druhém případě je `room` jediná reference na rozhraní `ILight`, navázaná na celé pole `lamps`. Způsob redukce pro `room.IsOn()` předepisuje atribut `[Aggregate(any)]` v deklaraci metody rozhraní. Volající nemusí znát počet členů ani to, že za referencí stojí pole. Mechanismus popisují [Rozhraní a skupiny komponent](/cs/rozhrani/#pole-jako-jediná-komponenta).

Návod: [scéna a stav osvětlení v celé místnosti](/cs/skupiny-zarizeni/).
