---
title: Public a integrace jednotlivých hodnot
slug: cs/public-a-integrace
description: Zveřejnění jednotlivých symbolů přes PUBLIC, původní entity HA a webViews.
---

Tato kapitola popisuje zveřejnění jednotlivých symbolů a původní symbolické vazby. Pro nové projekty slouží [kontrakty entit](/cs/kontrakty-entit/). Pro zařízení s profilem `[Device("light")]` nebo `[Device("cover")]` použij [export s profilem](/cs/spolecny-export-v-praxi/): Takt připraví paměť pro čtení hodnot, obsluhu povelů a katalog, který si Home Assistant načte z PLC. Oba mechanismy mohou v jednom projektu existovat vedle sebe; `[Public]` má stále samostatný význam.

Tento zkušební projekt má dva signály: Home Assistant zapisuje požadovaný stav do `command`, běžící PLC ho v cyklu kopíruje do `indicator`. Webový přehled indikátor jen zobrazuje. Jde o demonstraci na simulovaných proměnných, ne o bezpečnostní logiku pro fyzický výstup.

```takt source=examples/handbook/public/Integration.takt
```

## Zvol způsob zveřejnění

| Potřeba | Zápis a výsledek |
|---|---|
| Proměnnou číst i zapisovat přes běžné rozhraní PUBLIC | `[Public]` → `{PUBLIC}` → soubor `.pub` z Mosaicu. |
| Ukázat výsledek programu; klient nemá být jeho zapisovatelem | `[PublicOut]` → `{PUBLIC_OUT}` → výstupní PUBLIC položka. Směr u členů struktury ověř v PUX V3, pouhé `.pub` jej nemusí vždy vyjádřit. |
| Vystavit hodnotu pro Teco API | `[PublicApi]` → `{PUBLIC_API}` → `TecoApi.pub` z Mosaicu. Není to totéž co `[Public]`. |
| Vystavit typovanou entitu pro Home Assistant | Atribut entity, např. `[HaSwitch]`, zveřejní potřebné symboly a přidá záznam do `entities.json`. |
| Připravit data pro vlastní webové rozhraní PLC | Přidej `webViews` do projektu, generuje se rozložení polí a popis klienta. |
| Popsat zařízení jednou pro statickou stránku i Home Assistant (stav, povely, segmenty) | [Kontrakt](/cs/kontrakty-entit/) na typu a `[Expose]` na instanci, nebo starší profil `[Device("…")]` na typu a `[Web]`/`[HaLight]`/`[HaCover]` na instanci → katalog, šablony `TK*.XML`, `TKBIND.JS` a `entities.json` verze 2; viz [export s profilem](/cs/spolecny-export-v-praxi/). |

Podporované cíle, pojmenované prvky pole, `[NotPublic]` na členu struktury a hraniční případy jsou v [referenci atributů](/cs/atributy-a-integrace/). Atributy nejsou řízení přístupu uživatelů; vystav jen hodnoty, které klient skutečně potřebuje.

## Připrav metadata a sestav

Ulož první ukázku jako `Integration.takt`. Do stejné složky dej projekt `Integration.taktproj`:

```json source=examples/handbook/public/Integration.taktproj
```

Soubor `Status.webview.json` určuje, že se booleovský indikátor uloží do bitu 0 pole `web_demo.status`:

```json source=examples/handbook/public/Status.webview.json
```

Všechny klíče uvádí [popis webového přehledu](/cs/webove-prehledy/).

```powershell
takt build Integration.taktproj
```

V deklaraci ST vzniknou mimo jiné tyto řádky:

```text
command {PUBLIC} : BOOL;
indicator {PUBLIC_OUT} : BOOL;
```

`out/Integration.files` řadí `Integration.public.st` před `Integration.mos`. Zvlášť vzniká `entities.json` s entitou `demo_switch` a `web_demo.web.json` s rozložením stavů. Tyto dva JSON soubory nejsou součástí překladu Mosaicu. Jméno `web_cmd` je v popisu povinné, ale tento čistě čtecí přehled žádný zapisovatelný povelový kanál v PLC nevytváří.

## Nastav export v Mosaicu

