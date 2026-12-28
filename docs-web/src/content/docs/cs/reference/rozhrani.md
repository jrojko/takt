---
title: Rozhraní a skupiny komponent
slug: cs/rozhrani
description: Statický kontrakt, dynamické volání přes referenci a adaptér skupiny.
---

Rozhraní deklarované pomocí `interface` určuje, které metody a události musí vystavit jeho implementace. Neobsahuje jejich těla ani vlastní stav. `IStop` požaduje metodu `Stop()`; volání přes referenci `device` vykoná implementaci instance `pump`.

~~~takt verify=full
interface IStop
{
    void Stop();
}
~~~

~~~takt verify=fragment
ref IStop device = &pump;
device.Stop();
~~~

## Syntaxe

![Deklarace rozhraní](/generated/cs/syntax/interfaceDecl.svg "Deklarace rozhraní")

![Člen rozhraní](/generated/cs/syntax/interfaceMember.svg "Člen rozhraní")

![Metoda rozhraní](/generated/cs/syntax/interfaceMethod.svg "Metoda rozhraní")

Rozhraní obsahuje metody a deklarace [událostí](/cs/uzivatelske-udalosti/); metody zapisují [parametry](/cs/metody-a-volani/) stejně jako metody typu, ale místo těla mají středník.

## Kontrakt a volání

