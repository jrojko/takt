---
title: Časové signály a sekvence
slug: cs/casove-sekvence
description: Výrazy pro impulz, prodlevu, blikání a doběh. Skládání fází, podmínky spuštění a čtení stavu.
---

Časový výraz vrací hodnotu typu `bool`, jejíž průběh závisí na čase a případně na hodnotách vstupů. Například `pulse(1s)` vrací od prvního vyhodnocení po dobu jedné sekundy `true`, potom `false`. Časová sekvence spojuje několik takových výrazů do fází: následující fáze se začne vyhodnocovat až po dokončení předchozí.

Vyhodnocení nečeká na uplynutí intervalu. Při každém dosažení výrazu se provede jeden krok: výraz aktualizuje svůj stav podle aktuálního vzorku a program pokračuje. Proto hodnota `false` sama o sobě neznamená konec. Může například znamenat, že právě probíhá prodleva. Časové volání nebo sekvenci lze v místní deklaraci zapsat po `bool` i po `signal`. Následující zápisy jsou dvě alternativy pro totéž jméno `output`:

~~~takt verify=timing
bool output = pulse(1s) triggered rising(request);
~~~

~~~takt verify=timing
signal output = pulse(1s) triggered rising(request);
~~~

V obou případech se `output` čte jako `bool`. Jen deklarace `signal` navíc zpřístupní `output.Active` a `output.Completed`: stav běhu a příznak přirozeného dokončení. Stejnou deklarací lze pojmenovat i celou sekvenci:

~~~takt verify=timing
signal pattern = (pulse(1s) then delay(500ms)) triggered rising(request) until stop;
~~~

Proměnné `request` a `stop` jsou typu `bool`. Pozorovaný přechod `request` z `false` na `true` spustí sekvenci. První fáze dává sekundový impulz, druhá udržuje výstup na `false` po dobu půl sekundy. Hodnota `stop == true` běh zruší. Jméno `pattern` označuje výstupní hodnotu; `pattern.Active` a `pattern.Completed` popisují stav téhož kroku.

## Syntaxe

![Časové volání nebo sekvence po bool či signal](/generated/cs/syntax/timedDeclaration.svg "Časové volání nebo sekvence v místní deklaraci")

Diagram porovnává dva zápisy téže konstrukce, nikoli všechny způsoby inicializace proměnné typu `bool`. Volba `bool` nebo `signal` v těchto zápisech nemění pravou stranu, ale údaje dostupné přes deklarované jméno.

![Časová konstrukce: časové volání nebo sekvence s volitelnými modifikátory; celou konstrukci lze uzavřít do závorek](/generated/cs/syntax/timedConstruction.svg "Časové volání nebo sekvence")

Argument `duration` je kladná konstanta typu `time`, argumenty `condition` a `source` jsou výrazy typu `bool` a argument `count` je nezáporná celočíselná konstanta do 2 147 483 647.

![Časová volání: pulse a delay s jedním časem, blink s jedním nebo dvěma časy, hold s podmínkou a časem, repeat se zdrojem a počtem](/generated/cs/syntax/timedCall.svg "Časová volání")

Na pozici `timedFinitePhase` může být `pulse`, `delay`, `repeat` nebo vnořená konečná sekvence. Na pozici `timedLastPhase` může být libovolné časové volání, detektor nebo časovač, případně vnořená sekvence. Vnořená sekvence stojí v závorkách.

![Sekvence: jedna nebo více dvojic konečná fáze a then, za nimi poslední fáze](/generated/cs/syntax/timedSequence.svg "Složení fází pomocí then")

![Pulse, delay, repeat nebo konečná sekvence v závorkách](/generated/cs/syntax/timedFinitePhase.svg "Výrazy, které samy skončí")

![Dvě nebo více konečných fází spojených then](/generated/cs/syntax/timedFiniteSequence.svg "Sekvence, která sama skončí")

![Časové volání, detektor či časovač nebo sekvence v závorkách](/generated/cs/syntax/timedLastPhase.svg "Poslední výraz sekvence")

