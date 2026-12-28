---
title: Uložení a čtení hodnot v PLC
slug: cs/export-rozlozeni-a-konfigurace
description: Strategie full a split, skupiny hodnot, perioda obnovy a soubory s adresami pro web a Home Assistant.
---

Web může potřebovat číst polohu žaluzie často, ale jiné údaje mu stačí obnovovat zřídka. A pokud má komponenta hodně pomocných polí, nemá smysl je při každém čtení přenášet. Takt proto umožňuje zvolit, **co bude v čteném bloku paměti** a **jak se čtené hodnoty rozdělí do skupin**. Změna tohoto nastavení nemění význam [vlastností a povelů zařízení](/cs/export-web-a-ha/).

## Strategie `split` a `full`

Ve výchozím režimu `full` tvoří data celé instance jeden souvislý blok. To je jednoduché u malého světla. Režim `split` dává do čtených bloků jen hodnoty vybraných vlastností. Hodí se například pro žaluzii, u které je pro zobrazení potřeba jen poloha a natočení, zatímco program si ukládá řadu pomocných údajů o řízení pohonu.

|  | `full` (výchozí) | `split` |
| --- | --- | --- |
| Co klient přenáší | Celý blok instance a případné doprovodné hodnoty. | Buňky s hodnotami vybraných vlastností. |
| Getter tvaru `get => pole` stejného typu bez převodu | Je-li možné použít pole přímo, klient je čte uvnitř bloku instance. | Je-li možné použít pole přímo, leží ve čteném bloku samo pole; instance na něj odkazuje. |
| Vypočítaný getter, port nebo pole `[Public]` | Program na konci cyklu zapíše hodnotu do samostatné buňky za blokem instance. | Program na konci cyklu zapíše hodnotu do buňky příslušného segmentu. |
| Interní pole instance | Jsou součástí přenášeného bloku, i když je klient nezobrazuje. | Do čteného bloku se kvůli nim nic nekopíruje. |

