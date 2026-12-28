---
title: Notation and names
slug: lexikalni-stavba
description: The structure of a source file, comments, the notation of lists and links to the rules for names.
sidebar: { order: 1 }
grammars: [compilationUnit, declaration]
diagnostics: [TK0002, TK0004, TK0005]
related: [preprocesor, klicova-slova-a-identifikatory, jmena-a-prostory, konfigurace-programu, retezce-kodovani]
implementation: [formalni-gramatika]
sources: [TaktCompiler/Takt.g4, TaktCompiler/Takt.ebnf, TaktCompiler/src/Takt.Syntax/SyntaxParser.cs, TaktCompiler/tests/Takt.Tests/Syntax/LexerTests.cs]
---

A Takt source is UTF-8 text stored in a `.takt` file. A project can contain several such files. The example shows one complete file: the directives `#if` and `#endif` control compilation, `using` makes names available, `namespace` groups declarations and `program` is the root of the application.

```takt verify=full
using Heating;

namespace Heating
{
#if FOXTROT_2
    const int Comfort = 22;
#else
    const int Comfort = 21;
#endif
}

program
{
    // The heating request is recomputed in every cycle.
    int measured;
    bool demand;
    void Takt() { demand = measured < Comfort; }
}
```

## Syntax of a file after the preprocessor

![Top-level elements of a Takt file](/generated/syntax/compilationUnit.svg "Structure of a file after the preprocessor")

![Kinds of declarations at the top level](/generated/syntax/declaration.svg "Top-level declarations")

## The preprocessor and lines with `#`

The compiler evaluates line directives before it reads the syntax. In the example it therefore reads only one declaration of `Comfort`: for Foxtrot 2 with the value `22`, for other targets with the value `21`. A directive starts with `#` on a line, preceded by indentation at most. Neither the directive nor the omitted code is part of the diagram above. The notation and effects of the individual directives are described in [Conditional compilation and the preprocessor](/preprocesor/).

## Source text and comments

| Notation | Extent of the comment | Example |
| --- | --- | --- |
| `//` | From the mark to the end of the line. | `// Turn the heating on` |
| `/* … */` | From the opening mark to the first closing mark; it can continue over several lines and cannot be nested. | `/* limit value */` |

Comments are not part of declarations or statements. They can contain letters outside ASCII, just like the text of [string literals](/retezce-kodovani/); the notation of the language itself uses ASCII. Spaces, tabs and line ends separate parts of the notation. A new line does not replace a semicolon where the rules require one.

The compiler rejects an unknown character (error [TK0002](/diagnostika-taktu/#tk0002)), an unterminated string (error [TK0004](/diagnostika-taktu/#tk0004)) and an unterminated block comment (error [TK0005](/diagnostika-taktu/#tk0005)).

```takt verify=body expect=TK0005
int value = 2;  /* The end of the comment is missing
```

## Trailing comma

In a non-empty comma-separated list, one comma may follow the last item, provided that the list has an unambiguous syntactic end. The notations `[10, 20]` and `[10, 20,]` contain the same two items. The rule applies on one line as well as on several, and a comment may follow the comma.

~~~takt verify=body
int[2] limits = [
    10,
    20, // upper limit
];
~~~

A comma in an empty list `[,]`, an empty item `[10,,20]` and several trailing commas `[10,,]` are syntax errors. A parenthesized expression `(x)` and a range `lo..hi` do not form a list of items.

## Contents of a file and a project

The top level can contain `using` directives, `namespace` blocks and declarations. A separate variable `bool ready;` does not belong there: a variable is, for example, a member of `program`, a local variable in a method or an explicit global declaration `global bool ready;`. Statements such as the assignment to `demand` belong in the body of a method or function.

All sources listed in the project form a single compilation; the order of files does not matter when top-level declarations are looked up.

The structure of a file is followed up by [keywords and identifiers](/klicova-slova-a-identifikatory/), [namespaces and name lookup](/jmena-a-prostory/) and [the root program and configuration](/konfigurace-programu/). How the diagrams relate to the compiler's grammar is described in [Formal grammar](/formalni-gramatika/).
