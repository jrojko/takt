---
title: Keywords and identifiers
slug: klicova-slova-a-identifikatory
description: Reserved words, contextual words and the rules for your own names in Takt.
sidebar: { order: 3 }
grammars: [Identifier]
related: [lexikalni-stavba, jmena-a-prostory, skalarni-typy]
implementation: [formalni-gramatika]
sources: [TaktCompiler/Takt.g4, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Reactive.cs]
---

Keywords are part of the notation of the language; identifiers are your own names of variables, types and other declarations. In the example, `int` is a reserved word, but `State`, `state` and `_total` are three different names.

```takt verify=body
int State = 1;
int state = 0;
int _total = State + state;
```

## Syntax of identifiers

![Identifier](/generated/syntax/Identifier.svg "Identifier")

## Reserved and contextual words

| Area | Reserved words |
| --- | --- |
| Declarations and bindings | `using namespace type interface program enum struct global extern retain in out ref void` |
| Statements | `if else do while for foreach break continue return` |
| Boolean literals | `true false` |
| Types | `bool byte sbyte short ushort int uint float double time string date tod dt word dword` |

A reserved word cannot be used as your own name. For example, `int int = 10;` is not valid: the second `int` is in a place where an identifier is expected.

### Contextual keywords and marks

A contextual word has a special meaning only in a particular place of the notation. Elsewhere it can be your own name: in the example, `const` introduces a constant declaration, whereas `var` is the name of a variable.

~~~takt verify=body
const int Limit = 10;
int var = Limit;
~~~

| Words and marks | Where they have a special meaning |
| --- | --- |
| `alias`, `typedef` | [An alias of a type or a place and the declaration of a nominal type](/vycty-a-aliasy/). |
| `const`, `static`, `assert` | [A constant declaration, `static if` and `static assert`](/konstanty-a-staticke-podminky/). `assert` here is only a part of the notation `static assert`. |
| `readonly`, `get`, `set` | The modifier of a data member and [property accessors](/komponenty-a-porty/). |
| `switch`, `case`, `default`, `nobreak` | [The `switch` statement](/prikazy-rizeni/); the word `switch` also introduces [a value selection](/vyrazy-operatori/). |
| `_` | The default arm of a [`switch` expression](/vyrazy-operatori/) in the notation `_ => …`. In the notation [`out _`](/metody-a-volani/#output-arguments-out) the result is discarded, unless `_` is a visible name of your own. |
| `implements` | [An operator testing a static type](/vyrazy-operatori/), for example `item implements ILight`. |
| `once` | [A block executed once](/cyklus-a-reaktivita/). |
| `event`, `emit`, `on` | [Declaring, raising and subscribing to a user event](/uzivatelske-udalosti/). The word `on` also introduces the following two kinds of notation. |
| `startup`, `cycleStart`, `cycleEnd` | [Program blocks](/procesni-atributy/) `on startup`, `on cycleStart` and `on cycleEnd`. |
| `after`, `every`, `rising`, `falling`, `changed`, `repeat` | Names of triggers after `on` in a [reactive statement](/cyklus-a-reaktivita/), e.g. `on rising(button) …`. Outside an `on` statement, the same names can also denote built-in calls. |
| `then`, `triggered`, `until` | [Composing and controlling a time sequence](/casove-sekvence/). The modifier `while`, in contrast, is reserved outside a sequence too. |
| `tracked` | The mode of tracking truncation in the declaration [`string[N tracked]`](/retezce-kodovani/). |
| `compact`, `json` | Modifiers of a [raw string literal](/retezce-kodovani/) and of a [JSON template](/json-funkce/). |
| `count` | A part of the notation `count: out variable` in [mapping an array when reading JSON](/json-funkce/). |

### Contextual names in the place of a type

| Name | Special meaning |
| --- | --- |
| `var` | [Type inference](/deklarace-a-inicializace/#type-inference-var) from an initializer, or from the corresponding parameter in the [declaration `out var name`](/metody-a-volani/#output-arguments-out). |
| `signal` | [A local declaration of a time signal](/casove-sekvence/). |

In both cases, a visible type or alias of the same name takes precedence. Your own names can also hide [built-in calls](/vestavene-funkce/), such as `clamp`, or [time calls](/casove-sekvence/), such as `pulse`; their names are not keywords in themselves. [Encoding prefixes](/retezce-kodovani/) such as `utf8` have their own rule: they are written without a space before a literal. Keyword notations are case-sensitive.

## Identifiers and letter case

The first character is an ASCII letter or an underscore. Further characters can also be digits. Letter case matters both in keywords and in your own names: `type` is a reserved word, whereas `Type` is an identifier; `State` and `state` are two different names.

This rule applies to Takt names. The different comparison of [imported IEC names](/jmena-a-prostory/#names-from-iec) is a rule of lookup, not an exception in the notation of an identifier.
