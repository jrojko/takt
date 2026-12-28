---
title: Vzorkování, hrany a implicitní stav
slug: cs/cyklus-a-reaktivita
description: Vzorkování, hrany, časově řízené signály a implicitní stav instance.
---

Detektory jako `prev` nebo `rising` porovnávají aktuální vzorek s historií zaznamenanou přímo na místě použití. Každý výskyt detektoru si vede vlastní historii, i když čte stejnou proměnnou jako jiný výskyt.

~~~takt verify=timing
bool oldValue = prev(input);
bool pressed = rising(input);
~~~

V příkladu obsahuje `oldValue` předchozí hodnotu zaznamenanou výrazem `prev(input)`. Proměnná `pressed` je `true` při pozorovaném přechodu `input` z `false` na `true`.

<span id="výsledky-detektorů"></span>

## Detektory `prev`, `rising`, `falling`, `changed`

| Zápis | První vzorek a další kroky |
| --- | --- |
| `prev(x)` | Poprvé aktuální hodnota, dále poslední pozorovaná |
| `rising(b)`, `falling(b)` | Poprvé `false`; potom náběžná či sestupná hrana `bool` |
| `changed(x)` | Poprvé `false`; potom nerovnost skaláru či textu s minulým vzorkem |

Výsledky časových detektorů `duration`, `after` a `every` popisuje [Časová základna PLC](/cs/casova-zakladna/).

## Operand a interval detektoru

Kladné intervaly musejí být konstanty typu `time` (chyba [TK2049](/cs/diagnostika-taktu/#tk2049)).

`rising`, `falling`, `duration` a první argument `after` vyžadují `bool`. `prev` a `changed` přijímají skalár nebo řetězec s pevnou kapacitou; řetězcový vzorek je kopie. Argumenty detektorů jsou poziční. U výrazové formy může viditelné uživatelské jméno zastínit vestavěný název.

## Implicitní stav a jeho aktualizace

Stav patří konkrétnímu **syntaktickému výskytu a instanci**, nikoli názvu proměnné. Vynechaný vzorek stav nemění, ale čas plyne dál. Každé dosažení vyhodnotí operand jednou. Implicitní stav je povolen v neexportovaných metodách; volné funkce ani typy exportované do IEC ho nemohou použít (chyba [TK2041](/cs/diagnostika-taktu/#tk2041)).

Inicializace skrytý stav vynuluje. Vyhodnocení dvakrát v jednom cyklu používá stejnou historii a provede dva kroky. Přeskočená větev, zkrácené `&&` nebo `||` a nevolaná metoda stav nemění; změny vstupu mezi dvěma vzorky nelze obnovit. Stavové operace nejsou povolené ani v projekci agregace nebo při výpočtu vyžadovaném už při překladu.

## Jednorázové provedení `once`

~~~takt verify=timing
once { lamp = false; }
~~~

Při prvním dosažení daného místa nastaví `once` příznak a teprve poté vykoná tělo. Při dalším dosažení stejného `once` pro tutéž instanci se tělo přeskočí. Příklady, omezení a chování při inicializaci popisuje [příkaz once](/cs/prikazy-rizeni/#jednorázový-příkaz-once).

`on startup`, `on cycleStart` a `on cycleEnd` jsou [programové háky](/cs/procesni-atributy/), nikoli detektory. Podrobná pravidla časových konstrukcí jsou v [časové základně](/cs/casova-zakladna/) a [referenci sekvencí](/cs/casove-sekvence/).

<span id="syntaxe"></span>
<span id="příkaz-on"></span>

## Od detektoru k synchronní události

Výsledek detektoru může spustit příkaz `emit`. Detektor zjistí například hranu na vstupu, zatímco `emit` přímo zavolá obsluhy připojené v kořenovém programu. Zápis a příklad propojení popisuje oddíl [Reakce na běhový detektor](/cs/uzivatelske-udalosti/#reakce-na-běhový-detektor-příkaz-on).

Návod: [co se děje v jednom cyklu](/cs/prvni-cykly-plc/) a [stisk a trvající porucha](/cs/reaktivita-v-praxi/).
