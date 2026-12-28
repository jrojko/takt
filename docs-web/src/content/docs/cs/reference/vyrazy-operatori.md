---
title: Výrazy a operátory
slug: cs/vyrazy-operatori
description: Přehled operátorů podle typů operandů, přednosti a pořadí vyhodnocení.
---

Výraz po vyhodnocení poskytuje hodnotu. Operátory z hodnot počítají nový výsledek, porovnávají je nebo určují, kterou část výrazu vůbec vyhodnotit. Například řetězené porovnání `0 <= measured < 100` ověřuje obě meze a vrací `bool`. Podmíněný operátor `? :` podle této hodnoty zvolí výsledek typu `int`.

~~~takt verify=body
int measured = 84;
bool valid = 0 <= measured < 100;
int command = valid ? measured : 0;
~~~

<span id="syntaxe-porovnání-a-výběru-----in-implements---switch"></span>

## Syntaxe porovnání a výběru

![Podmíněný výraz](/generated/cs/syntax/conditional.svg "Podmíněný výraz")
![Rovnost a nerovnost](/generated/cs/syntax/equality.svg "Porovnání rovnosti")
![Relace, test rozhraní a příslušnost](/generated/cs/syntax/relation.svg "Relace, test rozhraní a příslušnost")
![Operátor uspořádaného porovnání](/generated/cs/syntax/comparison.svg "Operátor uspořádaného porovnání")
![Příslušnost k intervalu, seznamu nebo poli](/generated/cs/syntax/membership.svg "Příslušnost k intervalu, seznamu nebo poli")
![Výraz switch](/generated/cs/syntax/switchExpr.svg "Výraz switch")
![Větev výrazu switch](/generated/cs/syntax/switchArm.svg "Větev výrazu switch")

## Aritmetika, logika a bity

Celá čísla jsou `sbyte`, `byte`, `short`, `ushort`, `int` a `uint`. Reálná čísla jsou `float` a `double`. `word` a `dword` jsou bitové řetězce, nikoli číselné typy. Rozsahy a literály uvádí kapitola [Skalární typy](/cs/skalarni-typy/).

<span id="číselné-operandy-a-typ-výsledku------"></span>

### Aritmetické operátory

~~~takt verify=body
short measured = 84;
short adjusted = measured + 1;    // 85, výsledek má typ short
int remainder = 17 % 5;           // 2
~~~

![Unární aritmetika](/generated/cs/syntax/arithmeticPrefixDoc.svg "Unární aritmetické operátory")
![Binární aritmetika](/generated/cs/syntax/arithmeticBinaryDoc.svg "Binární aritmetické operátory")

