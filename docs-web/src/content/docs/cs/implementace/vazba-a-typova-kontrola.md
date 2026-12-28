---
title: Vazba jmen a typová kontrola
slug: cs/vazba-a-typova-kontrola
description: Od deklarací a symbolů po svázaný strom, iniciaci a graf volání.
---

Následující příkaz zavolá funkci s parametry `first` a `second`. Pojmenování argumentů nezamění pořadí jejich vyhodnocení.

```takt verify=full
global int position;

int Next()
{
    position += 1;
    return position;
}

int Pair(int first, int second)
{
    return first * 10 + second;
}

program
{
    void Takt()
    {
        position = 0;
        position = Pair(second: Next(), first: Next());
    }
}
```

Binder přiřadí první `Next()` parametru `second`, druhé parametru `first`. Lowering zachová pořadí zápisu: výsledkem je 21, ne 12. Při použití adresy (např. `ref pole[i]`) záleží nejen na pořadí volání, ale i na okamžiku určení cílového prvku.

## Průchody binderu

1. **Deklarace jednotek a jmenných prostorů.** Sbírají se symboly nejvyšší úrovně včetně typů, funkcí, globálů a konstant. Ověří se `using`. Včasná deklarace konstant a podpisů dovoluje, aby na ně odkazovaly rozměry polí a jiné typy.
2. **Podpisy a členy.** Přeloží se datové typy, aliasy, rozhraní, komponenty a podpisy metod a funkcí. Kontrolují se cykly v datových strukturách a instancích, implementace rozhraní, kořen programu a atributy.
3. **Statické hodnoty a vazby.** Vyhodnotí se hodnoty výčtů, konstant a výchozích argumentů. Svážou se inicializátory struktur, globálů, polí a portů; u členů programu v deklarovaném pořadí. Propojí se deklarované obsluhy událostí.
4. **Těla.** Binder přeloží výrazy a příkazy ve správném rozsahu, ověří přístup k místům, kompatibilitu typů a tok řízení. `BoundConversion` nese rozhodnutí o převodu; vlastní pravidla jsou v `TypeRules.cs`.
5. **Celý program.** Zkontrolují se zveřejněná jména. U programu bez dosavadních chyb se vyhodnotí volání, rekurze a hloubka. Výpočet pro inicializační řetěz P58 má vlastní limit.

### Proč existuje víc než jedna reprezentace grafu

Typový přehled odpovídá na otázku, kterou implementaci *může* volání na daném místě vybrat. Instanční graf může zužovat množinu adresátů podle skutečné statické vazby portů, referencí a rozhraní. Hrana události vyjadřuje synchronní volání obsluhy; změna příznaku `Tasks` je jiný vztah než přímé volání metody. Výsledný graf je užitečný pro kontrolu rekurze i pro zobrazení ve vývojovém nástroji. Mate-li výsledek, porovnej `DependencyBuilder.cs` s testy `DependencyGraphTests.cs` a `UnboundReferenceRecursionTests.cs`; nespoléhej jen na podobnost schématu s běžným objektovým grafem.

### Jména, která vypadají stejně

Takt zachovává velikost písmen. Import IEC má vlastní komparátor s ohýbáním velikosti ASCII písmen; nejde o přejmenování symbolů Taktu ani o pravidla aktuálního locale. Vedle importu existuje další hranice: xPRO assembler nerozlišuje velikost písmen, takže backend musí mapovat odlišná jména Taktu na nekolidující cílová jména. Tyto dvě kontroly mají odlišné účely.

### Kde podniknout změnu

| Otázka | Rozhoduje |
| --- | --- |
| Lze zápis vůbec parsovat? | `Takt.g4`, `AstBuilder` |
| Který symbol jméno označuje? | `SemanticAnalyzer.Lookup.cs`, `IecScope.cs` |
| Je možné hodnotu přečíst, přiřadit nebo předat referencí? | `SemanticAnalyzer.Expressions.cs`, `SemanticAnalyzer.Statements.cs`, `TypeRules.cs` |
| Kam je svázán port a kdy se počáteční stav zapisuje? | `SemanticAnalyzer.Initializers.cs`, poté `IrLowering.cs` a [generování procesů](/cs/implementace-procesu/) |
| Není překročena hloubka nebo nevznikla rekurze? | `Analysis/`, `CheckCalls()`, limity v [paměťovém modelu](/cs/pamet-a-platformy/) |

V testech je dobré odlišit platný program od zápisu, který očekává konkrétní kód a pozici. Samotné nenulové číslo návratu u záporného příkladu nestačí. Kódy a vysvětlení jsou v [diagnostice](/cs/diagnostika-taktu/).