V projektu Mosaicu zařaď vstupy v pořadí podle `.files`. Otevři nastavení projektu pro generování veřejných proměnných. Volby níže lze u konfigurace zkontrolovat podle sekce `[filesystem]` v souboru `.PLC`; nastavuj je v Mosaicu, ne ručním přepisem exportu.

| Volba | Význam pro nasazení |
|---|---|
| **Assembler (soubor .pub)** (`genpub=1`) | Základ: export jmen a adres, které klient potřebuje. |
| **XML (soubor .pux)**, V3, UTF-8 (`genpuxver=3`, `puxutf8=1`) | Doporučeno zejména kvůli typované struktuře, přesnějším směrům a českým názvům či komentářům. |
| **IEC 1131 (soubor .exp)** (`geniecexp=1`) | Doporučený IEC popis zveřejněných proměnných. |
| **Automaticky posílat novější soubory do PLC** | Pokud je čte aplikace na PLC, zapni i přenos potřebných `.pub`, `.pux` a `.exp` (`autofiletransfer`, `sendpub`, `sendpux`, `sendexp`). |

Na F2 s řádkovým MosaicL odpovídá běžnému PUBLIC exportu `-epub` a výstupu Teco API `-pub`. Když `mosaicProject` nebo `ioConfig` vede ke skutečné konfiguraci Mosaicu, `takt check` či `build` může upozornit na chybějící exporty nebo nastavení (varování [TK0101](/cs/diagnostika-taktu/#tk0101)). Ani tehdy je překladač sám nezmění.

## Připoj klienta k výstupům téhož překladu

Následující postup se týká symbolických entit HA a `webViews`, ne povelových schránek společného exportu. V projektu s katalogem v2 a `haDirectory` mohou být symbolické entity v1 načteny z katalogu na PLC spolu s `VAR.PUB`.

- **Home Assistant:** použij kompatibilní integraci, která načte `entities.json` a vyhledá stejnojmenné symboly v `.pub`. Atributy Taktu samy zařízení do Home Assistantu nenainstalují. `[HaButton]` jen poskytuje povelový bit; jeho obsluhu a vynulování píšeš v Taktu. Schopnosti klienta a to, co překladač dokáže popsat, jsou dvě různé věci. U textových senzorů starší klient potřebuje podporu `STRING[N]` a jeho kódování; podporu `double`/LREAL ověř zvlášť.
- **Web:** stránka a její přístup k PLC datům jsou vlastní vrstva (například WebMaker). `.web.json` říká, jak stav rozbalit a jaké kódy použít, negeneruje HTML ani JavaScript stránky. Vlastní prvek z ukázky čte `web_demo.status`; bit 0 odpovídá `indicator`. Skupiny `lights` a `commands` navíc generují zpracování povelů. Používej kódy z aktuálních metadat, ne ručně odvozené z pořadí prvků ve starém souboru.
- **Shoda sestavy:** znovu nasaď metadata i správný export symbolů spolu se změněným PLC programem. Identifikátor `revision` v obou JSON souborech odpovídá hodnotě `TaktRevision` v programu. Není to verze dokumentace ani číslo commitu. Pokud klient shodu nekontroluje, ověř ji před použitím dat nebo povelů.

Povely webového přehledu se spotřebují před hlavním cyklem Taktu a kanál se vynuluje; stavy se připravují až po hlavním cyklu a připojených ST programech. Kanál není fronta ani potvrzení povelu. Dva příliš rychlé zápisy se mohou přepsat.

## Když klient nevidí stav

1. V Mosaicu ověř, že `.pub` vznikl a že je z aktuálního sestavení, ne z dřívějšího pokusu.
2. Vyhledej symbol přesně podle `.pub` a metadat. Interní ladicí jména xPRO nejsou náhradou za zveřejněná jména. U pole nebo struktury ověř cestu včetně indexu a směr.
3. Porovnej revize a ověř typ hodnoty, který klient opravdu umí načíst. Překladač odmítne neplatnou definici webu (chyba [TK5012](/cs/diagnostika-taktu/#tk5012)) i kolidující identifikátory entit (chyba [TK5010](/cs/diagnostika-taktu/#tk5010)).
4. Na simulátoru změň `command` a sleduj `indicator`; skutečné ovládání fyzického zařízení připoj až po ověření povelového rozhraní a bezpečných mezí v PLC programu.
