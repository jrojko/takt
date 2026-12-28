---
title: Reference a referenční pole
slug: cs/reference
description: Vázání na existující úložiště, přesná typová shoda a pole adres.
---

Reference označuje existující úložiště, nikoli kopii jeho hodnoty. V ukázce se `selected` při deklaraci naváže na `samples[1]`; pozdější změna `i` vazbu nemění.

```takt verify=body
int[3] samples = [10, 20, 30];
int i = 1;
ref int selected = &samples[i];
i = 2;                     // Vazba se nepřepne.
selected = 42;             // Mění samples[1].
```

Při čtení nebo zápisu přes referenci se pracuje přímo s cílovým úložištěm. `selected = 42` zapisuje do cíle; reference se přiřazením nedá přesměrovat. `&` označuje cíl při vazbě. Nevytváří obecný ukazatel, se kterým by šlo počítat. Zápis `ref bool` odkazuje na bit, nikoli nutně na celý bajt.

## Syntaxe

![Lokální reference ref](/generated/cs/syntax/localReference.svg "Lokální reference ref")

![Vazba na adresovatelné místo](/generated/cs/syntax/referenceTarget.svg "Vazba na adresovatelné místo")

![Port ref nebo referenční člen programu](/generated/cs/syntax/referencePort.svg "Port ref nebo referenční člen programu")

![Typ prvku referenčního pole](/generated/cs/syntax/referenceElementType.svg "Typ prvku referenčního pole")

![Kapacita řetězce](/generated/cs/syntax/referenceStringElement.svg "Řetězcový typ prvku referenčního pole")

![Tvar pole referencí](/generated/cs/syntax/referenceArrayShape.svg "Tvar pole referencí")

![Seznam vazeb pole referencí](/generated/cs/syntax/referenceList.svg "Seznam vazeb pole referencí")

![Povinný znak & a cílové místo](/generated/cs/syntax/referenceListItem.svg "Jedna položka seznamu vazeb")

## Co je platný cíl

Cíl musí být adresovatelný: proměnná, člen, prvek pole, vhodný symbol I/O nebo instance. Pro zapisovatelnou referenci musí být zapisovatelná celá cesta. Kapacita `string[N]` je součást typové shody: převod hodnoty při kopírování neznamená kompatibilní referenci. Rozhraní je použitelné jen přes `ref`; cílem může být instance, která rozhraní implementuje, nebo celé pole takových instancí či referencí (viz [skupinová reference](#jedna-reference-na-rozhraní-a-pole-referencí)).

### Lokální deklarace `ref`

Lokální reference vzniká při každém vykonání deklarace; její inicializátor je povinný. Běhový index lze použít, protože se adresa určí až při vykonání deklarace. Podporované jsou reference na hodnoty či přes rozhraní; ne lokální pole referencí nebo lokální `ref` na konkrétní komponentový typ.
### Vazby portů `in`, `out`, `ref`

Porty se nastavují v inicializátoru instance. `in` může převzít adresu přesně typovaného místa, nebo běžný výraz, například `motor = { command = switchOn && enabled }`; výraz se vyhodnocuje při každém čtení portu uvnitř instance a používá běžné implicitní převody. `out` a `ref` zůstávají statickými vazbami na adresovatelný cíl; pro ně je `&` volitelné u jednoduché vazby a povinné v poli referencí. Na port sourozence lze odkázat až po deklaraci sourozence. Port `in` dovoluje jen čtení; `out` a `ref` umožňují i zápis. Pro komponenty a rozhraní se používá `ref`.
### Referenční člen `program`

Kořenový `program` nemá běžné vstupní ani výstupní porty. Výjimkou je `ref` člen typu rozhraní, jehož cíl či seznam cílů je přímo v deklaraci. Například `ref ISwitchable selected = &hall;`, je-li `hall` předtím deklarovaná instance vhodného typu.

## Pole referencí

| Deklarace portu | Co určuje počet cílů |
| --- | --- |
| `ref ICounter[2] counters;` | Deklarace vyžaduje přesně dva cíle, např. `{ counters = [&first, &second] }`. |
| `ref ICounter[] counters;` | Délka se odvodí z inicializátoru každé instance. Seznam může být prázdný. |

Prvky jsou odkazy, nikoli nové instance. Odvozená délka neznamená, že lze prvky přidávat za běhu. Při indexování rozhoduje skutečný počet cílů. U pole s odvozenou délkou se počet čte z popisovače pole.

Prvkem pevného nebo odvozeného pole může být i reference na hodnotu (podle pravidel portu), například `ref int[2] watched;`. Každý prvek je odkaz na samostatně vybraný cíl; různé seznamy mohou záměrně odkazovat na totéž. U pole komponentových instancí nepovoluje xPRO prvky, které samy mají port s referenčním polem odvozené délky.

Zapisovatelná reference vyžaduje zapisovatelné místo (chyba [TK3003](/cs/diagnostika-taktu/#tk3003)) a shodný typ (chyba [TK3004](/cs/diagnostika-taktu/#tk3004)). Lokální reference vyžaduje vazbu na existující úložiště už v deklaraci (chyba [TK3013](/cs/diagnostika-taktu/#tk3013)). V seznamu vazeb je před každým cílem povinné `&` (chyba [TK3010](/cs/diagnostika-taktu/#tk3010)).

Lokální referenci nelze ponechat bez cíle:

```takt verify=body expect=TK3013
ref int selected;
```

## Jedna reference na rozhraní a pole referencí

Následující tři deklarace v kořenovém programu předpokládají dříve deklarované instance `lamp` a `led`, které implementují `ILight`.

```takt verify=fragment
ref ILight single = &lamp;
ref ILight[] members = [&lamp, &led];
ref ILight group = &members;
```

| Jméno | Typ | Význam |
| --- | --- | --- |
| `single` | `ref ILight` | Jedna reference na jednotlivou komponentu. |
| `members` | `ref ILight[]` | Pole dvou referencí; `members[0]` zastupuje první světlo. |
| `group` | `ref ILight` | Jedna reference, která zastupuje celé pole. |

`single` a `group` mají stejný typ. Při vazbě `group = &members` překladač vytvoří [skupinový adaptér](/cs/rozhrani/#skupinový-adaptér). `group.Off()` například zavolá metodu `Off()` všech členů. Výsledek metod vracejících hodnotu určuje atribut [`Aggregate`](/cs/rozhrani/#pole-jako-jediná-komponenta) v deklaraci rozhraní. Nejde o další pole ani nový datový typ.

Adresní reprezentaci rozvádí [Paměť a platformy](/cs/pamet-a-platformy/).
