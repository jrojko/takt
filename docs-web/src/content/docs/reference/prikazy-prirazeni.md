---
title: Assignment statements
slug: prikazy-prirazeni
description: Simple, compound, chained and multiple assignments and the order of evaluation.
implementation: [generovani-xpro]
sidebar: { order: 121 }
grammars: [assignmentCommandDoc, assignmentCore, assignmentOperator, chainedAssignmentDoc, multiAssignStmt]
diagnostics: [TK2085, TK2086, TK2087, TK2112, TK4005]
related: [prikazy-rizeni, vyrazy-operatori, cyklus-for, inkrementace-dekrementace, typove-konverze]
sources: [TaktCompiler/Takt.g4, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs]
---

An assignment changes the value of a writable target. A simple assignment `=` writes a new value; a compound assignment first uses the current value of the target as the left operand of an operation. The statement itself does not yield any value.

## Simple and compound assignment

~~~takt verify=body
int count = 0;
count = 10;  // 10
count += 3;  // 13
count -= 2;  // 11
~~~

![Separate assignment statement](/generated/syntax/assignmentCommandDoc.svg "Assignment statement")
![Target, operator and value](/generated/syntax/assignmentCore.svg "Core of an assignment")
![Allowed assignment operators](/generated/syntax/assignmentOperator.svg "Assignment operators")

| Operator | Example | Effect |
| --- | --- | --- |
| `=` | `value = 10;` | Writes a new value. |
| `+=` | `value += 2;` | Adds a value; appends text to a string. |
| `-=` | `value -= 2;` | Subtracts a value. |
| `*=` | `value *= 2;` | Multiplies by a value. |
| `/=` | `value /= 2;` | Divides by a value. |
| `%=` | `value %= 10;` | Stores the remainder of integer division. |
| `<<=` | `bits <<= 1;` | Shifts bits to the left. |
| `>>=` | `bits >>= 1;` | Shifts bits to the right. |
| `&=` | `bits &= mask;` | Stores the result of AND. |
| `^=` | `bits ^= mask;` | Stores the result of XOR. |
| `\|=` | `bits \|= mask;` | Stores the result of OR. |

The types of the operands follow the rules of the corresponding [arithmetic, logical or bit operation](/vyrazy-operatori/#arithmetic-logic-and-bits). The result is stored in the type of the target. If both the type of the target and the result of the operation are integer or bit types, the result can be narrowed to the width of the target when written. A conversion from a real number to an integer still has to be written explicitly. A compound update of a property requires both `get` and `set`; it is not allowed for a string property.

The target is evaluated once and before the right-hand side. For example, in `values[index++] += step`, `index++` determines the element and increases the index only once. The current value of the element is captured before `step` is evaluated.

The core of a simple or compound assignment can also be in the initialization or iteration part of the header of a [`for` loop](/cyklus-for/). There, the header of the loop itself determines the terminator.

~~~takt verify=body
int i = 0;
for (i = 0; i < 10; i += 2) { }
~~~

:::caution[An assignment is not a value expression]
The notations `int y = (x += 2);` and `int y = (a = b = 0);` are not valid (error [TK4005](/diagnostika-taktu/#tk4005)). [Increment and decrement](/inkrementace-dekrementace/), in contrast, do yield a value.
:::

~~~takt verify=body expect=TK4005
int x = 1;
int y = (x += 2);
~~~

## Chained assignment

A chained assignment is a separate statement with two or more targets of the same scalar type. All links use plain `=`. For example, `a = b = c = 0;` writes zero to all three variables.

~~~takt verify=body
int a = 1;
int b = 2;
int c = 3;
a = b = c = 0;
~~~

![Writing the same value to several targets](/generated/syntax/chainedAssignmentDoc.svg "Chained assignment")

| Step | Order |
| --- | --- |
| Determining the targets | From left to right. Receivers of properties and indexes are determined once. |
| Evaluating the right-hand side | Once. The value is converted to the common type of the targets by the ordinary assignment rule. |
| Writes and setter calls | From right to left. All get the same captured value. |

A writable target can be a scalar variable, a data member, an array element or a property with a setter. Compound operators, different types of targets, strings and bit selection are not used in a chained assignment (error [TK2112](/diagnostika-taktu/#tk2112)). Chaining belongs neither in the header of a `for` nor inside an expression; parentheses do not turn an assignment into a value (error [TK4005](/diagnostika-taktu/#tk4005)).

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

The setter stores the value 80 in `meter.stored`, but 100 is still written to `requested`. The getter of `Limit` is not called in a write. The result of the setter's work is not passed on to further targets.

## Multiple assignment

~~~takt verify=body
int command = 84;
int oldCommand = 12;
(command, oldCommand) = (oldCommand, command);
~~~

![Multiple assignment](/generated/syntax/multiAssignStmt.svg "Multiple assignment")

| Part of the statement | Rule |
| --- | --- |
| Targets on the left | At least two. A target may be a writable variable, member or element, not a property or a bit selection (error [TK2086](/diagnostika-taktu/#tk2086)). Two obviously identical targets are rejected (error [TK2087](/diagnostika-taktu/#tk2087)). |
| Values on the right | There are as many as targets (error [TK2085](/diagnostika-taktu/#tk2085)). Each is assigned to the target at the same position. |

First all target addresses are determined from left to right, then all values, and only then do the writes take place. That is why the values in the example can be swapped without a helper variable. However, it is not a single atomic write with respect to other processes.
