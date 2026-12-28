---
title: Zkratky a formáty
slug: cs/zkratky-taktu
description: Co znamenají zkratky PLC, IEC, ST, IR a další označení používaná v příručce.
---

Zkratky mají v běžném textu na webu krátkou nápovědu a odkaz na heslo. Tady jsou pohromadě i s názvy formátů a provozních režimů, které se zkratkami často potkáš. Rozdíl mezi teplým a studeným restartem a další pojmy najdeš ve [Slovníku Taktu a PLC](/cs/slovnik/).

## Automat a nástroje

### CLI

Command-Line Interface: příkazové rozhraní, například takt check nebo takt build.

### FB

Function Block: funkční blok s vlastními daty; dvě instance téhož bloku mají oddělený stav.

### GUI

Graphical User Interface: grafické rozhraní, například okna a dialogy Mosaicu.

### HALT

Režim se zastaveným vykonáváním uživatelského programu, nikoli vypnuté napájení.

Viz [teplý a studený restart](/cs/slovnik/#restart-a-uchování-stavu).

### I/O

Input/Output: vstupy a výstupy; v programu často jejich obraz v paměti, nikoli přímo fyzické svorky.

Viz [zapojení komponenty](/cs/zapojeni-komponenty/). V kódu Taktu je `IO` jméno kořene importovaného katalogu aliasů; není to samostatný datový typ.

### IEC

International Electrotechnical Commission: Mezinárodní elektrotechnická komise.

V příručce „IEC“ nejčastěji odkazuje na normu IEC 61131‑3 pro programování automatů a na deklarace nebo symboly importované z prostředí Mosaicu.

### PLC

Programmable Logic Controller: programovatelný automat pro řízení stroje nebo technologie.

### POU

Program Organization Unit: jednotka programu v IEC, například program, funkce nebo funkční blok.

### RTC

Real-Time Clock: kalendářní hodiny zařízení, nikoli čítač uplynulé doby.

V Taktu `Cycle.Now` slouží k měření doby. Pro skutečné datum a čas jsou zapotřebí [hodiny PLC přes knihovní volání](/cs/spoluprace-s-iec/).

### RUN

Provozní režim, kdy běží uživatelský program automatu.

### SDK

Software Development Kit: nástroje a knihovny potřebné k sestavení, v projektu zejména .NET SDK.

### ST

Structured Text: textový jazyk pro PLC z rodiny IEC 61131‑3.

### VS Code

Visual Studio Code: editor, pro který je připravené rozšíření Takt Workbench.

### VSIX

Instalační balíček rozšíření: soubor s příponou .vsix.

Viz [instalace rozšíření v editoru](/cs/vscode/).

## Překladač a cílový zápis

### ABI

Application Binary Interface: dohoda o tom, jak přeložené části předávají data a volají se navzájem.

Patří sem například rozložení dat, parametry volání a výsledky. U Taktu rozhoduje mimo jiné o souhře s výstupem překladače Mosaicu.

### ANTLR

ANother Tool for Language Recognition: nástroj, který z gramatiky generuje parser.

Role souborů `Takt.g4` a `Takt.ebnf` rozlišuje kapitola [formální gramatika](/cs/formalni-gramatika/).

### AST

Abstract Syntax Tree: strom příkazů a výrazů získaný ze zápisu programu.

Ukazuje například, který násobek je součástí sčítání. Je to struktura zdrojového zápisu, ne seznam kroků pro automat.

### EBNF

Extended Backus–Naur Form: zápis pravidel gramatiky pomocí posloupností, voleb a opakování.

### IR

Intermediate Representation: mezireprezentace programu mezi typovou kontrolou a generováním cílového kódu.

Ukazuje už konkrétní kroky, například načtení hodnoty, výpočet a podmíněný skok. V Taktu ji lze vypsat pomocí `takt dump-ir`. Viz [architektura překladače](/cs/architektura-prekladace/).

### xPRO

Nízkoúrovňový zdrojový zápis pro Mosaic, do kterého Takt generuje kód.

xPRO tu používáme jako název, nikoli jako rozepisovanou zkratku. Takt typicky vygeneruje soubor `.mos`; Mosaic výsledný projekt teprve přeloží do podoby pro PLC. Viz [generování xPRO](/cs/generovani-xpro/).

## Text a integrace

### API

Application Programming Interface: dohodnutý způsob, jak spolu komunikují programy.

### ASCII

American Standard Code for Information Interchange: základní znaková sada bez české diakritiky.

### BOM

Byte Order Mark: značka na začátku textového souboru; u UTF-8 slouží jako podpis kódování.

### HA

Home Assistant: systém pro automatizaci, do něhož lze zpřístupnit vybrané hodnoty Foxtrotu.

### JSON

JavaScript Object Notation: textový formát pro výměnu strukturovaných dat.

### PUBLIC

Označení zveřejněných proměnných v prostředí Teco.

Zveřejnění neznamená automaticky možnost zápisu ani přístup z internetu. Viz [atributy a integrace](/cs/atributy-a-integrace/).

### Teco API

Rozhraní Teco pro zpřístupnění vybraných dat PLC jiným aplikacím.

Není to totéž co všechna data označená `[Public]`. Viz [zveřejnění a integrace](/cs/public-a-integrace/).

### UTF-8

Unicode Transformation Format, 8bitová forma: kódování Unicode, v němž znak může zabrat více bajtů.

### UTF-16

Unicode Transformation Format, 16bitová forma: kódování Unicode po 16bitových jednotkách.

Ve VS Code se tyto jednotky používají také pro pozice ve zdrojovém textu. Nezaměňuj je s počtem bajtů v řetězci PLC.

### XML

Extensible Markup Language: textový formát strukturovaný pomocí značek.
