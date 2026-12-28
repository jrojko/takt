---
title: Kontrakty entit
slug: cs/kontrakty-entit
description: Jak deklarovat entity, připojit knihovnu kontraktů a zobrazit výsledek ve Web Designeru.
---

V domě může být několik stejných světel, ale na webu a v Home Assistantu má být vidět jen to v kuchyni. Uživatel potřebuje zjistit, zda svítí, a mít možnost ho zapnout nebo vypnout. Nepotřebuje znát jméno proměnné, která v PLC řídí relé.

Takové samostatně ovladatelné světlo je **entita**. Její **kontrakt** určuje, které hodnoty lze číst a které povely má světlo přijímat. Atribut `[Light]` přiřazuje kontrakt typu komponenty. Teprve `[Expose]` určuje, která konkrétní instance se má zpřístupnit.

~~~takt verify=full
[Light]
type RelayLight
{
    bool relay;
    bool IsOn { get => relay; set => relay = value; }
}

program P
{
    [Expose("kitchen", Name = "Kitchen light"), Split]
    RelayLight kitchen;
    RelayLight workshop;

    void Takt() { }
}
~~~

Obě instance mají stejnou vlastnost `IsOn`. Klienti ale vidí jen `kitchen` pod názvem „Kitchen light“. Getter vrací stav relé. Povel `TurnOn` předá setteru `true`, `TurnOff` předá `false`. Samostatné metody pro tyto povely proto nejsou potřeba. Pokud by setter měnil jen požadovaný stav, skutečný stav by nadále určoval getter.

## Entita, zařízení a vazby členů

Jedna komponenta může poskytovat několik entit. Například termostat řídí teplotu a současně může nabízet samostatné měření vlhkosti. **Zařízení** tyto entity v Home Assistantu sdružuje. Každá entita má vlastní kontrakt; k rozlišení entit uvnitř jedné instance používá překladač jejich **klíče**.

Jméno členu může přímo odpovídat jménu v kontraktu, jako `IsOn` v ukázce. Liší-li se, atribut `[Bind]` přiřadí členu odpovídající položku kontraktu.

| Zápis | Význam |
|---|---|
| `[Device]` | Na typu seskupí entity zpřístupněné instance pod jedno zařízení. Nevybírá profil ani nezpřístupní instanci. |
| `[Cover]`, `[Light]` | Na typu určí složenou entitu s více hodnotami či povely. Hlavní entita má klíč `main`; poziční text určí klíč další entity. |
| `[Sensor]`, `[Temperature]`, `[Number]`, `[Button]` | Vytvoří entitu z označené hodnoty nebo metody. Výchozí klíč tvoří jméno členu. |
| `[Bind("Position")]` | Člen poskytne položku `Position` hlavní entity. `[Bind("vent.Percentage")]` odkazuje na položku `Percentage` entity s klíčem `vent`. |
| `[Entity]` | Na členu typu komponenty převezme hlavní entitu vnořené komponenty. Konkrétní kontrakt, například `[Light]` místo `[Entity]`, vybere jedinou odpovídající entitu vnořeného typu. |

U kontraktu `Sensor` určuje typ hodnoty variantu senzoru. `bool` vybírá binární senzor. Číslo, řetězec a výčet mají vlastní varianty. Meze `Min`, `Max` a krok `Step` patří k jednoduchému číselnému kontraktu nebo do `[Bind]` u členu složené entity. Meze z deklarace mohou zúžit rozsah daný kontraktem. Zapisovatelná hodnota navíc respektuje rozsah svého typu Taktu.

## Výběr instancí a hodnot pro čtení

| Zápis | Význam |
|---|---|
| `[Expose]` | Zpřístupní instanci v programu, samostatnou hodnotu s kontraktem nebo skupinu referencí v programu. |
| `[Full]`, `[Split]` | Spolu s `[Expose]` určují, zda se čte blok celé instance, nebo oddělené hodnoty. Bez atributu platí [nastavení projektu](/cs/export-rozlozeni-a-konfigurace/). |
| `[Fast]`, `[Slow]` | Vyberou skupinu hodnot `fast` nebo `slow`. Volba u členu má přednost před volbou u instance. |

