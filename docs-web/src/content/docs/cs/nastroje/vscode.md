---
title: VS Code
slug: cs/vscode
description: Rozšíření Takt Workbench pro projekty Mosaicu, Structured Text, xPRO a Takt, od psaní po nahrání do PLC.
---

Rozšíření **Takt Workbench** udělá z VS Code prostředí pro programy Foxtrotu. Pracuje s běžnými projekty Mosaicu, s projekty, které používají Takt, i se samotným Taktem. Podle obsahu složky pozná, co jsi otevřel, a nabízí jen to, co tam má smysl.

## Co potřebuješ

| Chceš | Kromě VS Code potřebuješ |
| --- | --- |
| Procházet projekty, upravovat `.st`, `.mos` a `.takt` | nic |
| Sestavit, spustit v simulátoru, nahrát do PLC | Mosaic a [TaktAutomation s TaktBridge](/cs/takt-automation/) |
| Sestavit projekt pro Foxtrot 2 bez Taktu | stačí Mosaic; když chybí TaktAutomation, použije se jeho překladač MosaicL |
| Kontrolovat Takt, mít doplňování a graf | překladač [`takt.exe`](/cs/instalace-nastroju/) |

Pokud Takt nepoužíváš, jeho překladač nepotřebuješ a rozšíření se o něm nezmíní.

## Instalace

