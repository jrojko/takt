---
title: Takt
description: Praktická příručka programovacího jazyka pro PLC Tecomat Foxtrot.
template: splash
hero:
  title: Takt
  tagline: Programovací jazyk pro Tecomat Foxtrot
---

## Co Takt přináší

Při řízení stroje nestačí napsat podmínku, která zapne výstup. Je také potřeba vědět, odkud podmínka bere vstupy, kdo smí měnit výstup a **kdy** se logika v PLC vykoná. Jakmile stejnou část řízení použiješ podruhé, chceš změnit její zapojení, ne kopírovat kód a přejmenovávat globální proměnné.

Takt spojuje zápis blízký C# s komponentovým modelem přímo pro PLC. Komponenta drží svůj stav, má metody a navenek zpřístupňuje **typované porty**. Kořenový program skládá instance, deklarativně spojuje jejich porty a určuje, kde se logika spouští. Používáš přitom skutečné procesy Foxtrotu, ne vlastní paralelní plánovač uvnitř jazyka.

### Logika zvlášť, zapojení zvlášť

Hlídač hladiny nezná konkrétní vstup ani výstup zařízení. Překladač kontroluje typy a směr vazeb; místo připojení je vidět v deklaraci instance. Příklad používá globální proměnné, takže ho lze přeložit i bez fyzického I/O.

```takt source=examples/handbook/LevelAlarm.takt
```

[Komponenty](/cs/komponenty-a-porty/) · [Typované porty a vazby na I/O](/cs/typovane-porty-a-io/) · [Praktická ukázka Toggle](/cs/komponenta-toggle/)

**[Řízení osvětlení domu](/cs/rizeni-osvetleni-domu/)** ukazuje stejný princip ve větší aplikaci: tlačítka, relé, časování a vztahy světel se nastavují v deklaracích. Srovnává úplné řešení v klasickém ST a Taktu a ukazuje, proč při změně zapojení není nutné přepisovat hlavní smyčku.

### Restart a běžný cyklus mají různé úlohy

Tady se počitadlo vynuluje při studeném restartu a potom přičítá jednou za cyklus. Atribut patří metodě kořenového programu. Neznamená, že je možné získat čas v sekundách počítáním průchodů.

```takt source=examples/handbook/RestartCounter.takt
```

[Procesní atributy](/cs/procesni-atributy/) · [Časová základna a reaktivita](/cs/cyklus-a-reaktivita/)

### Jednou popsané zařízení pro web i Home Assistant

Typ komponenty deklaruje své vlastnosti, například stav světla nebo polohu žaluzie. Výběr instance určí, zda se zařízení objeví na webu, v Home Assistant nebo v obou. Takt připraví společná data a povely; integrace HA si může stáhnout katalog přímo z PLC a obnovit entity po změně programu. [Vlastní web na PLC](/cs/web-na-plc/) · [Zařízení v Home Assistantu](/cs/home-assistant-v-praxi/) · [Atributy a přístup k hodnotám PLC](/cs/export-web-a-ha/)

### Od zdrojového kódu k PLC

**Takt → xPRO → Mosaic → Foxtrot.** Překladač Taktu prověří typy a zapojení a vygeneruje zdrojové soubory pro Mosaic. Finální překlad, simulace a nahrání do PLC nadále patří Mosaicu. Takt nenahrazuje IEC 61131‑3: může používat knihovny a symboly IEC a vedle něj může dál běžet kód v ST. [Spolupráce s IEC](/cs/spoluprace-s-iec/)

## Jak pracovat s příručkou

**Praktické návody** vedou krok za krokem od instalace po hotovou aplikaci. **Takt v praxi** vysvětluje, kdy a proč jednotlivé konstrukce použít. **Jazyková reference** a **Nástroje** slouží k dohledání přesných pravidel, příkazů a voleb; ukázky v nich proto bývají jen úryvky.

Syntaktické diagramy se čtou od vstupu vlevo k výstupu vpravo. Bílá zaoblená políčka obsahují doslovný zápis, například `then` nebo čárku. Zelená hranatá políčka pojmenovávají části, které se dosazují podle popisu nebo dalšího diagramu, například `zdroj` a `počet` v zápisu `repeat(zdroj, počet)`. Odbočky ukazují alternativy, průchod mimo políčko jeho vynechání a smyčka opakování. Názvy označené v textu jako kód odpovídají označení v diagramu nebo ukázce.

## Jak číst hlášení TKxxxx

`TK` a čtyři číslice označují konkrétní hlášení překladače Taktu. Číslice samy neříkají, jestli jde o chybu, nebo varování. Překladač vypíše závažnost zvlášť: **chyba** zastaví sestavení, po **varování** může překlad pokračovat.

V příručce je nejprve popsáno, co hlášení vyvolá; za tím následuje v závorce jeho závažnost a klikací kód. Například: číslo `300` se do proměnné typu `byte` nevejde (chyba [TK2004](/cs/diagnostika-taktu/#tk2004)). Po kliknutí najdeš původní znění, vysvětlení a podle potřeby návrh opravy. Kód z výpisu překladače můžeš také zadat do vyhledávání nebo ho najít v [katalogu diagnostik](/cs/diagnostika-taktu/).

## Kam dál

Návody používají stále stejný malý program, takže je můžeš projít popořadě.

| Chci | Kapitola |
| --- | --- |
| Zjistit, jestli to půjde s mým PLC a Mosaicem | [Kompatibilita](/cs/kompatibilita/) |
| Připravit počítač | [Instalace nástrojů](/cs/instalace-nastroju/) |
| Napsat a přeložit první program | [První projekt a překlad](/cs/prvni-projekt/) |
| Spustit ho bez PLC a najít chybu | [Simulátor a hledání chyb](/cs/simulator-a-hledani-chyb/) |
| Nahrát program do PLC | [Příprava a nasazení na PLC](/cs/nasazeni-na-plc/) |
| Ovládat zařízení z prohlížeče | [Vlastní web na PLC](/cs/web-na-plc/) |
| Mít zařízení v Home Assistantu | [Zařízení v Home Assistantu](/cs/home-assistant-v-praxi/) |
| Přidat Takt k hotovému programu v ST | [Takt v existujícím projektu](/cs/takt-v-existujicim-projektu/) |
| Naučit se jazyk | [Takt v praxi](/cs/takt-v-praxi/), pro znalce C# [hlavní rozdíly](/cs/rozdily-od-csharp/) |
| Dohledat pravidlo jazyka | [Jazyková reference](/cs/lexikalni-stavba/), [co jazyk nemá](/cs/omezeni-jazyka/) |
| Dohledat příkaz, volbu nebo nastavení | [Nástroje](/cs/nastroje-a-mosaic/) |
| Vyřešit chybu | [Řešení problémů](/cs/reseni-problemu/), [katalog diagnostik](/cs/diagnostika-taktu/) |
| Pochopit, jak překladač pracuje | [Implementace](/cs/architektura-prekladace/) |

[Slovník](/cs/slovnik/) · [Zkratky](/cs/zkratky-taktu/) · [Formální gramatika](/cs/formalni-gramatika/) · [Strojový index témat](/generated/cs/temata.json)
