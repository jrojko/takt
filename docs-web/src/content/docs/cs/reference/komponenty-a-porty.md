---
title: Komponenty
slug: cs/komponenty-a-porty
description: Typ a instance komponenty, jejich datové členy, vlastnosti, metody a pole instancí.
---

Deklarace `type` je v Taktu obdobou třídy v C#: dává jméno typu a sdružuje jeho **stav a chování**. Deklarace `Channel north` vytváří konkrétní **instanci** typu `Channel`. Kdyby program deklaroval druhou instanci, měla by vlastní `lastSample` a vlastní vazby portů, ale používala by stejnou definici metody `Takt()`.

~~~takt verify=full
type Channel
{
    in int sample;
    out bool alarm;
    readonly int threshold = 50;
    int lastSample;
    bool IsAlarm => alarm;

    void Takt()
    {
        lastSample = sample;
        alarm = lastSample >= threshold;
    }
}

global int northInput;
global bool northAlarm;
global int southInput;
global bool southAlarm;

program
{
    Channel north = {
        sample = northInput,
        alarm = northAlarm,
        threshold = 60,
    }, south = {
        sample = southInput,
        alarm = southAlarm,
        threshold = 45,
    };

    void Takt()
    {
        north.Takt();
        south.Takt();
    }
}
~~~

`north.Takt()` přečte hodnotu `northInput`, uloží ji do datového členu `north.lastSample` a zapíše výsledek porovnání do `northAlarm`. Čtení `north.IsAlarm` vrátí současnou hodnotu výstupního portu.

## Deklarace typu a jeho členy

![Deklarace komponenty](/generated/cs/syntax/typeDecl.svg "Deklarace komponenty")

![Člen deklarace komponenty](/generated/cs/syntax/typeMember.svg "Člen deklarace komponenty")

| Druh členu | Zápis v ukázce | Co představuje |
| --- | --- | --- |
| Datový člen (*field*) | `int lastSample;` | Vlastní uložený stav instance. Může to být i pole nebo vnořená komponenta. |
| Vlastnost (*property*) | `bool IsAlarm => alarm;` | Hodnota dostupná přes `north.IsAlarm`. Při čtení se spustí kód. |
| Metoda | `void Takt() { … }` | Operace nad instancí, zde volaná jako `north.Takt()`. |
| [Typovaný port](/cs/typovane-porty-a-io/) | `in int sample;`, `out bool alarm;` | Místo, kterým instance čte nebo zapisuje hodnotu mimo svůj vlastní stav. Vazbu určuje inicializátor instance. |

Seznam za dvojtečkou uvádí implementovaná [rozhraní](/cs/rozhrani/), nikoli rodičovskou třídu. V těle lze také deklarovat [konstanty a statické kontroly](/cs/konstanty-a-staticke-podminky/), [aliasy](/cs/vycty-a-aliasy/), [události a jejich obsluhy](/cs/uzivatelske-udalosti/) a [obsluhy fází cyklu](/cs/procesni-atributy/).

<span id="stav-vlastnosti-a-inicializace"></span>
<span id="datové-členy-a-vlastnosti-get-set"></span>

## Datové členy

~~~takt verify=members
int lastSample, peak;
int[4] history;
readonly int threshold = 50, minSample = 0;
~~~

![Deklarace datových členů](/generated/cs/syntax/fieldDecl.svg "Deklarace datových členů")

![Jméno a nepovinný inicializátor](/generated/cs/syntax/variableDeclarator.svg "Jméno a nepovinný inicializátor")

Zápis `north.lastSample = 12;` mění uloženou hodnotu instance `north`. Datovým členem může být i [pole](/cs/pole/), například `history`; každá instance má vlastní prvky tohoto pole. Stejně lze jako člena deklarovat [strukturu](/cs/struktury/), další komponentu nebo [importovaný funkční blok IEC](/cs/spoluprace-s-iec/).

