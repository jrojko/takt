---
title: Takt pro programátory v C#
slug: cs/rozdily-od-csharp
description: Podobný zápis, jiný model běhu, typy i práce s pamětí.
---

Číst jednoduchý Takt je snadné, pokud znáš C#. Přenášet jeho běhový model však není dobrý nápad. Takt běží na PLC a tvoje metody volá jeho plánovač procesů.

| V C# čekáš | V Taktu ověř |
| --- | --- |
| Vstup programu `Main`, případně top-level příkazy | Kořenový `program`, typicky cyklická metoda `Takt()` nebo explicitní [procesní atribut](/cs/procesni-atributy/). |
| Objekt vytvořený pomocí `new`, řízená halda | [Komponenty](/cs/komponenty-a-porty/) a jejich instance s typovanými, deklarativně zapojenými porty. Nevytvářej si představu o objektu na CLR haldě. |
| `string` jako sekvence UTF-16 | [`string[N]`](/cs/retezce-kodovani/) s kapacitou v bajtech. Kódování literálu neznamená průběžné překódování textu za běhu. |
| Datové struktury standardní knihovny .NET | Typy a [pole](/cs/pole/) dostupné v Taktu. Omezení vycházejí i z cíle PLC. |
| Přiřazení uvnitř výrazu | Přiřazení je příkaz. Prefixové a postfixové [inkrementace a dekrementace](/cs/inkrementace-dekrementace/) se naopak mohou použít ve výrazu, kde to jejich operand dovolí. |
| Volání sdílených knihoven .NET | [Spolupráci s IEC](/cs/spoluprace-s-iec/) řídí symboly a projekt Mosaicu, nikoli CLR. |
| Názvy jazyka vždy citlivé na velikost písmen | Jména Taktu ano; importovaná IEC jména se hledají bez rozlišení velikosti písmen. |
| Rozsah typů a výsledek přetypování podle C# | Takt používá zápis [`(T)x`](/cs/typove-konverze/), ale povolené kombinace a pravidla určuje překladač Taktu. |
| Všechny atributy jsou běžná metadata | Např. `[Cycle]` či `[ColdRestart]` mají na kořenové metodě přímý dopad na generovaný proces PLC. |

Při portování začni tím, že určíš **co je stav instance**, odkud se bere **I/O** a **kdy** se metoda vykoná. Tvar smyčky nebo výrazu řeš až potom.
