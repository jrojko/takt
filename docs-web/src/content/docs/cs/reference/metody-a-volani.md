---
title: Metody, funkce a parametry
slug: cs/metody-a-volani
description: Hodnoty, výstupní argumenty, výchozí hodnoty a omezení zásobníku.
---

Metoda je pojmenovaná část kódu patřící programu nebo typu; volná funkce patří souboru nebo jmennému prostoru. Deklarace určuje parametry, které přijímá, a typ případného výsledku. Volání předává argumenty odpovídající těmto parametrům.

```takt verify=full
void ScaleInto(int sample, out int result) { result = sample * 3; }

program
{
    int value = 7;

    void Takt()
    {
        ScaleInto(value, out int triple);
        // triple = 21
    }
}
```

Druhý parametr `result` je v deklaraci označený `out`. Argument `out int triple` vytvoří lokální proměnnou, do které metoda zapíše výsledek.

## Syntaxe

![Deklarace metody](/generated/cs/syntax/methodDecl.svg "Metoda · Deklarace")
![Deklarace volné funkce](/generated/cs/syntax/functionDecl.svg "Volná funkce · Deklarace")
![Seznam parametrů](/generated/cs/syntax/parameters.svg "Parametry deklarace")
![Seznam argumentů](/generated/cs/syntax/arguments.svg "Argumenty volání")
![Argument volání](/generated/cs/syntax/argument.svg "Argument volání")

## Deklarace a volání

