---
title: Datum, denní čas a časový interval
slug: cs/datum-a-cas
description: Literály, kalendářní konstrukce, rozsahy a časová aritmetika.
---

Datum a čas mají v Taktu čtyři typy. `time` vyjadřuje délku intervalu, `tod` čas od půlnoci bez data, `date` kalendářní den a `dt` datum spolu s denním časem. Žádný z nich neobsahuje časové pásmo; zápis literálu nečte hodiny PLC.

```takt verify=body
time debounce = 1.5s;
date serviceDay = @2026-12-24;
tod opening = @07:00;
dt deadline = serviceDay + 7h30min;
bool beforeOpening = @06:45 < opening;
int year = deadline.Year;
static assert(@0001-01-01 < @1970-01-01);
static assert(date(9999, 12, 31) > @2106-02-06);
```

| Typ | IEC | Význam | Reprezentace |
| --- | --- | --- | --- |
| `time` | `TIME` | Interval, může být záporný | 4 B, milisekundy se znaménkem |
| `tod` | `TIME_OF_DAY` | Denní čas | 4 B, milisekundy od půlnoci |
| `date` | `DATE` | Kalendářní den, vždy jeho půlnoc | 8 B, sekundy od 1. 1. 1970 v LREAL |
| `dt` | `DATE_AND_TIME` | Kalendářní datum s časem | 8 B, sekundy včetně zlomku od 1. 1. 1970 v LREAL |

Výchozí hodnota odpovídá nule v dané reprezentaci: `0ms`, `@00:00`, `@1970-01-01` nebo `@1970-01-01T00:00`.

## Zápis literálů

### Interval `time`

![Časový interval složený z jednotek.](/generated/cs/syntax/Time.svg "Časový interval · time")

Literál `2h30m` představuje dvě hodiny a třicet minut. Jednotky `d`, `h`, `min` (nebo `m`), `s` a `ms` následují od největší k nejmenší a neopakují se. Složky lze oddělit podtržítkem, například `1d_2h`. Zlomek může mít jen poslední jednotka a musí odpovídat celému počtu milisekund, například `1.5s` je 1 500 ms. Znaménko minus je samostatný unární operátor. Rozsah hodnot typu `time` je od `-2147483648ms` do `2147483647ms`.