`[Expose("kitchen")]` a `[Expose(Id = "kitchen")]` zapisují stejný identifikátor. Bez argumentu se použije plná cesta v programu. `Name` určuje zobrazovaný název, `Area` umístění a prvky pole mají v identifikátoru index. Jeden výslovný identifikátor lze uvést na deklaraci jediné proměnné.

## Hodnoty z Home Assistantu

Hodnoty, jejichž zdrojem je Home Assistant, zapisuje integrace do PLC po blocích. Pole označená `[Input]` a počitadlo `[InputMark]` leží v paměti za sebou, takže celý blok dorazí jedním zápisem mezi dvěma cykly.

| Zápis | Význam |
|---|---|
| `[Input]` | Číselné nebo výčtové pole komponenty. Přijímá `Name`, `Description`, `DeviceClass`, `Unit`, `Min`, `Max` a `Step`. |
| `[InputMark]` | Jediné pole `byte` téhož typu. Integrace ho změní při každém zápisu, program z něj pozná čerstvá data. |

Blok zapisuje akce `takt.write_block` se jménem instance z `[Expose]` a všemi hodnotami. Při chybějící, neznámé nebo nepovolené hodnotě se nezapíše nic. Rozsah kontroluje integrace, ne PLC. Web hodnoty čte jako senzory, v Home Assistantu pro ně entity nevznikají. Blok má nejvýš 246 bajtů a instance nemůže mít `[Full]`.

## Přímé zápisy z webu a Home Assistantu

Povel, který jen přiřazuje konstanty nebo parametry, zapíše web i integrace rovnou do proměnné. Schránku nepoužije. Rozhoduje překladač podle těla metody nebo setteru. Více přiřazení projde, jen když proměnné leží v paměti těsně za sebou.

| Tělo povelu | Cesta povelu |
|---|---|
| `command = Cmd.Up;` | Přímý zápis. |
| `setPoint = position; command = Cmd.SetPosition;` | Přímý zápis, když jsou obě pole vedle sebe. |
| Výpočet, podmínka, volání nebo index známý až za běhu | Schránka povelů. |
| Cokoli s atributem `[Checked]` | Schránka povelů. |

`[Checked]` nemá argumenty a patří na člen, instanci nebo celý typ. U přímého zápisu kontroluje rozsah jen klient, proto atribut použijte tam, kde má hodnotu hlídat PLC. Cestu každého povelu i důvod uvádí výpis exportu.

Přímý povel nemá v PLC žádný kód navíc. Klient před zápisem ověří, že PLC běží a má program, ke kterému patří jeho adresy. Když adresa cíle po překladu Mosaicem chybí, například u výstupu bez `{PUBLIC}`, sestavení skončí chybou.

## Společné povely skupiny

Zhasnout světla v celém domě lze jediným požadavkem. Skupinu tvoří pole referencí v kořenovém programu. Cíle referencí musí být známé při překladu a každá odkazovaná instance musí být sama zpřístupněná pomocí `[Expose]`.

~~~takt verify=full
interface ILighting { void Reset(); }

[Light]
type RelayLight : ILighting
{
    [Bind("IsOn")] bool relay;
    void Reset() { relay = false; }
}

program House
{
    [Expose, Split] RelayLight kitchen;
    [Expose, Split] RelayLight garden;

    [Expose("allLights")]
    ref ILighting[] lights = [&kitchen, &garden];

    void Takt() { }
}
~~~

Skupina `allLights` nabízí dva povely: `TurnOn` a `TurnOff`. Určuje je kontrakt světla, nikoli výčet metod rozhraní `ILighting`. Samotná přítomnost metody `Reset` v rozhraní z ní povel neudělá. Při jednom požadavku `TurnOff` provede PLC po kontrole argumentů zápis nejprve pro `kitchen` a pak pro `garden`. Opakovanou referenci zpracuje při každém výskytu.

