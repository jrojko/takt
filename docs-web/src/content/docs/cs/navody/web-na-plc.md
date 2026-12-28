---
title: Vlastní web na PLC
slug: cs/web-na-plc
description: Od zpřístupnění lampy přes návrh stránky a náhled na počítači po otevření webu hostovaného na PLC.
---

Lampu z [prvního projektu](/cs/prvni-projekt/) teď ovládneš z prohlížeče. Stránku servíruje samo PLC: není potřeba žádný další server ani cloud. Stav lampy drží program, stránka ho jen čte a posílá požadavek na změnu.

## Předpoklady

- Program funguje [v simulátoru](/cs/simulator-a-hledani-chyb/) a víš, jak ho [nahrát do PLC](/cs/nasazeni-na-plc/).
- PLC řady L (CP-1001). Jiné řady nejsou s tímto webem vyzkoušené.
- Projekt Mosaicu s [TaktBridge](/cs/nastroje-a-mosaic/#přímé-sestavení-s-taktbridge).
- Pro grafický návrh Node.js 20 nebo novější a checkout repozitáře Takt s nainstalovanými balíčky (`npm ci` v jeho kořeni). Hotovou stránku z tohoto návodu lze použít i bez Designeru.

## 1. Zpřístupni lampu

K proměnné přidej dva atributy. `[Switch]` říká, že jde o přepínač, který lze číst i nastavit. `[Expose]` ho nabídne klientům pod trvalým označením `lamp`.

```takt source=examples/handbook/web-and-ha/FirstCycle.takt
```

Chování programu se nezměnilo. Tlačítko přepíná lampu dál a web je jen další způsob, jak změnit tutéž proměnnou. Proto stačí na lampu kdykoli kliknout a příští stisk tlačítka ji zase obrátí.

`"lamp"` je identita zařízení. Název `Kitchen lamp` můžeš kdykoli změnit, identitu ne: odkazují na ni stránky i Home Assistant. Další druhy zařízení, jako světlo se stmíváním nebo žaluzie, popisují [kontrakty entit](/cs/kontrakty-entit/).

## 2. Doplň projekt

```json source=examples/handbook/web-and-ha/FirstCycle.taktproj
```

`web` je složka se zdroji stránek. `export.webDirectory` je složka, kterou Mosaic při nahrání přenese do `//WWW` v PLC. `haDirectory` a `homeAssistant` využije až [další návod](/cs/home-assistant-v-praxi/). Všechny cesty se počítají od souboru `.taktproj`, který má ležet ve složce projektu Mosaicu.

```powershell
takt build FirstCycle.taktproj
```

**Očekávaný výsledek:** v `out` přibyl katalog `FirstCycle.export.json`, zdroj `FirstCycle.public.st` a výpis hlásí `1 contract entit(ies)`. Adresy v katalogu ještě nejsou, ty určí až Mosaic.

## 3. Navrhni stránku

Hotové soubory ke stažení: [site.json](/generated/examples/web-and-ha/web/site.json.txt) a [lampa.json](/generated/examples/web-and-ha/web/pages/lamp.json.txt). Ulož je bez koncovky `.txt` jako `web/site.json` a `web/pages/lamp.json`. `site.json` popisuje celý web, každá stránka má vlastní soubor:

```json source=examples/handbook/web-and-ha/web/pages/lamp.json
```

Prvek `field` čte vlastnost `Value` zařízení `contract:lamp:` a po kliknutí do ní zapíše novou hodnotu. `contract:` znamená zařízení zpřístupněné pomocí `[Expose]`, potom následuje jeho označení. Za poslední dvojtečkou je klíč členu; samostatná proměnná ho má prázdný.

Totéž sestavíš myší ve Web Designeru. Spusť ho z kořene repozitáře s cestou ke svému projektu:

```powershell
node TaktWeb/designer/server.mjs --project C:\Projects\FirstCycle\FirstCycle.taktproj
```

S balíčkem Web Designeru použij `designer\server.mjs` z jeho složky a přidej volbu `--takt` s cestou k `takt.exe`.

1. V katalogu komponent najdi **Kitchen lamp** a přetáhni ji na stránku.
2. Ulož změny (Ctrl+S).
3. Klávesou **F5** přepni do náhledu a na přepínač klikni.

**Očekávaný výsledek:** přepínač v náhledu mění stav. Data jsou simulovaná, k PLC se Designer při návrhu nepřipojuje. Karta **Simulace** umí předvést i pomalou odezvu, výpadek a odmítnutý povel. Podrobnosti jsou v kapitole [Web Designer](/cs/web-designer/).

## 4. Přelož v Mosaicu

1. Do projektu Mosaicu zařaď `out\FirstCycle.public.st` a za něj `FirstCycle.takt`. Při ručním sestavení místo něj `FirstCycle.mos`.
2. Zapni generování souboru `.pub` a automatické posílání souborů do PLC. Jména voleb jsou v kapitole [Public a integrace](/cs/public-a-integrace/#nastav-export-v-mosaicu).
3. Ve WebMakeru založ uživatele webu, který smí hodnoty měnit.
4. Použij **Přeložit vše**. Po úspěšném překladu se sám spustí `takt mosaic-verify`: porovná rozložení paměti s mapou, doplní adresy a zabalí stránky.

Při ručním sestavení spusť kontrolu sám:

```powershell
takt mosaic-verify FirstCycle.taktproj --map Sysgen\FirstCycle.map
```

**Očekávaný výsledek:** výpis obsahuje `mosaic-verify: PASS` a ve složce `SendRoot\WWW` leží tyto soubory. Když kontrola neprojde (chyba [TK5021](/cs/diagnostika-taktu/#tk5021)), nic nenahrávej.

| Soubor | Obsah |
| --- | --- |
| `TKLIVE.HTM`, `TKLIVE.JS`, `TKLIVE.GZ`, `TKSTYLE.CSS` | Tvoje stránky a program, který je vykresluje. |
| `INDEX.HTM` | Přesměruje z adresy PLC na `TKLIVE.HTM`. Nevznikne, pokud ve složce leží úvodní stránka jiného webu. |
| `TKBIND.JS`, `TKBIND.GZ`, `TKREV.JS` | Adresy hodnot a označení sestavení. |
| `TKD1.XML`, `TKRUN.XML` | Šablony, přes které stránka čte a zapisuje. |

## 5. Nahraj a otevři

Nahraj program i se složkou `SendRoot` podle návodu [Příprava a nasazení na PLC](/cs/nasazeni-na-plc/#5-nahraj). Potom v prohlížeči otevři adresu PLC, případně přímo `TKLIVE.HTM`, a přihlas se uživatelem z WebMakeru.

**V PLC se změní** program a soubory ve `//WWW` se stejným jménem. Vlastní stránky WebMakeru s jinými jmény zůstanou.

## 6. Ověř

1. Stránka ukazuje skutečný stav lampy.
2. Po kliknutí na přepínač se změní `G_lamp` v ladění Mosaicu.
3. Po stisku tlačítka se změna objeví na stránce.
4. Vypni PLC. Stránka musí ukázat, že data nejsou platná, ne poslední stav jako skutečný.

Po další změně programu nahraj vždy program i soubory z téhož překladu. Otevřená stránka změnu sestavení pozná, nic nezapíše a načte se znovu. Změníš-li jen vzhled stránek, stačí v Designeru **Nahrát web do PLC** a program běží dál.

:::caution[Přihlášení k webu nechrání jednotlivé hodnoty]
Kdo se přihlásí účtem s právem zápisu, může měnit všechno, co je zpřístupněné. Meze a blokování patří do programu v PLC. Web PLC nevystavuj do internetu.
:::

## Když to nefunguje

| Příznak | Co ověřit |
| --- | --- |
| V katalogu Designeru lampa není. | Proběhl `takt build` a je u proměnné `[Expose]`? |
| `SendRoot\WWW` je prázdná. | Proběhl `takt mosaic-verify` a je nastavené `export.webDirectory`? |
| Prohlížeč otevře původní web. | Otevři přímo `TKLIVE.HTM`. |
| Stránka hlásí jiné sestavení. | Nahraj program i `SendRoot` z téhož překladu. |
| Hodnota se čte, ale nejde změnit. | Má přihlášený uživatel právo zápisu? |

Další krok je [zařízení v Home Assistantu](/cs/home-assistant-v-praxi/).
