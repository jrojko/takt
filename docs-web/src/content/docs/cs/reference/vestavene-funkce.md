---
title: Vestavěné funkce a vlastnosti
slug: cs/vestavene-funkce
description: Matematika, překladové dotazy a přehled vestavěných rozhraní Taktu.
---

Vestavěné funkce jsou součástí jazyka Takt a nevyžadují knihovnu Mosaicu. Matematická volání počítají s hodnotami; překladové dotazy jako `sizeof` nebo `nameof` vracejí konstantu odvozenou z deklarace. Viditelná uživatelská deklarace nebo dostupná funkce IEC může vestavěné jméno zastínit.

```takt verify=body
float measured = 18.0;
float limited = clamp(measured, 0.0, 15.0);
float radians = rad(limited);
float slope = tan(radians);
```

## Syntaxe

![Jednoargumentové a víceargumentové matematické funkce](/generated/cs/syntax/numericIntrinsics.svg "Matematické funkce")

![Překladové dotazy nameof, countof, sizeof a implements](/generated/cs/syntax/compileTimeQueries.svg "Překladové dotazy")

## Matematické funkce

| Zápis | Význam |
| --- | --- |
| `sin(x)`, `cos(x)`, `tan(x)` | Goniometrické funkce, úhel v radiánech |
| `asin(x)`, `acos(x)`, `atan(x)` | Inverzní funkce; výsledek v radiánech |
| `sqrt(x)`, `exp(x)` | Odmocnina, exponenciála o základu e |
| `ln(x)`, `log(x)` | Přirozený a desítkový logaritmus |
| `deg(x)`, `rad(x)` | Z radiánů na stupně a zpět, bez zalamování intervalu |
| `pow(x, y)` | Mocnina, smíšené reálné typy přejdou na `double` |
| `abs(x)` | Absolutní hodnota |
| `clamp(x, lo, hi)` | Celočíselný nebo reálný výsledek typu `x` omezený mezemi |
| `saturatingAdd(x, y)`, `saturatingSub(x, y)` | Součet a rozdíl celočíselných hodnot nebo intervalů `time`, omezený rozsahem typu `x` |

Reálné matematické funkce přijímají poziční argumenty typu `float` nebo `double` a vracejí hodnotu reálného typu. Omezení pro `clamp` a saturační operace jsou odlišná. Menší celá čísla a přesně reprezentovatelné konstanty lze převést podle pravidel příslušné funkce; běhový `int` ani `uint` se automaticky nepřizpůsobí reálnému přetížení jako v C#. `abs` navíc přijímá celá čísla se znaménkem: `sbyte` a `short` vrátí `int`; nejmenší `int` zůstane stejný, protože kladný protějšek v tomto typu není. Celočíselné typy bez znaménka nejsou argumentem `abs` (chyba [TK2067](/cs/diagnostika-taktu/#tk2067)).

