---
title: Web Designer
slug: cs/web-designer
description: Návrh stránek nad katalogem projektu, náhled se simulovanými daty a nahrání webu do PLC.
---

Web Designer je editor stránek, který běží na tvém počítači v prohlížeči. Nabízí zařízení z katalogu, který vytvořil překladač, takže se nemůžeš splést v adrese ani typu hodnoty. První stránkou tě provede [návod](/cs/web-na-plc/).

## Spuštění

Potřebuješ Node.js 20 nebo novější. Z kořene repozitáře:

```powershell
node TaktWeb/designer/server.mjs --project C:\Projects\FirstCycle\FirstCycle.taktproj
```

V rozbaleném balíčku je server v `designer\server.mjs` a cestu k překladači zadej volbou `--takt`.

Ve Windows stačí i dvojklik na `designer\start-designer.bat`; ukončí ho `stop-designer.bat`. Jejich hlášení jsou česky, když je proměnná prostředí `TAKT_DESIGNER_LANGUAGE` nastavená na `cs`. Designer je dostupný jen z tohoto počítače na `http://127.0.0.1:8766/designer/`.

| Volba | Význam |
| --- | --- |
| `--project <.taktproj>` | Projekt otevřený po startu. |
| `--shared-library <složka>` | Sdílená knihovna widgetů. Výchozí je `Dokumenty\Takt\Knihovna widgetů`, v anglickém systému `Widget library`; existující složka má přednost. |
| `--takt <takt.exe>` | Překladač pro **Přeložit projekt**. Jinak se použije překladač sestavený v repozitáři. |
| `--port <číslo>` | Jiný port. |
| `--no-window` | Neotevře okno prohlížeče. |

## Jazyk

Designer mluví česky a anglicky. Při prvním spuštění se řídí jazykem prohlížeče, potom volbou **Zobrazení → Jazyk**.

Web má vlastní jazyk, nezávislý na jazyku Designeru. Nastavíš ho ve vlastnostech webu volbou **Jazyk webu** a uloží se do `site.json` jako `"language": "en"`; Designer ho zapíše do každého nového webu. Starší web bez tohoto klíče zůstává český. Určuje hlášení, zápis čísel a dat a výchozí texty nových prvků. Názvy a texty, které jsi napsal, se nepřekládají. Nový web dostane jazyk Designeru.

## Soubory webu

| Soubor | Obsah |
| --- | --- |
| `web/site.json` | Název a jazyk webu, navigace, barvy, výchozí stránka, displeje pro náhled. |
| `web/pages/<id>.json` | Jedna stránka. |
| `web/assets/` | Obrázky, například půdorysy. |
| složka knihovny | Vlastní widgety, každý v jednom souboru. |

Složku webu určuje klíč [`web`](/cs/taktproj/#web-a-home-assistant) v projektu. Soubory lze upravovat i ručně: Designer změnu na disku pozná a při střetu se zeptá. Při ukládání soubor přeformátuje.

## Pracovní postup

1. **Přeložit projekt** obnoví katalog zařízení. Potřebuješ ho po každé změně `[Expose]` nebo atributů.
2. Přetáhni zařízení z karty **Komponenty** na stránku nebo na půdorys. Vyber, jak se má zobrazit.
3. Ve vlastnostech prvku nastav vazby a akce. Nabízejí se jen zdroje odpovídajícího typu, nevhodné jsou zakázané s vysvětlením.
4. **F5** přepíná **Návrh** a **Náhled**. Karta **Simulace** předvede běžný provoz, pomalou odezvu, zastaralá data, výpadek a odmítnutý povel.
5. **Diagnostika** ukáže chyby. Klepnutím přejdeš na chybný prvek.
6. Ulož pomocí Ctrl+S.

| Potřebuješ | Použij |
| --- | --- |
| Totéž pro všechna zařízení z pole | Kolekci: jedna šablona pro všechny položky. |
| Opakovaný vlastní prvek | Widget. Úprava se projeví všude, kde je použitý. |
| Stejné widgety ve více projektech | Sdílenou knihovnu. Web na ni odkazuje jako `shared:<jméno>`. |
| Značky na půdorysu | Volnou plochu s obrázkem na pozadí. |
| Vyzkoušet telefon a tablet | **Zobrazení → Upravit displeje**. |

## Zabalení a nahrání

Při překladu v Mosaicu se web zabalí sám. Tlačítka potřebuješ jen při změně stránek bez změny programu:

| Tlačítko | Co udělá |
| --- | --- |
| **Zabalit pro PLC** | Zapíše soubory webu do `export.webDirectory`. Do PLC nic nenahraje. |
| **Nahrát web do PLC** | Porovná web s PLC, po potvrzení nahraje jen změněné soubory a ověří je. Program běží dál. |

Nahrání Designer odmítne, pokud v PLC neběží stejný překlad téhož projektu. Tehdy nahraj program z Mosaicu. Adresu PLC napoprvé navrhne podle projektu Mosaicu; zkontroluj ji. Po nahrání obnov stránku v prohlížeči.

## Omezení

- Designer neukazuje skutečná data z PLC. K tomu slouží web nahraný v PLC.
- Mezery a šířky sloupců nelze nastavit volně, jen výběrem rozložení.
- Barvy platí pro celý web.
- Kroky zpět se ztratí u souboru, který mezitím změnil jiný editor.