Překladač odmítne neplatnou skladbu nebo přesnost intervalu (chyba [TK0011](/cs/diagnostika-taktu/#tk0011)) i interval mimo rozsah typu `time` (chyba [TK0007](/cs/diagnostika-taktu/#tk0007)).

### Kalendářní datum `date`

![Zavináč, rok, měsíc a den oddělené pomlčkami.](/generated/cs/syntax/dateLiteral.svg "Kalendářní datum · date")

Literál `@1789-12-31` představuje půlnoc na začátku uvedeného dne. Přípustná jsou gregoriánská data roků 1 až 9999. Datum před 1. 1. 1970 má v cílové reprezentaci záporný počet sekund. Rok 0 neexistuje.

### Denní čas `tod`

![Zavináč a denní čas; sekundy i jejich desetinná část jsou volitelné.](/generated/cs/syntax/todLiteral.svg "Denní čas · tod")

Literály `@06:30` a `@06:32:15.08` označují časy téhož dne, bez kalendářního data. Hodina je v rozsahu 0 až 23, minuta a sekunda v rozsahu 0 až 59. Sekunda má nejvýše tři desetinná místa.

### Datum a denní čas `dt`

![Zavináč, datum, velké T a denní čas.](/generated/cs/syntax/dtLiteral.svg "Datum a denní čas · dt")

Literál `@2026-12-24T18:00:00` spojuje kalendářní datum a denní čas. Velké `T` je oddělovač, nikoli označení časového pásma. Pro části platí stejné rozsahy jako u `date` a `tod`. Překladač odmítne neplatnou kalendářní hodnotu i neplatný denní čas (chyba [TK0010](/cs/diagnostika-taktu/#tk0010)).

## Aritmetika

| Operandy | Výsledek |
| --- | --- |
| `time + time`, `time - time`, `-time` | `time` |
| `time * celé`, `celé * time`, `time / celé` | `time` |
| `tod + time`, `time + tod`, `tod - time` | `tod`, bez přetočení o půlnoci |
| `tod - tod` | `time` |
| `date` nebo `dt` posunuté o `time` | `dt` s přesností na milisekundy |
| Rozdíl dvou hodnot typu `date` nebo `dt`, i smíšený | `time`, oříznutý na krajní hodnoty tohoto typu |

`date` se implicitně převede na `dt` o půlnoci; porovnávat lze časové hodnoty stejného typu i dvojici `date` / `dt`. Běžná aritmetika `time` a `tod` za běhu neověřuje přetečení; přetečení při výpočtu konstanty překladač odmítne (chyba [TK2004](/cs/diagnostika-taktu/#tk2004)). Funkce `saturatingAdd` a `saturatingSub` omezují výsledek na krajní hodnoty typu. Celé číslo se tu převádí na `int`, proto běhovou hodnotu typu `uint` převeď výslovně: `t * (int)count`.

Hodnota `date` s denním časem se spojí zápisem `day + (time)timeOfDay`.

Rozsah časového literálu není totožný s rozsahem výsledku operace: `@25:00` je chyba, ale `(@23:00 + 2h).Hour` má hodnotu 25.

<span id="složení-z-čísel-a-čtení-částí"></span>

## Složení z čísel: `date`, `tod`, `dt`

Tyto funkce sestaví datum nebo denní čas z jednotlivých číselných složek.

| Volání | Výsledek |
| --- | --- |
| `date(rok, měsíc, den)` | `date`: půlnoc na začátku daného dne. |
| `tod(h, m, s[, ms])` | `tod`: denní čas bez data. |
| `dt(rok, měsíc, den, h, m, s[, ms])` | `dt`: datum s denním časem. |

```takt verify=body
date serviceDay = date(2026, 12, 24);
tod opening = tod(7, 30, 0);
dt recordedAt = dt(2026, 12, 24, 7, 30, 0, 250);
```

Časové argumenty `h`, `m`, `s` a `ms` znamenají hodinu, minutu, sekundu a milisekundu. Hranaté závorky v tabulce značí, že `ms` lze vynechat; výchozí hodnota je nula.

Funkce přijímají jen poziční argumenty typu `int` nebo hodnoty, které lze na `int` implicitně převést. Chybný počet nebo druh argumentů překladač odmítne (chyba [TK2109](/cs/diagnostika-taktu/#tk2109)). Nejde o přetypování: zápis `(date)n` místo toho převádí počet sekund na datum.

Překladač odmítne neplatné konstantní části už při kompilaci (např. měsíc 13 nebo kombinaci den 31, měsíc 4 i v jinak běhovém volání). Když se až za běhu ukáže neplatná kombinace, vrací se nula daného typu, nikoli oříznutá část či výjimka PLC.

Běhová konstrukce se počítá do hloubky volání: `date` a `tod` jedna úroveň, `dt` dvě. Pro samé konstanty se hodnota složí při překladu.

## Čtení částí data a času

Část data nebo časového intervalu je dostupná jako vlastnost hodnoty: například zápis `deadline.Year` uvádí za tečkou název vlastnosti `Year` bez závorek. Hodnotou může být i přímo zapsaný literál:

~~~takt verify=body
dt deadline = @2026-12-24T18:00;
int year = deadline.Year;            // 2026
double seconds = 1.5s.TotalSeconds;  // 1.5
~~~

| Typ hodnoty před tečkou | Čtecí vlastnosti |
| --- | --- |
| `date`, `dt` | `Year`, `Month`, `Day`, `DayOfWeek` (1 = pondělí, 7 = neděle), výsledky `int` |
| `dt` | `Date` (`date`), `TimeOfDay` (`tod`) |
| `tod`, `dt` | `Hour`, `Minute`, `Second`, `Millisecond` (`int`) |
| `time` | `TotalMilliseconds` (`int`); `TotalSeconds`, `TotalMinutes`, `TotalHours`, `TotalDays` (`double`, se znaménkem a zlomkem) |

Literály i skládání z čísel přijímají roky 1 až 9999. Stejný rozsah nezaručují hodiny PLC ani funkce knihoven. Počáteční hodnoty členů typu s `[IecExport]` musí ležet od 1970-01-01 do 2106-02-06, protože je zpracovává překladač ST.

Neexistující datum je chyba překladu i tehdy, když zápis má správný tvar:

```takt verify=body expect=TK0010
date invalid = @2100-02-29;
```

Běhové rozdělení překladu popisuje [generování xPRO](/cs/generovani-xpro/).