Povel je společný, mají-li všichni členové stejný identifikátor kontraktu, klíč entity a jméno povelu. Argument musí vyhovovat všem členům. Například z mezí 10 až 30 a 15 až 35 vznikne rozsah 15 až 30. U výběru z možností zůstanou jen společné kódy, u řetězce rozhoduje nejmenší kapacita. Je-li průnik rozsahů nebo možností prázdný, skupina daný povel nenabízí.

## Vlastní knihovna

Projekt `ContractDemo.taktproj` používá dvě knihovny: `WaterTank.contract.json` pro nádrž a `Message.contract.json` pro textovou zprávu. Pole `contracts` přijímá cesty k souborům `*.contract.json` nebo adresářům s knihovnami. Cesty se vyhodnocují vůči projektovému souboru.

~~~json source=examples/contracts/ContractDemo.taktproj
~~~

~~~takt source=examples/contracts/ContractDemo.takt region=tank
~~~

Překladač čte definice v UTF-8. Definice obsahuje `schemaVersion: 1`, jedinečné `id`, jméno atributu `attribute` a alespoň jednu položku v `properties` či `commands` (chyba [TK0100](/cs/diagnostika-taktu/#tk0100)). Atribut vlastního kontraktu se nabídne i ve VS Code. Pokud chybí povinný člen nebo některá z vazeb nutných pro podporu určité funkce, překladač označí atribut kontraktu (chyba [TK5007](/cs/diagnostika-taktu/#tk5007)).

## Standardní knihovna

| Oblast | Atributy |
|---|---|
| Hodnoty | `Sensor`, `Number`, `Select`, `Button` |
| Ovládání | `Light`, `Cover`, `Climate`, `Switch`, `Fan`, `Valve` |
| Měření | `Temperature`, `Humidity`, `Pressure`, `WindSpeed`, `Illuminance`, `BatteryLevel`, `Voltage`, `Current`, `Power`, `Energy` |
| Čas | `Time`, `Duration`, `Date`, `DateTime` |

## Katalog, web a Home Assistant

**Katalog** je soubor s popisem zpřístupněných instancí, jejich hodnot a povelů. Neobsahuje aktuální stav světel. Příkaz `takt build ContractDemo.taktproj` vytvoří `out/ContractDemo.export.json`. V části `contractCatalog` jsou použité kontrakty, identity instancí, entity s vazbami a skupiny se společnými povely. To stačí Web Designeru, aby podle identifikátoru kontraktu vybral vhodný ovládací prvek a nabídl mu členy konkrétní entity.

Po překladu Mosaicem ověří `takt mosaic-verify` rozložení a doplní katalog o adresy. Vytvoří datové šablony `TKD*.XML`, vazby `TKBIND.JS`, případnou příkazovou šablonu `TKCMD.XML` a pro entity s doménou Home Assistantu také `entities.json`. Projekt může určit cílové složky v `export.webDirectory` a `export.haDirectory`. Podrobnosti jsou v kapitole [Rozložení exportu](/cs/export-rozlozeni-a-konfigurace/).

Sestavení a přenos pro CP-1001 popisuje [praktický postup](/cs/spolecny-export-v-praxi/).

Web i Home Assistant čtou stav z PLC. Běžné povely [zapisují přímo](#přímé-zápisy-z-webu-a-home-assistantu), ostatní posílají [do schránky](/cs/export-povely-a-klienti/). Při neshodě čísla sestavení programu a katalogu klient zápis zablokuje.

Home Assistant zobrazuje `Duration` v sekundách. Příkaz do PLC přenáší celé milisekundy. Pro `DateTime` určuje časové pásmo PLC položka `homeAssistant.plcTimeZone`, například `Europe/Prague`. Nejednoznačný nebo neexistující místní čas při přechodu na letní či zimní čas se zobrazí jako neznámý.