Rozhraní deklaruje signatury metod a [události](/cs/uzivatelske-udalosti/), nikoli uložená data. `type T : IA, IB { … }` musí **výslovně** deklarovat rozhraní a dodat odpovídající metody (návratový typ, typy i režimy parametrů) a události (návratový typ a posloupnost typů parametrů). Jména parametrů události se mohou lišit. Samotná shoda jmen metod nenahrazuje deklaraci implementace. Překladač odlišuje chybějící metodu (chyba [TK2005](/cs/diagnostika-taktu/#tk2005)) od metody s jiným podpisem (chyba [TK2006](/cs/diagnostika-taktu/#tk2006)). Totéž platí pro chybějící událost (chyba [TK2101](/cs/diagnostika-taktu/#tk2101)) a událost s jiným podpisem (chyba [TK2102](/cs/diagnostika-taktu/#tk2102)).

`IStop` je přípustné přes reference a jejich pole, nikoli jako datová hodnota vytvářená deklarací. Jedna instance v několika skupinách nezíská nové kopie stavu. Při volání přes rozhraní se výchozí hodnoty parametrů řídí jeho deklarací. Stejnou metodu implementující shodné metody dvou různých rozhraní profil xPRO odmítá (chyba [TK9001](/cs/diagnostika-taktu/#tk9001)).

## Test statického typu `implements`

Výraz `implements` zjišťuje při překladu, zda lze z **deklarovaného typu** zaručit dané rozhraní. Nezjišťuje, na jakou konkrétní instanci reference ukazuje.

~~~takt verify=full
interface IStop { void Stop(); }
interface IReset { void Reset(); }

type Pump : IStop, IReset
{
    void Stop() {}
    void Reset() {}
}

program
{
    Pump pump;
    Pump[2] pumps;
    int index;
    ref IStop device = &pump;

    void Takt()
    {
        static assert(Pump implements IReset);
        static assert(implements(pump, IReset));
        static assert(pumps[index++] implements IReset); // index se nezmění
        static assert(device implements IStop);
        static assert(!(device implements IReset));
    }
}
~~~

![Dvě podoby statického testu implementace rozhraní](/generated/cs/syntax/implementsTestDoc.svg "Test statického typu")

| Zápis | Co lze testovat |
| --- | --- |
| `Pump implements IReset` | Jméno typu nebo výraz s hodnotou. Výsledek vychází z typu výrazu; výraz se za běhu ani jednou nevyhodnotí. |
| `implements(pump, IReset)` | Dva poziční argumenty. První je jméno typu nebo cesta k proměnné či datovému členu, například `station.pump`. Není to obecný výraz, takže sem nepatří volání ani indexování. |

V diagramu je `shift` úroveň výrazu, na kterou se infixový test váže; srovnání s ostatními operátory ukazuje [tabulka přednosti](/cs/vyrazy-operatori/#přednost-operátorů). Jméno napravo (nebo druhý argument) musí označovat rozhraní. Nepřípustný tvar argumentu nebo symbol jiného druhu překladač odmítne (chyba [TK2035](/cs/diagnostika-taktu/#tk2035)). Výsledek obou tvarů je konstantní `bool`. Volací tvar `implements(…)` může zastínit vlastní symbol stejného jména; infixový tvar tím není dotčen.

:::caution[Statický typ není typ cílové instance]
`device implements IReset` je v ukázce `false`, přestože `device` ukazuje na `pump` a `Pump` implementuje obě rozhraní. Z deklarace `ref IStop device` vyplývá jen `IStop`. Stejně ani skupinová reference neodhalí typy svých členů.
:::

## Pole jako jediná komponenta

Jednu referenci na rozhraní lze navázat na konkrétní komponentu **nebo na celé pole** komponent implementujících totéž rozhraní. `single` a `group` níže mají obě typ `ref ILight`; výrazy `single.Off()` a `group.Off()` se proto zapisují stejně.

~~~takt verify=full
interface ILight
{
    void Off();
    [Aggregate(any)] bool IsOn();
    [Aggregate(sum)] int Power();
}

type Light : ILight
{
    bool running;
    int watts;
    void Off() { running = false; }
    bool IsOn() { return running; }
    int Power() { return running ? watts : 0; }
}

program
{
    Light lamp = { running = true, watts = 5 };
    Light[3] lamps = [
        { running = false, watts = 12 },
        { running = true, watts = 17 },
        { running = true, watts = 23 }
    ];

    ref ILight single = &lamp;
    ref ILight group = &lamps;
    bool groupOn;
    int groupPower;

    void Takt()
    {
        groupOn = group.IsOn();     // true při prvním volání
        groupPower = group.Power(); // 40 při prvním volání
        single.Off();              // Vypne lamp.
        group.Off();               // Vypne všechny prvky lamps.
    }
}
~~~

### Skupinový adaptér

**Skupinový adaptér** je implementace rozhraní, kterou překladač vytvoří při vazbě jedné reference na celé pole. Nejprve se tedy voláním přes `group` vybere metoda adaptéru a teprve ta volá skutečné metody jednotlivých komponent. Adaptér pracuje přímo s navázaným polem: nekopíruje komponenty, nevytváří druhé pole a neukládá souhrnný stav.

| Vazba v ukázce | Co se stane při volání |
| --- | --- |
| `single = &lamp` | `single.Off()` zavolá přímo implementaci `Off()` u instance `lamp`. |
| `group = &lamps` | `group.Off()` přes adaptér zavolá `lamps[0].Off()`, `lamps[1].Off()` a `lamps[2].Off()`, v tomto pořadí. |
| `group = &lamps` | `group.IsOn()` přes adaptér přečte `lamps[0].IsOn()` → `false`, pak `lamps[1].IsOn()` → `true`. Díky `any` už `lamps[2].IsOn()` nezavolá. |

Stejným způsobem se navazuje celé pole referencí. V následujícím zápisu může `members` obsahovat dva různé typy světel, pokud oba implementují `ILight`. Je to **pole referencí**, zatímco `room` je pořád **jedna reference**:

~~~takt verify=fragment
ref ILight[] members = [&lamp, &led];
ref ILight room = &members;
~~~

Složení lze opakovat: prvkem referenčního pole může být i reference na jinou skupinu. Vnořená skupina se zpracuje na místě svého prvku. Skupina není množina: stejná instance uvedená dvakrát dostane při úplném průchodu dvě volání. Adaptér přidává další úroveň volání; pokud skupina přes své členy znovu zavolá sama sebe, jde o rekurzi (chyba [TK4009](/cs/diagnostika-taktu/#tk4009)).

[Přímé hromadné volání](/cs/hromadne-volani-metod/) jako `lamps.Off()` žádný adaptér nepotřebuje. Rozdíl je v tom, že adaptér umožňuje zapojit **celou skupinu do místa, které očekává jedinou referenci**, například do portu ovladače světel. Pravidla zápisu shrnuje oddíl [Jedna reference na rozhraní a pole referencí](/cs/reference/#jedna-reference-na-rozhraní-a-pole-referencí).

### Návratové hodnoty skupinové implementace `[Aggregate]`

U metody `void Off()` adaptér zavolá všechny členy; žádný výsledek neskládá. U hodnotové metody určuje atribut `[Aggregate(…)]` v **deklaraci metody rozhraní**, jak má adaptér z výsledků členů získat jedinou hodnotu. Na samotnou implementaci u jednotlivého světla atribut nemá vliv.

~~~takt verify=fragment
bool lampOn = single.IsOn(); // Výsledek jediného světla.
bool roomOn = group.IsOn();  // Alespoň jedno světlo svítí.
int watts = group.Power();  // Součet příkonů všech světel.
~~~

![Atribut Aggregate a povolené redukce](/generated/cs/syntax/aggregateAttributeDoc.svg "Atribut Aggregate na metodě rozhraní")

| Atribut | Návratový typ metody | Výsledek pro skupinu | Prázdná skupina |
| --- | --- | --- | --- |
| `[Aggregate(any)]` | `bool` | `true`, pokud alespoň jeden člen vrátí `true`. | `false` |
| `[Aggregate(all)]` | `bool` | `true`, pokud všichni členové vrátí `true`. | `true` |
| `[Aggregate(sum)]` | `int`, `uint`, `float`, `double` | Součet hodnot v pořadí průchodu. | `0` daného typu |
| `[Aggregate(min)]` | `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `float`, `double` | Nejmenší hodnota. | Nepřípustná. |
| `[Aggregate(max)]` | `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `float`, `double` | Největší hodnota. | Nepřípustná. |

Význam redukcí odpovídá [přímé agregaci](/cs/agregace-a-hromadne-operace/). Například `group.IsOn()` při vazbě na `lamps` odpovídá `any(lamps.IsOn())`. Rozdíl je v umístění rozhodnutí: u adaptéru je `any` součástí kontraktu rozhraní, nikoli místa volání.

:::caution[any a all nemusejí zavolat všechny členy]
`any` skončí u prvního `true`, `all` u prvního `false`. Mají-li se všechny komponenty aktualizovat bez ohledu na výsledek, odděluje se změna stavu do metody `void` a zjištění souhrnného stavu do hodnotové metody.
:::

Atribut nelze použít na metodu `void` ani s jinou redukcí ani s neodpovídajícím návratovým typem (chyba [TK2103](/cs/diagnostika-taktu/#tk2103)). Při vazbě na skupinu musí mít svůj atribut **každá** hodnotová metoda daného rozhraní a žádná metoda nesmí mít parametr `ref` ani `out` (chyba [TK2104](/cs/diagnostika-taktu/#tk2104)). Stačí jedna nevyhovující metoda, i když ji program vůbec nevolá. `min` a `max` znemožní vazbu na prázdnou skupinu (chyba [TK2105](/cs/diagnostika-taktu/#tk2105)).

Úplný scénář s ovladačem a skupinou světel obsahuje [návod pro skupiny zařízení](/cs/skupiny-zarizeni/#předávej-místnost-jako-jediné-osvětlení).
