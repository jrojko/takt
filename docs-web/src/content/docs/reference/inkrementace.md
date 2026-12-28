---
title: Increment and decrement
slug: inkrementace-dekrementace
description: A change by one and the difference between prefix and postfix.
implementation: [generovani-xpro]
sidebar: { order: 30 }
grammars: [unary, postfix]
diagnostics: [TK2003, TK3014, TK4005]
related: [cyklus-for, typove-konverze]
sources: [TaktCompiler/Takt.ebnf, TaktCompiler/Takt.g4, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs]
---

The operators `++` and `--` change the value of a writable numeric target by one. Writing them before or after the operand determines whether the result of the expression is the value after the change or before it.

```takt verify=body
int index = 3;
int before = index++;   // before = 3, index = 4
int after = ++index;    // after  = 5, index = 5
--index;                // index  = 4
```

## Syntax

![Unary expression including prefix operators](/generated/syntax/unary.svg "Notation before the operand")
![Primary expression with access and postfix operations](/generated/syntax/postfix.svg "Member access, indexing and calls")

## Prefix and postfix `++` and `--`

| Notation | Update | Value of the expression |
| --- | --- | --- |
| `++x` / `--x` | adds / subtracts 1 | new |
| `x++` / `x--` | adds / subtracts 1 | original |

Prefix is a unary operator; postfix follows access operations, for example `samples[i]++`. The target must be numeric and writable. Enumerations, logical values and the result of a computation are not valid operands. For a property, the getter and the setter are used. For an indexed target, the location is not evaluated again just because of the write.

## Where the notation can be used

`++` and `--` work on their own, inside an expression and in the iteration part of a [for loop](/cyklus-for/). Assignment operators, including `+=`, do not return a value, unlike them.

The compiler rejects an unsupported operand type, for example `bool` (error [TK2003](/diagnostika-taktu/#tk2003)). The operand must also be writable (error [TK3014](/diagnostika-taktu/#tk3014)). An assignment such as `x += 1` therefore cannot be nested as a subexpression (error [TK4005](/diagnostika-taktu/#tk4005)).
