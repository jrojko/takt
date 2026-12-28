---
title: Řetězce a kódování
slug: cs/retezce-kodovani
description: Kapacita v bajtech, prefixy literálů a bezpečná práce s UTF-8.
---

Typ `string` uchovává text jako posloupnost bajtů s pevnou kapacitou; například `string[2]` má místo na dva bajty textu.

```takt verify=body
string[12] message = "Ready";
```

<span id="řetězcové-literály-a-prefixy-kódování"></span>

## Zápis řetězcových literálů

![Řetězcový literál: volitelný prefix, pak běžný, surový nebo interpolovaný řetězec.](/generated/cs/syntax/stringLiteral.svg "Řetězcový literál")

Běžný literál je v dvojitých uvozovkách na jednom řádku. Zápisy `\n`, `\r`, `\t`, `\\` a `\"` označují konec řádku LF, návrat vozíku, tabulátor, zpětné lomítko a uvozovku.

## Kapacita `string[N]` a reprezentace

`string[N]` uloží nejvýše **N bajtů** textu a skrytou zakončovací nulu; `N` je od 1 do 255. Samotné `string` znamená `string[80]`. Kapacitu mimo povolený rozsah překladač odmítne (chyba [TK2029](/cs/diagnostika-taktu/#tk2029)). Když překladač předem zná délku explicitně kódované konstanty, [příliš malý cíl odmítne](#kódování-literálů). Kopie hodnoty za běhu se může oříznout na kapacitu cíle.

Řetězcová proměnná nenese informaci o kódování. `Substring(start, count)`, porovnání i ostatní řetězcové operace pracují po bajtech, pozice metod začínají od nuly.

:::caution[Výřez může rozdělit znak UTF-8]
`utf8"č"` zabírá dva bajty. Volání `Left(1)` nad touto hodnotou vrátí první bajt; nejde o zápis celého znaku `č` v UTF-8.
:::

## Kódování literálů

Zdrojový soubor `.takt` je vždy v UTF-8. To určuje, jak překladač přečte znaky ve zdroji, ne jaké bajty z nich uloží do PLC. Kódování literálu se volí při překladu:

| Zápis nebo nastavení | Použité kódování |
| --- | --- |
| `utf8"č"`, `cp1250"č"`, `ascii"OK"` | Kódování určuje prefix konkrétního literálu. Má přednost před nastavením projektu. |
| `"č"` v projektu s nastaveným `stringLiteralEncoding` | Kódování určuje nastavení projektu `.taktproj`, například `"stringLiteralEncoding": "utf-8"`. |
| `"č"` bez projektového nastavení | Windows-1250 bez ohledu na výchozí kódování operačního systému. |

Prefix stojí bez mezery přímo před uvozovkami nebo před znakem `$` či `$$` u šablony. Platí také pro surové literály, například `utf8"""č"""`. Překladač podporuje UTF-8 a dostupná jednobajtová kódování slučitelná s ASCII, například `cp1250`, `cp1251` a `ascii`; UTF-16 nepodporuje. Znak, který ve zvoleném kódování nemá zápis, nenahrazuje otazníkem. Neznámé či nepodporované kódování, nepřevoditelný znak, nulový bajt v textu nebo více než 255 bajtů jsou chyba (chyba [TK2030](/cs/diagnostika-taktu/#tk2030)).

Stejný znak `č` má v Windows-1250 jeden bajt (`E8`), v UTF-8 dva (`C4 8D`). Do `string[2]` se proto oba zápisy vejdou, ale jejich délky se liší:

```takt verify=body
string[2] display = cp1250"č";
string[2] network = utf8"č";
int displayBytes = display.Length; // 1
int networkBytes = network.Length; // 2
```

Kapacita se posuzuje podle zakódovaných bajtů. Například `utf8"AČČ"` potřebuje pět bajtů. Pro cíl `string[3]` překladač takový explicitně kódovaný literál odmítne (chyba [TK2030](/cs/diagnostika-taktu/#tk2030)).

```takt verify=body expect=TK2030
string[3] tooSmall = utf8"AČČ";
```

Řetězec za běhu si použité kódování nepamatuje. Přiřazení ani běžné operace bajty nepřekódují. Prefix u interpolované šablony kóduje její pevný text, ale nepřekóduje už uložené bajty řetězce vloženého z proměnné. Je tedy možné nechtěně smíchat různá kódování i v jedné hodnotě.

<span id="surové-literály--a-modifikátor-compact"></span>

## Surové literály `"""…"""`

Surový literál zachovává zpětná lomítka. Jednořádkový zápis uzavírá obsah přímo mezi trojice uvozovek:

```takt verify=body
string path = """C:\Data\log.txt""";
```

Ve víceřádkovém zápisu stojí oddělovače na samostatných řádcích. Odsazení koncové trojice uvozovek určuje přesný prefix mezer a tabulátorů, který se odebere z každého neprázdného řádku. V ukázce je výsledkem `"first\nsecond"`: oddělovací řádky nevytvoří krajní LF a vnitřní konce řádků se sjednotí na LF.

```takt verify=body
string notes = """
    first
    second
    """;
```

Nesprávný tvar uvozovek nebo odsazení překladač odmítne (chyba [TK0012](/cs/diagnostika-taktu/#tk0012)).

## Normalizace bílých znaků `compact`

Před surovým literálem `"""…"""` nebo surovou šablonou `$$"""…"""` může stát modifikátor `compact`. Po zpracování odsazení spojí každou vnitřní posloupnost ASCII mezer, tabulátorů a konců řádků do jedné mezery a krajní odstraní. V prvním příkladu tak vznikne `"A B"`.

```takt verify=body
string words = compact """
    A
       B
    """;
```

V surové šabloně se mění jen pevný text, ne bajty dosazené hodnoty. V ukázce se mezery za `text:` sloučí do jedné, ale tři mezery uvnitř proměnné `label` zůstanou.

```takt verify=body
string label = "A   B";
string message = compact $$"""  text:   {{label}}  """;
// Výsledek: "text: A   B"
```

`compact` nerozlišuje, zda je mezera uvnitř uvozovek v pevném textu. Pro strukturovaný JSON se používají [JSON šablony](/cs/json-funkce/), nikoli `compact`. Modifikátor nepatří před běžné `"…"` ani `$"…"`.

<span id="interpolace-a-formát"></span>

## Interpolované literály `$"…"` a `$$"""…"""`

```takt verify=body
float temp = 23.45;
int room = 3;
string[40] status = $"Room {room:D3}: {temp:F1}";
string[40] text = $$"""Room {{room:D3}}""";
```

Běžná šablona `$"…{výraz}…"` vloží hodnotu výrazu; zdvojená závorka v textu zapíše literální závorku. Surová šablona `$$"""…{{výraz}}…"""` odděluje díry dvojitými závorkami a dovolí více řádků. Pro `float` a `double` vybírá `F0` až `F9` počet desetinných míst; pro celé číslo `D1` až `D9` minimální počet číslic. Jiný než podporovaný formát je neplatný (chyba [TK2073](/cs/diagnostika-taktu/#tk2073)). [JSON šablony](/cs/json-funkce/) přidávají validaci syntaxe a vlastní pravidla pro typy, escapování i přetečení.

## Vlastnosti a metody

Vlastnosti a metody jsou dostupné za tečkou za hodnotou řetězce. Zápis `message.Length` čte vlastnost bez závorek, zatímco `message.Left(2)` volá metodu s argumentem v závorkách.

~~~takt verify=body
string[12] message = "Ready";
int used = message.Length;         // 5 bajtů
int space = message.FreeSpace;     // 7 bajtů
string[2] prefix = message.Left(2); // "Re"; message zůstane "Ready"
~~~

| Zápis za hodnotou řetězce | Význam |
| --- | --- |
| `Length`, `Capacity`, `FreeSpace` | Délka, kapacita a volné místo v bajtech bez koncové nuly (`int`). Kapacita je známá z typu. |
| `IsEmpty`, `IsFull` | Test nulové délky nebo plného bufferu (`bool`). |
| `IndexOf(text)` | První výskyt od 0, nebo −1. |
| `Contains(text)`, `StartsWith(text)`, `EndsWith(text)` | Test výskytu, začátku a konce (`bool`). |
| `Left(count)`, `Right(count)` | Určený počet bajtů od kraje. |
| `Substring(start, count)` | Výřez o počtu bajtů od zadané pozice. |
| `Insert(index, text)` | Kopie s vložením před zadanou pozici. |
| `Remove(index, count)` | Kopie bez zadaného úseku. |
| `Replace(index, count, text)` | Náhrada úseku, nikoli hledání a náhrada textu. |

Metoda nemění zdroj: `text = text.Remove(0, 1);` uloží změněný výsledek, samotné `text.Remove(0, 1);` zahozený výsledek neakceptuje (chyba [TK4004](/cs/diagnostika-taktu/#tk4004)). Metody přijímají poziční argumenty. Zápornou **konstantu** pro pozici či počet překladač odmítne (chyba [TK2071](/cs/diagnostika-taktu/#tk2071)). Záporná běhová hodnota se omezí na nulu. Přesah přes konec se omezí na zbývající délku: vložení za koncem připojí, výřez vrátí prázdný text. Hledání prázdného textu je úspěšné; `IndexOf` vrátí 0. Porovnání je bajtové, nikoli podle národního řazení nebo pravidel Unicode.

Řetězcový mezivýsledek metod může mít kapacitu až 255, takže `var part = s.Left(2);` nemusí znamenat malý buffer. Explicitní deklarace výsledku určuje kapacitu jeho úložiště. Pro člena, který převede velikost písmen nebo kódování za běhu, Takt zatím nemá obecné vestavěné rozhraní; takové funkce mohou být součástí konkrétní IEC knihovny.

### Přepis ze ST

Funkce ST nad řetězci se v Taktu nepoužívají. Pozice v ST začínají jedničkou, v Taktu nulou:

| ST | Takt |
| --- | --- |
| `LEN(s)` | `s.Length` |
| `LEFT(s, L)`, `RIGHT(s, L)` | `s.Left(L)`, `s.Right(L)` |
| `MID(s, L, P)` | `s.Substring(P - 1, L)` |
| `CONCAT(a, b)` | `a + b` |
| `INSERT(a, b, P)` | `a.Insert(P - 1, b)`; Mosaic vkládá před pozici `P` |
| `DELETE(s, L, P)` | `s.Remove(P - 1, L)` |
| `REPLACE(a, b, L, P)` | `a.Replace(P - 1, L, b)` |
| `FIND(a, b)` | `a.IndexOf(b) + 1`; nenalezený text dá v obou případech 0 |

### Přiřazení `=`, připojení `+=` a příznak `Truncated`

`a + b` spojuje hodnoty. `a += b;` zachytí cíl i jeho původní hodnotu před vyhodnocením pravé strany a připojí text. Při kopii či spojení platí kapacita cíle; proměnná s těsnou kapacitou proto není bezpečná pro data, jejichž úplnost se musí ověřit.

```takt verify=body
string[5 tracked] buffer;
string[12] reading = "123456789";
buffer = reading;
bool incomplete = buffer.Truncated;
buffer += "!";
```

`string[N tracked]` přidává čtecí příznak `Truncated`. Obyčejný řetězec zabírá `N + 1` bajtů včetně zakončovací nuly; sledovaný `N + 2`. Při `=` příznak odpovídá ztrátě při zápisu nebo dřívějšímu zkrácení zdroje, při `+=` se přidává i dosavadní příznak cíle. Přesné zaplnění není zkrácení. Záměrný výřez sám příznak nenastavuje, ale zachovává už existující zkrácení. Kopie do obyčejného řetězce příznak zahodí. Přímá referenční vazba musí souhlasit kapacitou i režimem. Vstupní port `in` lze také navázat na výraz s hodnotovou konverzí podle pravidel [portů](/cs/typovane-porty-a-io/#přímá-a-vypočítávaná-vazba). Přímý export do IEC nepoužívá sledovanou reprezentaci.

Druhý pár závorek v `string[20][5]` značí pole pěti řetězců: kapacita každého je 20 bajtů. Viz [pole](/cs/pole/).

Záporný konstantní začátek výřezu se na rozdíl od běhového vstupu odmítne:

```takt verify=body expect=TK2071
string[8] data = "Ready";
string[8] invalid = data.Substring(-1, 2);
```

Souvislosti s dočasnými buffery viz [paměťový model](/cs/pamet-a-platformy/).