Modifikátory se připojují k celému operandu. Za `triggered` následuje [`triggerSource`](#počítání-impulsů-repeat), za `until` a `while` následuje `condition` typu `bool`. `triggered` a `while` nelze kombinovat.

![Modifikátory: triggered událost s volitelným until, until podmínka s volitelným while, nebo samotné while podmínka](/generated/cs/syntax/timedControl.svg "Spuštění a zrušení")

Tvary detektorů a časovačů používaných jako součást časových konstrukcí popisuje [reference vzorkování](/cs/cyklus-a-reaktivita/#výsledky-detektorů).

## Základní časové výrazy `pulse`, `delay`, `blink`, `hold`

`pulse` vytváří impulz, `delay` představuje prodlevu, `blink` střídá zapnutou a vypnutou fázi a `hold` prodlužuje stav `true` po poklesu vstupu.

Argumenty se předávají pozičně. Argumenty `duration`, `onDuration` a `offDuration` musí být kladné konstanty typu `time`; neplatný počet argumentů nebo neplatný interval vede k diagnostice časové konstrukce (chyba [TK2049](/cs/diagnostika-taktu/#tk2049)).

| Zápis | Hodnota při vyhodnocení | Přirozené dokončení |
| --- | --- | --- |
| `pulse(duration)` | Od prvního kroku `true`. Od prvního kroku, který zjistí uplynutí intervalu `duration`, vrací `false`. | Při zjištění, že uplynul interval `duration`. |
| `delay(duration)` | Vždy `false`, a to i během čekání. | Při zjištění, že uplynul interval `duration` od prvního kroku. |
| `blink(duration)` nebo `blink(onDuration, offDuration)` | Střídá `true` a `false`, počínaje `true`. S jedním argumentem mají obě fáze stejnou délku; se dvěma určuje `onDuration` dobu `true` a `offDuration` dobu `false`. | Nemá. |
| `hold(condition, duration)` | Je-li `condition` pravdivá, vrací `true`. Od prvního pozorovaného přechodu podmínky na `false` drží výstup na `true` ještě po dobu `duration`. Nové `true` doběh ukončí a výstup zůstane `true`. Pokud `condition` dosud nebyla pozorována jako `true`, nevzniká žádný doběh. | Nemá. |

Argument `condition` ve volání `hold(condition, duration)` musí mít typ `bool`; jiný typ není přípustný (chyba [TK2013](/cs/diagnostika-taktu/#tk2013)). U `blink` může jediný krok změnit fázi nejvýše jednou, i když od posledního vyhodnocení uplynulo několik intervalů. Doba nové fáze se měří od kroku, ve kterém přepnutí skutečně nastalo.

## Počítání impulsů `repeat`

`repeat(source, count)` sleduje impulzy na vstupu `source` a skončí po napočítání zadaného počtu. Přesný okamžik dokončení závisí na tom, zda je `source` událost, nebo úroveň.

| Zápis | Hodnota při vyhodnocení | Přirozené dokončení |
| --- | --- | --- |
| `repeat(source, count)` | Vrací hodnotu argumentu `source` včetně kroku dokončení. V dalších krocích nebo když je `count` nula vrací `false`. | U události při posledním započítaném impulzu. U úrovně při jeho následném poklesu. Pokud je `count` nula, dokončí se ihned. |

Argument `source` je výraz typu `bool`; jiný typ překladač odmítne (chyba [TK2013](/cs/diagnostika-taktu/#tk2013)). Argument `count` je celočíselná konstanta od 0 do 2 147 483 647. Nekonstantní hodnota, jiný typ nebo hodnota mimo rozsah nejsou přípustné (chyba [TK2095](/cs/diagnostika-taktu/#tk2095)). Způsob počítání závisí na tom, zda je `source` událost, nebo úroveň.

**Událost** vyjadřuje výskyt v jednom vyhodnocení. Za události se považují `rising`, `falling`, `changed`, `after`, `every` a `repeat` nad událostí. U `a || b` musí být událostí oba operandy, u `a && b` alespoň jeden. Negace, prostá proměnná typu `bool` ani sekvence `then` nejsou události. `repeat` započítá každé `true`, i ve dvou po sobě jdoucích vyhodnoceních. Dokončí se přímo v kroku s poslední událostí a v tomto kroku ještě vrátí `true`.

**Úroveň** může zůstat `true` po více vyhodnocení. `repeat` počítá pozorované přechody z `false` na `true`; započítá také `true` při prvním vyhodnocení zdroje. Dokončí se až v prvním kroku s `false` po posledním započítaném impulzu. Pokud tento pokles nenastane, výraz zůstane rozběhnutý.

Po dokončení se `source` už nevyhodnocuje. Je-li `count` nula, `source` se nevyhodnotí ani jednou. Jako `source` se nesmí přímo použít `pulse`, `delay`, jiný `repeat` ani konečná sekvence `then` (chyba [TK2094](/cs/diagnostika-taktu/#tk2094)). Kontrola přímého zdroje nezaručuje, že složený logický výraz skutečně dodá požadovaný počet impulzů. Příkaz `on repeat(...)` připouští pouze opakování události, nikoli úrovně (chyba [TK2096](/cs/diagnostika-taktu/#tk2096)).

## Složení fází pomocí `then`

~~~takt verify=timing
bool output = pulse(1s) then delay(500ms) then blink(250ms);
~~~

Každá fáze může být jeden ze základních časových výrazů, `repeat`, sekvence v závorkách nebo jeden z detektorů a časovačů `rising`, `falling`, `changed`, `after`, `every`. Pouhá hodnota typu `bool` jako fáze nestačí (chyba [TK2090](/cs/diagnostika-taktu/#tk2090)).

Každá fáze kromě poslední musí umět přirozeně skončit. Před poslední fází se proto připouští pouze `pulse`, `delay`, `repeat` nebo sekvence, jejíž poslední fáze je sama konečná. Nekonečný výraz na této pozici překladač odmítne (chyba [TK2099](/cs/diagnostika-taktu/#tk2099)). Detektor smí být poslední, ale jeho událost celou sekvenci nedokončí. Vnořené sekvence se rozvinou do jedné posloupnosti. Více než 255 fází po rozvinutí není přípustných (chyba [TK2008](/cs/diagnostika-taktu/#tk2008)).

Při každém kroku se vyhodnotí právě aktuální fáze. Dokončující krok ještě vrátí výsledek této fáze; následující fáze se vyhodnotí až při dalším dosažení sekvence a teprve tehdy si začne měřit vlastní interval. Například `pulse(1s) then pulse(1s)` vrátí na rozhraní fází jednou `false`, přestože druhý impulz začne v následujícím kroku.

## Spuštění, opakované spuštění a zrušení

~~~takt verify=timing
bool flash = pulse(1s) triggered rising(request) until stop;
bool lamp = blink(250ms) until stop while enabled;
~~~

Operand může být stejný druh výrazu jako fáze `then`, případně celá sekvence. `then` váže silněji než modifikátory, takže v `a then b until stop` se `until` vztahuje k celé sekvenci. Závorky kolem této sekvence nejsou nutné. Podmíněný operátor `?:` a operátory v jeho operandech vážou silněji než `then` a modifikátory.

Bez `triggered` a `while` nastane spuštění při prvním dosažení výrazu. Konečný výraz se při dalším dosažení sám nespustí znovu. U konečného výrazu v podmíněně prováděném kódu překladač na tento jednorázový běh upozorňuje (varování [TK2097](/cs/diagnostika-taktu/#tk2097)).

## Spuštění událostí `triggered`

Zápis `triggered triggerSource` spustí nebo restartuje operand při každém výskytu události. Restart nastane i tehdy, když by dosavadní běh v témže kroku přirozeně skončil. Úroveň jako spoušť nestačí (chyba [TK2089](/cs/diagnostika-taktu/#tk2089)).

## Zrušení při splnění podmínky `until`

Zápis `until condition` zruší probíhající běh i spuštění ve stejném kroku, je-li `condition` pravdivá. Pokud chybí `triggered` i `while`, zruší také jediné implicitní spuštění, i kdyby byla podmínka pravdivá již při prvním dosažení.

## Běh řízený podmínkou `while`

Zápis `while condition` spustí operand, pokud je `condition` pravdivá už při prvním vyhodnocení nebo později přejde z `false` na `true`. Při hodnotě `false` běh zruší, nikoli pozastaví. Po dokončení nebo zrušení přes `until` jej trvající `true` znovu nespustí.

## Společná pravidla modifikátorů

Podmínky `until` a `while` jiného typu než `bool` nejsou přípustné (chyba [TK2013](/cs/diagnostika-taktu/#tk2013)). Opakování modifikátoru nebo jiné pořadí, než ukazuje zápis, je nepřípustné (chyba [TK2093](/cs/diagnostika-taktu/#tk2093)). Modifikátory `triggered` a `while` nelze kombinovat (chyba [TK2092](/cs/diagnostika-taktu/#tk2092)). Modifikovaný výraz nesmí být vnořený do operandu jiné reaktivní konstrukce, například jako jednotlivá fáze `then` nebo jako zdroj `repeat` (chyba [TK2091](/cs/diagnostika-taktu/#tk2091)).

Při každém dosažení se podmínky vyhodnotí jednou a v pořadí zápisu, i když operand neběží. Teprve potom se rozhoduje o výsledku: přednost má pravdivé `until`, potom nepravdivé `while`, potom spuštění nebo restart. Pokud operand po tomto rozhodnutí běží, provede se jeden jeho krok a případně se zaznamená přirozené dokončení. Při zrušení nebo v neaktivním stavu se operand nevyhodnotí a výraz vrátí `false`. Restart vynuluje stav výrazů zapsaných uvnitř operandu, nikoli stav podmínek modifikátorů ani stav uvnitř volaných metod.

## Lokální deklarace `signal`

~~~takt verify=timing
signal held = hold(request, 300ms);
~~~

`signal` se zapisuje na místě typu, ale neoznačuje samostatný datový typ. Jméno deklarované tímto zápisem má typ `bool`; zvláštní je způsob jeho deklarace a dostupnost dvou dalších hodnot. Inicializátor je povinný: musí být přímo `pulse`, `delay`, `blink`, `hold`, `repeat`, sekvence `then` nebo výraz s reaktivním modifikátorem. Samostatný detektor, například `rising(request)`, ani logická kombinace, například `!blink(1s)`, jako inicializátor nestačí (chyba [TK2100](/cs/diagnostika-taktu/#tk2100)).

Vestavěný zápis platí jen pro lokální deklaraci v bloku, ne v hlavičce `for`, jako člen typu, typ parametru, návratový typ ani jako typ prvku pole (chyba [TK2100](/cs/diagnostika-taktu/#tk2100)). Je-li v daném místě viditelný uživatelský typ nebo typový alias jménem `signal`, má přednost.

### Úroveň, aktivita a přirozený konec

Každé provedení deklarace vyhodnotí inicializátor jednou a uloží tři hodnoty typu `bool`:

- `pattern` je výstupní hodnota výrazu v tomto kroku.
- `pattern.Active` určuje, zda výraz po kroku běží. Je `true` i během `delay` nebo zhasnuté fáze `blink`, ale ne v kroku, který zaznamená přirozený konec nebo zruší běh.
- `pattern.Completed` je `true` od kroku přirozeného dokončení a zůstává pravdivé až do nového spuštění. Zrušení příznak nenastavuje ani nemaže už zaznamenané dokončení. Výraz bez přirozeného konce jej nikdy nenastaví.

Všechny tři hodnoty jsou jen pro čtení a jejich čtení inicializátor znovu nevyhodnocuje. Nelze je předat odkazem. Při přiřazení do běžné proměnné typu `bool` nebo předání hodnotou se přenese jen čtená hodnota, ne stav výrazu.

| Krok v úvodní ukázce | `pattern` | `pattern.Active` | `pattern.Completed` |
| --- | :---: | :---: | :---: |
| Před prvním spuštěním | false | false | false |
| Během impulzu | true | true | false |
| Při dokončení impulzu a během prodlevy | false | true | false |
| Při přirozeném dokončení prodlevy a následně do nového spuštění | false | false | true |
| Při zrušení rozběhnuté sekvence před dokončením | false | false | false |

Poslední událost z `repeat` nad událostí je příkladem kroku, v němž může být výstup i `.Completed` zároveň `true`, zatímco `.Active` je již `false`.

## Kde se uchovává stav

Stav patří každému výskytu časového výrazu a každé instanci zvlášť. Konstrukce vyžaduje běhovou metodu instance typu nebo programu Taktu bez `[IecExport]`; ve volné funkci tento stav není k dispozici (chyba [TK2041](/cs/diagnostika-taktu/#tk2041)). V cyklu se všechny iterace téhož výskytu dělí o jeden stav (varování [TK2098](/cs/diagnostika-taktu/#tk2098)).

Pokud se výraz nevyhodnotí, například v přeskočené větvi, jeho stav se neposune, ale čas běží dál. Konec intervalu se projeví až při některém z následujících vyhodnocení. Dva průchody stejným místem programu v jednom cyklu PLC naproti tomu znamenají dva kroky nad týmž stavem.

Související: [vzorkování a detektory hran](/cs/cyklus-a-reaktivita/), [časová základna PLC](/cs/casova-zakladna/), [světelná sekvence v praxi](/cs/casovani-v-praxi/#světelná-sekvence-má-během-běhu-více-fází).