Překladač zvolenou strategii sám nemění. `full` vyžaduje, aby mohl ověřit rozložení celého bloku. U typů s referencemi na rozhraní, poli referencí, sledovanými řetězci, IEC bloky nebo `[IecExport]` je potřeba `Strategy = "split"` (chyba [TK5020](/cs/diagnostika-taktu/#tk5020)). U `full` leží celá instance v jediném segmentu, proto lze `Segment` určit jen na typu nebo instanci, ne na jednotlivé vlastnosti (chyba [TK5014](/cs/diagnostika-taktu/#tk5014)).

:::caution[Co klient dostane v režimu full]
Klient obdrží i uložená pole, která nemají atribut `[Status]` ani `[Control]`. Pokud některá data nemá dostat v přenášeném bloku, zvol `split`. Ani tím se neomezí, co může číst klient, který má přímý přístup k paměti PLC.
:::

## Segmenty a obnova dat

**Segment** je pojmenovaná skupina hodnot uložená v jednom souvislém bloku paměti. Například `fast` může nést aktuální polohu a `slow` údaje, které stránka nepotřebuje obnovovat stejně často. Stránka může žádat o jednotlivé segmenty nezávisle.

Každému bloku předchází osm bajtů s pomocnými údaji. První dva bajty tvoří **značku změny**: šestnáctibitové počítadlo, které PLC zvýší po zpracování dat segmentu podle jeho nastavené periody. Webserver podle značky pozná, kdy přestat vydávat dříve uloženou odpověď. Perioda určuje obnovování značky, nikoli to, jak často musí web či Home Assistant poslat dotaz. Data se mohou měnit mezi dvěma zvýšeními a počítadlo roste, i když se nezměnila.

Home Assistant používá EPSNET a čte paměť přímo. Může proto dostat novou hodnotu se starou značkou. Shodné značky nezaručují shodné hodnoty ani konzistentní snímek. Po teplém i studeném restartu vychází počáteční značka z hodin PLC. Počítadlo se přetáčí a posun či neplatný čas může způsobit opakování značky. Po novém připojení proto klient načítá hodnoty znovu.

Segment delší než 65 535 B překladač odmítne (chyba [TK5018](/cs/diagnostika-taktu/#tk5018)). Pokud jeden segment nebo souhrnný blok přesáhne kapacitu jedné webové stránky PLC (8 192 B), překladač upozorní na omezení webového přenosu (varování [TK5019](/cs/diagnostika-taktu/#tk5019)).

## Konfigurace projektu

~~~json
"export": {
  "strategy": "full",
  "segments": [ { "name": "fast", "period": 100 }, { "name": "slow", "period": 1000 } ],
  "webDirectory": "SendRoot/WWW",
  "haDirectory": "SendRoot/TAKT"
}
~~~

| Klíč | Výchozí | Význam |
| --- | --- | --- |
| `strategy` | `"full"` | Výchozí rozložení pro instance s `[Expose]` i pro profily. U kontraktu má přednost `[Full]` nebo `[Split]` u instance, u profilu vlastní `Strategy`. |
| `segments` | `fast` 100 ms, `slow` 1000 ms | Každá položka má jméno (malá písmena, číslice či `_`) a periodu obnovy značky v ms. Chybějící perioda znamená 100 ms, `0` znamená každý cyklus; hodinová značka nerozlišuje cykly kratší než 1 ms. |
| `webDirectory` | Nenastaveno | Kam po kontrole sestavení zkopírovat datové soubory pro web. Má-li projekt i položku `web`, překlad sem zabalí také stránky webu. Cesta je relativní k projektu. Při zapnutém automatickém přenosu je Mosaic z uvedené složky `SendRoot/WWW` pošle do `//WWW` v PLC. |
| `webBindings` | `compact` | Podoba `TKBIND.JS`: `compact` obsahuje jen údaje, které stránka čte, bez odsazení; `full` celý odsazený řez katalogu pro ladění. Totéž přepíná `takt mosaic-verify --web-bindings full`. |
| `haDirectory` | Nenastaveno | Kam zapsat katalog Home Assistantu jako `ENTITIES.JSN` a u starších entit také `VAR.PUB`. Při zapnutém přenosu je Mosaic z uvedené složky `SendRoot/TAKT` pošle do `//TAKT`, odkud je čte integrace. |

## Sestavení a kontrola po Mosaicu

Klienti potřebují znát adresy platné pro program skutečně nahraný do PLC. `takt build` vytvoří `<jméno>.export.json`, tedy popis zařízení, vlastností, mezí a povelů, a `<jméno>.export.txt` s velikostmi bloků a odhadem obou strategií. Konečné adresy dodá až překlad Mosaicem. TaktAutomation potom spustí `takt mosaic-verify`, který ověří rozložení proti mapě překladu a doplní adresy do katalogu a souborů pro klienty.

| Soubor | K čemu slouží |
| --- | --- |
| `TKD<n>.XML` | Webová šablona pro čtení jednoho segmentu. |
| `TKDATA.XML` | Jedna šablona pro čtení všech dat, pokud se vejdou do 8 192 B. |
| `TKRUN.XML` | Údaje o běžícím programu. Přímý povel se tu ověří a na tutéž stránku odešle. |
| `TKCMD.XML` | Webová šablona pro zadání a potvrzení povelu schránkou. Vznikne, jen když program takový povel má. |
| `TKBIND.JS` | Jména, adresy a další údaje, podle kterých stránka přečte hodnoty a sestaví povel. Neobsahuje návrh stránky. |
| `TKREV.JS` | Revize sestavení a otisk obsahu `TKBIND.JS`. Stránka ho čte bez cache a `TKBIND.JS?v=<otisk>` načte z cache prohlížeče, takže velký soubor stahuje jen po jeho změně. |
| `TKBIND.GZ` | Totéž co `TKBIND.JS` v gzipu, asi šestnáctkrát menší. Webový server PLC nekomprimuje, stránka soubor rozbalí sama; když to prohlížeč neumí, použije `TKBIND.JS`. |
| `entities.json` verze 2 nebo 3 | Katalog pro Home Assistant. Rozsahy EPSNET mají nejvýše 246 B, jedna čtená vlastnost se nedělí mezi rozsahy a do jednoho datagramu se seskupuje nejvýše pět čtení. |

Při neshodě rozložení `takt mosaic-verify` selže (chyba [TK5021](/cs/diagnostika-taktu/#tk5021)), odstraní generované webové soubory a integrace odmítne nasazení. Ruční nahrání tuto kontrolu samo nespustí; před ním je nutné ji provést výslovně. Jména `ENTITIES.JSN` a `VAR.PUB` respektují omezení 8.3 starších Foxtrotů. Celý postup nahrání popisuje [praktický návod](/cs/spolecny-export-v-praxi/), formát souborů `TaktCompiler/docs/export-catalog.md`.
