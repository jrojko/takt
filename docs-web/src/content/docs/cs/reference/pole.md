---
title: Pole hodnot, struktur a instancí
slug: cs/pole
description: Statické tvary polí, meze, indexování a bitově balené hodnoty bool.
---

Pole sdružuje prvky téhož typu pod jedním jménem. Prvek vybírá index nebo sada indexů; u běžného pole je tvar pevný od překladu. V příkladu má `readings` pět prvků s indexy od −2 do 2 a `table` má dva řádky se třemi sloupci.

```takt verify=body
short[-2..2] readings = [8, 15, 11, 6, 9];
int[2, 1..3] table = [[1, 2, 3], [4, 5, 6]];
bool[40] changed;
changed[8] = readings[-2] != table[1, 3];
```

## Syntaxe

![valueArrayType · deklarovaný typ běžného pole](/generated/cs/syntax/valueArrayType.svg "Deklarovaný typ běžného pole")

![elementType · typ jednoho prvku](/generated/cs/syntax/elementType.svg "Typ jednoho prvku")

![stringElement · typ řetězcového prvku](/generated/cs/syntax/stringElement.svg "Typ řetězcového prvku")

![arrayShape · tvar pole](/generated/cs/syntax/arrayShape.svg "Tvar pole")

![dimension · jeden rozměr pole](/generated/cs/syntax/dimension.svg "Jeden rozměr pole")

![Inicializátor pole](/generated/cs/syntax/arrayInit.svg "Inicializátor pole")

![Výběr prvku pole](/generated/cs/syntax/arraySubscript.svg "Výběr prvku pole")

`nonStringBuiltinType` označuje vestavěný typ kromě `string`, tedy [skalární typy](/cs/skalarni-typy/) a [datum a čas](/cs/datum-a-cas/). `qualifiedName` zastupuje pojmenovaný typ, například výčet, strukturu nebo komponentu. Řetězce mají v diagramu vlastní větev `stringElement`, protože první závorky určují kapacitu řetězce a druhé tvar pole: `string[20][5]`.

`bound` označuje celočíselný konstantní výraz, `arrayReceiver` výraz označující pole a `expression` výraz indexu. Index nemusí být konstantní. Referenční pole s klíčovým slovem `ref` má [vlastní pravidla](/cs/reference/#pole-referencí).

## Tvar a typ prvku

| Tvar | Příklad | Význam |
| --- | --- | --- |
| Pevná délka | `int[4] values` | Indexy 0 až 3. |
| Výslovné meze | `short[-2..2] readings` | Obě meze jsou včetně. |
| Vícerozměrné | `int[2, 1..3] table` | Přístup `table[i, j]`; uloženo po řádcích. |
| Řetězce | `string[20][5] names` | Pět řetězců kapacity 20 bajtů každý. |
| Komponenty nebo IEC FB | `Counter[3] counters` | Samostatná instance v každém prvku, jeden rozměr od nuly. |
| Reference | `ref ICounter[2] counters` / `ref ICounter[] counters` | Už existující cíle, nikoli kopie; [vlastní pravidla vazeb](/cs/reference/#pole-referencí). |

Délka, meze a kapacita jsou celočíselné konstantní výrazy. Podporují i pojmenované konstanty deklarované později, ovšem nesmí vzniknout cyklus. Lze v nich použít i `countof` a `sizeof` jiné proměnné, například `int[countof(readings)] offsets;`. Typ, který tak závisí sám na sobě, překladač odmítne (chyba [TK2113](/cs/diagnostika-taktu/#tk2113)). Délka je kladná; výslovná horní mez nesmí být menší než dolní. Víc rozměrů a výslovné meze se používají u hodnot a struktur, ne u referencí, komponentových instancí ani portů a nestandardní tvar nepodporuje adaptér `[IecExport]`. Počet prvků seznamu musí přesně odpovídat délce. U více rozměrů tvoří jednotlivé řádky vnořené seznamy. Prvky inicializátoru datového pole jsou konstantní; pro pole struktur může mít prvek objektový inicializátor. Celé pole nelze kopírovat přiřazením ani předat jako běžný hodnotový parametr.

## Indexy a hranice

Indexů musí být stejně jako rozměrů (chyba [TK2031](/cs/diagnostika-taktu/#tk2031)). Konstantní index musí ležet ve známých mezích (chyba [TK2018](/cs/diagnostika-taktu/#tk2018)).

:::caution[Index mimo meze může zastavit PLC]
xPRO ověřuje běhový index zadaný v programu instrukcí `RCHK` (u vícerozměrného pole pro každý rozměr). Index mimo meze se neořízne ani nevrátí bezpečnou výchozí hodnotu; může zastavit PLC.
:::

U interního indexu ve smyčce nad pevným polem může překladač kontrolu vynechat, pokud platnost indexu už zaručuje mez smyčky. Pravidla pro indexy zadané v programu to nemění.

V cestách přes několik indexovaných míst může xPRO omezit počet dynamických indexů. Toto omezení je nezávislé na počtu rozměrů jediného pole.

Vlastnosti a metody pro zjištění tvaru patří výrazu pole, nikoli názvu jeho typu. Vlastnosti nemají závorky; argument metody vybírá rozměr počítaný od nuly:

~~~takt verify=body
short[-2..2] readings;
int[2, 1..3] table;
int firstIndex = readings.LowerBound; // -2
int cellCount = table.Length;         // 6, ne počet řádků
int columns = table.GetLength(1);     // 3
~~~

| Zápis | Výsledek typu `int` |
| --- | --- |
| `table.Length` | Celkový počet prvků ve všech rozměrech. |
| `table.Rank` | Počet rozměrů (u `table` dva). |
| `readings.LowerBound`, `readings.UpperBound` | Dolní a horní mez jednorozměrného pole. |
| `table.GetLength(d)` | Počet prvků v rozměru `d`. |
| `table.GetLowerBound(d)`, `table.GetUpperBound(d)` | Dolní nebo horní mez rozměru `d`. |

Parametr `d` je poziční a musí být konstantní. Je-li údaj znám při překladu, čtení nevyhodnotí samotný výraz pole. U referenčního pole s odvozenou délkou má prázdné pole délku 0 a horní mez −1.

Překladač odmítne neplatnou mez nebo délku (chyba [TK0008](/cs/diagnostika-taktu/#tk0008)), stejně jako mez či délku určenou až za běhu (chyba [TK2084](/cs/diagnostika-taktu/#tk2084)). Seznam v inicializátoru musí odpovídat délce pole (chyba [TK3008](/cs/diagnostika-taktu/#tk3008)).

## Uložení pole bool

`bool[N]` ukládá jeden bit na prvek, od nejnižšího bitu prvního bajtu. Samotné pole zabírá zaokrouhlení `N/8` nahoru: `bool[40]` potřebuje 5 bajtů. U pole od nuly je `b[7]` nejvyšší bit prvního bajtu a `b[8]` nejnižší bit druhého. To není velikost celé okolní struktury ani rozložení pole referencí na bity.

Index pod výslovnou dolní mezí se zjistí už při překladu:

```takt verify=body expect=TK2018
byte[1..3] readings = [1, 2, 3];
byte invalid = readings[0];
```

Pro postupné čtení všech prvků viz [cyklus `foreach`](/cs/cyklus-foreach/).

Implementační souvislosti popisuje [paměťový model](/cs/pamet-a-platformy/).

Metodu typu `void` lze zavolat postupně na každém prvku pole instancí nebo referencí. Viz [hromadné volání metod nad polem](/cs/hromadne-volani-metod/).
