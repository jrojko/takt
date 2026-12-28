---
title: Zapojení komponenty od simulátoru k I/O
slug: cs/zapojeni-komponenty
description: Vytvoř komponentu a připoj ji nejprve na proměnné a potom na aliasy Mosaicu.
---

Chci zkopírovat stav tlačítka na výstup a počítat jeho stisky. Komponenta potřebuje znát **typ a způsob přístupu**, ne alias modulu. Nejprve připojím tři obyčejné proměnné a zkusím chování v simulátoru. Potom na stejnou komponentu připojím skutečný vstup a výstup. Algoritmus se nezmění.

## 1. Napiš a zapoj komponentu bez hardwaru

```takt verify=full
type Signal
{
    in bool button;
    out bool relay;
    ref int presses;
    bool previous;

    void Takt()
    {
        if (button && !previous)
        {
            presses++;
        }
        relay = button;
        previous = button;
    }
}

global bool testButton;
global bool testRelay;
global int total;

program
{
    Signal panel = {
        button = testButton,
        relay = testRelay,
        presses = total
    };

    [Cycle]
    void Takt()
    {
        panel.Takt();
    }
}
```

| Deklarace | Úloha v příkladu | Co spojení znamená |
| --- | --- | --- |
| `in bool button;` | Komponenta stav smí číst, ale nepřepisuje tlačítko. | `panel.button` čte přímo `testButton`. Hodnota se nekopíruje při zapojení. |
| `out bool relay;` | Komponenta vypočte a zapisuje příkaz pro výstup. | Zápis jde do `testRelay`. V Taktu jde `out` i číst, ale přečtený příkaz není potvrzení od fyzického zařízení. |
| `ref int presses;` | Komponenta čte a mění čítač, který spravuje program. | `presses++` mění přímo `total`. Je to stejná uložená hodnota, ne výsledek zkopírovaný při návratu z metody. |
| `bool previous;` | Stav potřebný pro rozpoznání náběžné hrany. | Patří instanci `panel`, nikdo ho nenavazuje. Druhá instance má vlastní minulý stav. |

U skalárů dovolují `out` i `ref` číst a zapisovat. V návrhu je používej k vyjádření úlohy: `out` pro místo, kam komponenta vydává výsledek, `ref` pro záměrně sdílenou hodnotu. Nejde o C# parametr `out` s povinným prvním přiřazením ani o přidělení výhradního přístupu. Pro odkazy na celé komponenty nebo rozhraní použij `ref`, viz [reference portů](/cs/typovane-porty-a-io/).

Inicializátor instanci **propojí**; sám nevykoná ani jediný průchod metodou. Za běhu je vazba pevná. Kořenový `[Cycle]` je vstup do procesu PLC, zatímco `panel.Takt()` je výslovné volání obyčejné metody. Bez něj se logika komponenty nespustí.

## 2. Ověř celý průchod na paměťových proměnných

Ulož program jako `Signal.takt` a zkus `takt check Signal.takt` a `takt build Signal.takt`. Pak použij [postup pro simulátor z prvního projektu](/cs/prvni-projekt/). Po startu sleduj ladicí symboly `G_testButton`, `G_testRelay`, `G_total`. Začni od nuly a po každé změně vstupu nech proběhnout cyklus.

| Úkon | `testButton` | `testRelay` | `total` |
| --- | --- | --- | --- |
| Výchozí stav | `false` | `false` | 0 |
| Stisk | `true` | `true` | 1 |
| Držení přes další cykly | `true` | `true` | 1 |
| Uvolnění | `false` | `false` | 1 |
| Další stisk | `true` | `true` | 2 |

Výstup sleduje vstup, počítadlo však roste jen při přechodu z `false` na `true`. Příklad neřeší odskok kontaktů. Pulz, který program vůbec nezastihne při čtení, nezapočítá. Čítač je obyčejný `int`, nikoli retentivní hodnota nebo čítač s automatickým resetem.

Pomůže-li zkouška odhalit problém, oprav logiku tady, dokud není zapojen fyzický výstup. Pravidlo návrhu: zapisuje-li někdo další do `testRelay` nebo `total`, mění **tutéž** paměť. Pro fyzický výstup proto zvol jediného zapisovatele; více požadavků vyhodnoť na jednom místě. Port sám nehlídá vlastníka, nerozhoduje mezi požadavky a nezajišťuje atomický zápis napříč procesy.

## 3. Použij aliasy z projektu Mosaicu

1. V **IOConfiguratoru Mosaicu** nastav a ulož skutečné aliasy kanálů. Jeden musí být digitální vstup, druhý digitální výstup; nestačí jim dát názvy, které tak vypadají.
2. Do svého `.taktproj` přidej `ioConfig`. Například při sousedních adresářích Taktu a projektu Mosaicu použij `"ioConfig": "../MyProject/IOConfigurator"`. Je to relativní cesta vůči `.taktproj`; může vést také přímo na `config.xml`. Zvol cíl Taktu podle skutečného cíle svého projektu Mosaicu. Změna `target` sama nenastaví hardware ani komunikaci.
3. Proveď `takt io MujProgram.taktproj`. Najdi přesný alias, IEC typ a směr. `in` znamená jen pro čtení, `out` přístup pro čtení i zápis. `public` a `publicAPI` z IOConfiguratoru jsou oddělené příznaky zveřejnění, ne změna směru. Samotnému Taktu k lokálnímu čtení a zápisu stačí platný alias.
4. Vyměň jen vazby v kořenovém programu. Když IOConfigurator hlásí `IO.Button` jako `BOOL in` a `IO.Lamp` jako `BOOL out`, zapojení vypadá takto. Typ `Signal` zůstává stejný, deklarace `testButton` a `testRelay` už nejsou potřeba:

```takt verify=fragment
global int total;

program
{
    Signal panel = {
        button = IO.Button,
        relay = IO.Lamp,
        presses = total
    };

    [Cycle]
    void Takt()
    {
        panel.Takt();
    }
}
```

Toto jsou skutečná jména v testovací konfiguraci repozitáře, nikoli výchozí názvy libovolné instalace. V kopii repozitáře je můžeš ověřit bez hardwaru:

```powershell
takt io examples\08-io-from-ioconfigurator\IoImport.taktproj
takt build examples\08-io-from-ioconfigurator\IoImport.taktproj
```

Projekt `IoImport` ukazuje vedle vazeb i přímý přístup a načítá testovací `IOConfigurator`. K vlastnímu simulačnímu projektu bez modulů potřebuje náhradu `IoImport_config.st`, která popíše stejné symboly pro Mosaic. Ke skutečnému projektu ji **nepřidávej**, protože jeho `CONFIG.ST` spravuje IOConfigurator. Příkazy `takt io` a `takt build` nezapisují do konfigurace PLC ani nenahrávají program.

Takt typy a cesty aliasů odvozuje z uloženého `config.xml` a popisů zařízení `.tdd` a `.tod`. Neodvozuje je ze starého vygenerovaného `CONFIG.ST` a pro vazby není třeba ručně počítat adresu. `BOOL` odpovídá `bool`, `INT` odpovídá `short` a `REAL` odpovídá `float`. Například `IO.Ch1Count` z uvedeného projektu má typ `short`. Vazba na `in short` může být přímá reference; `in int` použije implicitní hodnotovou konverzi při čtení. Pro zapisovatelné porty `out` a `ref` je nadále nutná přesná typová shoda. Importované IEC názvy se vyhledávají bez ohledu na velikost písmen, vlastní identifikátory Taktu ji rozlišují.

## Parametry chování patří k zapojení instance

Při opakovaném použití komponenty není nutné měnit jen vazby na I/O. Můžeš také nastavit počáteční hodnoty datových členů přímo v inicializátoru instance. Například u časovaného světla z [řízení osvětlení domu](/cs/rizeni-osvetleni-domu/) lze nastavit `timeout = 45s` pro schodiště a jinou hodnotu pro chodbu. Obě světla používají stejný algoritmus.

Společnou neměnnou hodnotu, která má být dostupná při překladu (například počet prvků pevného pole), deklaruj pomocí `const`. Hodnotu, která se má lišit podle instance nebo měnit za běhu, ulož do datového členu nebo ji přiveď portem `in`. Pokud má být nastavena při sestavení aplikace, datový člen lze nastavit v inicializátoru. Při čtení vypočítávaného vstupu se naopak výraz vyhodnocuje znovu. Viz [konstanty a statické kontroly](/cs/konstanty-a-staticke-podminky/) a [porty](/cs/typovane-porty-a-io/).

## 4. Rozliš příkaz, obraz a skutečný stav

:::caution[Povel na výstup není zpětná vazba]
Při běžném cyklickém zpracování pracuje Takt s I/O obrazy Mosaicu. Zápis přes port mění proměnnou v obrazu výstupů, nevynutí okamžitý přenos na sběrnici a nedokládá, že relé skutečně přepnulo. Potřebuješ-li zpětnou vazbu, přiveď ji dalším `in` portem z vhodného samostatného vstupu. Čas aktualizace fyzického signálu ovlivňuje cyklus PLC, konfigurovaná komunikace a modul; samotná deklarace portu ho nemění.
:::

Před přechodem ze simulátoru ověř směr, typ a skutečné zapojení kanálů, očekávaný stav při startu i při ztrátě komunikace. Změna schématu zapojení nemá být skrytá uvnitř typu. Zkoušej jen na odděleném nebo výslovně uvolněném zařízení, ne na živém výstupu, který může rozběhnout stroj.

**Ověření příkladů:** paměťová varianta i stejný typ navázaný na aliasy testovací konfigurace prošly kontrolou a překladem do xPRO pro cíle F2, K i L. V repozitáři má příbuzný scénář `IoImport` zaznamenané simulační testy F2 a K, každý 9/9. Tento návod není nové ověření konkrétního modulu ani měření odezvy na fyzickém PLC.

Reference: [typy a pravidla vazeb](/cs/typovane-porty-a-io/) a [deklarace komponent](/cs/komponenty-a-porty/). Dál: [jak komponenta oznámí změnu](/cs/udalosti-v-praxi/).
