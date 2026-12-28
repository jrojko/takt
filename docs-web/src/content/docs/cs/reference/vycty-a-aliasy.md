---
title: Výčty, typedef a alias
slug: cs/vycty-a-aliasy
description: Výčty, nominální typy a aliasy typů i statických míst.
---

`enum` vytváří typ s pojmenovanými hodnotami, `typedef` vytváří nový skalární typ nad existující reprezentací a `alias` přidává jméno pro existující typ nebo místo, aniž by vytvářel nový typ či proměnnou.

| Deklarace | Co zavádí | Nová typová identita |
| --- | --- | --- |
| `enum Position : byte { Stop, Up }` | Výčet pojmenovaných hodnot | Ano |
| `typedef float Celsius;` | Nominální skalární typ | Ano |
| `alias RowId = ushort;` | Další jméno typu | Ne |
| `alias second = values[1];` | Další jméno existujícího místa | Ne |

Žádná z těchto deklarací sama nevytváří proměnnou.

<span id="syntaxe"></span>

## Výčty `enum`

```takt verify=full
enum Position : byte { Stop, Up, Down, Preset = 5, Service }

global Position request = Position.Up;
```

![Výčet enum](/generated/cs/syntax/enumDecl.svg "Výčet enum")

Podklad je `sbyte`, `byte`, `short`, `ushort`, `int` nebo `uint`; bez určení se použije `int`. První hodnota bez explicitního přiřazení je 0, každá další je o jednu vyšší než předchozí (`Position.Service` v ukázce je 6). Explicitní hodnota může být konstantní celočíselný výraz nebo hodnota téhož výčtu; uvnitř definice znamená prosté jméno člena podkladové číslo, kvalifikované `Position.Up` typ výčtu. Dopředné odkazy jsou možné, ale nesmějí vytvořit cyklus závislostí (chyba [TK2036](/cs/diagnostika-taktu/#tk2036)).

Přiřazení a porovnání vyžadují hodnoty téhož výčtu. Celé číslo vyžaduje [explicitní převod](/cs/typove-konverze/), například `(Position)n`; ten netestuje, zda výsledku odpovídá pojmenovaný člen. Výchozí hodnota má podkladovou hodnotu nula, i když jí žádný člen nedává jméno. Ve styku s IEC se přenáší podkladová reprezentace.

Při deklaraci výčtu překladač odmítne nepodporovaný podkladový typ (chyba [TK2025](/cs/diagnostika-taktu/#tk2025)), hodnotu mimo jeho rozsah (chyba [TK2026](/cs/diagnostika-taktu/#tk2026)), nepovolený druh inicializátoru (chyba [TK2063](/cs/diagnostika-taktu/#tk2063)) a opakované jméno člena (chyba [TK1001](/cs/diagnostika-taktu/#tk1001)).

### Příznaky `[Flags]`

```takt verify=full
[Flags]
enum Alarm : byte { None = 0, Fire = 1, Door = 2, All = Fire | Door }

program
{
    Alarm active;
    void Takt()
    {
        active.Set(Alarm.Fire);
        if (active.HasAll(Alarm.All))
            active.Clear(Alarm.Door);
    }
}
```

Hodnoty výčtu označeného `[Flags]` lze kombinovat operátory `& | ^ ~`. Například `Alarm.Fire | Alarm.Door` je opět typ `Alarm`. Inverze obrací všechny bity podkladu, i nepojmenované. `active.HasAny(Alarm.Fire | Alarm.Door)` vrátí `true`, pokud platí alespoň jeden z těchto příznaků. `active.HasAll(Alarm.All)` požaduje všechny příznaky v masce. U prázdné masky vrátí první test `false` a druhý `true`. Příkazy `active.Set(...)`, `active.Clear(...)`, `active.Toggle(...)` a přiřazení `|=`, `&=`, `^=` mění zapisovatelný cíl a nevracejí hodnotu. Cíl i původní hodnotu zachytí před vyhodnocením masky.

## Nominální skalární typ `typedef`

```takt verify=full
typedef float Celsius;
typedef float Pascal;

global Celsius temperature = (Celsius)21.5;
global Pascal pressure = (Pascal)101325.0;
```

![Nominální typ typedef](/generated/cs/syntax/nominalTypeDecl.svg "Nominální typ typedef")

`Celsius` a `Pascal` mají stejnou reprezentaci, ale přiřazení, parametry, porty a rozhraní vyžadují shodnou typovou identitu. Proměnnou `pressure` proto nelze přiřadit přímo do `temperature`. [Alias typu](#alias-typu-alias) by naopak identitu původního typu zachoval. Podkladem může být vestavěný číselný skalár, `word` nebo `dword`, včetně transparentního aliasu jednoho z nich. Jiný podklad nelze použít (chyba [TK2062](/cs/diagnostika-taktu/#tk2062)). Převod mezi různými nominálními typy vyžaduje mezikrok přes vestavěný typ. Mezi stejnými nominálními typy je dovolena rovnost; číselné podklady navíc dovolují relační porovnání, součet a rozdíl. Součet a rozdíl zachovávají nominální typ. Při interoperabilitě IEC rozhoduje podklad; `typedef` nepřidává jednotkovou algebru ani kontrolu fyzikálního rozsahu.

<span id="jméno-typu-nebo-místa-alias"></span>

## Alias typu `alias`

Alias typu je druhé jméno pro existující typ. V ukázce mají `selected` a `raw` přesně stejný typ; přiřazení nevyžaduje převod.

```takt verify=full
alias RowId = ushort;

program
{
    RowId selected = 12;
    ushort raw;
    void Takt() { raw = selected; }
}
```

![Společný tvar deklarace aliasu typu nebo místa](/generated/cs/syntax/typeAliasDecl.svg "Alias typu nebo místa")

`RowId[2]` znamená totéž co `ushort[2]`. `alias Label = string[12];` dovolí zapsat `Label[2]` pro dva řetězce. Alias pevného pole už obsahuje jeho tvar. Typový alias patří na nejvyšší úroveň nebo do jmenného prostoru, lze jej použít i před deklarací, nesmí však vzniknout cyklus aliasů (chyba [TK1013](/cs/diagnostika-taktu/#tk1013)).

## Alias místa `alias`

Alias místa označuje stejný cíl jako původní cesta, nikoli kopii hodnoty. Přiřazení do `second` tedy změní přímo `values[1]`.

```takt verify=body
int[2] values = [10, 20];
alias second = values[1];
second = 25; // values[1] je nyní 25
```

Za `=` stojí místo názvu typu cesta k hodnotě. Cesta může vést například k proměnné, členu, prvku pole nebo bitu; index prvku či bitu musí být konstantní. Alias přebírá typ i zapisovatelnost cíle. Zápis pod novým jménem je možný jen tehdy, když lze zapisovat i do původního cíle. Konstantu lze pouze číst. Volání metody ani vypočítávaná vlastnost nejsou statickou cestou.

Alias místa a [reference](/cs/reference/) umožňují pracovat se stejnou hodnotou. Alias je jiné jméno staticky určené cesty; lokální reference může naproti tomu zachytit i běhový index při vykonání deklarace.

Místem může být i bit nebo výřez bitů registru s konstantními mezemi: `alias mode = status[4..7];`. Cesta se vyhodnotí v oboru deklarace aliasu. Lokální alias je dostupný od deklarace; členský alias je soukromé jméno v kódu typu, nikoli člen přístupný jako `instance.Alias`. Cíl musí být platný a staticky určený už při deklaraci aliasu, i když se alias nikde nepoužije (chyba [TK2088](/cs/diagnostika-taktu/#tk2088)).

Jak překladač uchovává typovou identitu, ukazuje [vazba a typová kontrola](/cs/vazba-a-typova-kontrola/).
