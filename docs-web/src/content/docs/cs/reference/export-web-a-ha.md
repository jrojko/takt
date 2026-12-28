---
title: Přístup k hodnotám PLC z webu a Home Assistantu
slug: cs/export-web-a-ha
description: Jak vybrat vlastnosti, povely a instance pro web a Home Assistant a jak si oba klienti čtou stav z PLC.
---

Webová stránka na Foxtrotu i Home Assistant mají u světla zobrazit, zda svítí, a umožnit ho zapnout. Skutečný stav zná program v PLC. Obě rozhraní jej proto čtou z PLC. Když uživatel stiskne tlačítko, rozhraní pošle požadavek a program v PLC rozhodne, jak jej provede. Web a Home Assistant spolu přímo nekomunikují.

V novém projektu popisují světlo [kontrakty entit](/cs/kontrakty-entit/): `[Light]` určuje, co světlo umí, a `[Expose]` vybírá konkrétní instanci. Tato kapitola vysvětluje **starší zápis s profily**, se kterým se lze setkat například v projektu `ExportPilot`.

| Účel | Kontrakt | Profil |
|---|---|---|
| Popsat světlo | `[Light]` | `[Device("light")]` |
| Zpřístupnit stav i ovládání | Vlastnost `IsOn` nebo vazba `[Bind("IsOn")]` | `[Control("on")]` |
| Vybrat instanci | `[Expose]` | `[Web]` pro web, `[HaLight]` pro Home Assistant |

V obou případech Takt připraví místo v paměti PLC, obsluhu požadavků a soubory, podle kterých si klienti hodnoty najdou. Takt negeneruje vzhled webové stránky a PLC neposílá stav samo od sebe.

V ukázce je `On` vlastnost Taktu. Jméno `"on"` jí přiřazuje význam „světlo je zapnuté“, podle kterého ji poznají obě rozhraní. `[Web]` a `[HaLight]` pak vybírají konkrétní světlo `kitchen`.

~~~takt verify=full
[Device("light")]
type Light
{
    bool state;

    [Control("on")]
    bool On { get => state; set => state = value; }
}

program House
{
    [Web, HaLight(Name = "Kitchen", Id = "kitchen")]
    Light kitchen;
}
~~~

## Atributy typu

**Profil zařízení** je sada jmen vlastností a povelů s předem daným významem a typem. `[Device("light")]` vybírá profil světla. Překladač podle něj například zkontroluje, že typ má zapisovatelnou vlastnost `on` typu `bool`. Název vlastnosti ve zdrojovém kódu může být jiný; v úvodní ukázce je to `On`.

Atributy používají [obecný zápis atributů Taktu](/cs/atributy-taktu/). U profilu první argument atributu `[Device("light")]` vybírá profil, u `[Status]`, `[Control]` a `[Command]` jméno z profilu. Další argumenty se zapisují jménem. **Samotné `[Device]` bez argumentu má jiný význam:** seskupuje entity popsané kontrakty a žádný profil nevybírá.

| Zápis | Kam patří | Co umožní |
| --- | --- | --- |
| `[Device("light")]` | Deklarace `type` | Určí, která jména a typy vlastností a povelů zařízení používá. |
| `[Status("position")]` | Vlastnost s getterem | Zpřístupní čtení hodnoty. Například `Position` vrací skutečnou polohu žaluzie. |
| `[Control("on")]` | Vlastnost s getterem i setterem | Zpřístupní čtení i požadavek na změnu. Getter poskytne hodnotu ke čtení; po přijetí požadavku PLC zavolá setter. |
| `[Command("set_position")]` | Metoda `void` s hodnotovými parametry | Zpřístupní akci. Parametry metody jsou argumenty povelu. Samotný povel neposkytuje stav ke čtení. |

Ovládání žaluzie ilustruje rozdíl mezi stavem a požadavkem: `Position` vrací polohu, které žaluzie skutečně dosáhla. Povel `set_position` může jen nastavit cíl. Dokud pohon cíle nedosáhne, čtená poloha se od požadované liší.

