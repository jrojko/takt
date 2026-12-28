---
title: Klíčová slova a identifikátory
slug: cs/klicova-slova-a-identifikatory
description: Rezervovaná slova, kontextová slova a pravidla pro vlastní jména v Taktu.
---

Klíčová slova jsou součástí zápisu jazyka; identifikátory jsou vlastní jména proměnných, typů a dalších deklarací. V ukázce je `int` rezervované slovo, ale `State`, `state` a `_total` jsou tři různá jména.

```takt verify=body
int State = 1;
int state = 0;
int _total = State + state;
```

## Syntaxe identifikátorů

![Identifikátor](/generated/cs/syntax/Identifier.svg "Identifikátor")

## Rezervovaná a kontextová slova

| Oblast | Rezervovaná slova |
| --- | --- |
| Deklarace a vazby | `using namespace type interface program enum struct global extern retain in out ref void` |
| Příkazy | `if else do while for foreach break continue return` |
| Pravdivostní literály | `true false` |
| Typy | `bool byte sbyte short ushort int uint float double time string date tod dt word dword` |

Rezervované slovo nelze použít jako vlastní jméno. Například `int int = 10;` není platné: druhý výskyt `int` stojí na místě, kde se očekává identifikátor.

### Kontextová klíčová slova a značky

Kontextové slovo má zvláštní význam jen na určeném místě v zápisu. Jinde může být vlastním jménem: v ukázce `const` uvádí deklaraci konstanty, zatímco `var` je jméno proměnné.

~~~takt verify=body
const int Limit = 10;
int var = Limit;
~~~

| Slova a značky | Kde mají zvláštní význam |
| --- | --- |
| `alias`, `typedef` | [Alias typu nebo místa a deklarace nominálního typu](/cs/vycty-a-aliasy/). |
| `const`, `static`, `assert` | [Deklarace konstanty, `static if` a `static assert`](/cs/konstanty-a-staticke-podminky/). Samotné `assert` zde tvoří součást zápisu `static assert`. |
| `readonly`, `get`, `set` | Modifikátor datového členu a [přístupové bloky vlastnosti](/cs/komponenty-a-porty/). |
| `switch`, `case`, `default`, `nobreak` | [Příkaz `switch`](/cs/prikazy-rizeni/); slovo `switch` také uvádí [výběr hodnoty](/cs/vyrazy-operatori/). |
| `_` | Výchozí rameno [výrazu `switch`](/cs/vyrazy-operatori/) v zápisu `_ => …`. V zápisu [`out _`](/cs/metody-a-volani/#výstupní-argumenty-out) se výsledek zahodí, pokud `_` není viditelné vlastní jméno. |
| `implements` | [Operátor testující statický typ](/cs/vyrazy-operatori/), například `item implements ILight`. |
| `once` | [Jednorázově vykonaný blok](/cs/cyklus-a-reaktivita/). |
| `event`, `emit`, `on` | [Deklarace, vyvolání a odběr uživatelské události](/cs/uzivatelske-udalosti/). Slovo `on` uvádí také následující dva druhy zápisu. |
| `startup`, `cycleStart`, `cycleEnd` | [Programové bloky](/cs/procesni-atributy/) `on startup`, `on cycleStart` a `on cycleEnd`. |
| `after`, `every`, `rising`, `falling`, `changed`, `repeat` | Názvy spouštěčů po `on` v [reaktivním příkazu](/cs/cyklus-a-reaktivita/), např. `on rising(button) …`. Mimo příkaz `on` mohou stejná jména označovat i vestavěná volání. |
| `then`, `triggered`, `until` | [Složení a řízení časové sekvence](/cs/casove-sekvence/). Modifikátor `while` je naproti tomu rezervovaný i mimo sekvenci. |
| `tracked` | Režim sledování zkrácení v deklaraci [`string[N tracked]`](/cs/retezce-kodovani/). |
| `compact`, `json` | Modifikátory [surového řetězcového literálu](/cs/retezce-kodovani/) a [JSON šablony](/cs/json-funkce/). |
| `count` | Část zápisu `count: out proměnná` v [mapování pole při čtení JSON](/cs/json-funkce/). |

### Kontextová jména na místě typu

| Jméno | Zvláštní význam |
| --- | --- |
| `var` | [Odvození typu](/cs/deklarace-a-inicializace/#odvození-typu-var) z inicializátoru nebo z odpovídajícího parametru při [deklaraci `out var jméno`](/cs/metody-a-volani/#výstupní-argumenty-out). |
| `signal` | [Lokální deklarace časového signálu](/cs/casove-sekvence/). |

Viditelný typ nebo alias stejného jména má v obou případech přednost. Vlastní jména mohou zastínit také [vestavěná volání](/cs/vestavene-funkce/), například `clamp`, nebo [časová volání](/cs/casove-sekvence/), například `pulse`; jejich jména sama o sobě nejsou klíčová slova. [Prefixy kódování](/cs/retezce-kodovani/) jako `utf8` mají vlastní pravidlo: zapisují se bez mezery před literálem. Klíčové zápisy rozlišují velká a malá písmena.

## Identifikátory a velikost písmen

První znak je písmeno ASCII nebo podtržítko. Další znaky mohou být i číslice. V zápisu klíčových slov i vlastních jmen záleží na velikosti písmen: `type` je rezervované slovo, kdežto `Type` je identifikátor; `State` a `state` jsou dvě různá jména.

Toto pravidlo platí pro jména Taktu. Odlišné porovnávání [importovaných jmen IEC](/cs/jmena-a-prostory/#jména-z-iec) je pravidlem vyhledávání, nikoli výjimkou v zápisu identifikátoru.
