---
title: Inkrementace a dekrementace
slug: cs/inkrementace-dekrementace
description: Změna o jedna a rozdíl mezi prefixem a postfixem.
---

Operátory `++` a `--` změní hodnotu zapisovatelného číselného cíle o jedna. Zápis před operandem a zápis za operandem se liší v tom, zda je výsledkem výrazu hodnota před změnou, nebo po ní.

```takt verify=body
int index = 3;
int before = index++;   // before = 3, index = 4
int after = ++index;    // after  = 5, index = 5
--index;                // index  = 4
```

## Syntaxe

![Unární výraz včetně prefixových operátorů](/generated/cs/syntax/unary.svg "Zápis před operandem")
![Základní výraz s přístupovými a postfixovými operacemi](/generated/cs/syntax/postfix.svg "Přístupy k členům, indexace a volání")

<span id="prefix-a-postfix"></span>

## Prefixové a postfixové `++` a `--`

| Zápis | Aktualizace | Hodnota výrazu |
| --- | --- | --- |
| `++x` / `--x` | přičte / odečte 1 | nová |
| `x++` / `x--` | přičte / odečte 1 | původní |

Prefix je unární operátor; postfix se připojí za přístupové operace, například `samples[i]++`. Musí jít o zapisovatelný numerický cíl. Výčty, logické hodnoty nebo výsledek výpočtu nejsou platnými operandy. U vlastnosti se používá getter a setter. U indexovaného cíle se umístění nevyhodnocuje znovu jen kvůli zápisu.

## Kde lze zápis použít

`++` a `--` fungují samostatně, uvnitř výrazu i v iteraci [cyklu for](/cs/cyklus-for/). Přiřazovací operátory včetně `+=` na rozdíl od nich hodnotu nevracejí.

Překladač odmítne nepodporovaný typ operandu, například `bool` (chyba [TK2003](/cs/diagnostika-taktu/#tk2003)). Operand musí být také zapisovatelný (chyba [TK3014](/cs/diagnostika-taktu/#tk3014)). Přiřazení jako `x += 1` proto nelze vnořit jako podvýraz (chyba [TK4005](/cs/diagnostika-taktu/#tk4005)).
