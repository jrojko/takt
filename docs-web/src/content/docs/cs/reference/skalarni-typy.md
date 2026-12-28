---
title: Skalární typy a číselné hodnoty
slug: cs/skalarni-typy
description: Logické hodnoty, celé a reálné typy, jejich literály a bitové řetězce.
---

Skalární hodnota představuje jediný údaj, například naměřené číslo, stav spínače nebo bitovou masku. Přiřazením se hodnota zkopíruje; přístup k původnímu úložišti poskytuje reference `ref`. Tato kapitola popisuje logické, číselné a bitové typy. [Datum a čas](/cs/datum-a-cas/) a [řetězce](/cs/retezce-kodovani/) mají samostatné kapitoly.

```takt verify=body
bool heating = false;
short measuredTenths = -125;
float measured = measuredTenths / 10.0;
word alarmMask = 0b0000_1111;
bool alarm = (alarmMask & 0x0001) != 0;
```

## Logické hodnoty `bool`

| Takt | Odpovídající typ IEC | Reprezentace | Hodnoty nebo rozsah | Příklady literálů |
| --- | --- | --- | --- | --- |
| `bool` | `BOOL` | 1 bit v poli nebo struktuře | pravda, nepravda | `true`, `false` |

Výchozí hodnota je `false`. Číslo není logická hodnota: podmínka se vyjadřuje například jako `count != 0`, nikoli samotným `count`.

## Celá čísla `sbyte`, `byte`, `short`, `ushort`, `int`, `uint`

Celočíselné typy uchovávají celé hodnoty v pevném rozsahu. Liší se šířkou a tím, zda dovolují záporné hodnoty. Výchozí hodnotou všech je nula.

| Takt | Odpovídající typ IEC | Reprezentace | Hodnoty nebo rozsah | Příklady literálů |
| --- | --- | --- | --- | --- |
| `sbyte` | `SINT` | 1 B se znaménkem | −128 až 127 | `127` |
| `byte` | `USINT` (při importu také `BYTE`) | 1 B bez znaménka | 0 až 255 | `0xFF` |
| `short` | `INT` | 2 B se znaménkem | −32 768 až 32 767 | `32_767` |
| `ushort` | `UINT` | 2 B bez znaménka | 0 až 65 535 | `0xFFFF` |
| `int` | `DINT` | 4 B se znaménkem | −2 147 483 648 až 2 147 483 647 | `1_000_000` |
| `uint` | `UDINT` | 4 B bez znaménka | 0 až 4 294 967 295 | `4_294_967_295` |

Příklady ve sloupci jsou použitelné v daném cílovém typu; zápis literálu sám o sobě tento typ neurčuje.

### Celočíselné literály

Stejnou celočíselnou hodnotu lze zapsat v desítkové, šestnáctkové, dvojkové nebo osmičkové soustavě. Všechny čtyři deklarace mají hodnotu 165.

```takt verify=body
int decimalValue = 165;
int hexadecimal = 0xA5;
int binary = 0b1010_0101;
int octal = 0o245;
```

![Celočíselný literál bez předpony nebo s předponou 0x, 0b či 0o.](/generated/cs/syntax/integerLiteralDoc.svg "Celočíselné literály")

| Soustava | Předpona | Číslice | Příklad |
| --- | --- | --- | --- |
| Desítková | žádná | `0` až `9` | `1_000` |
| Šestnáctková | `0x` nebo `0X` | `0` až `9`, `a` až `f`, `A` až `F` | `0xFF_FF` |
| Dvojková | `0b` nebo `0B` | `0`, `1` | `0b1010_0101` |
| Osmičková | `0o` nebo `0O` | `0` až `7` | `0o7_55` |

Podtržítko odděluje dvě číslice; nepatří přímo za předponu, na konec ani dvakrát za sebou. Znaménko minus v `-125` je unární operátor, nikoli součást literálu.

Má-li deklarace známý celočíselný cílový typ, lze v něm literál použít, pokud se do jeho rozsahu vejde. Bez takového kontextu má hodnota do `2_147_483_647` typ `int` a vyšší hodnota do `4_294_967_295` typ `uint`. Takt nemá 64bitový celočíselný typ. Desítkový zápis přesto parser přečte až do `9_223_372_036_854_775_807`, zatímco zápis s předponou je už při načtení omezen na hodnotu `0xFFFF_FFFF`.

