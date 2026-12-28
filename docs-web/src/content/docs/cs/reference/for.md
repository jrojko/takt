---
title: Cyklus for
slug: cs/cyklus-for
description: Inicializace, podmínka a iterace v jedné hlavičce.
---

Cyklus `for` vykonává příkaz nebo blok opakovaně. Hlavička odděluje tři kroky: co se stane před prvním průchodem, kdy může začít další průchod a co se vykoná na konci průchodu.

```takt verify=body
int sum = 0;
for (int i = 1; i <= 4; i++)
{
    sum += i;
}
// sum = 10
```

## Syntaxe

![Cyklus for s volitelnou inicializací, podmínkou a iterací](/generated/cs/syntax/forStmt.svg "Cyklus for · Hlavička a tělo")

![Deklarace proměnných v hlavičce](/generated/cs/syntax/variableInit.svg "Typ a seznam lokálních proměnných")

![Jméno a nepovinný inicializátor](/generated/cs/syntax/variableDeclarator.svg "Jméno a nepovinný inicializátor")

![Seznam operací oddělených čárkami](/generated/cs/syntax/expressionList.svg "Operace v hlavičce")

## Pořadí vykonávání

1. Inicializace proběhne jednou. Proměnné deklarované v hlavičce existují v rámci cyklu, nikoli za ním.
2. Před každým průchodem se zkontroluje podmínka. Podmínka má typ `bool`; při `false` se tělo neprovede.
3. Po těle proběhne iterace a řízení se vrátí k podmínce. `continue` v těle také pokračuje iterací; `break` cyklus ihned opustí.

## Více proměnných v hlavičce

~~~takt verify=body
int[4] samples = [10, 20, 30, 40];
int sum = 0;
for (int left = 0, right = 3; left < right; left++, right--)
{
    sum += samples[left] + samples[right];
}
~~~

`left` a `right` jsou dvě lokální proměnné společného typu `int`. Nastaví se zleva doprava před první kontrolou podmínky. Čárka v iterační části zde naopak odděluje dvě operace nad již deklarovanými proměnnými.

## Vynechané části hlavičky a seznamy operací

Všechny tři části hlavičky jsou volitelné, středníky ale zůstávají. Chybějící podmínka znamená, že cyklus nemá podmínkou daný konec. Inicializace a iterace mohou obsahovat seznam operací oddělených čárkou. Složené přiřazení lze v iteraci použít jako příkaz. Nesmí však být uvnitř hodnotového výrazu, třeba `2 * (i += 1)` (chyba [TK4005](/cs/diagnostika-taktu/#tk4005)).

:::caution[Cyklus jazyka není cyklus PLC]
`for` své iterace vykonává uvnitř aktuálního volání metody. Neposune sám práci do příštího taktu PLC. Práci lze rozložit mezi cykly uložením stavu nebo použitím vhodného [procesní atribut](/cs/procesni-atributy/).
:::

[Cyklus `foreach`](/cs/cyklus-foreach/) prochází prvky pole bez explicitního indexu.
