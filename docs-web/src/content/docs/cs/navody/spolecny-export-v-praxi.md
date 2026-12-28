---
title: Export světla a žaluzie s profilem
slug: cs/spolecny-export-v-praxi
description: Od deklarace světla přes sestavení a nahrání do PLC po automatické načtení zařízení v Home Assistant a vlastní web.
---

Tento postup používá starší profil `[Device("light")]` a vlastní webovou stránku. V novém projektu začni návody [Vlastní web na PLC](/cs/web-na-plc/) a [Zařízení v Home Assistantu](/cs/home-assistant-v-praxi/), které používají [kontrakty entit](/cs/kontrakty-entit/).

Cílem je ovládat jedno světlo z webu i z Home Assistantu a v obou rozhraních vidět jeho skutečný stav. Stav drží PLC: web a Home Assistant ho čtou a při změně posílají PLC požadavek. Takt ze stejného popisu světla připraví údaje pro oba klienty. Není třeba udržovat dva seznamy adres ani v programu ručně kopírovat stav do komunikačních proměnných.

Tento návod vychází z již fungujícího [projektu Taktu v Mosaicu](/cs/nastroje-a-mosaic/#přímé-sestavení-s-taktbridge). Používá testovací světlo bez fyzického výstupu, aby šlo bezpečně zkusit povel i jeho následný stav.

## 1. Popiš zařízení a vyber jeho instanci

Ulož zdroj jako `Svetla.takt`:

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
    [Web(Name = "Kitchen", Id = "kitchen"), HaLight(Name = "Kitchen", Id = "kitchen")]
    Light kitchen;

    void Takt() { }
}
~~~

`[Device("light")]` vybírá profil světla; `[Control("on")]` zpřístupňuje vlastnost `on` pro čtení i zápis. Getter vrací stav, setter ho mění. Teprve atributy instance určují, komu se zařízení nabídne. Při povelu z HA nebo webu překladačem vytvořená obsluha zavolá `On` setter; není potřeba volat ji v `Takt()` ani zpracovávat ručně komunikační registry.

Chceš-li stejné zařízení zpřístupnit jen v HA, vynech `[Web]`; pro samotný web vynech `[HaLight]`. Bez obou atributů není instance součástí společného exportu. `Id` ponechej stejné, pokud zařízení jen přejmenováváš. `[Public]` k tomuto exportu není potřeba.

Přesný zápis, další vlastnosti a profily najdeš v [referenci exportních atributů](/cs/export-web-a-ha/).

## 2. Nastav projekt a cílové adresáře

Pro projekt s CP-1001 může `Svetla.taktproj` ve složce projektu Mosaicu vypadat takto:

~~~json
{
  "name": "Svetla",
  "target": "L",
  "sources": ["Svetla.takt"],
  "output": "out",
  "mosaicProject": ".",
  "export": {
    "webDirectory": "SendRoot/WWW",
    "haDirectory": "SendRoot/TAKT"
  }
}
~~~

Pro jinou řadu PLC přizpůsob `target` projektu Mosaicu. Tady není potřeba nastavovat strategii ani segmenty: výchozí `full` a rychlý segment s periodou 100 ms pro malé světlo postačují. Větší zařízení lze později rozdělit pomocí `split`; deklaraci vlastností a jejich použití to nemění. Podrobnosti jsou v [konfiguraci exportu](/cs/export-rozlozeni-a-konfigurace/).

Obě cesty jsou relativní vůči `.taktproj`. `webDirectory` určuje umístění generovaných datových šablon a vazeb webu. `haDirectory` umožní nahrát katalog zařízení na PLC společně s programem; bez tohoto nastavení je třeba katalog předat integraci jiným podporovaným způsobem.

## 3. Sestav v Mosaicu a nahraj program