| Operátor | Přípustné operandy | Typ výsledku |
| --- | --- | --- |
| `+x` | Celé nebo reálné číslo, `time` | Typ operandu |
| `-x` | Celé nebo reálné číslo, `time`; běhový `uint` není povolen | Pro celočíselnou konstantu a pro běhové `byte` a `ushort` je výsledkem `int`, jinak typ operandu |
| `a + b`, `a - b` | Kompatibilní čísla, dva operandy stejného číselného nominálního typu nebo povolená kombinace časových typů | Společný číselný či původní nominální typ, u času podle [časové aritmetiky](/cs/datum-a-cas/#aritmetika) |
| `a + b` | Dva řetězce | [Řetězcový výraz](/cs/retezce-kodovani/) |
| `a * b`, `a / b` | Kompatibilní čísla nebo povolená kombinace `time` a celého čísla | Společný číselný typ, u času `time` |
| `a % b` | Kompatibilní celá čísla | Společný celočíselný typ |

Společný číselný typ vzniká pouze tehdy, mají-li operandy stejný typ, může-li se celočíselná konstanta přizpůsobit druhému operandu nebo lze-li jeden typ rozšířit na druhý. Například `shortValue + 1` vrací `short`, je-li `shortValue` typu `short`. Proměnné typu `int` a `uint` nemají společný implicitní číselný typ; přesná pravidla obsahuje kapitola [Typové konverze](/cs/typove-konverze/). Nepodporovanou dvojici typů překladač odmítne (chyba [TK2002](/cs/diagnostika-taktu/#tk2002)); pro unární operátor platí obdobná diagnostika (chyba [TK2003](/cs/diagnostika-taktu/#tk2003)). Konstantní dělení nulou je chyba překladu (chyba [TK2022](/cs/diagnostika-taktu/#tk2022)); chování běhového dělení nulou závisí na platformě.

Záporná celočíselná konstanta má vždy typ `int`, i když je operand `uint`: `-((uint)2)` je −2.

:::caution[Dělení nulou ošetři před výpočtem]
Takt dělitele za běhu nekontroluje. Celočíselné dělení nulou dalo v simulátoru F2 i na CP-1001 výsledek −1. Reálné dělení nulou dává obvykle NaN místo nekonečna podle IEEE 754. Výsledek určuje cílové PLC, proto na něj nespoléhej. Podmínka `divisor != 0 && value / divisor > limit` díky zkratu `&&` dělení nulou vynechá.
:::

<span id="zkratové-a-nezkratové-logické-operátory------"></span>

### Logické operátory

~~~takt verify=body
bool ready = true;
bool blocked = false;
bool allowed = ready && !blocked;
~~~

![Negace podmínky](/generated/cs/syntax/logicPrefixDoc.svg "Logická negace")
![Operace se dvěma logickými operandy](/generated/cs/syntax/logicBinaryDoc.svg "Binární logické operátory")

Operandy i výsledek v této tabulce mají typ `bool`.

| Operátor | Výsledek | Vyhodnocení |
| --- | --- | --- |
| `!x` | Obrátí pravdivost hodnoty `x`. | Vyhodnotí `x`. |
| `a && b` | Pravda, pokud platí obě podmínky. | `b` jen pokud platí `a`. |
| `a \|\| b` | Pravda, pokud platí alespoň jedna podmínka. | `b` jen pokud neplatí `a`. |
| `a & b` | Pravda, pokud platí obě podmínky. | Obě strany. |
| `a \| b` | Pravda, pokud platí alespoň jedna podmínka. | Obě strany. |
| `a ^ b` | Pravda, pokud platí právě jedna podmínka. | Obě strany. |

Zkrat `&&` umožňuje před čtením prvku ověřit index, například `index >= 0 && index < values.Length && values[index] != 0`. Při použití `&` by se prvek četl i při nesplněné podmínce.

<span id="masky-posuny-a-výběr-bitů-------i-lohi"></span>

### Bitové operátory a výběr bitů

~~~takt verify=body
word reg = 0x1234;
word high = reg & 0xFF00;  // 0x1200
bool selected = reg[2];   // true
uint low = reg[0..3];     // 4
~~~

![Masky, negace a posuny](/generated/cs/syntax/bitOperationDoc.svg "Bitové operátory")
![Index a výřez bitů](/generated/cs/syntax/bitSelectionDoc.svg "Výběr bitu a výřezu")

| Operátor | Přípustné operandy | Typ výsledku |
| --- | --- | --- |
| `a & b`, `a \| b`, `a ^ b` | Kompatibilní celá čísla či bitové řetězce nebo dva operandy stejného výčtu s `[Flags]` | Společný celočíselný či bitový typ nebo původní výčtový typ |
| `~x` | Celé číslo, bitový řetězec nebo výčet s `[Flags]` | Typ operandu; negace všech bitů v jeho šířce |
| `a << n`, `a >> n` | Vlevo `byte`, `ushort`, `uint`, `word`, `dword` nebo nezáporná konstanta typu `int`; vpravo celé číslo | Typ levého operandu; u nezáporné konstanty typu `int` vlevo `uint` |
| `reg[i]` | `byte`, `word` nebo `dword`; `i` je index bitu. | `bool` |
| `reg[lo..hi]` | `byte`, `word` nebo `dword`; obě meze jsou konstantní. | `uint` |

Při operaci `&`, `|` nebo `^` s bitovým řetězcem lze celočíselnou konstantu použít jako masku v šířce bitového řetězce, například `reg & ~0x00FF`. To obecně neplatí pro proměnnou celočíselného typu. Operátor `~` zachová šířku, například `~(byte)0x0F` má hodnotu `0xF0` a typ `byte`.

Operand v úzkém celočíselném typu se před operací převede na šířku svého typu, viz [mezivýsledky](/cs/skalarni-typy/#aritmetika-celých-čísel). Bity vysunuté z typu se ztratí i u konstant: `const uint b = 8454531 << 17;` je 50724864. Překladač odmítne až výsledek, který se nevejde do cíle, například `const int x = 1 << 31;` (chyba [TK2004](/cs/diagnostika-taktu/#tk2004)).

Posun doprava zleva doplňuje nuly. Konstantní vzdálenost posunu musí být v rozsahu 0 až 31 (chyba [TK2027](/cs/diagnostika-taktu/#tk2027)). Za běhu se použije pouze pět nejnižších bitů vzdálenosti, tedy vzdálenost modulo 32.

Index 0 označuje nejnižší bit; dynamický index podléhá kontrole mezí. Výřez zahrnuje obě meze a nejnižší vybraný bit je ve výsledku na pozici 0. Zápis do výřezu vyžaduje zapisovatelný registr; ukládaná hodnota se do něj musí vejít a ostatní bity se nemění.

## Porovnání, příslušnost a výběr

<span id="rovnost-a-uspořádání------"></span>

### Rovnost a uspořádání

~~~takt verify=body
int measured = 84;
bool inRange = 0 <= measured < 100;
bool full = measured == 100;
~~~

| Operátor | Přípustné operandy | Typ výsledku |
| --- | --- | --- |
| `==`, `!=` | Dvě hodnoty `bool`, kompatibilní čísla, kompatibilní bitové operandy, kompatibilní časové typy, dva řetězce, stejný výčtový nebo stejný nominální skalární typ | `bool` |
| `<`, `<=`, `>`, `>=` | Kompatibilní čísla a časové typy, dva řetězce, stejný výčet nebo stejný číselný nominální typ | `bool` |

Celá pole, struktury ani instance se těmito operátory neporovnávají. `bool`, `word` a `dword` podporují rovnost, nikoli uspořádané porovnání. Časové hodnoty mohou mít stejný typ nebo tvořit dvojici `date` a `dt`; v té se `date` bere jako `dt` o půlnoci. Porovnání řetězců používá pořadí bajtů.

Pro [řetězené porovnání](#řetězené-porovnání) platí zvláštní pravidlo vyhodnocování.

:::note[Porovnání NaN na PLC]
Výchozí režim s NaN zachovává pravidla IEEE 754: `NaN == NaN` je nepravda, `NaN != NaN` je pravda a uspořádaná porovnání s NaN neplatí. Projektová volba `"realComparisons": "platform"` přepne běhový kód na porovnávání podle cíle; výpočty konstant zůstávají IEEE. Konkrétní rozdíly popisují [Platformy](/cs/platformy-plc/).
:::

<span id="příslušnost-k-intervalu-seznamu-nebo-poli-in"></span>

### Příslušnost k intervalu, seznamu nebo poli

~~~takt verify=body
int value = 5;
bool within = value in 1..10;
bool selected = value in [2, 5, 8];
~~~

| Operátor | Přípustné operandy | Typ výsledku |
| --- | --- | --- |
| `x in lo..hi` | `x`, `lo` a `hi` musí být porovnatelné v jednom uspořádaném typu | `bool` |
| `x in [a, b]` nebo `x in values` | Skalární nebo řetězcová hodnota `x`; prvky s ní musejí být porovnatelné na rovnost | `bool` |

Interval `x in lo..hi` zahrnuje obě meze a vyhodnotí `x`, `lo` a `hi` v pořadí zápisu. Dvě obrácené konstantní meze překladač odmítne (chyba [TK2052](/cs/diagnostika-taktu/#tk2052)); pokud jsou obrácené až za běhu, výsledek je `false`.

Pro `x in [a, b]` se `x` vyhodnotí jednou a hledání postupuje zleva do první shody. Prázdný seznam dává `false`, ale `x` se přesto vyhodnotí. Pro `x in values` se nejprve zachytí `x`, pak jednou vybere adresovatelné pole a hledá se obdobně jako při průchodu `foreach`.

<span id="test-statického-typu-implements"></span>

### Test statického typu

~~~takt verify=full
interface IDevice { void Off(); }
type Device : IDevice { void Off() { } }
static assert(Device implements IDevice);
~~~

| Operátor | Přípustné operandy | Typ výsledku |
| --- | --- | --- |
| `obj implements IDevice` | Výraz se statickým typem a název rozhraní | Konstantní `bool` |

`obj implements IDevice` testuje vztah mezi statickým typem `obj` a rozhraním `IDevice`. Netestuje běhovou instanci ani hodnotu reference. Oba tvary a omezení testu popisuje oddíl [Test statického typu](/cs/rozhrani/#test-statického-typu-implements).

<span id="výběr-výsledné-hodnoty---a-switch"></span>

### Výběr výsledné hodnoty

~~~takt verify=body
int position = -3;
int direction = position switch { < 0 => -1, 0 => 0, _ => 1 };
int magnitude = position < 0 ? -position : position;
~~~

| Operátor | Přípustné operandy | Typ výsledku |
| --- | --- | --- |
| `c ? a : b` | Podmínka `bool`, slučitelné hodnoty `a` a `b` | Společný typ větví |
| `x switch { … }` | Skalární výběrová hodnota, přípustné vzory a slučitelné výsledky větví | Společný typ větví |

Operátor `c ? a : b` vyžaduje podmínku typu `bool` (chyba [TK2013](/cs/diagnostika-taktu/#tk2013)). Vyhodnotí jen vybranou větev. Typ výsledku se ale určuje z obou větví: například ze dvou kapacit řetězce se použije větší, kombinace `date` a `dt` dá `dt`. Pokud společný typ neexistuje, výraz překladač odmítne (chyba [TK2032](/cs/diagnostika-taktu/#tk2032)).

Výraz `switch` vyhodnotí výběrovou hodnotu jednou a jednotlivé vzory zkouší v pořadí zápisu. Vzory s hodnotou používají konstantu převoditelnou na typ výběrové hodnoty. Například `< 0` testuje uspořádání a samotné `0` rovnost. Vyhodnotí se výsledek jen první odpovídající větve. Záchytná větev `_` je případně poslední; bez ní musí jít úplnost dokázat pro `bool`, celé číslo nebo výčet.

## Přednost a pořadí vyhodnocování

Přednost určuje, jak jsou části výrazu seskupené. Pořadí vyhodnocování určuje, kdy se potřebné operandy skutečně vyhodnotí.

<span id="přednost"></span>

### Přednost operátorů

~~~takt verify=body
int first = 2 + 3 * 4;     // 14
int second = (2 + 3) * 4;  // 20
~~~

Tabulka je seřazena od nejvyšší přednosti k nejnižší. Jeden řádek znamená stejnou přednost. Běžné binární operace se na stejné úrovni seskupují zleva, například `a - b - c` je `(a - b) - c`. Řetězená porovnání mají vlastní pravidlo a podmíněný operátor se váže zprava. Závorky mohou výchozí seskupení změnit.

| Konstrukce | Zápis |
| --- | --- |
| Přístup ke členu, index, volání, postfixový operátor | `a.b`, `a[i]`, `f(x)`, `x++`, `x--` |
| Unární operátor, převod a prefixový operátor | `!x`, `-x`, `+x`, `~x`, `&x`, `(T)x`, `++x`, `--x` |
| Výraz `switch` | `x switch { … }` |
| Násobení, dělení, zbytek | `*`, `/`, `%` |
| Sčítání a odčítání | `+`, `-` |
| Posuny | `<<`, `>>` |
| Uspořádané porovnání, rozhraní, příslušnost | `<`, `<=`, `>`, `>=`, `implements`, `in` |
| Rovnost a nerovnost | `==`, `!=` |
| Bitové nebo logické AND | `&` |
| Bitové nebo logické XOR | `^` |
| Bitové nebo logické OR | `\|` |
| Zkratové AND | `&&` |
| Zkratové OR | `\|\|` |
| Podmíněný výraz | `c ? a : b` |
| Časová sekvence a její řízení | `then`, poté `triggered`, `until`, `while` |

Samostatné [příkazy přiřazení](/cs/prikazy-prirazeni/) nejsou hodnotové výrazy. Podrobnosti o časových operátorech jsou v kapitole [Časové signály a sekvence](/cs/casove-sekvence/).

:::tip[Porovnání má přednost před bitovým AND]
Výraz `(register & mask) != 0` nejprve použije masku. Bez závorek by se nejprve vypočítalo `mask != 0`, tedy hodnota `bool`, která není druhým operandem bitové operace s registrem.
:::

<span id="pořadí-a-přiřazení"></span>

### Pořadí vyhodnocování

~~~takt verify=body
int index = 0;
int value = index++ * 10 + index++;  // value je 1, index je 2
~~~

Operandy s vedlejšími účinky se vyhodnocují zleva doprava právě jednou, pokud je příslušný operátor potřebuje. V ukázce první `index++` poskytne `0` a druhé `1`. Při volání se nejprve určí přijímač. Adresu `ref` nebo `out` překladač zachytí v místě argumentu. Podrobnosti o čistých argumentech a výchozích hodnotách uvádí kapitola [Metody a volání](/cs/metody-a-volani/).

Překladač může přesunout čisté čtení bez volání: pokud by selhaly dvě kontroly mezí a jiný účinek není, pořadí těchto chyb není zaručeno.

### Řetězené porovnání

Řetězené porovnání porovnává **sousední dvojice** a vrací `true`, jen když platí všechny. Například `0 <= measured < 100` znamená „alespoň 0 a méně než 100“. Dolní mez do rozsahu patří, horní ne.

~~~takt verify=body
int measured = 84;
bool valid = 0 <= measured < 100;    // true
bool atLimit = 0 <= 100 < 100;      // false
~~~

![Řetěz alespoň dvou uspořádaných porovnání](/generated/cs/syntax/comparisonChainDoc.svg "Řetězené porovnání")

| Zápis | Porovnávané dvojice |
| --- | --- |
| `a <= b < c` | `a <= b` a `b < c` |
| `a >= b > c` | `a >= b` a `b > c` |
| `a < b > c` | `a < b` a `b > c`; mezi `a` a `c` se nic netestuje. |

Řetězit lze `<`, `<=`, `>` a `>=`. Rovnost `==` a nerovnost `!=` nejsou součástí tohoto řetězu. Slučitelnost typů i případné převody se posuzují zvlášť pro každou sousední dvojici.

### Kdy se další operand vynechá

Dvojice se zkoušejí zleva doprava. Jakmile jedna neplatí, celý řetěz vrátí `false` a zbývající operandy se nevyhodnotí. Prostřední hodnota se zachytí jednou a použije se v obou sousedních porovnáních. Proto ruční rozpis s `&&`, který dvakrát volá stejnou prostřední funkci, nemusí mít stejné chování.

~~~takt verify=body
int sample = -1;
int upper = 100;
bool valid = 0 <= sample++ < upper++;
// valid je false, sample je 0, upper zůstane 100.
~~~

První dvojice porovná `0` s původní hodnotou `sample`, tedy s `-1`. U druhé dvojice by se použila tatáž hodnota `-1`, nikoli nová hodnota `0`. První test ale neprošel, takže se `upper++` vůbec neprovede. Zápis má právě proto vedlejší účinky, na které nelze spoléhat, pokud mají nastat při každém vyhodnocení podmínky.

:::caution[Obrácené meze nebo špatný směr]
`100 <= measured < 0` je platný zápis, ale pro měření typu `int` je vždy `false`: žádná hodnota není zároveň alespoň 100 a menší než 0. Takt z takového řetězu neodvozuje interval ani nekontroluje pořadí jeho krajních hodnot.

`0 <= measured > 100` zase horní mez vůbec neomezuje: druhá dvojice vyžaduje, aby `measured` bylo **větší** než 100. Pokud mají do rozsahu patřit oba kraje, odpovídá tomu `0 <= measured <= 100` nebo [`measured in 0..100`](#příslušnost-k-intervalu-seznamu-nebo-poli). Zápis `in` navíc obrácené konstantní meze odmítne.
:::

<span id="jednoduché-a-složené-přiřazení------------"></span>
<span id="vícenásobné-přiřazení-a-b--x-y"></span>

Pořadí vyhodnocení cílů a hodnot popisují [Příkazy přiřazení](/cs/prikazy-prirazeni/).