1. Nainstaluj [VS Code](https://code.visualstudio.com/Download) 1.100 nebo novější.
2. V pohledu **Extensions** zvol [**Install from VSIX…**](https://code.visualstudio.com/docs/configure/extensions/extension-marketplace#_install-from-a-vsix) a vyber `takt-workbench-<verze>.vsix`.
3. Otevři složku s projektem přes **File → Open Folder…** a potvrď, že jí důvěřuješ. V omezeném režimu můžeš procházet a upravovat, ale žádný program se nespustí.

Ikona **PLC** v postranní liště otevře dva pohledy. **Projekty** ukazují projekty ve složce. **Nástroje** ukazují, který Mosaic, TaktAutomation a překladač Taktu se našly a kde.

### Nastavení

Obvykle nemusíš nastavovat nic. Mosaic se hledá mezi nainstalovanými, TaktAutomation u toho Mosaicu, do kterého jsi nainstaloval TaktBridge, a potom v `PATH`. Překladač Taktu se bere z `takt.automation.json` projektu, jinak z `PATH`. Vyplněná cesta má vždy přednost.

| Nastavení | Význam |
| --- | --- |
| `taktWorkbench.mosaic.path` | Absolutní cesta ke složce `Application` s `Mosaic.exe`. |
| `taktWorkbench.automation.path` | Absolutní cesta k `TaktAutomation.exe`. |
| `taktWorkbench.mosaic.startupMonitor` | Kde Mosaic otevřít: `primary`, `secondary`, pořadí nebo název obrazovky. Prázdné ponechá obvyklé místo. |
| `taktWorkbench.takt.compilerPath` | Absolutní cesta k `takt.exe`. |
| `taktWorkbench.takt.codeLens` | Nad deklaracemi Taktu ukáže volání, události a hloubku volání. Výchozí je zapnuto. |

Jazyk rozšíření se řídí jazykem VS Code; k dispozici je angličtina a čeština.

## Projekty

Otevři složku se skupinou `.mpr`, složku nad ní, nebo složku jednoho projektu; skupina se najde až dvě úrovně nad ní. Složka nebo pracovní prostor může obsahovat více skupin a projektů Taktu najednou. Soubor `.taktproj`, který patří k projektu Mosaicu, je vidět pod tímto projektem, ne podruhé zvlášť.

Příkazy pracují s **aktivním projektem**. Je to projekt souboru, který upravuješ; u ostatních souborů naposledy použitý. Stavový řádek ho ukazuje i s cílem, například `House · simulátor`. Kliknutím vybereš jiný.

## Příkazy

Příkazy jsou v paletě příkazů pod **PLC**, nejčastější i ve stavovém řádku a u projektu v pohledu **Projekty**.

| Příkaz | Co udělá |
| --- | --- |
| **Sestavit** | Uloží změny a sestaví aktivní projekt. Projekt Mosaicu sestaví Mosaic včetně Taktu, samostatný `.taktproj` přeloží překladač Taktu do xPRO. Zkratka je Ctrl+Shift+B. |
| **Zkontrolovat projekt Taktu** | Zkontroluje projekt Taktu aktivního souboru bez sestavení. Soubor `.takt` bez projektu zkontroluje samostatně. |
| **Spustit v simulátoru** | Sestaví projekt a nahraje ho do simulátoru se **studeným restartem**, takže se vynulují všechny proměnné. Podporovaný je jen simulátor K a obsluhuje vždy jen jeden spuštěný Mosaic. |
| **Zastavit simulátor (HALT)**, **Spustit program v simulátoru (RUN)…** | Zastaví program v simulátoru a znovu ho spustí s restartem, který vybereš. |
| **Nahrát do PLC…** | Sestaví projekt a po tvém potvrzení ho nahraje do [skutečného PLC](#nahrání-do-skutečného-plc). |
| **Zastavit PLC (HALT)…**, **Spustit program v PLC (RUN)…** | Po tvém potvrzení zastaví nebo spustí program ve [skutečném PLC](#halt-a-run-skutečného-plc). |
| **Zobrazit stav simulátoru nebo PLC** | Režim a nahraný program. |
| **Otevřít v Mosaicu** | Otevře projekt v Mosaicu a v případě potřeby ho spustí. |
| **Zobrazit graf závislostí** | [Graf](#graf-závislostí-a-sekvence) projektu Taktu. |
| **Otevřít skupinu projektů…**, **Vybrat projekt…**, **Obnovit projekty a nástroje**, **Zobrazit výstup** | Skupina mimo složku, aktivní projekt, nové hledání projektů a nástrojů, podrobný výpis. |

**Spustit v simulátoru** se nabízí u projektu, který má v Mosaicu zvolený simulátor, **Nahrát do PLC…** u projektu s pevnou IP adresou. Cíl se mění v Mosaicu, proto se obě tlačítka nikdy nenabízejí u stejného projektu.

### Chyby

Chyby Mosaicu i překladače Taktu jsou v panelu **Problems**; kliknutí otevře řádek. Chyba je tam jednou, i když ji hlásí editor i sestavení. Když řádek opravíš, zpráva posledního sestavení z něj zmizí. Čísla `TK…` dohledáš v [příručce diagnostik](/cs/diagnostika-taktu/).

### Vlastní úlohy

Projekt může mít úlohu v `.vscode/tasks.json`, například k volbě výchozího sestavení:

```json
{
  "version": "2.0.0",
  "tasks": [
    { "type": "plc", "action": "build", "project": "House/Main/Main.plc", "group": { "kind": "build", "isDefault": true } }
  ]
}
```

`action` je `build` nebo `check`. `project` je soubor `.plc`, `.mpr`, `.taktproj` nebo `.takt` s cestou od otevřené složky. Přímo uvedený `.taktproj` se přeloží jen do xPRO, i když patří k projektu Mosaicu.

## Nahrání do skutečného PLC

Nahrání používá příkaz [`plc deploy`](/cs/takt-automation/#fyzické-plc) programu TaktAutomation se všemi jeho kontrolami. Jednou ho připrav:

1. V Mosaicu nastav projektu připojení přes Ethernet s pevnou adresou a vypni online změny.
2. Doplň adresu do `plc.allowedTargets` v `settings.json` programu TaktAutomation. Rozšíření to za tebe nikdy neudělá; u nepovolené adresy řekne, co doplnit.

Před nahráním otevři projekt v Mosaicu a zapni v něm komunikaci s PLC. Rozšíření ji samo nezapíná; bez ní se nahrání odmítne a nic se neodešle.

**Nahrát do PLC…** pak proběhne takto:

1. Ověří, že je adresa povolená, online změny jsou vypnuté a že odpovídá PLC očekávaného typu.
2. Sestaví projekt.
3. Vybereš teplý restart, který zachová proměnné RETAIN, nebo studený, který vynuluje všechno.
4. Okno ukáže adresu, typ a režim PLC, program, sestavení a restart. Nahrání začne teprve po tvém potvrzení. Běží-li v PLC program jiného jména, jeho nahrazení potvrdíš ještě jednou.

:::caution[PLC se při nahrávání zastaví]
Při výměně programu se mohou změnit výstupy. Nahrávej, jen když to připojená zařízení snesou.
:::

Zatím lze nahrávat jen do CP-1001. Do ostatních centrálních jednotek nahraj program v Mosaicu.

### HALT a RUN skutečného PLC

**Zastavit PLC (HALT)…** a **Spustit program v PLC (RUN)…** pracují s programem, který už v PLC je; nic nesestavují ani nenahrávají. Adresa musí být povolená a projekt otevřený v Mosaicu, stejně jako u nahrání. Okno ukáže adresu, typ a režim PLC a co se stane; dokud ho nepotvrdíš, nic se neodešle.

- **Nejdřív v Mosaicu vypni komunikaci s PLC.** PLC přijímá tyto povely jen od jednoho spojení a Mosaic ho drží.
- Teplý nebo studený restart běžícího programu ho nejdřív asi na 5 sekund zastaví.
- Po HALT program nic neřídí, dokud ho znovu nespustíš.

## Structured Text a xPRO

Ve složce s projektem Mosaicu se soubory `.st` otevřou jako **Mosaic Structured Text** a soubory `.mos` jako **Mosaic xPRO**. Přednost má nastavení `files.associations`. Oba jazyky mají zvýraznění, sbalování a komentáře. Pro Structured Text navíc funguje:

- osnova souboru a **Go to Symbol in Editor**,
- **Go to Definition**, nápověda pod myší a doplňování funkcí, bloků, typů, proměnných a členů ze zdrojů projektu,
- šablony a **Format Document**, který píše klíčová slova velkými písmeny.

Rozšíření čte jen zdroje projektu. Obsah knihoven `.mlb` nezná; chyby hlásí sestavení.

Soubor, který by Mosaic přečetl špatně, má varování s rychlou opravou: soubor s konci řádků LF, který Mosaic přeloží jako prázdný, a UTF-8 bez značky BOM. Existující soubor ve Windows-1250 se v tomto kódování otevře i uloží.

## Takt

- Sémantická kontrola běží při psaní, s uloženou konfigurací, knihovnami a katalogy projektu.
- **Trigger Suggest** ukáže jména viditelná v daném místě. Po tečce nabízí členy objektu, jmenného prostoru, výčtu nebo symboly IEC. U volání vidíš signaturu.
- U atributů pro web a Home Assistant se nabízejí i profily, vlastnosti, segmenty a členy kontraktů, včetně vlastních knihoven.
- Neaktivní větve preprocesoru jsou ztlumené podle cíle a symbolů projektu. Patří-li zdroj do více projektů, netlumí se.

Konečné slovo má vždy **Zkontrolovat projekt Taktu** nebo **Sestavit** nad uloženými soubory.

### Graf závislostí a sekvence

**Zobrazit graf závislostí** projekt podle potřeby zanalyzuje a otevře graf. Stejná data získáš i bez editoru:

```powershell
takt check FirstCycle.taktproj --dependency-graph dependencies.json
```

| Pohled | K čemu slouží |
|---|---|
| **Instance** a **Typy** | Strom instancí, jejich vazby a deklarované typy. Vazba reference není důkaz směru toku dat. |
| **Volání**, **Události**, **Cykly** | Staticky známá volání, uživatelské události a cykly grafu. Zúžení pomocí rozsahu a filtrů usnadní orientaci. |
| **Provádění**, **Dopad** | Možné dosažitelné uzly od vstupu nebo v okolí vybraného symbolu, nikoli garantovaný průběh ani analýza hodnot. |
| **Sekvence** | Možný průběh synchronního vykonávání včetně alternativ, smyček a nepřímých cílů. Nejde o nový běh ani o měření doby cyklu. |

Dvojklik naviguje do zdroje, je-li graf aktuální. **Analyzovat** aktualizuje data z uloženého projektu. **Exportovat JSON** uloží zobrazený výběr, zatímco volba příkazové řádky vytvoří celý výstup. Po změně zdroje nebo neúspěšné analýze můžeš vidět dřívější graf označený jako **zastaralý**; neber ho jako popis posledních změn.

## Když to nefunguje

| Příznak | Co ověřit |
| --- | --- |
| Chybí **Sestavit** nebo **Spustit v simulátoru**. | Důvěřuje VS Code složce? Je projekt v pohledu **Projekty** a je aktivní ten správný? |
| „TaktAutomation nebyl nalezen.“ | Nainstaluj do Mosaicu [TaktBridge](/cs/takt-automation/), nebo nastav cestu. Potom spusť **Obnovit projekty a nástroje**. |
| PLC příkaz odmítlo, protože jeho programovací kanál drží jiné spojení. | Vypni v Mosaicu komunikaci s PLC, případně zavři jiné programy připojené k PLC. |
| U jazyka souboru `.takt` je napsáno, že se překladač nenašel. | Nastav `taktWorkbench.takt.compilerPath`, nebo přidej `takt.exe` do `PATH`. |
| Sestavení v Mosaicu stále běží. | Vypršelo jen čekání. Výsledek ukáže `TaktAutomation.exe build status <buildId>` s číslem ze zprávy; sestavení nespouštěj znovu. |
| Rozšíření tě žádá, abys přešel do Mosaicu a zavřel okno. | Mosaic čeká na odpověď, kterou za tebe rozšíření nesmí dát. |
| PLC není povolené. | Doplň jeho adresu do `plc.allowedTargets`, viz [Nahrání do skutečného PLC](#nahrání-do-skutečného-plc). |
| Cokoli dalšího. | **Zobrazit výstup** a [`doctor`](/cs/takt-automation/#kontrola-instalace). |
