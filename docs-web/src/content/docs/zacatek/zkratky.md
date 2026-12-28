---
title: Abbreviations and formats
slug: zkratky-taktu
description: What PLC, IEC, ST, IR and other designations used in the handbook mean.
sidebar: { order: 91 }
related: [slovnik, prvni-projekt, architektura-prekladace, generovani-xpro, formalni-gramatika, spoluprace-s-iec, retezce-kodovani]
---

On the web, abbreviations in running text have a short tooltip and a link to their entry. Here they are all together, along with the names of formats and operating modes that you often meet next to them. The difference between a warm and a cold restart and other terms are in the [Glossary of Takt and PLC terms](/slovnik/).

## Controller and tools

### CLI

Command-Line Interface, for example takt check or takt build.

### FB

Function Block: a block with its own data; two instances of the same block have separate state.

### GUI

Graphical User Interface, for example the windows and dialogs of Mosaic.

### HALT

The mode in which the user program is stopped; the power is not off.

See [warm and cold restart](/slovnik/#restarts-and-keeping-state).

### I/O

Input/Output; in a program often their image in memory, not the physical terminals themselves.

See [wiring a component](/zapojeni-komponenty/). In Takt code, `IO` is the name of the root of the imported alias catalog; it is not a separate data type.

### IEC

International Electrotechnical Commission.

In this handbook "IEC" mostly refers to the IEC 61131‑3 standard for programming controllers and to declarations or symbols imported from the Mosaic environment.

### PLC

Programmable Logic Controller: a computer for controlling a machine or a process.

### POU

Program Organization Unit: a unit of a program in IEC, such as a program, a function or a function block.

### RTC

Real-Time Clock: the calendar clock of a device, not a counter of elapsed time.

In Takt, `Cycle.Now` is used to measure durations. For the actual date and time you need the [PLC clock through a library call](/spoluprace-s-iec/).

### RUN

The operating mode in which the user program of the controller is running.

### SDK

Software Development Kit: the tools and libraries needed for building, in this project mainly the .NET SDK.

### ST

Structured Text: a textual PLC language from the IEC 61131‑3 family.

### VS Code

Visual Studio Code: the editor for which the Takt Workbench extension is available.

### VSIX

The installation package of an extension: a file with the .vsix extension.

See [installing the extension in the editor](/vscode/).

## Compiler and target notation

### ABI

Application Binary Interface: an agreement on how compiled parts pass data and call each other.

It covers, for example, data layout, call parameters and results. In Takt it determines, among other things, how the code works together with the output of the Mosaic compiler.

### ANTLR

ANother Tool for Language Recognition: a tool that generates a parser from a grammar.

The roles of the files `Takt.g4` and `Takt.ebnf` are explained in the [formal grammar](/formalni-gramatika/) chapter.

### AST

Abstract Syntax Tree: the tree of statements and expressions obtained from the program text.

It shows, for example, which multiplication is part of an addition. It is the structure of the source text, not a list of steps for the controller.

### EBNF

Extended Backus–Naur Form: a notation for grammar rules that uses sequences, choices and repetition.

### IR

Intermediate Representation: the form of the program between type checking and generation of the target code.

It already shows concrete steps, such as loading a value, a computation and a conditional jump. In Takt you can print it with `takt dump-ir`. See [compiler architecture](/architektura-prekladace/).

### xPRO

The low-level source notation for Mosaic into which Takt generates code.

We use xPRO as a name, not as an abbreviation to be spelled out. Takt typically generates a `.mos` file; only then does Mosaic compile the resulting project into the form for the PLC. See [generating xPRO](/generovani-xpro/).

## Text and integration

### API

Application Programming Interface: an agreed way for programs to communicate.

### ASCII

American Standard Code for Information Interchange: the basic character set without accented letters.

### BOM

Byte Order Mark: a mark at the beginning of a text file; in UTF-8 it serves as a signature of the encoding.

### HA

Home Assistant: a home automation system to which selected Foxtrot values can be exposed.

### JSON

JavaScript Object Notation: a text format for exchanging structured data.

### PUBLIC

The marking of published variables in the Teco environment.

Publishing does not automatically mean that the value can be written or reached from the internet. See [attributes and integration](/atributy-a-integrace/).

### Teco API

The Teco interface that makes selected PLC data available to other applications.

It is not the same as all data marked `[Public]`. See [publishing and integration](/public-a-integrace/).

### UTF-8

Unicode Transformation Format, 8-bit form: a Unicode encoding in which a character may take several bytes.

### UTF-16

Unicode Transformation Format, 16-bit form: a Unicode encoding that uses 16-bit units.

VS Code also uses these units for positions in source text. Do not confuse them with the number of bytes in a PLC string.

### XML

Extensible Markup Language: a text format structured with tags.