| Zápis | Výsledek |
| --- | --- |
| Celočíselná proměnná `int` nebo `uint` jako argument reálné funkce | Překladač ji odmítne (chyba [TK2067](/cs/diagnostika-taktu/#tk2067)). Převeď ji: `sin((double)angle)`. |
| Pojmenovaný argument | Nelze použít (chyba [TK4007](/cs/diagnostika-taktu/#tk4007)). |
| Jiný počet argumentů | Překladač ho odmítne (chyba [TK4006](/cs/diagnostika-taktu/#tk4006)). |
| Volání jako samostatný příkaz | Výsledek nelze zahodit (chyba [TK4004](/cs/diagnostika-taktu/#tk4004)). |
| Funkce IEC téhož jména v projektu, například `DEG` z knihovny OSCAT | Má přednost před vestavěnou a může se chovat jinak. |
| Vstup mimo definiční obor: `asin(2.0)`, `sqrt` nebo `ln` záporného čísla | NaN. Ověř ho pomocí `IsFinite`. |

<span id="omezení-rozsahu-a-saturační-aritmetika"></span>

### Meze a přetečení `clamp`, `saturatingAdd`, `saturatingSub`

Argumenty `lo` a `hi` ve volání `clamp(x, lo, hi)` se implicitně převádějí na typ `x`. Obrácené konstantní meze překladač odmítne (chyba [TK2069](/cs/diagnostika-taktu/#tk2069)). Obrácené běhové meze vrátí horní mez (`min(max(x, lo), hi)`). NaN v libovolném reálném argumentu dává NaN. Totéž vyhodnocení argumentů právě jednou a v pořadí zápisu platí pro saturační operace.

### Výpočet při překladu a za běhu

Běžné konečné konstantní výsledky vypočte překladač. Běhové výsledky instrukcí PLC, zejména mimo definiční obor, nejsou obecně shodné po posledním bitu se skládáním konstant. Pro malé argumenty používá `tan` nativní instrukci; pro ostatní konečné hodnoty redukuje úhel v pomocné funkci (v LREAL, pro velmi velké argumenty s tabulkou 2/π). Každý použitý typ sdílí jeden pomocný kód; běhové volání přidává jednu úroveň do [rozpočtu volání](/cs/platformy-plc/). Nekonečno a NaN vracejí NaN, znaménko nuly se nemění. Konečný výsledek u singularity není zaručen. Vlastnost `slope.IsFinite` rozlišuje konečný a nekonečný či nedefinovaný výsledek. Instrukce používaná přímo ve ST se nemění.

## Překladové dotazy

| Zápis | Výsledek bez běhového čtení |
| --- | --- |
| `nameof(x.member)` | Poslední identifikátor ve zdrojovém zápisu |
| `countof(array)` | Počet všech prvků pevného pole včetně vícerozměrného |
| `sizeof(T)`, `sizeof(x.member)` | Bajtová velikost podporovaného typu podle uložení v cíli |
| `x implements IFoo`, `implements(x, IFoo)` | Statický test typu bez vykonání výrazu |

`sizeof` přijímá typy a hodnotové členy, nikoli rozhraní, komponenty, libovolnou referenci, IEC strukturu ani přímý parametr typu s hranatou závorkou. Pole se v `sizeof` uvádí jménem proměnné.

| Typ | `sizeof` |
| --- | --- |
| `bool`, `byte`, `sbyte` | 1 |
| `short`, `ushort`, `word` | 2 |
| `int`, `uint`, `dword`, `float`, `time`, `tod` | 4 |
| `double`, `date`, `dt` | 8 |
| `string[N]`, `string[N tracked]` | N + 1, N + 2 |
| pole `bool` o `n` prvcích | `n / 8` zaokrouhleno nahoru |
| `struct` | Součet členů bez zarovnání. Sousední členy `bool` sdílejí bajt, každý jiný člen začíná na novém. Prázdná struktura má 1. |

Nepodporovaný argument `sizeof` překladač odmítne (chyba [TK2035](/cs/diagnostika-taktu/#tk2035)).

## Specializovaná rozhraní

- Konstanty typu jako `byte.MaxValue` a `float.NaN` a testy konkrétní hodnoty jako `slope.IsFinite` viz [skalární typy](/cs/skalarni-typy/).
- `date`, `tod`, `dt` z částí a jejich kalendářní vlastnosti viz [datum a čas](/cs/datum-a-cas/). Hodiny PLC poskytuje knihovní `GetDateTime()` podle [IEC spolupráce](/cs/spoluprace-s-iec/).
- `message.Length`, `message.Capacity`, `message.Substring(0, 2)` a další bajtové operace viz [řetězce](/cs/retezce-kodovani/), rozměry a meze viz [pole](/cs/pole/).
- Skládání skupin viz [agregace](/cs/agregace-a-hromadne-operace/), `Cycle`, `elapsed`, hrany a časovače viz [reaktivita](/cs/cyklus-a-reaktivita/).
- `Tasks.<metoda>.Enable()`, `Disable()` a `Enabled` viz [procesní atributy](/cs/procesni-atributy/).
- `json.parse`, `serialize` a další typované operace viz [JSON](/cs/json-funkce/).
