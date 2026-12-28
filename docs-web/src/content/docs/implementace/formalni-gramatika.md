---
title: Formal grammar
slug: formalni-gramatika
description: The ANTLR source, the structural EBNF and the boundary between the parser and semantics.
sidebar: { order: 70 }
grammars: [compilationUnit, programDecl, forStmt, unary, typeName]
related: [architektura-prekladace, vazba-a-typova-kontrola, cyklus-for, typove-konverze, diagnostika-taktu]
sources: [TaktCompiler/Takt.g4, TaktCompiler/Takt.ebnf, TaktCompiler/src/Takt.Syntax/Takt.Syntax.csproj, TaktCompiler/src/Takt.Syntax/SyntaxParser.cs, TaktCompiler/src/Takt.Syntax/Parsing/Preprocessor.cs, TaktCompiler/src/Takt.Syntax/Parsing/AstBuilder.cs, TaktCompiler/tests/Takt.Tests/Syntax/ParserTests.cs, TaktCompiler/tests/Takt.Tests/Syntax/LexerTests.cs]
---

The entry rule describes a file after the preprocessor. A unit can contain imports, namespaces and declarations; whether it forms a correct project is decided only by the analysis of several units and the IEC catalog.

![Compilation unit in Takt](/generated/syntax/compilationUnit.svg "Structure of a file after the preprocessor")

## Complete sources

- [Combined ANTLR grammar: Takt.g4](/generated/grammar/Takt.g4.txt). It is the input of the generator of the lexer and parser.
- [Structural overview in EBNF: Takt.ebnf](/generated/grammar/Takt.ebnf.txt). The handbook takes the rules for the overview diagrams from it. The notes in the file do not by themselves express all contextual conditions, the exact lexical boundaries or typing.

The rules in the two files are not identical in name: e.g. `programDecl` and `forStmt` are `programDeclaration` and `forStatement` in ANTLR. The file `Takt.ebnf` is not an input of the parser generator. If they disagree, the actual parser decides whether a text is accepted; further restrictions are in the binder and the backend.

The optional comma is inside the nonempty branch of a list in both grammars. The general rule and an example are in the chapter [Notation and names](/lexikalni-stavba/#trailing-comma).

### Before the parser and after it

| Layer | Example of a decision |
| --- | --- |
| Preprocessor | Removes an inactive `#if` branch, keeps the positions of the original text and passes on changes of symbols. The body of an inactive branch is not parsed as ordinary Takt. |
| Lexer | Distinguishes case-sensitive tokens, the reserved `do` and built-in types. Decides whether a token forms e.g. a binary or octal literal, or a malformed number. |
| Parser and AST | Recognizes the structure of a statement, the precedence of operators and contextual alternatives. `AstBuilder` converts the tree to nodes with a `SourceSpan`; it verifies some details of values already when the AST is created. |
| Semantics | Determines whether a name denotes a type or a value, whether an operand is writable and whether the given operator or conversion exists for its type. It does not infer conversions from the drawing of a diagram. |
| Backend | Selects an emission supported by the target. Acceptance of the syntax implies neither sufficient capacity of the PLC nor the validity of its Mosaic project. |

The combined grammar uses the syntactic context where the same characters can mean two different constructs. Recognizing a cast to a named type uses lookahead, so that some continuations of an expression are not taken for a cast. The prefix of a string encoding is recognized only immediately next to the literal. A notation that the parser recognizes as an assignment does not have to be allowed as the value of an expression. The individual cases are described in the language reference.

## Regenerating the parser

When the grammar changes, `src/Takt.Syntax/Takt.Syntax.csproj` regenerates the generated C# files in `obj/Antlr/`. It uses ANTLR 4.13.1 (tool and runtime of the same version), verifies the SHA-256 of the tool and runs it with `-Werror`. The generated files are not edited by hand.

When adjusting a rule, check the corresponding tokens in `LexerTests.cs`, the forms in `ParserTests.cs` and the AST listings in the syntax tests. For practical verification, use `takt dump-ast file.takt`, then `takt check` on real project inputs.