Překladač rozlišuje neplatný zápis, například dvojkový literál s číslicí `2` (chyba [TK0003](/cs/diagnostika-taktu/#tk0003)), překročení meze pro samotný zápis (chyba [TK0006](/cs/diagnostika-taktu/#tk0006)) a platný zápis hodnoty, která se nevejde do cílového typu (chyba [TK2004](/cs/diagnostika-taktu/#tk2004)).

### Aritmetika celých čísel

Celočíselné dělení zkracuje výsledek směrem k nule. Zbytek po dělení má znaménko dělence. Úzký celočíselný výsledek se při uložení ořízne na šířku cíle, ne však automaticky v každém mezivýsledku. V následujícím příkladu je `zero` nepravdivé, ale v `stored` je nula.

```takt verify=body
byte a = 255;
byte b = 1;
bool zero = (a + b) == 0;
byte stored = a + b;
```

Mezivýsledek úzkých typů je 32bitový se znaménkem:

| Výraz pro `byte a = 1; byte b = 2;` | Hodnota | Proč |
| --- | --- | --- |
| `a - b` | −1 | Mezivýsledek se neořízne na `byte`. |
| `(a - b) < 0` | `true` | Porovnává se mezivýsledek. |
| `byte c = a - b;` | 255 | Uložení ponechá spodních 8 bitů. |
| `~(a - b)`, `(a - b) \| 0`, `(a - b) >> 1` | 0, 255, 127 | Bitové operace převedou operand nejdřív na jeho typ, tedy na 255. |
| `-17 / 5`, `-17 % 5` | −3, −2 | Dělení zkracuje k nule, zbytek má znaménko dělence. |

S mezivýsledkem pracují i detektory `prev` a `changed`. Pokud potřebuješ hodnotu v šířce typu, převeď ji výslovně: `(byte)(a - b)`.

Přetečení `int` a `uint` za běhu se nekontroluje. Přetečení při výpočtu konstanty překladač odmítne (chyba [TK2004](/cs/diagnostika-taktu/#tk2004)). Záměrné zúžení popisují [typové konverze](/cs/typove-konverze/).

## Reálná čísla `float`, `double`

| Takt | Odpovídající typ IEC | Reprezentace | Hodnoty nebo rozsah | Příklady literálů |
| --- | --- | --- | --- | --- |
| `float` | `REAL` | 4 B, IEEE 754 binary32 | konečné hodnoty přibližně od −3,4 × 10³⁸ do 3,4 × 10³⁸ | `0.5`, `1e6` |
| `double` | `LREAL` | 8 B, IEEE 754 binary64 | konečné hodnoty přibližně od −1,8 × 10³⁰⁸ do 1,8 × 10³⁰⁸ | `0.5`, `1.5e40` |

Typ `double` má větší rozsah i přesnost než `float`. Výchozí hodnota obou typů je nula. Nekonečno a `NaN` nejsou literály; zápis těchto hodnot uvádí [Meze typu a další vlastnosti](#meze-typu-minvalue-maxvalue-a-další-vlastnosti).

### Reálné literály

```takt verify=body
float fraction = 0.5;
double factor = 1.5e40;
```

![Reálný literál s desetinnou částí, exponentem nebo obojím.](/generated/cs/syntax/Real.svg "Reálný literál")

Zápis má desetinnou část (`0.5`), exponent (`1e6`) nebo obojí (`1.5e40`). Je-li přítomna desetinná tečka, na obou stranách musí být číslice. Podtržítko odděluje číslice. Literál má běžně typ `float`, při větší velikosti `double`; ve vhodném kontextu deklarace `double` se načte bez předběžného zaokrouhlení na `float`. Aritmetika `float` i jeho konstantní výrazy mají přesnost REAL. Reálné typy nepodporují bitové operátory ani `%`.

## Bitové řetězce `word`, `dword`

| Takt | Odpovídající typ IEC | Reprezentace | Hodnoty nebo rozsah | Příklady literálů |
| --- | --- | --- | --- | --- |
| `word` | `WORD` | 2 B (16 bitů) | `0x0000` až `0xFFFF` | `0x000F`, `0b0000_1111` |
| `dword` | `DWORD` | 4 B (32 bitů) | `0x0000_0000` až `0xFFFF_FFFF` | `0x8000_0000` |

Výchozí hodnota má všechny bity nulové. Typy `word` a `dword` nemají vlastní zápis literálu: pro masku se používá [celočíselný literál](#celočíselné-literály), který se vejde do šířky cílového typu.

Bitové řetězce podporují rovnost, nerovnost, bitové operace a posuny. Nepodporují aritmetiku ani uspořádání. Výraz `alarmMask + 1` proto není platný (chyba [TK2002](/cs/diagnostika-taktu/#tk2002)). Souhrn podporovaných kombinací uvádí kapitola [Výrazy a operátory](/cs/vyrazy-operatori/).

<span id="číselné-konstanty-a-testy"></span>

## Meze typu `MinValue`, `MaxValue` a další vlastnosti

Zápis `byte.MaxValue` označuje konstantu `255` typu `byte`: před tečkou stojí název typu a za ní název konstanty. Naproti tomu `reading.IsFinite` pracuje s aktuální hodnotou proměnné `reading`. Ani jeden zápis nepoužívá závorky.

```takt verify=body
byte full = byte.MaxValue;       // 255
int lowest = int.MinValue;       // -2147483648
int registerBits = word.BitCount; // 16
```

| Název | Co stojí před tečkou | Výsledek |
| --- | --- | --- |
| `MinValue`, `MaxValue` | Název celočíselného, bitového nebo reálného typu | Dolní a horní mez jako konstanta téhož typu. U reálných typů jsou obě meze konečné a `MinValue` je nejzápornější konečné číslo. |
| `BitCount` | Název celočíselného nebo bitového typu | Počet bitů daného typu jako `int`. |
| `NaN`, `PositiveInfinity`, `NegativeInfinity` | Název `float` nebo `double` | Speciální konstanta příslušného reálného typu. |
| `IsNaN`, `IsFinite`, `IsInfinity` | Hodnota typu `float` nebo `double` | Logická hodnota: zda operand není číslo, je konečný, nebo je nekonečno libovolného znaménka. |

Stejné zápisy podporují [aliasy a nominální skalární typy](/cs/vycty-a-aliasy/) podle svého podkladového typu. Je-li `Register` nominální typ deklarovaný pomocí `typedef`, pak má `Register.MaxValue` typ `Register`. Uložení na PLC popisuje kapitola [Paměť a platformy](/cs/pamet-a-platformy/).