| Volitelný argument | Kde | Význam |
| --- | --- | --- |
| `Min = 1, Max = 100` | `[Status]` nebo `[Control]` | Rozsah hodnoty pro rozhraní; u zápisu přes `[Control]` ho PLC kontroluje před zavoláním setteru. |
| `Unit = "%"` | `[Status]` nebo `[Control]` | Text jednotky pro zobrazení. U `bool` se jednotka neuvádí. |
| `Strategy = "split"` | `[Device]` | Přepíše projektovou volbu, zda se pro čtení připraví celý blok instance (`full`), nebo jen vybrané hodnoty (`split`). |
| `Segment = "slow"` | `[Device]`, `[Status]` nebo `[Control]` | Vybere skupinu hodnot čtenou jako jeden blok. Její jméno a periodu určuje [konfigurace projektu](/cs/export-rozlozeni-a-konfigurace/#konfigurace-projektu). |

Meze jsou číselné literály v rozsahu typu vlastnosti. Překladač odmítne mez mimo typ, zlomek u celočíselné vlastnosti nebo `Min` větší než `Max` (chyba [TK5015](/cs/diagnostika-taktu/#tk5015)).

### Profily zařízení

| Profil | Jméno | Zápis na členu a význam |
| --- | --- | --- |
| `light` | `on` | Povinná vlastnost `bool` s `[Control]`. Zapnuto nebo vypnuto. |
| `light` | `brightness` | Volitelná celočíselná vlastnost s `[Control]`. Přidává regulaci jasu. |
| `cover` | `position` | Povinná číselná vlastnost s `[Status]` nebo `[Control]`. Horní mez znamená otevřeno. |
| `cover` | `tilt` | Volitelná číselná vlastnost s `[Status]` nebo `[Control]`. Natočení lamel. |
| `cover` | `open`, `close`, `stop` | Volitelné povely bez parametrů. |
| `cover` | `set_position(position[, tilt])` | Volitelný povel s číselnou polohou a případně číselným natočením. Meze přebírá z odpovídajících vlastností. |

Překladač odmítne neznámý profil nebo chybějící povinnou vlastnost či povel (chyba [TK5013](/cs/diagnostika-taktu/#tk5013)). Odmítne i jméno vlastnosti nebo povelu mimo profil, duplicitní vlastnost, nesprávný typ, chybějící setter u `[Control]`, `[Status]` místo povinného `[Control]`, jednotku u `bool` nebo metodu s nepovolenou signaturou (chyba [TK5014](/cs/diagnostika-taktu/#tk5014)).

## Výběr instancí

Samotná deklarace profilu žádnou instanci nezpřístupní. Díky tomu lze stejným typem popsat všechna světla a vybrat třeba jen jedno pro web a dvě pro Home Assistant. **Entita** je položka v Home Assistant, přes kterou se konkrétní světlo nebo žaluzie zobrazuje a ovládá.

| Zápis | Výsledek |
| --- | --- |
| `[Web]` | Instanci typu s profilem může použít web. Jejím výchozím webovým ID je cesta instance v programu. |
| `[Web(Name = "Garden", Id = "garden", Segment = "slow")]` | Určí zobrazované jméno, ID používané webovou stránkou a skupinu hodnot, ve které se instance čte. |
| `[HaLight(Name = "Kitchen", Id = "kitchen")]` | Z instance s profilem `light` integrace vytvoří entitu světla. |
| `[HaCover(Name = "Blinds", Id = "blinds", DeviceClass = "blind")]` | Z instance s profilem `cover` integrace vytvoří entitu krytu; `DeviceClass` ji v HA označí jako žaluzii. |

~~~takt verify=fragment
[Web, HaLight(Name = "Kitchen", Id = "kitchen")] Light kitchen;
[Web(Name = "Garden")] Light garden;
Light pantry;
~~~

Světlo `kitchen` je dostupné v obou rozhraních, `garden` jen na webu a `pantry` v žádném. Web a Home Assistant čtou pro kuchyň stejná data. Každý posílá vlastní požadavky na změnu; není třeba synchronizovat dvě kopie stavu. `[Public]` k tomu není potřeba. `[HaLight]` bez `[Device]` zůstává [starším zápisem s vazbou na `bool state`](/cs/atributy-a-integrace/#home-assistant-a-podmíněná-volání).

`[Web]` lze použít i na vnořené komponentě nebo pevném poli. Například `[Web] Blind[4] blinds;` zpřístupní každý prvek samostatně a jako jeho webové ID použije cestu s indexem. Výslovné `Id` u pole, shodná webová ID nebo `[Web]` na typu bez `[Device]` překladač odmítne (chyba [TK5016](/cs/diagnostika-taktu/#tk5016)). Odmítne i shodná ID entit včetně starších entit HA (chyba [TK5010](/cs/diagnostika-taktu/#tk5010)) a atribut HA na nevhodném cíli, například na celém poli (chyba [TK5011](/cs/diagnostika-taktu/#tk5011)).

`Segment` lze zadat také u `[HaLight]` a `[HaCover]`. Pokud jej u jedné instance mají atribut pro web i atribut pro HA, jejich hodnoty se musí shodovat (chyba [TK5016](/cs/diagnostika-taktu/#tk5016)). Výběr segmentu má pořadí **vlastnost → instance → typ → první segment projektu**. Překladač odmítne neznámé jméno segmentu (chyba [TK5017](/cs/diagnostika-taktu/#tk5017)). V režimu `full` nelze jednu vlastnost z bloku instance přesunout zvlášť (chyba [TK5014](/cs/diagnostika-taktu/#tk5014)).

## Jak se hodnoty dostanou na obrazovku

Webová stránka žádá o hodnoty webserver Foxtrotu. Integrace Home Assistant čte příslušný rozsah paměti PLC protokolem EPSNET. Adresy oběma dodává překladač v souborech vytvořených při sestavení; v programu ani na stránce se nemusejí psát ručně.

Požadavek na změnu jde do vyhrazeného místa v PLC. Obsluha v PLC ho zkontroluje a zavolá setter nebo metodu komponenty. Uživatelské rozhraní pak znovu přečte aktuální stav. Tato cesta usměrňuje zápisy podporovaných klientů; nechrání celou paměť PLC před jiným klientem s přístupem k jeho komunikačním rozhraním.

Postup od programu k fungujícímu ovládání ukazuje [návod v praxi](/cs/spolecny-export-v-praxi/). Navazující kapitoly vysvětlují [kde hodnoty v PLC leží](/cs/export-rozlozeni-a-konfigurace/) a [jak se předává a potvrzuje povel](/cs/export-povely-a-klienti/).
