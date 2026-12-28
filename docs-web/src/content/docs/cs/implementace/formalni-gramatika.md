---
title: Formální gramatika
slug: cs/formalni-gramatika
description: Zdroj ANTLR, strukturální EBNF a hranice mezi parserem a sémantikou.
---

Vstupní pravidlo popisuje soubor po preprocesoru. Jednotka může obsahovat importy, jmenné prostory a deklarace; zda tvoří správný projekt, rozhoduje až analýza více jednotek a katalogu IEC.

![Kompilační jednotka v Taktu](/generated/cs/syntax/compilationUnit.svg "Stavba souboru po preprocesoru")

## Úplné zdroje

- [Kombinovaná gramatika ANTLR: Takt.g4](/generated/grammar/Takt.g4.txt). Je vstupem generátoru lexeru a parseru.
- [Strukturální přehled EBNF: Takt.ebnf](/generated/grammar/Takt.ebnf.txt). Příručka z něj bere pravidla pro přehledové diagramy. Poznámky v souboru samy nevyjadřují všechny kontextové podmínky, přesné lexikální hranice ani typování.

Pravidla v obou souborech nejsou jmenně totožná: např. `programDecl` a `forStmt` jsou v ANTLR `programDeclaration` a `forStatement`. Soubor `Takt.ebnf` není vstupem generátoru parseru. Při rozporu je pro přijetí textu rozhodující skutečný parser, následná omezení jsou v binderu a backendu.

Volitelná čárka je v obou gramatikách uvnitř neprázdné větve seznamu. Obecné pravidlo a ukázku obsahuje kapitola [Zápis a jména](/cs/lexikalni-stavba/#koncová-čárka).

### Před parserem a po něm

| Vrstva | Příklad rozhodnutí |
| --- | --- |
| Preprocesor | Vyřadí neaktivní větev `#if`, zachová pozice původního textu a předá změny symbolů. Tělo neaktivní větve se neparsuje jako běžný Takt. |
| Lexer | Rozliší case-sensitive tokeny, rezervované `do` a vestavěné typy. Rozhoduje, jestli token tvoří např. binární či osmičkový literál, nebo vadné číslo. |
| Parser a AST | Rozpozná strukturu příkazu, prioritu operátorů a kontextové alternativy. `AstBuilder` převede strom na uzly se `SourceSpan`; některé detaily hodnot ověří už při vzniku AST. |
| Sémantika | Určí, zda jméno označuje typ nebo hodnotu, zda je operand zapisovatelný a zda daný operátor či převod pro jeho typ existuje. Převody neodvozuje z kresby diagramu. |
| Backend | Zvolí emisi podporovanou cílem. Z přijetí syntaxe neplyne ani dostatečná kapacita PLC, ani platnost jeho projektu Mosaicu. |

Kombinovaná gramatika užívá syntaktický kontext tam, kde stejné znaky mohou znamenat dvě různé konstrukce. Rozpoznání přetypování na pojmenovaný typ používá pohled dopředu, aby se některá pokračování výrazu nepovažovala za cast. Prefix kódování řetězce se rozpozná jen v bezprostředním sousedství literálu. Zápis, který parser rozezná jako přiřazení, nemusí být povolen jako hodnota výrazu. Jednotlivé případy popisuje jazyková reference.

## Obnova parseru

`src/Takt.Syntax/Takt.Syntax.csproj` při změně gramatiky obnovuje generované C# soubory v `obj/Antlr/`. Používá ANTLR 4.13.1 (nástroj a runtime stejné verze), ověřuje SHA-256 nástroje a spouští jej s `-Werror`. Generované soubory se needitují ručně.

Při úpravě pravidla zkontroluj příslušné tokeny v `LexerTests.cs`, tvary v `ParserTests.cs` a AST výpisy v syntaktických testech. Pro praktické ověření použij `takt dump-ast soubor.takt`, poté `takt check` nad skutečnými projektovými vstupy.
