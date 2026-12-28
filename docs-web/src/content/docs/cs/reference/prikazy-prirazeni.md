---
title: Příkazy přiřazení
slug: cs/prikazy-prirazeni
description: Jednoduchá, složená, řetězená a vícenásobná přiřazení a pořadí vyhodnocení.
---

Přiřazení mění hodnotu zapisovatelného cíle. Jednoduché přiřazení `=` zapíše novou hodnotu; složené přiřazení nejprve použije dosavadní hodnotu cíle jako levý operand operace. Příkaz sám žádnou hodnotu neposkytuje.

## Jednoduché a složené přiřazení

~~~takt verify=body
int count = 0;
count = 10;  // 10
count += 3;  // 13
count -= 2;  // 11
~~~

![Samostatný příkaz přiřazení](/generated/cs/syntax/assignmentCommandDoc.svg "Příkaz přiřazení")
![Cíl, operátor a hodnota](/generated/cs/syntax/assignmentCore.svg "Jádro přiřazení")
![Povolené operátory přiřazení](/generated/cs/syntax/assignmentOperator.svg "Operátory přiřazení")

| Operátor | Příklad | Účinek |
| --- | --- | --- |
| `=` | `value = 10;` | Zapíše novou hodnotu. |
| `+=` | `value += 2;` | Přičte hodnotu; u řetězce připojí text. |
| `-=` | `value -= 2;` | Odečte hodnotu. |
| `*=` | `value *= 2;` | Vynásobí hodnotou. |
| `/=` | `value /= 2;` | Vydělí hodnotou. |
| `%=` | `value %= 10;` | Uloží zbytek po celočíselném dělení. |
| `<<=` | `bits <<= 1;` | Posune bity vlevo. |
| `>>=` | `bits >>= 1;` | Posune bity vpravo. |
| `&=` | `bits &= mask;` | Uloží výsledek AND. |
| `^=` | `bits ^= mask;` | Uloží výsledek XOR. |
| `\|=` | `bits \|= mask;` | Uloží výsledek OR. |

Typy operandů se řídí pravidly příslušné [aritmetické, logické nebo bitové operace](/cs/vyrazy-operatori/#aritmetika-logika-a-bity). Výsledek se uloží do typu cíle. Je-li typ cíle i výsledek operace celočíselný nebo bitový, může se výsledek při zápisu zúžit na šířku cíle. Převod z reálného čísla na celé je nadále nutné zapsat explicitně. Složená aktualizace vlastnosti vyžaduje `get` i `set`; není povolená u řetězcové vlastnosti.

Cíl se vyhodnotí jednou a před pravou stranou. Například u `values[index++] += step` určí `index++` prvek a index zvýší jen jednou. Dosavadní hodnota prvku se zachytí ještě před vyhodnocením `step`.

Jádro jednoduchého či složeného přiřazení může být i v inicializační nebo iterační části hlavičky [cyklu `for`](/cs/cyklus-for/). Tam terminátor určuje samotná hlavička cyklu.

~~~takt verify=body
int i = 0;
for (i = 0; i < 10; i += 2) { }
~~~

:::caution[Přiřazení není hodnotový výraz]
Zápisy `int y = (x += 2);` a `int y = (a = b = 0);` nejsou platné (chyba [TK4005](/cs/diagnostika-taktu/#tk4005)). [Inkrementace a dekrementace](/cs/inkrementace-dekrementace/) naopak hodnotu poskytují.
:::

~~~takt verify=body expect=TK4005
int x = 1;
int y = (x += 2);
~~~

## Řetězené přiřazení

Řetězené přiřazení je samostatný příkaz se dvěma nebo více cíli stejného skalárního typu. Všechna spojení používají prosté `=`. Například `a = b = c = 0;` zapíše nulu do všech tří proměnných.

~~~takt verify=body
int a = 1;
int b = 2;
int c = 3;
a = b = c = 0;
~~~

![Zápis stejné hodnoty do více cílů](/generated/cs/syntax/chainedAssignmentDoc.svg "Řetězené přiřazení")

| Krok | Pořadí |
| --- | --- |
| Určení cílů | Zleva doprava. Přijímače vlastností i indexy se určí jednou. |
| Vyhodnocení pravé strany | Jednou. Hodnota se běžným pravidlem přiřazení převede na společný typ cílů. |
| Zápisy a volání setterů | Zprava doleva. Všechny dostanou tutéž zachycenou hodnotu. |

Zapisovatelným cílem může být skalární proměnná, datový člen, prvek pole nebo vlastnost se setterem. Složené operátory, různé typy cílů, řetězce ani výběr bitu se v řetězeném přiřazení nepoužívají (chyba [TK2112](/cs/diagnostika-taktu/#tk2112)). Řetězení nepatří do hlavičky `for` ani dovnitř výrazu; závorky z přiřazení neudělají hodnotu (chyba [TK4005](/cs/diagnostika-taktu/#tk4005)).

~~~takt verify=full
type Meter
{
    int stored;
    int Limit { get => stored; set => stored = value > 80 ? 80 : value; }
}

program
{
    Meter meter;
    int requested;
    void Takt() { requested = meter.Limit = 100; }
}
~~~

Setter uloží do `meter.stored` hodnotu 80, ale do `requested` se přesto zapíše 100. Getter `Limit` se při zápisu nevolá. Výsledek práce setteru se dalším cílům nepředává.

## Vícenásobné přiřazení

~~~takt verify=body
int command = 84;
int oldCommand = 12;
(command, oldCommand) = (oldCommand, command);
~~~

![Vícenásobné přiřazení](/generated/cs/syntax/multiAssignStmt.svg "Vícenásobné přiřazení")

| Část příkazu | Pravidlo |
| --- | --- |
| Cíle vlevo | Alespoň dva. Cílem smí být zapisovatelná proměnná, člen nebo prvek, ne vlastnost či výběr bitu (chyba [TK2086](/cs/diagnostika-taktu/#tk2086)). Dva zjevně totožné cíle se odmítnou (chyba [TK2087](/cs/diagnostika-taktu/#tk2087)). |
| Hodnoty vpravo | Je jich stejně jako cílů (chyba [TK2085](/cs/diagnostika-taktu/#tk2085)). Každá se přiřadí cíli na stejné pozici. |

Nejprve se zleva doprava určí všechny adresy cílů, potom všechny hodnoty a teprve nato proběhnou zápisy. Proto lze hodnoty v uvedeném příkladu prohodit bez pomocné proměnné. Nejde ale o jediný atomický zápis vůči jiným procesům.
