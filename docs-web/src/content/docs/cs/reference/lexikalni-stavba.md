---
title: Zápis a jména
slug: cs/lexikalni-stavba
description: Stavba zdrojového souboru, komentáře, zápis seznamů a odkazy k pravidlům jmen.
---

Zdroj Taktu je text v UTF-8 uložený v souboru `.takt`. Projekt může obsahovat více takových souborů. Ukázka zachycuje jeden celý soubor: direktivy `#if` a `#endif` řídí překlad, `using` zpřístupňuje jména, `namespace` seskupuje deklarace a `program` je kořen aplikace.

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
    // Požadavek na topení se přepočítá v každém cyklu.
    int measured;
    bool demand;
    void Takt() { demand = measured < Comfort; }
}
```

## Syntaxe souboru po preprocesoru

![Prvky nejvyšší úrovně v souboru Taktu](/generated/cs/syntax/compilationUnit.svg "Stavba souboru po preprocesoru")

![Druhy deklarací na nejvyšší úrovni](/generated/cs/syntax/declaration.svg "Deklarace na nejvyšší úrovni")

## Preprocesor a řádky s `#`

Překladač před čtením syntaxe vyhodnotí řádkové direktivy. V ukázce proto čte jen jednu deklaraci `Comfort`: pro Foxtrot 2 s hodnotou `22`, pro jiné cíle s hodnotou `21`. Direktiva začíná `#` na řádku, před nímž je nanejvýš odsazení. Direktiva ani vynechaný kód nejsou součástí výše uvedeného diagramu. Zápis a účinky jednotlivých direktiv popisuje [Podmíněný překlad a preprocesor](/cs/preprocesor/).

## Zdrojový text a komentáře

| Zápis | Rozsah komentáře | Příklad |
| --- | --- | --- |
| `//` | Od značky do konce řádku. | `// Zapnout topení` |
| `/* … */` | Od otevírací po první uzavírací značku; může pokračovat přes více řádků a nelze ho vnořit. | `/* mezní hodnota */` |

Komentáře nejsou součástí deklarací ani příkazů. Mohou obsahovat češtinu, stejně jako text [řetězcových literálů](/cs/retezce-kodovani/); pro samotný zápis jazyka se používá ASCII. Mezery, tabulátory a konce řádků oddělují části zápisu. Nový řádek nenahrazuje středník tam, kde ho pravidla vyžadují.

Překladač odmítne neznámý znak (chyba [TK0002](/cs/diagnostika-taktu/#tk0002)), neukončený řetězec (chyba [TK0004](/cs/diagnostika-taktu/#tk0004)) i neukončený blokový komentář (chyba [TK0005](/cs/diagnostika-taktu/#tk0005)).

```takt verify=body expect=TK0005
int value = 2;  /* Chybí konec komentáře
```

## Koncová čárka

V neprázdném seznamu odděleném čárkami může za poslední položkou stát jedna čárka, pokud má seznam jednoznačný syntaktický konec. Zápisy `[10, 20]` a `[10, 20,]` obsahují stejné dvě položky. Pravidlo platí na jednom i na více řádcích a za čárkou může být komentář.

~~~takt verify=body
int[2] limits = [
    10,
    20, // horni mez
];
~~~

Čárka v prázdném seznamu `[,]`, prázdná položka `[10,,20]` i více koncových čárek `[10,,]` jsou syntaktické chyby. Zápisy se seskupeným výrazem `(x)` a s intervalem `lo..hi` žádný seznam položek netvoří.

## Obsah souboru a projektu

Na nejvyšší úrovni mohou stát direktivy `using`, bloky `namespace` a deklarace. Samostatná proměnná `bool ready;` tam nepatří: proměnná je například členem `program`, lokální proměnnou v metodě nebo explicitní globální deklarací `global bool ready;`. Příkazy, jako je přiřazení do `demand`, patří do těla metody nebo funkce.

Všechny zdroje uvedené v projektu tvoří jednu kompilaci; při hledání deklarací nejvyšší úrovně nerozhoduje pořadí souborů.

<span id="syntaxe-identifikátorů"></span>
<span id="identifikátory"></span>
<span id="rezervovaná-a-kontextová-slova"></span>

Na stavbu souboru navazují [klíčová slova a identifikátory](/cs/klicova-slova-a-identifikatory/), [jmenné prostory a hledání jmen](/cs/jmena-a-prostory/) a [kořenový program a konfigurace](/cs/konfigurace-programu/). Vztah diagramů ke gramatice překladače popisuje [Formální gramatika](/cs/formalni-gramatika/).