Deklarace metody je členem `program` nebo `type`. Takt nepodporuje přetěžování: překladač odmítne dvě deklarace stejného jména ve stejném oboru (chyba [TK1001](/cs/diagnostika-taktu/#tk1001)).

## Typy parametrů a výsledku

Parametr je skalár, výčet, řetězec nebo struktura.

| Deklarace | Co dostane metoda nebo funkce |
| --- | --- |
| `T value` | Kopii hodnoty. |
| `ref T value` | Odkaz na původní místo. |
| `out T value` | Odkaz na místo pro zápis výsledku. |

U `ref` a `out` se typ místa musí shodovat přesně, u řetězce i v kapacitě. Deklarace parametru `in` ani parametr pole, instance nebo rozhraní nejsou povoleny (chyba [TK2008](/cs/diagnostika-taktu/#tk2008)); `in` patří [portům](/cs/typovane-porty-a-io/).

Povinné parametry předcházejí volitelné. Výchozí hodnotu určuje konstantní výraz u hodnotového parametru skalárního, výčtového nebo řetězcového typu.

Návratový typ je `void`, skalár, výčet nebo řetězec; metody rozhraní řetězec nevracejí. Složený výsledek typu struktury lze předat parametrem `out`. Překladač nekontroluje, že volaná metoda cíl `out` skutečně zapíše.

## Poziční a pojmenované argumenty

Poziční argument určuje parametr svým místem v seznamu. Pojmenovaný argument používá jméno z deklarace a může být v jiném pořadí než parametr.

~~~takt verify=full
int Window(int start, int end, int step = 1) { return (end - start) / step; }
program
{
    void Takt()
    {
        int a = Window(10, 30, 2);
        int b = Window(10, end: 30, step: 2);
        int c = Window(
            step: 2,
            end: 30,
            start: 10,
        );
    }
}
~~~

![Poziční a pojmenovaný hodnotový argument](/generated/cs/syntax/valueArgumentDoc.svg "Předání hodnotového argumentu")

| Zápis | Jak se argumenty přiřadí |
| --- | --- |
| `Window(10, 30, 2)` | Podle pořadí parametrů: `start = 10`, `end = 30`, `step = 2`. |
| `Window(10, end: 30, step: 2)` | `start` dostane první argument, zbylé dva se přiřadí podle jména. |
| `Window(step: 2, end: 30, start: 10)` | Všechny se přiřadí podle jména. Výsledek je ve všech třech případech 10. |

Poziční argumenty musí být před pojmenovanými. Po prvním pojmenovaném argumentu proto už nesmí následovat nepojmenovaný zápis jako v `Window(start: 10, 30)`. Jméno musí odpovídat deklaraci včetně velikosti písmen. Jeden parametr nelze zadat dvakrát, ani jednou pozičně a podruhé jménem (chyba [TK4015](/cs/diagnostika-taktu/#tk4015)). Například `Window(10, start: 20, end: 30)` zadává `start` dvakrát.

U metod a funkcí Taktu se `ref` a `out` předávají vždy pozičně a modifikátor musí odpovídat deklaraci (chyba [TK4007](/cs/diagnostika-taktu/#tk4007)). Odlišná pravidla pro [volání IEC](/cs/spoluprace-s-iec/) se na běžná volání Taktu nevztahují.

## Výstupní argumenty `out`

Parametr `out` nepředává kopii hodnoty. Volající mu poskytne místo, do něhož může metoda nebo funkce zapsat výsledek vedle své běžné návratové hodnoty.

~~~takt verify=full
bool TryRead(out int sample) { sample = 21; return true; }
program
{
    bool enabled;
    int accepted;

    void Takt()
    {
        int existing = 0;
        TryRead(out existing);
        TryRead(out int fresh);
        TryRead(out _);

        if (enabled && TryRead(out var value) && value > 0)
            accepted = value;
    }
}
~~~

![Předání cíle nebo deklarace nového lokálu](/generated/cs/syntax/outputArgumentDoc.svg "Výstupní argument out")

| Zápis | Kam se výsledek zapisuje |
| --- | --- |
| `out existing` | Do existujícího zapisovatelného místa, například proměnné nebo prvku pole. |
| `out int fresh` | Do nové lokální proměnné deklarované přímo ve volání. |
| `out var value` | Do nové lokální proměnné; typ se převezme z parametru `out`. V ukázce je to `int`. |
| `out _` | Do dočasného úložiště, pokud `_` není viditelné jméno. Existuje-li zapisovatelná proměnná `_`, je cílem ona. |

Existující cíl musí být zapisovatelný (chyba [TK4016](/cs/diagnostika-taktu/#tk4016)) a musí mít přesně typ parametru, u řetězce včetně kapacity (chyba [TK2001](/cs/diagnostika-taktu/#tk2001)). Nelze například předat `out short` k parametru `out int` jen proto, že hodnotu `short` lze jinak rozšířit na `int`.

Novou proměnnou lze deklarovat v samostatném volání Taktu nebo ve volání, které je podmínkou běžného `if` či součástí řetězce `&&` v této podmínce. Po samostatném volání je nový lokál viditelný do konce obklopujícího bloku. Další argumenty **téhož volání** nové jméno ještě nevidí. Po volání je viditelné v dalších operandech `&&`, v obou větvích `if` i po podmínce až do konce obklopujícího bloku. U `||`, `!`, `?:` nebo v podmínce `while` se tato deklarace nepovoluje (chyba [TK4020](/cs/diagnostika-taktu/#tk4020)). To je omezení deklarace nového lokálu, nikoli předání už existujícího cíle.

:::caution[Vynechané volání není načtená hodnota]
Když je `enabled` nepravdivé, zkrat `&&` přeskočí `TryRead` a nový lokál `value` zůstane na výchozí hodnotě `0`. To není potvrzení, že se nula načetla. Ani u provedeného volání překladač nekontroluje, že metoda do `out` skutečně zapsala. K rozlišení úspěchu slouží v příkladu návratová hodnota `TryRead`.
:::

## Výchozí hodnoty a pořadí

### Který parametr dostane výchozí hodnotu

Výchozí hodnota patří parametru, ne pořadí argumentů. V deklaraci má tvar `typeName Identifier = constantExpression`. Lze ji použít u skaláru (včetně výčtu) či řetězce předaného hodnotou, ne u `ref`, `out` ani struktury (chyba [TK2058](/cs/diagnostika-taktu/#tk2058)). Všechny povinné parametry musí být před volitelnými (chyba [TK2059](/cs/diagnostika-taktu/#tk2059)).

~~~takt verify=full
int Scale(int sample, int gain = 2, int offset = 1)
{
    return sample * gain + offset;
}
program
{
    void Takt()
    {
        int a = Scale(10);              // 21
        int b = Scale(10, offset: 5);   // 25
        int c = Scale(10, 3, 5);        // 35
        int d = Scale(10);              // zase 21
    }
}
~~~

![Deklarace volitelného parametru](/generated/cs/syntax/optionalParameterDoc.svg "Parametr s výchozí hodnotou")

| Zápis | `sample` | `gain` | `offset` |
| --- | --- | --- | --- |
| `Scale(10)` | 10 | výchozí 2 | výchozí 1 |
| `Scale(10, offset: 5)` | 10 | výchozí 2 | 5 |
| `Scale(10, 3, 5)` | 10 | 3 | 5 |

Pozičně lze vynechat jen konec seznamu. Pojmenováním `offset` lze přeskočit volitelný `gain`, ale povinný `sample` musí být vždy zadán (chyba [TK4019](/cs/diagnostika-taktu/#tk4019)). Při volání přes rozhraní se výchozí hodnota bere z deklarace rozhraní; při přímém volání z deklarace konkrétní metody.

Vynechaný argument nikdy nepřebírá hodnotu z předchozího volání. Když generovaný kód používá přednastavený blok parametrů, výchozí hodnotu obnoví i po předčasném návratu. Knihovní volání a předávání argumentů obsluze události blok vyplňují.

### V jakém pořadí se vyhodnotí argumenty

Nejdřív se určí přijímač metody, pak se zachovají účinky argumentů v pořadí zápisu. Jména určují **kam** hodnoty patří, nikoli **kdy** se spočítají.

~~~takt verify=full
int Combine(int first, int last) { return 100 * first + last; }
program
{
    int state = 10;
    int packed;

    int Next() { state++; return state; }

    void Takt()
    {
        packed = Combine(last: Next(), first: Next());
    }
}
~~~

Pokud je před voláním `state = 10`, první `Next()` dá pro `last` hodnotu 11 a druhé pro `first` hodnotu 12. Funkce `Combine` dostane `first = 12` a `last = 11`, takže vrátí 1211.

Překladač smí při ukládání parametrů přeuspořádat čisté argumenty, pokud tím nezmění účinky volání. V `Combine(first: state, last: Next())` se ale stará hodnota `state` zachytí před `Next()`, která ji může změnit. Je-li důležité přesné pořadí několika čistých čtení, například dvou registrů měněných jiným procesem, lze každé čtení provést zvláštním příkazem do lokální proměnné.

<span id="podmíněné-volání"></span>
<span id="výběr-symbolu-conditional"></span>

## Podmíněné volání `[Conditional]`

Atribut `[Conditional(TRACE)]` říká, že se volání metody do sestavení vloží jen tam, kde je aktivní symbol `TRACE`. Rozhoduje stav symbolu **v místě volání**, nikoli v místě deklarace metody. Není to běhová podmínka jako `if`.

~~~takt verify=full
global int lastTrace;

[Conditional(TRACE)]
void Trace(int value) { lastTrace = value; }

program
{
#define TRACE
    [Cycle]
    void DebugStep() { Trace(1); } // Volání se přeloží.

#undef TRACE
    [Cycle]
    void NormalStep() { Trace(2); } // Volání se nevloží.
}
~~~

V ukázce se do `lastTrace` zapíše `1`. Zápis `Trace(2)` se typově zkontroluje, ale ve výsledném kódu se metoda z tohoto místa nezavolá. Atribut přijímá jediný poziční symbol, zde `TRACE` (chyba [TK5007](/cs/diagnostika-taktu/#tk5007)). Symboly ze souboru i z nastavení sestavení popisuje [preprocesor](/cs/preprocesor/).

:::caution[S voláním může zmizet i výpočet argumentů]
Není-li symbol aktivní, za běhu se nevyhodnotí přijímač (ani jeho index) ani argumenty. Platí to i pro [hromadné volání](/cs/hromadne-volani-metod/). Výpočet umístěný před podmíněným voláním se vyhodnotí bez ohledu na stav symbolu.
:::

Atribut lze použít na běžnou metodu nebo volnou funkci s návratem `void`. Nepatří na metodu pojmenovanou `Takt`, jiný automatický procesní vstup ani programovou obsluhu fáze. Nelze jej použít ani na metodu rozhraní nebo její implementaci či na obsluhu události (chyba [TK5002](/cs/diagnostika-taktu/#tk5002)).

## Hloubka volání

Přímá i nepřímá rekurze je zakázaná, a to i přes rozhraní (chyba [TK4009](/cs/diagnostika-taktu/#tk4009)). Výjimkou je [strom instancí](#strom-instancí). Každé běžící vnoření spotřebuje část rozpočtu, včetně adaptéru skupiny a některých funkcí knihoven. Příliš hlubokou strukturu zploštíš tak, že metody vnořených instancí zavoláš z vyšší úrovně. Podrobnosti a rozdíly F2, K a L popisuje [platformní profil](/cs/platformy-plc/). Volání bloků IEC se řídí [jiným předáváním](/cs/spoluprace-s-iec/).

### Strom instancí

Metoda smí volat sebe samu v jiné instanci, pokud volání mezi navázanými instancemi netvoří cyklus. Vazby jsou známé při překladu, takže překladač strom ověří a jeho hloubku započítá do limitu volání:

```takt verify=full
type Zone
{
    ref Zone[] children;
    bool local;
    bool lit;

    void Collect()
    {
        lit = local;
        foreach (ref Zone child in children)
        {
            child.Collect();
            lit = lit | child.lit;
        }
    }
}

program House
{
    Zone house = { children = [&hall, &kitchen] };
    Zone hall = { children = [] };
    Zone kitchen = { children = [] };

    void Takt() { house.Collect(); }
}
```

List má prázdné pole. Uzel, který je svým vlastním potomkem, je chyba, i kdyby volání za běhu omezovala podmínka (chyba [TK4009](/cs/diagnostika-taktu/#tk4009)). Uzel uvedený u dvou rodičů se zavolá dvakrát.

Pro metody `void` nad celou skupinou instancí viz [hromadné volání metod nad polem](/cs/hromadne-volani-metod/), zejména vyhodnocení společných argumentů.

Návod: [hodnota, stav a metoda](/cs/hodnota-stav-a-metoda/).