Modifikátor `readonly` znamená, že se hodnota zvolí při inicializaci a za běhu ji nelze měnit. Platí pro všechna jména v deklaraci stejně jako případné atributy. V ukázce má `north.threshold` hodnotu `60`; instance bez výslovného nastavení by převzala `50`. Je-li členem pole nebo struktura, zákaz zápisu platí také pro prvek nebo vnitřní člen (chyba [TK3014](/cs/diagnostika-taktu/#tk3014)).

## Vlastnosti `get` a `set`

~~~takt verify=full
type Settings
{
    int limit = 50;

    int Limit
    {
        get => limit;
        set { limit = value < 0 ? 0 : value; }
    }

    bool IsEnabled => limit > 0;
}

program
{
    Settings settings;

    void Takt()
    {
        settings.Limit = -5;
        int actual = settings.Limit; // 0
    }
}
~~~

![Vlastnost komponenty](/generated/cs/syntax/componentPropertyDoc.svg "Vlastnost komponenty")

![Čtecí blok get](/generated/cs/syntax/componentGetterDoc.svg "Čtecí blok get")

![Zapisovací blok set](/generated/cs/syntax/componentSetterDoc.svg "Zapisovací blok set")

| Zápis | Kdy se spouští |
| --- | --- |
| `bool IsEnabled => limit > 0;` | Zkrácený zápis vlastnosti pouze pro čtení. Výraz se vyhodnotí při každém čtení `settings.IsEnabled`. |
| `get => limit;` | Čtení `settings.Limit`. Bloková varianta `get { return limit; }` vrací hodnotu přes `return`. |
| `set { limit = value < 0 ? 0 : value; }` | Zápis `settings.Limit = -5;`. Implicitní parametr `value` má typ vlastnosti. Setter může hodnotu upravit nebo uložit jinam. Výrazová varianta je například `set => limit = value;`. |

Vlastnost má skalární nebo řetězcový typ. Vyžaduje právě jeden `get`; `set` je volitelný a může být uveden i před `get`. Do vlastnosti bez setteru nelze přiřadit (chyba [TK2048](/cs/diagnostika-taktu/#tk2048)). Složené přiřazení a `++` či `--` používají čtení i zápis. Řetězcové `+=` vyžaduje uloženou proměnnou, nikoli vlastnost.

:::caution[Vlastnost není datový člen]
Vlastnost sama nemá adresu. Nelze ji použít jako cíl portu `out` nebo `ref` ani jako adresu argumentu `out` či `ref`. Její přečtenou hodnotu lze použít ve vypočítávané vazbě portu `in`.
:::

## Metody instance

~~~takt verify=fragment
north.Takt();
~~~

![Deklarace metody](/generated/cs/syntax/methodDecl.svg "Metoda · Deklarace")

Uvnitř `Takt()` znamenají neupřesněná jména `lastSample`, `sample` a `alarm` členy té instance, na které se metoda volá. U portu není při čtení ani při zápisu třeba explicitní dereference. Parametry a návratovou hodnotu popisuje kapitola [Metody, funkce a parametry](/cs/metody-a-volani/).

Běžné metody komponent se spouštějí výslovným voláním. Samotné jméno `Takt()` z metody komponenty neudělá vstup do cyklu PLC; automatický vstup podle jména má [kořenový program](/cs/konfigurace-programu/). Zvláštní pravidla má také [export komponenty do IEC](/cs/spoluprace-s-iec/).

<span id="deklarace-a-vazba"></span>
<span id="směr-portu-in-out-ref"></span>
<span id="typované-porty-in-out-a-ref"></span>

Samostatná kapitola [Typované porty a vazby na I/O](/cs/typovane-porty-a-io/) popisuje deklaraci a zapojení portů, včetně vazeb na výraz, proměnnou a I/O Mosaicu.

## Instance a inicializátor

~~~takt verify=fragment
Channel north = { sample = northInput, alarm = northAlarm, threshold = 60 },
        south = { sample = southInput, alarm = southAlarm, threshold = 45 };
~~~

![Deklarace instancí komponenty](/generated/cs/syntax/componentInstanceDoc.svg "Deklarace instancí komponenty")

![Jméno instance a nepovinný inicializátor](/generated/cs/syntax/componentInstanceDeclaratorDoc.svg "Jméno instance a nepovinný inicializátor")

![Inicializátor instance](/generated/cs/syntax/objectInit.svg "Inicializátor instance")

![Položka inicializátoru instance](/generated/cs/syntax/memberInit.svg "Položka inicializátoru")

Jedna deklarace může vytvořit více samostatných instancí stejného typu. `north` a `south` mají vlastní stav a každá má vlastní inicializátor. Pokud typ inicializátor nevyžaduje, lze ho vynechat:

~~~takt verify=full
type Light
{
    bool isOn;
}

program
{
    Light kitchen, livingRoom, bedroom;

    void Takt() { kitchen.isOn = true; }
}
~~~

Inicializátor uvádí vlevo jméno portu nebo datového členu a vpravo jeho vazbu nebo počáteční hodnotu. Pokud má komponenta porty, musí deklarace instance navázat všechny (chyba [TK3001](/cs/diagnostika-taktu/#tk3001)). Ostatní datové členy převezmou hodnoty z deklarace typu, pokud nejsou v inicializátoru výslovně nastavené. Skalární počáteční hodnota datového členu musí být konstantní (chyba [TK3007](/cs/diagnostika-taktu/#tk3007)); vlastnost není položkou inicializátoru (chyba [TK3006](/cs/diagnostika-taktu/#tk3006)). Každý člen lze uvést nanejvýš jednou (chyba [TK3005](/cs/diagnostika-taktu/#tk3005)).

Takt vytváří instance staticky jako členy `program` nebo `type`, nikoli za běhu výrazem `new`. Instance má identitu; přiřazením `south = north;` ji nelze zkopírovat ani nahradit (chyba [TK2014](/cs/diagnostika-taktu/#tk2014)). Typ nemůže přímo ani nepřímo obsahovat instanci sebe sama (chyba [TK2011](/cs/diagnostika-taktu/#tk2011)); to není totéž jako odkaz portem `ref` na existující instanci.

Inicializace nejprve zapojí porty, pak inicializuje vnořené instance a nakonec aplikuje explicitní hodnoty přebíjející výchozí nastavení. Sourozenec použitý ve vazbě (např. `b = { input = a.output }`) musí být deklarován dříve (chyba [TK3009](/cs/diagnostika-taktu/#tk3009)). Ve společné deklaraci proto musí být `a` vlevo od `b`. Porty vnořené instance se zapojují v typu, který ji deklaruje; inicializátor nadřazené instance nemůže nastavovat její členy zvnějšku (chyba [TK2008](/cs/diagnostika-taktu/#tk2008)). Údaj zvenčí lze předat přes port nadřazené komponenty a navázat jej na port vnořené instance. Importovaný IEC funkční blok dostává vstupy při [volání FB](/cs/spoluprace-s-iec/), nikoli tímto inicializátorem.

## Pole instancí

~~~takt verify=fragment
Channel[2] channels = [
    { sample = northInput, alarm = northAlarm },
    { sample = southInput, alarm = southAlarm }
];
~~~

~~~takt verify=fragment
channels[0].Takt();
~~~

![Deklarace jednoho nebo více polí instancí](/generated/cs/syntax/componentArrayDoc.svg "Deklarace jednoho nebo více polí instancí")

![Jméno pole a nepovinný inicializátor](/generated/cs/syntax/componentArrayDeclaratorDoc.svg "Jméno pole a nepovinný inicializátor")

![Inicializátor pole instancí](/generated/cs/syntax/componentArrayInitDoc.svg "Inicializátor pole instancí")

Každé deklarované pole typu `Channel[2]` obsahuje dvě samostatné instance. `channels[0].lastSample` a `channels[1].lastSample` jsou různá datová místa. Pole instancí je jednorozměrné, indexuje se od nuly a má konstantní délku. Je-li uveden seznam inicializátorů, na každý prvek připadá právě jeden (chyba [TK3008](/cs/diagnostika-taktu/#tk3008)). Bez seznamu lze deklarovat pole jen tehdy, když typ nevyžaduje zapojení portů.

Naproti tomu `ref Channel[2] channels;` je port k **již existujícím** instancím. Na jednotlivém prvku lze volat metodu; [hromadné volání](/cs/hromadne-volani-metod/) umožňuje zavolat metodu typu `void` na všech prvcích.

Praktická ukázka: [Zapojení komponenty od simulátoru k I/O](/cs/zapojeni-komponenty/) a [řízení osvětlení domu](/cs/rizeni-osvetleni-domu/).
