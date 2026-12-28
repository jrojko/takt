---
title: Atributy, Public a integrace
slug: cs/atributy-a-integrace
description: Rozdíl mezi globální proměnnou a zveřejněným symbolem; běžný export, Teco API a integrace.
---

Globální proměnná není automaticky zveřejněná. `global` deklaruje proměnnou pro kód Taktu; atributy `[Public]`, `[PublicOut]` a `[PublicApi]` nezávisle určují, do kterých katalogů symbolů ji Mosaic může vypsat a jaký směr přístupu má v běžném exportu.

~~~takt verify=full
global int cycleCount;
[Public] global bool request;
[PublicOut] global bool active;
[PublicApi] global int apiCounter;
[Public, PublicApi] global int sharedCounter;

program
{
    void Takt()
    {
        cycleCount++;
        active = request;
        apiCounter = cycleCount;
        sharedCounter = cycleCount;
    }
}
~~~

## `global`, `[Public]`, `[PublicOut]` a `[PublicApi]`

| Zápis z ukázky | Co znamená pro běžný export Mosaicu | Co znamená pro export Teco API |
| --- | --- | --- |
| `global int cycleCount;` | Žádná položka jen na základě `global`. | Žádná položka jen na základě `global`. |
| `[Public] global bool request;` | Jméno `request` v běžném `.pub`, pro čtení i zápis. | Samotný `[Public]` položku nepřidá. |
| `[PublicOut] global bool active;` | Jméno `active` v běžném `.pub`, se směrem ven z programu: klient čte, Takt smí zapisovat. | Samotný `[PublicOut]` položku nepřidá. |
| `[PublicApi] global int apiCounter;` | Samotný `[PublicApi]` položku nepřidá. | Jméno `apiCounter` v `TecoApi.pub`. |
| `[Public, PublicApi] global int sharedCounter;` | Položka `sharedCounter` pro běžný export. | Tatáž hodnota pod jménem `sharedCounter` i v exportu Teco API. |

`global` určuje **deklaraci a úložiště v programu**. `cycleCount` lze používat z různých metod podle pravidel jmenného prostoru, i když se neobjeví v žádném z těchto katalogů. Jde o nezávislou otázku od toho, zda je hodnota remanentní nebo zda ji umí zobrazit ladicí nástroj. Viz [deklarace a inicializace](/cs/deklarace-a-inicializace/).

**Zvenčí** zde znamená „přes rozhraní pracující se zveřejněnými symboly PLC“. Může to být například obrazovka operátora, webová vizualizace PLC nebo jiný klient, který podle katalogu vyhledá hodnotu v PLC. Neznamená to z jiné metody Taktu ani automaticky přístup z internetu. V příkladu může klient zapisovat požadavek `request`; program z něj vypočte a zapíše `active`, klient ale `active` v běžném exportu jen čte.

`[PublicApi]` vybírá **jiný katalog symbolů**, ne silnější verzi `[Public]` ani variantu `[PublicOut]`. Je-li zapnutý odpovídající export v Mosaicu, `[Public, PublicApi]` zpřístupní tutéž hodnotu pod stejným jménem pro oba typy klientů. To samo nezapne komunikaci, neurčuje uživatelská oprávnění a nevytvoří nový koncový bod API.

:::caution[Zveřejnění není řízení přístupu]
`[PublicOut]` popisuje směr v běžném zveřejněném rozhraní, nikoli obecný zákaz změny téže paměti všemi ostatními cestami. Nepřítomnost symbolu v `.pub` zase sama neznamená, že je hodnota nedostupná ladicím nástrojům nebo jiným rozhraním PLC.
:::

### Podobné zápisy, jiný účel

