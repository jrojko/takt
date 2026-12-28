---
title: Zveřejnění symbolů, HA a webové přehledy
slug: cs/exporty-a-webove-prehledy
description: ST zrcadla, metadata sestavy, balení bitů a povelový kanál PLC.
---

Publikovaný název, adresa v PLC a popis pro klienta jsou různé části jednoho kontraktu. U symbolických entit (v1) `entities.json` obsahuje symbol a identitu sestavy; adresu klient najde v `.pub`. Katalog společného exportu (v2) má po ověření mapy i konkrétní adresy čtecích bloků a vlastností. Obě cesty používají revizi sestavení.

## Od kontraktu ke katalogu

U [kontraktů entit](/cs/kontrakty-entit/) probíhá výběr hodnot dříve, než jsou známé jejich adresy v PLC. Při kontrole atributů volá `SemanticAnalyzer` metodu `ContractBindings.Compute`. Ta přiřadí členy komponenty k položkám kontraktu. Metoda `GroupCommands` hledá společné povely podle trojice identifikátor kontraktu, klíč entity a jméno povelu. Pro každý parametr počítá průnik omezení členů. Chybí-li povel jedinému členovi nebo nemají-li parametry společný rozsah, ve skupině se nenabídne.

Příkazová řádka sestaví z vazeb katalog voláním `ContractCatalog.Create`. Mapu po překladu v Mosaicu kontroluje `ExportVerification`. Při hledání chyby tak lze rozlišit dvě situace: pokud entita v katalogu chybí, je třeba zkontrolovat výběr a vazby v Taktu. Pokud v katalogu je, ale klient čte nesprávnou hodnotu, rozhodují adresy a shoda sestavení. Výstupy pro jednotlivé klienty připravují `WebExport` a `HaExport`.

## Deklarace zveřejněných symbolů v ST

`PublicExports` zkontroluje jména a cesty zveřejněných hodnot a vytvoří model pro `<jméno>.public.st`. Soubor obsahuje deklarace s direktivami pro PUBLIC, četbu či zápis a podle potřeby PUBLIC_API. Je první ze [zdrojových souborů](/cs/generovani-xpro/), aby bylo k dispozici při sestavení dalších částí.

Backend odkazuje na zveřejněné buňky vygenerovanými symboly. U zveřejněné struktury odpovídá rozložení zrcadla normálnímu rozložení dat, a proto lze při vhodném známém umístění využít blokový přesun. Vynechání zveřejnění členu pomocí `[NotPublic]` neznamená vypuštění jeho paměti ze struktury. Pokud potřebuješ ověřit konkrétní místo a bit, použij mapu Mosaicu a [manifest rozložení](/cs/pamet-a-platformy/).

