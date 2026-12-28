---
title: Conditional compilation and the preprocessor
slug: preprocesor
description: Selecting source before parsing, your own symbols and the choice of the PLC target.
sidebar: { order: 2 }
grammars: [preprocessorBlock, preprocessorCondition, ppOr, ppAnd, ppEquality, ppOperand]
diagnostics: [TK0013, TK0014, TK0015]
related: [lexikalni-stavba, konstanty-a-staticke-podminky]
implementation: [architektura-prekladace]
sources: [TaktCompiler/src/Takt.Syntax/Parsing/Preprocessor.cs, TaktCompiler/src/Takt.Compiler/Compilation.cs]
---

The preprocessor decides which lines of the source are passed to the parser. Symbols express compilation settings, such as the target platform. In the example, each platform gets one declaration of `filterWindow`.

```takt verify=body
#if FOXTROT_2
    time filterWindow = 20ms;
#elif FOXTROT_K || FOXTROT_L
    time filterWindow = 30ms;
#else
    #error Unknown compilation target
#endif
```

## Syntax

![Conditional preprocessor block](/generated/syntax/preprocessorBlock.svg "Conditional preprocessor block")

![Preprocessor condition](/generated/syntax/preprocessorCondition.svg "Preprocessor condition")

![Logical OR in a preprocessor condition](/generated/syntax/ppOr.svg "Logical OR in a preprocessor condition")

![Logical AND in a preprocessor condition](/generated/syntax/ppAnd.svg "Logical AND in a preprocessor condition")

![Equality in a preprocessor condition](/generated/syntax/ppEquality.svg "Equality in a preprocessor condition")

![Operand of a preprocessor condition](/generated/syntax/ppOperand.svg "Operand of a preprocessor condition")

## Directives and the active branch

A directive starts with `#` as the first character of a line, apart from indentation by spaces or tabs. In active code, a `#` inside a comment or a string is not taken as the start of a directive.

| Directive | Effect |
| --- | --- |
| `#if`, `#elif`, `#else`, `#endif` | Processes the first branch whose condition holds; blocks can be nested. The structure and the conditions of directives must be valid even in an inactive branch. |
| `#define SYMBOL`, `#undef SYMBOL` | In an active branch, changes symbols from the place of the declaration onward in the **same file**. |
| `#error message`, `#warning message` | In an active branch, reports an error or a warning. |
| `#region name`, `#endregion` | Marks a section for the editor; the compiler leaves the lines out and does not check that they are paired. |

## Conditions and symbols of `#if`, `#elif`

A simple operand of a condition after `#if` or `#elif` is `true`, `false` or the name of a symbol, for example `TRACE` in `#if TRACE`. If the symbol `TRACE` is not defined for that place of the compilation, the condition is false. A run-time variable of the same name does not affect the result. Operators from the highest precedence: parentheses, `!`, `==` / `!=`, `&&`, `||`. Nesting of parentheses is limited to 128 levels. These are not Takt expressions: variables, ordinary `const` and types are not available here.

At the beginning of every file, the project's `defines` and the symbols from `--define SYMBOL` apply. They are case-sensitive. `TAKT` and the platform symbols `FOXTROT_2`, `FOXTROT_K`, `FOXTROT_L` are reserved; the current compilation sets the corresponding symbol for the target F2, K or L.

In an inactive branch, only the conditions and the pairing of `#if`, `#elif`, `#else` and `#endif` are checked. Other lines starting with `#` are skipped even if they contain an unknown directive.

Inactive source is left out before the parser gets it; lines, columns and offsets of the active code are preserved. This is how `#if` differs from [`static if`](/konstanty-a-staticke-podminky/#checks-and-selection-at-compile-time), both branches of which must be syntactically valid.

An invalid directive, condition or pairing stops compilation (error [TK0013](/diagnostika-taktu/#tk0013)). In an active branch, the directive `#error` requests an error (error [TK0014](/diagnostika-taktu/#tk0014)) and `#warning` requests a warning (warning [TK0015](/diagnostika-taktu/#tk0015)).

The compiler detects a missing end of a conditional block inside a method too:

```takt verify=body expect=TK0013
#if TAKT
int counter = 0;
```

How this phase fits into the compilation chain is shown in [compiler architecture](/architektura-prekladace/).