| Zápis | Co řeší |
| --- | --- |
| `extern int ExistingCounter;` | Takt se připojí k již existující globální proměnné IEC. Novou nevytvoří ani ji tímto zápisem nezveřejní. Viz [spolupráce s IEC](/cs/spoluprace-s-iec/#externí-globální-symboly-extern). |
| `in bool request;`, `out bool active;` | Určují způsob, jak komponenta přistupuje k navázaným datům. Samotný port nic nepřidá do katalogu. Viz [typované porty](/cs/typovane-porty-a-io/). |
| `[IecExport] type Counter { … }` | Připraví typ jako funkční blok pro použití z IEC. Není to zveřejnění hodnoty pod jménem v `.pub`. Viz [export funkčního bloku](/cs/spoluprace-s-iec/#export-funkčního-bloku-iecexport). |

## Syntaxe

![Atributy v hranatých závorkách](/generated/cs/syntax/attributes.svg "Atributy v hranatých závorkách")

Zveřejňovací atributy používají [obecný zápis a argumenty atributů](/cs/atributy-taktu/#syntaxe). Název rozlišuje velikost písmen. Neznámé jméno (chyba [TK5001](/cs/diagnostika-taktu/#tk5001)), nepovolený cíl (chyba [TK5002](/cs/diagnostika-taktu/#tk5002)) a neslučitelné atributy jsou různé chyby. Například `[Public, PublicOut]` na stejné deklaraci není platná kombinace (chyba [TK5007](/cs/diagnostika-taktu/#tk5007)); `[Public, PublicApi]` v úvodní ukázce platná je.

<span id="přehled-cílů"></span>
<span id="cesty-a-zrcadla-public"></span>

## Co lze zveřejnit a pod jakým jménem

Podporovanou skalární hodnotu nebo prostý `string[N]` lze zveřejnit jako globál i jako datový člen instance. U zveřejnění celého pole nebo struktury je podporovaným kořenem globál. Nevhodný cíl či nepodporovaný typ hodnoty překladač odmítne (chyba [TK5009](/cs/diagnostika-taktu/#tk5009)).

~~~takt verify=full
type Room { [PublicOut] short temperature = 20; }

program House
{
    Room[2] rooms;
    void Takt() { rooms[1].temperature = 21; }
}
~~~

`temperature` není `global`: každá instance `Room` má vlastní hodnotu. Atribut na členu typu platí pro obě instance a vytvoří samostatné cesty `House.rooms[0].temperature` a `House.rooms[1].temperature`. U globálu v jmenném prostoru je součástí cesty i prostor, například `Home.away`. Velikost písmen ve zveřejněném jménu zůstává, ale při kontrole kolizí se nerozlišuje (chyba [TK5006](/cs/diagnostika-taktu/#tk5006)). Cesta `TaktRevision` je vyhrazená.

### Zveřejnění struktury `[Public]`, `[NotPublic]`

~~~takt verify=full
struct PanelState
{
    bool request;
    [PublicOut] bool active;
    [NotPublic] int internalCount;
}

[Public] global PanelState panel;

program
{
    void Takt()
    {
        panel.active = panel.request;
        panel.internalCount++;
    }
}
~~~

`[Public]` na globálu poskytne výchozí pravidlo pro členy. V ukázce je `panel.request` čitelný i zapisovatelný zvenčí, `panel.active` je pro klienta jen ke čtení a `panel.internalCount` není zveřejněný. `[NotPublic]` člen neodstraní ze struktury: program do něj stále může zapisovat.

### Zveřejnění pole `Names`

| Zápis | Veřejná jména |
| --- | --- |
| `[Public] global int[2] samples;` | Prvky zůstanou v poli: `samples[0]` a `samples[1]`. |
| `[Public("p1", "p2")] global int[2] samples;` | Každý prvek dostane samostatné kořenové jméno: `p1` a `p2`. |
| `[Public("meters", Names = MeterId)] global int[2] samples;` | Jeden kořen `meters` a členy pojmenované podle výčtu `MeterId`, například `meters.Hall` a `meters.Office`. |

Počet jmen musí odpovídat délce pole a u `Names` musí hodnoty členů výčtu odpovídat indexům pole (chyba [TK5007](/cs/diagnostika-taktu/#tk5007)). Jména slouží pro export; zápis `samples[0]` v Taktu se tím nemění.

<span id="zrcadlo-st-a-rozložení-paměti"></span>

## Jak vznikají zveřejněné symboly

Takt vytvoří soubor `<jméno>.public.st` s deklaracemi v jazyce ST pro Mosaic. Například z `[Public] global bool request;` vznikne deklarace s direktivou `{PUBLIC}`. Pro `[PublicOut]` používá Takt `{PUBLIC_OUT}` a pro `[PublicApi]` používá `{PUBLIC_API}`. Mosaic pak při zapnutém exportu doplní katalog jmen a adres: běžný `.pub` nebo `TecoApi.pub`.

Tomuto generovanému ST souboru se v implementaci říká *zrcadlo*. Odráží jména a strukturu deklarací Taktu, **neobsahuje druhou kopii hodnot**. Kód Taktu i klient používají stejné datové místo v PLC. Není potřeba kopírovat `request` z pomocné proměnné ani ručně synchronizovat obě strany.

Je-li jako výstup označena celá struktura, Takt může umístit `{PUBLIC_OUT}` na kořen. Mosaic pak jednotlivé členy přesto vypíše v `.pub` jako `PUB_INOUT`. Směr těchto členů nelze určit jen z jejich řádku v `.pub`; nese jej popis `.pux` V3.

### Rozložení a předávání zveřejněných dat

Zveřejněná struktura na dostatečně určité adrese se může předat přes `ref` bez kopie. Prvek zveřejněného pole s běhovým indexem nelze takto předat; omezení se týkají i některých navazujících dynamických indexů. Veřejný globál s `retain`, sledovaný řetězec v některých zveřejňovaných strukturách či vypočtený zdroj přiřazení do zveřejněné struktury mohou překročit možnosti cílového generátoru (chyba [TK9001](/cs/diagnostika-taktu/#tk9001)).

Volba `"constantOffsets": true` nahrazuje dynamický výpočet offsetů předpokládaným rozložením Mosaicu. Toto rozložení porovná krok `takt mosaic-verify` po překladu Mosaicem mezi `layout.json` a výslednou mapou Mosaicu; TaktAutomation ho spouští sama. Při odchylce se vygenerovaný program nesmí nahrát. Podrobnosti jsou v kapitole [Zveřejnění symbolů a webové přehledy](/cs/exporty-a-webove-prehledy/).

<a id="home-assistant-a-podmíněná-volání"></a>

## Entity Home Assistant

`HaLight` označuje člen–instanci s `bool state` nebo `out bool state`. `HaSwitch`, `HaButton` a `HaBinarySensor` mají logickou hodnotu. `HaSensor` podporuje předepsané celočíselné a reálné hodnoty i prostý řetězec; textová entita přijímá jen `Name` a `Id`. Jedna hodnota nese nanejvýš jeden HA atribut. Pojmenované řetězcové `Name` a `Id` jsou povinné, identifikátor smí použít malá písmena, číslice, `_` a `-`; konsolidace pomlček na podtržítka může odhalit kolizi (chyba [TK5010](/cs/diagnostika-taktu/#tk5010)). Atribut hodnotu také zveřejní. Pro konkrétní postup nastavení integrace viz [praktický návod](/cs/public-a-integrace/).

Jak zpřístupnit stav a ovládání světla nebo žaluzie popisuje [přístup k hodnotám PLC z webu a Home Assistantu](/cs/export-web-a-ha/). Společný zápis a odkazy na další atributy uvádí [přehled atributů Taktu](/cs/atributy-taktu/).