`.pub` vytváří **Mosaic**, ne Takt. Je-li v projektu zveřejnění vyžadováno a konfigurace jej negeneruje, překladač na konfiguraci upozorní (varování [TK0101](/cs/diagnostika-taktu/#tk0101)). Zkontroluj nastavení v Mosaicu. Rozlišuj dostupnost jména v mapě od skutečného oprávnění zvenčí zapisovat.

## Číslo sestavení

Pro program s entitami HA, webovým přehledem, profilovými zařízeními nebo katalogem kontraktů vytvoří překladač nejprve výstupy s nulovou revizí. Do výpočtu SHA-256 zahrne texty generovaných zdrojů a zdrojů IEC v pořadí zařazení do Mosaicu, jména a SHA-256 použitých knihoven a případně také serializovaný katalog kontraktů. Prvních 32 bitů výsledku použije jako číslo sestavení a vygeneruje výstupy znovu:

- `TaktRevision` je publikovaný `UDINT`, který se nastaví v P58.
- `revision` v metadatech je stejná hodnota jako osm hexadecimálních číslic. Není to Git SHA ani verze jazyka.
- Klient má při spojení s PLC porovnat revize a neměl by podle starých metadat interpretovat nová bitová pole nebo posílat povely.

Konkrétní entity `[HaLight]`, `[HaSwitch]`, `[HaButton]`, `[HaBinarySensor]` a `[HaSensor]` popisují vazby pro klienta. Klient ani běh Home Assistantu nejsou součástí výstupu kompilátoru.

## Webový přehled jako generovaný kód

`webViews` v projektu určuje vstupní soubory `*.webview.json`. Popis nese skupiny a symboly, nikoli vlastní adresy PLC. `IrLowering.WebView.cs` řeší existenci a typ symbolů, povelové rozsahy i kolize. Údaje UI prochází do výsledku bez interpretace.

| Z jakého výsledku číst | Co znamená |
| --- | --- |
| `<view>.web.json` | Symboly, skupiny, pořadí bitů, kódy povelů a identita sestavy. |
| `.pub` z příslušné sestavy | Adresy zveřejněných hodnot, které používá konkrétní běžící PLC. |
| Generovaný xPRO | Rozdělení povelů před aplikačním cyklem a balení stavů po explicitně přidaných IEC voláních v P0. |

Bitové skupiny se balí do slov po 32 bitech v pořadí popisu. Povelový kanál je jedna zveřejněná hodnota, kterou obsluha zpracuje a vynuluje. Není to fronta ani potvrzovací protokol: dva rychlé zápisy před obsluhou se mohou přepsat. U skupin `commands` nelze předpokládat, že poslouží libovolná cesta do členu IEC globální struktury nebo obecný výraz; viz ověřené tvary v `WebViewTests.cs` a rozdíly proti staršímu návrhu v `docs/web-view-design.md`.

Projekt `TaktCompiler/tests/verify/WebView.taktproj` s doprovodným popisem ukazuje reálné vstupy. Podrobná pravidla exportních atributů a příklady strojových výstupů jsou v `docs/language-constructs/build-and-integration.md`, D-034, D-038, D-039, D-041 a D-074.

## Společný export komponent (D-088 až D-095)

Nový export využívá týž princip statického přesměrování uložených dat, nikoli novou konvenci volání. `DeviceExports` mapuje vlastnosti na gettery a settery a povely na metody. `IrLowering.Export.cs` připravuje kořen `TaktExport` se segmenty a osmibajtovými obaly. `split` přesouvá přímo dostupná pole pomocí ukazatelů D-034, `full` přesouvá blok celé vybrané instance a vlastník na něj odkazuje ukazatelem. V obou případech zůstává jedna uložená hodnota pro oba klienty; vypočítané gettery, porty a některé veřejné členy se podle potřeby materializují v P64.

Periodické značky v hlavičkách řídí invalidaci webové cache, nikoliv detekci změn. CRC se v této verzi nepočítá. Čtení přes EPSNET může vidět aktuální hodnoty dříve než web. [Strategie a konfigurace](/cs/export-rozlozeni-a-konfigurace/).

`IrLowering.DirectWrites.cs` hledá povely, které jen přiřazují konstanty nebo parametry do proměnných s pevnou adresou.
Backend k nim určí symboly a `takt mosaic-verify` adresy; Home Assistant je pak zapisuje bez schránky. Důvod, proč
povel potřebuje schránku, je v katalogu i ve výpisu exportu.

`IrLowering.Commands.cs` generuje vyhrazenou schránku HA a konfigurovatelný počet webových schránek.
Před hlavní logikou programu PLC zpracuje povely a rezervace. Webové přidělení platí do zpracování povelu
nebo do uplynutí 3000 ms. PLC kontroluje identifikátor běhu, číslo požadavku a token. Při zahození starého
požadavku ponechá předchozí potvrzení. [Povely a pravidla klientů](/cs/export-povely-a-klienti/).

`ExportCatalog` vytváří logický katalog, `takt mosaic-verify` (v `Takt.Interop.Mosaic`) ověřuje rozložení proti mapě Mosaicu, doplní adresy a vytvoří XML a `TKBIND.JS` pro web a katalog `entities.json` v2 pro HA. Produkční brána je v C#; Pythonová kontrola rozložení je nezávislá součást testů. S `haDirectory` se katalog přenáší do `//TAKT/ENTITIES.JSN`, případně i `VAR.PUB` pro entity v1. HA tak může po změně programu obnovit entity z PLC bez ručního přenosu katalogu.
