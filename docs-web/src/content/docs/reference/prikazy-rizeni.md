---
title: Statements and flow control
slug: prikazy-rizeni
description: Conditions, loops, branching and early exit.
implementation: [generovani-xpro]
sidebar: { order: 120 }
grammars: [ifStmt, switchStmt, switchLabel, whileStmt, doWhileStmt, loopControlDoc, returnStmt, nobreakDoc, onceStatementDoc]
diagnostics: [TK2013, TK2019, TK2039, TK2041, TK4001, TK4003, TK4004, TK4025, TK4026]
related: [vyrazy-operatori, prikazy-prirazeni, cyklus-for, cyklus-foreach, agregace-a-hromadne-operace, cyklus-a-reaktivita]
sources: [TaktCompiler/Takt.g4, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs]
---

Flow control statements determine which parts of a method or function are executed and how many times. The notations `=`, `+=` and others change a value; an overview of them is in the chapter [Assignment statements](/prikazy-prirazeni/).

## Branching: `if`, `else` and `switch`

### Conditional statement: `if`

![Condition and optional else branch](/generated/syntax/ifStmt.svg "Conditional statement if")

| Form | Rule |
| --- | --- |
| `{ … }` | A block creates a scope of local names. |
| `if (c) s; else t;` | `c` is a `bool`; an `else` branch belongs to the nearest unfinished `if`. |
| `static if (c) … else …` | `c` is a constant `bool` (error [TK2039](/diagnostika-taktu/#tk2039)); both branches are parsed, only the selected one is type-checked and generated. This notation belongs in the body of a method or function. The [`static if` diagram](/konstanty-a-staticke-podminky/#syntax) is with the static checks. |

### Selecting a branch: `switch`

![Selector and branches of the switch statement](/generated/syntax/switchStmt.svg "Branching with switch")
![A case or default label](/generated/syntax/switchLabel.svg "Label of a switch branch")

| Form | Rule |
| --- | --- |
| `switch (x) { case k: … break; default: … break; }` | The selector is evaluated once, `case` is a convertible constant; `default` is optional. |

Several labels can share one branch of a `switch`; every group has its own scope. Duplicate values after conversion to the type of the selector are an error. A branch must not simply run on into the next one: if its end remains reachable and a statement to exit or move on is missing, the compiler rejects it (error [TK4025](/diagnostika-taktu/#tk4025)). Selecting a value instead of a statement is possible with the [`switch` expression](/vyrazy-operatori/).

### Moving on to the next branch with `nobreak`

`break;` ends the `switch` statement. In contrast, `nobreak;` runs **the body of the next branch in the order written**, even if its `case` does not match the value of the selector. The selector is not evaluated again and the next label is not tested. This is neither the next pass of a loop nor a jump to an arbitrary `case`.

In the example, the branch for `mode == 0` resets the counter and continues with the write to `displayed` in the second branch. For `mode == 1`, only the write is executed.

~~~takt verify=body
int mode = 0;
int total = 5;
int displayed = -1;

switch (mode)
{
    case 0:
        total = 0;
        nobreak;
    case 1:
        displayed = total;
        break;
    default:
        break;
}
~~~

![The nobreak statement](/generated/syntax/nobreakDoc.svg "Moving on to the next branch")

| Value of `mode` | Executed branches | Resulting `displayed` |
| --- | --- | --- |
| `0` | `case 0` resets `total`; `nobreak` continues in `case 1`. | `0` |
| `1` | Only `case 1`. | `5` |
| Another value | Only `default`, without an assignment. | `-1` |

`nobreak;` may only be the last statement directly in a branch that is followed by another branch. It can neither be hidden inside an `if` nor used in the last branch (error [TK4026](/diagnostika-taktu/#tk4026)). The successor can also be the `default` branch. Local variables of the previous branch are not visible in the next one.

The common labels `case 0: case 1:` mark a single body, whereas `nobreak;` joins two different bodies. Because `nobreak;` moves on to the next branch in the order written, reordering the branches can change the behavior.

## Loops and exits

### Loops: `while` and `do … while`

~~~takt verify=body
int requested = 2;
int steps = 0;
do { steps++; } while (steps < requested);
~~~

![Condition before the body](/generated/syntax/whileStmt.svg "while loop")
![Body before the condition](/generated/syntax/doWhileStmt.svg "do … while loop")

In `while`, the condition is tested before the body is entered, so the body may not run even once. In `do … while`, the condition comes after the body. The condition must have the type `bool` (error [TK2013](/diagnostika-taktu/#tk2013)). None of these loops waits for the next PLC cycle by itself. A long or infinite loop can exceed the cycle time and trigger the watchdog.

### Overview of loops

| Notation | When the body runs | Where `continue` leads |
| --- | --- | --- |
| `while (c) …` | After every true test | To the test |
| `do … while (c);` | At least once | To the test after the body |
| [`for (init; c; iter) …`](/cyklus-for/) | After initialization and a true test, or without a test | To the iteration part |
| [`foreach (T item in values) …`](/cyklus-foreach/) | Once per element, the array is determined in advance | To the next element |
| [`foreach (ref T item in references) …`](/cyklus-foreach/#going-through-an-array-of-references) | Once per target of a reference array | To the next target |

The exact types, the order and work with the original element are described in [the `foreach` loop](/cyklus-foreach/).

### Exiting a loop and the next pass

![Ending a construct or continuing a loop](/generated/syntax/loopControlDoc.svg "The break and continue statements")

`break;` ends the nearest loop or `switch`; `continue;` looks for the nearest loop even through a `switch`. The compiler rejects a `break` or `continue` outside an admissible context (error [TK4003](/diagnostika-taktu/#tk4003)).

### Returning from a method or function: `return`

![Return with an optional value](/generated/syntax/returnStmt.svg "Returning from a method or function")

`return;` ends a method or a `void` function; others must return a compatible value on all reachable paths (error [TK4001](/diagnostika-taktu/#tk4001)). An expression alone is generally not a statement. Typical statements with an expression are assignments, increments and calls that may be used as a statement (error [TK4004](/diagnostika-taktu/#tk4004)).

### One-time statement: `once`

The block `once { … }` is executed **the first time the given place is reached in a particular instance**. It means neither "in the first PLC cycle" nor "once in every method call". If the block is in a branch of an `if`, it waits until that branch is actually executed for the first time.

~~~takt verify=full
type Meter
{
    int starts;

    void Takt(bool enabled)
    {
        if (enabled)
            once { starts++; }
    }
}

program
{
    Meter inlet;
    Meter outlet;
    bool inletEnabled;
    bool outletEnabled;

    void Takt()
    {
        inlet.Takt(inletEnabled);
        outlet.Takt(outletEnabled);
    }
}
~~~

![One-time statement with a mandatory block](/generated/syntax/onceStatementDoc.svg "One-time statement once")

In the example, `inlet` and `outlet` have their own state even though both instances call the same method. After initialization, `starts` begins at zero for both.

| Reaching the statement | What happens |
| --- | --- |
| `inletEnabled` is still `false`. | The `once` block in `inlet` has not been reached yet. |
| `inletEnabled` is `true` for the first time. | `inlet.starts` increases to 1. It has no effect on `outlet`. |
| `inletEnabled` falls to `false` and is later `true` again. | `inlet.starts` stays 1. Skipping the branch does not cancel the state of `once`. |
| `outletEnabled` is `true` for the first time. | `outlet.starts` increases to 1 regardless of when `inlet` ran. |

Every occurrence of `once` has its own flag in every instance. Even in the body of a loop, the same occurrence does not run again in the next pass. The flag is reset when the instance is initialized; it is not retentive. After a restart, it depends on whether the initialization runs again. `once` belongs in methods of a component or of the root program. A free function has no instance of its own, and a component with `[IecExport]` does not support this state (error [TK2041](/diagnostika-taktu/#tk2041)).

:::caution[After an early return, the body is not tried again]
The flag is set **before entering the body**. If `return` ends the body early, the next call already skips it. A condition that should only postpone the run therefore belongs before `once`, like `if (enabled)` in the example.
:::

| Construct | What it relates to |
| --- | --- |
| `once { … }` | The first time a particular place in an instance is reached after initialization. |
| [`firstCycle()`](/casova-zakladna/) | The first cycle after initialization. In it, it can return `true` in several evaluations; in a later first call it is already `false`. |
| [`[Startup]` or `on startup`](/procesni-atributy/) | The phase of starting the program; the first use of a particular method is not awaited. |
