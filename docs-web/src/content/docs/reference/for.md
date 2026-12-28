---
title: The for loop
slug: cyklus-for
description: Initialization, condition and iteration in one header.
implementation: [generovani-xpro]
sidebar: { order: 40 }
grammars: [forStmt, expressionList, variableInit, variableDeclarator]
diagnostics: [TK4005]
related: [cyklus-foreach, inkrementace-dekrementace, procesni-atributy]
sources: [TaktCompiler/Takt.ebnf, TaktCompiler/Takt.g4]
---

A `for` loop executes a statement or a block repeatedly. The header separates three steps: what happens before the first pass, when the next pass may begin, and what is executed at the end of a pass.

```takt verify=body
int sum = 0;
for (int i = 1; i <= 4; i++)
{
    sum += i;
}
// sum = 10
```

## Syntax

![for loop with optional initialization, condition and iteration](/generated/syntax/forStmt.svg "for loop · Header and body")

![Declaration of variables in the header](/generated/syntax/variableInit.svg "Type and list of local variables")

![Name and optional initializer](/generated/syntax/variableDeclarator.svg "Name and optional initializer")

![List of operations separated by commas](/generated/syntax/expressionList.svg "Operations in the header")

## Order of execution

1. The initialization runs once. Variables declared in the header exist within the loop, not after it.
2. The condition is checked before every pass. It has the type `bool`; when it is `false`, the body is not executed.
3. The iteration runs after the body and control returns to the condition. `continue` in the body also continues with the iteration; `break` leaves the loop immediately.

## Several variables in the header

~~~takt verify=body
int[4] samples = [10, 20, 30, 40];
int sum = 0;
for (int left = 0, right = 3; left < right; left++, right--)
{
    sum += samples[left] + samples[right];
}
~~~

`left` and `right` are two local variables of the common type `int`. They are set from left to right before the first check of the condition. In the iteration part, on the other hand, the comma separates two operations on variables that are already declared.

## Omitted parts of the header and lists of operations

All three parts of the header are optional, but the semicolons remain. A missing condition means that the loop has no end given by a condition. The initialization and the iteration can contain a list of operations separated by commas. A compound assignment can be used in the iteration as a statement. It must not, however, be inside a value expression such as `2 * (i += 1)` (error [TK4005](/diagnostika-taktu/#tk4005)).

:::caution[A loop of the language is not the PLC cycle]
`for` executes its iterations inside the current method call. It does not by itself move work to the next PLC cycle. Work can be spread over cycles by storing state or by using a suitable [process attribute](/procesni-atributy/).
:::

The [`foreach` loop](/cyklus-foreach/) goes through the elements of an array without an explicit index.
