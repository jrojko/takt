---
title: Co jazyk nemá
slug: cs/omezeni-jazyka
description: Konstrukce známé z ST a C#, které Takt nepodporuje, a čím je nahradit.
---

Takt vynechává konstrukce, které cílové PLC neumí nebo které ztěžují odhad paměti a doby cyklu. Tabulky ukazují, co použít místo nich. Omezení, která závisí na řadě PLC, jsou v kapitole [Cílové platformy](/cs/platformy-plc/).

## Typy

| Chybí | Použij |
| --- | --- |
| 64bitová celá čísla `LINT`, `ULINT`, `LWORD` | `int`, `uint`, `dword`; pro větší rozsah `double`, přesný do 2⁵³ |
| `LTIME`, `LDATE`, `LTOD`, `LDT` | [`time`, `date`, `tod`, `dt`](/cs/datum-a-cas/) |
| Znaky `CHAR`, `WCHAR` a `WSTRING` | [`string[N]`](/cs/retezce-kodovani/) se zvoleným kódováním |

Tyto typy nezná ani ST v Mosaicu. Proměnnou IEC nepodporovaného typu překladač odmítne při použití (chyba [TK1012](/cs/diagnostika-taktu/#tk1012)).

## Výrazy a příkazy

| Chybí | Použij |
| --- | --- |
| Přiřazení uvnitř výrazu, `if (a = b)` | Samostatný příkaz (chyba [TK4005](/cs/diagnostika-taktu/#tk4005)) |
| Aritmetický posun doprava | Dělení; `>>` doplňuje nuly a bere jen typy bez znaménka |
| `offsetof` | Rozložení paměti popisují jen [`sizeof`](/cs/vestavene-funkce/#překladové-dotazy) a mapa Mosaicu |

## Struktura programu

| Chybí | Použij |
| --- | --- |
| Třídy, dědičnost, `new` a dynamická paměť | [Komponenty](/cs/komponenty-a-porty/) s pevnými instancemi a [rozhraní](/cs/rozhrani/) |
| Rekurze | Cyklus nebo [strom instancí](/cs/metody-a-volani/#strom-instancí) (chyba [TK4009](/cs/diagnostika-taktu/#tk4009)) |
| Přetěžování metod | Různá jména nebo [výchozí hodnoty parametrů](/cs/metody-a-volani/#výchozí-hodnoty-a-pořadí) |
| Generické typy a lambdy | Rozhraní a [hromadné operace](/cs/agregace-a-hromadne-operace/) |
| Výjimky | Návratová hodnota `bool` s parametrem `out` |
| Parametr `in` | Hodnotový parametr nebo `ref` |

## Spolupráce s PLC

| Chybí | Použij |
| --- | --- |
| Metoda `Init()` volaná automaticky | Inicializátory a [`on startup`](/cs/procesni-atributy/) |
| Vstup `R_EDGE` | [`rising`](/cs/cyklus-a-reaktivita/) |
| Přerušovací procesy P41 až P48 | ST v projektu Mosaicu |
| Export volné funkce do ST | [Typ s `[IecExport]`](/cs/spoluprace-s-iec/#export-funkčního-bloku-iecexport) |
| Jména vstupů a výstupů s více úrovněmi z IOConfiguratoru | [Plochá jména `IO.<alias>`](/cs/symboly-a-io/), případně [alias](/cs/vycty-a-aliasy/#alias-místa-alias) |
| Krokování po řádcích Taktu | [Hledání chyb](/cs/simulator-a-hledani-chyb/) podle hodnot proměnných |
