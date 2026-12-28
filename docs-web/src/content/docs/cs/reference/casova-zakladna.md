---
title: Časová základna PLC
slug: cs/casova-zakladna
description: Vzorkování času, přetečení, periodická práce a dohled nad odezvou.
---

Časovou základnou Taktu je milisekundový systémový čítač PLC. `Cycle.Now` přečte jeho aktuální hodnotu; `elapsed(začátek)` vrátí dobu od dříve uloženého vzorku. Jde o měření doby běhu, nikoli o kalendářní čas.

~~~takt verify=timing
if (rising(request))
    startedAt = Cycle.Now;
bool expired = waiting && elapsed(startedAt) >= 2s;
~~~

## Význam časových operací `duration`, `after`, `every`, `elapsed`

| Zápis | Výsledek |
| --- | --- |
| `duration(active)` | Doba pozorovaného `true`; `false` ji nuluje. První `true` vrátí `0ms`. |
| `after(active, 800ms)` | `true` jednou při dosažení intervalu; odjistí se pozorovaným `false`. |
| `every(250ms)` | První `true` až po celé periodě. Vynechané periody sloučí do jednoho výsledku `true`; zachová původní fázi. |
| `elapsed(startedAt)` | Rozdíl od předaného okamžiku v časové základně `Cycle.Now`; nemá vlastní stav. |

Intervaly `after` a `every` musejí být kladné konstanty typu `time` (chyba [TK2049](/cs/diagnostika-taktu/#tk2049)). Časový detektor mění výsledek jen při vyhodnocení, ne ve chvíli, kdy fyzicky vyprší interval. U `every(100ms)` po prvním vzorku v `0ms` například vzorky v `115ms` a `365ms` vrátí `true`; po `365ms` je další hranice stále `400ms`.

<span id="položky-cycle"></span>

## Čas a pořadí cyklu `Cycle`

| Zápis | Typ | Význam |
| --- | --- | --- |
| `Cycle.Now` | `time` | Systémový čítač `%SL52`. Čítač má krok 1 ms. |
| `Cycle.Delta` | `time` | Interval mezi začátky předchozího a aktuálního cyklu; při prvním cyklu `0ms`. |
| `Cycle.Count` | `uint` | Pořadí cyklu; poprvé 1, potom modulo 2³². Je to čítač, nikoli doba. |
| `Cycle.First`, `firstCycle()` | `bool` | Příznak prvního generovaného cyklu po inicializaci. |

`Now` a `elapsed` lze použít i v knihovně. `Delta`, `Count` a `First` potřebují kořenový program (chyba [TK2110](/cs/diagnostika-taktu/#tk2110)); hodnoty jsou běhové a jen ke čtení. Vlastní deklarace jménem `Cycle` má přednost. Při inicializaci se vynulují `Delta` i `Count`, takže v `[Startup]` mají nulovou hodnotu. Hlavní cyklus a fáze restartu rozlišují [procesní atributy](/cs/procesni-atributy/).

## Přetečení a rozsah

Porovnání absolutních okamžiků, například `Cycle.Now >= requestedAt + 2s`, nemusí přes přetečení čítače odpovídat pořadí okamžiků. Porovnání `elapsed(requestedAt) >= 2s` pracuje s rozdílem vzorků. `elapsed` zvládá přetečení pro dobu pod 2³¹ ms (asi 24,8 dne) a větší rozdíl v rámci jednoho oběhu saturuje na maximum typu `time`. Po plném oběhu čítače (asi 49,7 dne) nelze z dvojice okamžiků zjistit počet oběhů. Po restartu nemá dříve uložený okamžik význam; do remanentního stavu patří případný záměr, ne tento vzorek čítače. Pro kalendářní čas viz [datum a čas](/cs/datum-a-cas/).

Návod: [časový limit a pravidelná práce](/cs/casovani-v-praxi/).