1. Zapoj projekt do TaktBridge podle [návodu k integrovanému sestavení](/cs/nastroje-a-mosaic/#přímé-sestavení-s-taktbridge). Potřebné generované ST deklarace (zejména `Svetla.public.st`, pokud je překladač vyžaduje) patří před zdroj Taktu. Dodrž pořadí podle výstupu sestavení a diagnostiky.
2. V projektu Mosaicu zapni automatické posílání novějších souborů do PLC (`autofiletransfer`). Pro web nastav v projektu WebMakeru přihlašovací účet s odpovídajícím oprávněním. Potřebná nastavení PUBLIC exportu se řídí diagnostikou projektu; pokud se `.pub`, `.pux` či `.exp` posílají do staršího PLC, použij krátké jméno pro vysílání nejvýše osm znaků.
3. Přelož celý projekt obvyklým způsobem. Integrační cesta spustí Takt, Mosaic a následnou kontrolu `takt mosaic-verify`. Teprve po úspěšné kontrole vzniknou soubory s konečnými adresami. Pokud kontrola odhalí nesoulad rozložení (chyba [TK5021](/cs/diagnostika-taktu/#tk5021)), program nenahrávej; sestav znovu po odstranění příčiny.
4. Zkontroluj výstupy a nahraj ověřený build včetně souborů ze `SendRoot` do správného testovacího PLC. Zkontroluj režim RUN.

Při samostatném ručním sestavení je po překladu Mosaicem potřeba spustit `takt mosaic-verify Svetla.taktproj` (případně se skutečnou cestou k mapě pomocí `--map`). Samotný `takt build` nepřiděluje finální adresy PLC a není náhradou za následnou kontrolu.

| Výstup | K čemu slouží |
| --- | --- |
| `out/Svetla.export.json` | Společný katalog, po kontrole včetně adres vlastností a ID povelů. |
| `out/Svetla.export.txt` | Přehled objemu exportu, strategií a segmentů. |
| `SendRoot/WWW/TKD<n>.XML`, `TKCMD.XML`, `TKBIND.JS` | Datové šablony, povelový kanál a vazby pro web. |
| `SendRoot/TAKT/ENTITIES.JSN` | Katalog pro HA, v PLC jako `//TAKT/ENTITIES.JSN`. |

Při kombinaci s původními entitami HA vznikne pro jejich symbolické adresy také `SendRoot/TAKT/VAR.PUB`. Soubor `ENTITIES.JSN` má záměrně příponu `JSN`, nikoli `JSON`: starší Foxtrot podporuje jména souborů 8.3. Mosaic při přenosu potřebné složky vytvoří.

## 4. Připoj Home Assistant

Integraci nainstaluj podle kapitoly [Integrace pro Home Assistant](/cs/home-assistant/#instalace-a-aktualizace).

1. V Home Assistant otevři **Nastavení → Zařízení a služby → Přidat integraci** a zvol **Takt**.
2. Zadej IP adresu běžícího PLC dostupného z HA. V režimu načítání katalogu z PLC není potřeba zadávat lokální cestu k `entities.json` ani `.pub`.
3. Po načtení katalogu vyhledej entitu světla s názvem Kitchen. Zapni ji a vypni. Její stav má odpovídat hodnotě `kitchen.On` v PLC.

Integrace stahuje katalog prostřednictvím souborové služby EPSNET, ne z webového XML. Katalog určuje typy a identity entit, čtecí rozsahy a povely. Běžnou změnu programu provedeš v Taktu, sestavíš a nahraješ společně s novým katalogem. Integrace při detekci nové sestavy katalog sama načte a aktualizuje seznam entit včetně odebrání již neexistujících. Kvůli běžné změně PLC programu není nutný restart HA.

Pokud HA startuje v době, kdy PLC není dostupné, integrace se připojí znovu, jakmile bude PLC dostupné. Během výpadku se stav označí jako nedostupný; staré hodnoty nejsou potvrzením funkčnosti zařízení.

## 5. Připoj webovou stránku

Takt vytváří rozhraní pro web, nikoliv vlastní návrh stránky. V `//WWW` jsou po nahrání šablony pro čtení (`TKD<n>.XML`, případně společná `TKDATA.XML`), povely (`TKCMD.XML`) a `TKBIND.JS`. HTML, CSS, SVG a JavaScript vizualizace jsou samostatné soubory. Grafický Web Designer není podmínkou.

Jako kompletní funkční příklad je v repozitáři projekt `examples/CP1001Projects/ExportPilot`. Má vlastní stránky `SendRoot/WWW/PILOT.HTM` a `BLINDS.HTM` s odpovídajícími skripty, obsahuje světla i žaluzie a používá generované vazby. Chceš-li si nejdřív vyzkoušet hotovou vizualizaci, sestav tento projekt s odpovídající konfigurací testovacího PLC, nahraj ho včetně webu a po přihlášení otevři `PILOT.HTM`. Používáš-li místo něj vlastní příklad `Svetla`, připrav stránku odpovídající jeho vlastním instancím a vlastnostem; pilotní stránky nejsou univerzální automatický generátor UI.

Vlastní stránka používá `window.TaktExport` z `TKBIND.JS`, čte data v intervalech přiměřených jejich změnám a požadavky na nastavení posílá jako jeden POST na povelovou šablonu. Před čtením podle adres i před odesláním povelu zkontroluje shodu revize. Postup pro implementaci klienta popisují [povely a pravidla klientů](/cs/export-povely-a-klienti/).

Web a HA mohou ovládat stejné zařízení: změna z HA je vidět i na stránce a naopak. Skutečný stav se čte z PLC, nikoli od druhého klienta. Při vývoji vlastní stránky nepoužívej ručně zapsané adresy z jiné sestavy.

:::caution[Nezaměňuj zkušební světlo za fyzický výstup]
Zde setter mění pouze `bool state`. Teprve v reálné komponentě propojíš logiku s I/O. Bezpečné meze, blokování souběžných směrů pohonu a reakce na poruchy patří do programu PLC, ne do klientského JavaScriptu ani do automatizace HA. Přihlašovací účet webu není ochrana jednotlivých PLC adres.
:::

## 6. Když se zařízení neobjeví nebo nereaguje

| Příznak | Co ověřit |
| --- | --- |
| Sestavení neobsahuje zařízení | `[Device]`, požadované vlastnosti a `[HaLight]` nebo `[Web]` na správné instanci. |
| HA katalog nenajde | `haDirectory`, přenos `SendRoot`, skutečný soubor `//TAKT/ENTITIES.JSN` a dostupnost EPSNET z HA. |
| Web vrací chybu nebo prázdná data | Přihlášení, nahrání souborů `//WWW`, běh PLC a aktuální vygenerované šablony. |
| Klient hlásí jinou revizi | Znovu načti stránku nebo nech HA načíst nový katalog; ověř, že se nahrál tentýž build PLC i jeho soubory. |
| Povel se odmítne | Výsledek povelu, profil, oprávněný cíl a meze argumentů. Vlastní klient musí zapsat celý požadavek najednou. |
| Stav po povelu ještě neodpovídá | Potvrzení říká, že PLC zavolalo setter nebo metodu; změna zařízení může trvat a web má periodickou invalidaci cache. |

## 7. Nasazení kontraktů na CP-1001

Pro CP-1001 nastav v `.taktproj` `"target": "L"` a v `export` obě složky `SendRoot/WWW` a `SendRoot/TAKT` podle [konfigurace exportu](/cs/export-rozlozeni-a-konfigurace/). Při ručním sestavení překládej v Mosaicu pro řadu L a po překladu předej jeho mapu příkazu `takt mosaic-verify`. Po ověření mapy a přenosu ze `SendRoot` musí být stejná revize v běžícím programu, `//WWW/TKBIND.JS` a `//TAKT/ENTITIES.JSN`.

Webový projekt z Web Designeru uveď v `.taktproj` položkou `"web": "web"`. Překlad v Mosaicu ho pak pokaždé sám zabalí do `SendRoot/WWW`. Po nahrání souborů otevři na PLC `TKLIVE.HTM`. V Home Assistantu přidej integraci pro adresu CP-1001 podle [návodu](/cs/home-assistant-v-praxi/).

Ukázka zdrojů, kontraktů a webového modelu je v repozitáři v `examples/contracts`. Druhy entit a atributy vysvětluje kapitola [Kontrakty entit](/cs/kontrakty-entit/).

Pokračuj na [rozložení dat a konfiguraci](/cs/export-rozlozeni-a-konfigurace/), pokud potřebuješ větší počet zařízení nebo odlišné periody čtení. Pro jednotlivé symboly PUBLIC a Teco API je samostatný návod [Public a integrace](/cs/public-a-integrace/).
