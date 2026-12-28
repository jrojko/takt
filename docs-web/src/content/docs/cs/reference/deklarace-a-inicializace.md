---
title: Proměnné a inicializace
slug: cs/deklarace-a-inicializace
description: Globály, extern, remanence, lokály, var a počáteční hodnoty.
---

Deklarace proměnné určuje její jméno, typ, dobu života a případně počáteční hodnotu. V ukázce `total` a `threshold` sdílejí všechny cykly programu, zatímco `overLimit` a `allow` vznikají při každém vykonání deklarace v metodě `Takt`.

```takt verify=full
global retain uint total;
global short threshold = 250;

program
{
    void Takt()
    {
        var overLimit = total > (uint)threshold;
        bool allow = !overLimit;
    }
}
```

## Syntaxe

![Globální proměnná global](/generated/cs/syntax/globalDecl.svg "Globální proměnná global")

![Externí proměnná extern](/generated/cs/syntax/externDecl.svg "Externí deklarace IEC symbolu")

![Deklarace lokální proměnné](/generated/cs/syntax/variableStmt.svg "Deklarace lokální proměnné")

![Typ a seznam lokálních proměnných](/generated/cs/syntax/variableInit.svg "Typ a seznam lokálních proměnných")

![Jméno a nepovinný inicializátor](/generated/cs/syntax/variableDeclarator.svg "Jméno a nepovinný inicializátor")

![Tvar inicializátoru](/generated/cs/syntax/initializer.svg "Tvar inicializátoru")

## Více proměnných v jedné deklaraci

~~~takt verify=body
int a = 1, b = 2, c = 3;
int next = c + 1, following = next + 1, spare;
~~~

Typ se zapíše jednou před seznam jmen. Za každým jménem může být vlastní inicializátor; bez něj dostane proměnná výchozí hodnotu typu, v ukázce `spare` dostane `0`. Zápis se chová jako samostatné deklarace zleva doprava. Proto lze při inicializaci `following` použít hodnotu už deklarované proměnné `next`.

Čárkou lze oddělit lokální proměnné, globální proměnné (`global int min = 5, max = 10;`) i datové členy. V rámci seznamu platí stejná pravidla jako pro každé jméno zvlášť, včetně společných modifikátorů a atributů tam, kde je deklarace připouští. Každý lokál `ref` musí mít vlastní cíl. U odvozeného `var` se typ určuje z inicializátoru každého jména zvlášť. Zápisy `extern`, `const` a deklarace portů zůstávají po jednom jménu.

## Druhy úložiště

Globál a datový člen zůstávají mezi cykly PLC, lokál vzniká při každém vykonání deklarace. `extern` označuje už existující úložiště IEC.

| Zápis | Kdy vzniká a kdy se inicializuje |
| --- | --- |
| `global T name = …;` | Úložiště projektu. Výchozí nebo konstantní počáteční hodnota se připraví před prvním cyklem. |
| `global retain T name;` | Remanentní globál v paměti PLC. V profilu xPRO nemá počáteční hodnotu z inicializátoru. |
| `extern T name;` | Odkaz na již existující IEC globál stejného jména a kompatibilního typu; jméno se hledá bez rozlišení velikosti písmen. |
| `T name = …;` uvnitř bloku | Lokál se nastaví při vykonání deklarace z výrazu nebo na výchozí hodnotu. Platí do konce bloku. |
| `var name = …;` uvnitř bloku | Lokál s pevným typem odvozeným z typovaného výrazu. |

Globálně lze deklarovat data (skaláry, výčty, řetězce, struktury a podporovaná pole), nikoli instance komponent. Ty patří do stavu programu nebo typu. IEC globál uvedený v deklaraci `extern` musí existovat (chyba [TK1009](/cs/diagnostika-taktu/#tk1009)). Lokál, konstanta či parametr nesmějí opakovat jméno v témže nebo obklopujícím bloku (chyba [TK1011](/cs/diagnostika-taktu/#tk1011)).

### Stav mezi cykly a životnost lokálu

```takt verify=full
program
{
    int counter;
    void Takt()
    {
        int localCounter = 0;
        counter++;
        localCounter++;
    }
}
```

| Cyklus | `counter` po inkrementaci | `localCounter` po inkrementaci |
| --- | ---: | ---: |
| 1 | 1 | 1 |
| 2 | 2 | 1 |
| 3 | 3 | 1 |

`counter` je datový člen programu a uchovává hodnotu mezi cykly. `localCounter` se inicializuje při každém vykonání deklarace. Uchování hodnoty mezi cykly samo o sobě neznamená remanenci: tu vyjadřuje `retain` a řídí pravidla cílového PLC.

## Remanence v profilu xPRO

Profil xPRO omezuje inicializaci a zveřejnění remanentního úložiště. Při `build` odmítá výslovný inicializátor remanentního skaláru, struktury či pole, výchozí hodnoty členů uvnitř remanentní struktury/pole a zveřejnění `retain` globálu (chyba [TK9001](/cs/diagnostika-taktu/#tk9001)).

| Událost | Hodnota `retain` |
| --- | --- |
| Teplý restart | Zůstane. |
| Studený restart | Vynuluje se. |
| Nahrání programu se změněnými deklaracemi | Nespoléhej na ni. Mosaic může proměnné rozmístit jinak. |
| Výpadek napájení | Na skutečném PLC není ověřeno. |

Chování při restartu bylo ověřené v simulátoru Foxtrotu 2. Na jiných řadách ho nejdřív vyzkoušej. Protože `retain` nemá počáteční hodnotu, rozpoznej první spuštění v programu, například podle hodnoty mimo platný rozsah.

## Inicializátory a odvození

### Inicializace výrazem

Výraz jako `220 + 30` inicializuje hodnotu. Globální nebo členský datový inicializátor musí být konstantní (chyba [TK3007](/cs/diagnostika-taktu/#tk3007)); lokální skalární výraz může záviset na běhu. Bez inicializátoru použije překladač výchozí hodnotu typu.
<span id="inicializace-polí-objektu"></span>

### Inicializátor struktury nebo instance `{ … }`

`{ low = 10, high = 30 }` nastaví jmenované členy [struktury](/cs/struktury/). U instance komponenty slouží navíc k vazbám portů a přepsání počátečních hodnot členů. Inicializátor nesmí uvést neznámý člen (chyba [TK3006](/cs/diagnostika-taktu/#tk3006)) ani tentýž člen dvakrát (chyba [TK3005](/cs/diagnostika-taktu/#tk3005)).
<span id="inicializace-pole"></span>

### Inicializace pole `[ … ]`

`[10, 20, 30]` určí hodnoty [pole](/cs/pole/). Přesný počet musí odpovídat délce; pro víc rozměrů se používají vnořené seznamy. Lokální pole se nastaví znovu při každém vykonání deklarace, ne jen poprvé.
### Odvození typu `var`

`var` odvozuje typ z výrazu se samostatně známým typem, typicky skaláru, výčtu, řetězce nebo podporované struktury. Kontextové `{ … }`, `[ … ]`, pole a reference vyžadují výslovný typ. Pokud je viditelný typ/typový alias jménem `var`, má přednost před odvozováním. Inicializátor bez vlastního typu pro `var` nestačí (chyba [TK2060](/cs/diagnostika-taktu/#tk2060)). Ani z výrazu známého, ale nepodporovaného typu nevznikne lokální hodnota `var` (chyba [TK2061](/cs/diagnostika-taktu/#tk2061)).

Sestavení inicializačního kódu přibližuje [generování xPRO](/cs/generovani-xpro/).
