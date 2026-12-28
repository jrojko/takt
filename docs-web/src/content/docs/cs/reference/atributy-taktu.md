---
title: Atributy Taktu
slug: cs/atributy-taktu
description: Společný zápis a rozcestník atributů podle toho, ke které deklaraci patří.
---

Atribut připojuje pravidlo ke konkrétní **deklaraci**. Například `[PublicOut]` u globální proměnné označuje, že zvenčí se hodnota smí číst, ale ne měnit. Zápis v hranatých závorkách je společný; pro pravidla jednotlivých atributů vede z přehledu odkaz na příslušnou kapitolu.

~~~takt verify=full
[PublicOut] global bool running;
~~~

## Syntaxe

![Atributy v hranatých závorkách](/generated/cs/syntax/attributes.svg "Atributy v hranatých závorkách")

![Zápis jednoho atributu](/generated/cs/syntax/attribute.svg "Zápis jednoho atributu")

![Argumenty atributu](/generated/cs/syntax/attributeArguments.svg "Argumenty atributu")

![Poziční a pojmenovaný argument atributu](/generated/cs/syntax/attributeArgument.svg "Poziční a pojmenovaný argument atributu")

Jméno atributu je citlivé na velikost písmen. Zapisuje se před deklaraci, například `[PublicOut] global bool running;`. Více atributů může mít vlastní závorky nebo být odděleno čárkou uvnitř jedné dvojice. Argument může být poziční, například `[Aggregate(any)]`, nebo pojmenovaný, například `Name = "Running"` u atributu Home Assistant. Platnost cíle, argumentů a kombinací kontroluje překladač. Vlastní atributy nelze deklarovat jako v C#. Jméno kontraktu lze ale použít jako atribut, pokud kontrakt poskytuje [knihovna projektu](/cs/kontrakty-entit/#vlastní-knihovna).

<span id="podmíněné-volání"></span>
<span id="podmíněné-volání-conditional"></span>
<span id="výběr-symbolu-conditional"></span>
<span id="agregace-je-kontrakt-rozhraní"></span>
<span id="výběr-redukce-aggregate"></span>
<span id="redukce-adaptéru-rozhraní-aggregate"></span>

## Který atribut kam patří

| Atributy | Deklarace | Účinek |
| --- | --- | --- |
| `[Conditional(SYMBOL)]` | Volná funkce nebo běžná metoda `void`, nikoli automatický vstup či metoda rozhraní | [Vynechání volání při překladu](/cs/metody-a-volani/#podmíněné-volání) včetně vyhodnocení přijímače a argumentů. |
| `[Aggregate(any)]`, `[Aggregate(all)]`, `[Aggregate(sum)]`, `[Aggregate(min)]`, `[Aggregate(max)]` | Hodnotová metoda **rozhraní** | [Výsledek metody rozhraní při vazbě reference na celé pole](/cs/rozhrani/#návratové-hodnoty-skupinové-implementace-aggregate). |
| `[Cycle]`, `[Phase1]` až `[Phase4]`, `[Every400ms]`, `[Every3200ms]`, `[Every25600ms]`, `[Every204800ms]`, `[Every1638400ms]`, `[Task]`, `[WarmRestart]`, `[ColdRestart]`, `[EndCycle]` | Bezparametrická metoda `void` kořenového programu | [Nativní proces Foxtrotu](/cs/procesni-atributy/). |
| `[Startup]`, `[CycleStart]`, `[CycleEnd]` | Bezparametrická metoda `void` kořenového programu | [Inicializační a cyklické háky](/cs/procesni-atributy/#obálka-p0-a-společný-stav), nikoli samostatné nativní procesy. |
| `[Public]`, `[PublicOut]`, `[PublicApi]` | Podporovaný globál, datový člen nebo člen struktury; složený veřejný kořen má zvláštní pravidla | [Zveřejnění hodnot a směr přístupu](/cs/atributy-a-integrace/). `PublicOut` omezuje zápis zvenčí, ne zápis z programu. |
| `[NotPublic]` | Člen struktury | [Vynechání členu ze zveřejněného zrcadla](/cs/atributy-a-integrace/#zveřejnění-struktury-public-notpublic). |
| `[HaLight(...)]` | Datový člen typu podporované instance | [Zveřejnění entity světla](/cs/atributy-a-integrace/#entity-home-assistant). |
| `[HaSwitch(...)]`, `[HaButton(...)]`, `[HaBinarySensor(...)]`, `[HaSensor(...)]` | Podporovaný globál nebo datový člen | [Zveřejnění entity pro Home Assistant](/cs/atributy-a-integrace/#home-assistant-a-podmíněná-volání). |
| `[Light]`, `[Sensor]`, `[Temperature]` a další kontrakty | Typ komponenty nebo jednotlivá hodnota podle kontraktu | [Druh entity a význam jejích hodnot](/cs/kontrakty-entit/). |
| `[Device]` bez argumentů, `[Entity]`, `[Bind(...)]` | Typ seskupující entity, člen představující entitu nebo člen poskytující její hodnotu či povel | [Zařízení, entity a vazby členů](/cs/kontrakty-entit/#entita-zařízení-a-vazby-členů). |
| `[Expose]`, `[Full]`, `[Split]`, `[Fast]`, `[Slow]` | Zpřístupněná instance nebo hodnota; rychlost čtení lze určit i na členu | [Výběr instancí, rozložení a četnost čtení](/cs/kontrakty-entit/#výběr-instancí-a-hodnot-pro-čtení). |
| `[Input]`, `[InputMark]` | Číselné nebo výčtové pole komponenty a její počitadlo `byte` | [Hodnoty z Home Assistantu](/cs/kontrakty-entit/#hodnoty-z-home-assistantu). |
| `[Checked]` | Metoda, vlastnost, pole, globál, instance nebo typ s povely | [Povel vždy zpracuje a zkontroluje PLC](/cs/kontrakty-entit/#přímé-zápisy-z-webu-a-home-assistantu). |
| `[Device("light")]` s názvem profilu | Deklarace `type` | [Starší zápis s profilem zařízení](/cs/export-web-a-ha/#atributy-typu). |
| `[Status("property")]`, `[Control("property")]`, `[Command("command")]` | Vlastnost, resp. metoda `void` typu s profilem | [Vlastnosti a povely zařízení](/cs/export-web-a-ha/#atributy-typu). |
| `[Web(...)]`, `[HaLight(...)]` a `[HaCover(...)]` na instanci typu s profilem | Instance typu s profilem | [Výběr instance pro web a Home Assistant](/cs/export-web-a-ha/#výběr-instancí). |
| `[JsonName("key")]`, `[JsonFormat("F2")]`, `[JsonIgnore]` | Člen struktury | [Mapování klíče, formát reálného čísla a vynechání v JSON](/cs/json-funkce/); neovlivní veškeré použití členu v Taktu. |
| `[Flags]` | Deklarace výčtu | [Výčet jako kombinovatelné příznaky](/cs/vycty-a-aliasy/). |
| `[IecExport]` | Deklarace typu komponenty | [Výstup komponenty jako IEC funkčního bloku](/cs/spoluprace-s-iec/), nikoli export volné funkce. |

Správné hranaté závorky ještě nestačí. Překladač odmítne neznámé jméno (chyba [TK5001](/cs/diagnostika-taktu/#tk5001)), nepovolený cíl nebo podpis (chyba [TK5002](/cs/diagnostika-taktu/#tk5002)) a také neplatné argumenty, duplicitu či zakázanou kombinaci (chyba [TK5007](/cs/diagnostika-taktu/#tk5007)).
