---
title: Prvky a chování webu na PLC
slug: cs/web-runtime
description: Stavební prvky stránek, výrazy, zobrazení hodnot a chování webu při povelech, výpadku a novém programu.
---

Runtime je program v prohlížeči, který z popisu stránek a katalogu projektu vykreslí web. V PLC leží jen jeho soubory, řízení na něm nezávisí. Většinu voleb níže nastavíš [v Designeru](/cs/web-designer/); jejich jména potřebuješ při ruční úpravě JSON.

## Prvky stránky

| Prvek | K čemu je |
| --- | --- |
| `text` | Text nebo hodnota. `format`: `date`, `datetime`, `time`, `duration`. Nenastavené datum se ukáže jako „—“. |
| `value`, `stat` | Číslo s jednotkou, `stat` s popiskem jako souhrn. `decimals` určí počet desetinných míst. |
| `field` | Upravitelná hodnota nebo přepínač. `scale` a `unit` převedou jednotky: doba v ms se s `scale` 60000 zadává v minutách. |
| `button` | Akce. Vzhled určuje `style`: `primary` nebo `large`. |
| `table` | Tabulka zařízení, na telefonu poskládaná pod sebe. |
| `row`, `column`, `grid` | Rozložení. Pojmenované varianty: `cards`, `stats`, `list`, `tiles`, `dashboard`, `columns`, `floor` a další. |
| `canvas` | Volná plocha, například půdorys s obrázkem. |
| `symbol`, `blindPlan`, `badge` | Značka, žaluzie a štítek na půdorysu. |
| `coverView`, `blindPreview`, `tank`, `saunaView` | Názorný obrázek vrat a žaluzií, nádrže a sauny. |
| `panel`, `image`, `link` | Orámovaná skupina, obrázek a odkaz. |
| `repeat`, `search` | Opakování šablony pro kolekci zařízení a hledání v ní. |
| `widget`, `detail` | Vlastní widget a widget vybraný podle druhu zařízení. |
| `forecast` | [Předpověď počasí](#předpověď-počasí). |

Každý prvek může mít `visible`: zobrazí se jen při hodnotě `true`. Úplný seznam prvků a jejich povinných polí je ve schématu `TaktWeb/runtime/schema.json`, podle kterého Designer stránky kontroluje.

## Výrazy

Místo pevné hodnoty lze použít objekt s klíčem `ref`:

| `ref` | Význam |
| --- | --- |
| `property` | Vlastnost zařízení. |
| `state` | Stav stránky, například právě vybrané zařízení. |
| `input` | Vstup widgetu. |
| `item` | Položka kolekce, kterou se prvek opakuje. |
| `count` | Počet zařízení, která splňují podmínku. |
| `entity` | Jiná entita téhož zařízení, určená pomocí `key`. |
| `event` | Hodnota, kterou uživatel právě zadal. |
| `map` | Převod podle tabulky `cases` s hodnotami `default` a `missing`. |
| `all` | Platí všechny podmínky v `of`. |

Bez platných dat je výsledek neznámý. Prvek pak neukazuje poslední hodnotu jako skutečnou.

## Čtení a povely

- **Čtení:** stránka se ptá podle období segmentů. V každé odpovědi ověří, že data pocházejí ze stejného překladu.
- **Povel:** před odesláním zkontroluje meze, stav RUN a shodu programu. Potom pošle jediný požadavek a znovu načte hodnoty.
- **Nejistý výsledek:** ohlásí ho a povel neopakuje. Ověř skutečný stav a rozhodni sám.
- **Nový program v PLC:** stránka nic nezapíše a načte se znovu. Pokud se ani pak nesejde s programem, nahraj program i soubory z jednoho překladu.

Přesná pravidla má kapitola [Povely a klienti](/cs/export-povely-a-klienti/). Runtime nabízí jen zařízení, která mají v katalogu povolený web.

## Vzhled

Uživatel si v postranním panelu volí světlý nebo tmavý režim, případně podle systému. Volba zůstane v jeho prohlížeči. Barvy ze `site.json` platí pro světlý režim, tmavý z nich přebírá `accent`.

## Jazyk

Klíč `"language"` v `site.json` má hodnotu `"en"` nebo `"cs"`. Web bez klíče je starší a zůstává český. Řídí hlášení runtime, čísla a data: anglický web ukáže `21 Dec 2026` a desetinnou tečku. Texty ze stránek a názvy z programu zůstávají, jak jsou napsané.

## Předpověď počasí

`forecast` stahuje data ze služby [Open-Meteo](https://open-meteo.com) přímo v prohlížeči, takže zařízení potřebuje internet. PLC se neúčastní.

- Odesílá se jen poloha zaokrouhlená přibližně na kilometr.
- Data se stahují nejvýš jednou za půl hodiny. Bez internetu zůstává poslední předpověď nejdéle 24 hodin.
- Služba je zdarma jen pro nekomerční použití a vyžaduje uvedení zdroje, které prvek zobrazuje.

## Místní zkouška

Stránky vyzkoušíš v [Designeru klávesou F5](/cs/web-designer/#pracovní-postup). Skutečná data ukáže až web nahraný v PLC, protože hodnoty dodává jeho webový server.

## Balení

`takt mosaic-verify` zabalí web do `export.webDirectory` při každém překladu. [Seznam souborů](/cs/web-na-plc/#4-přelož-v-mosaicu) je v návodu. Web bez projektu Taktu zabalíš ručně:

```powershell
node TaktWeb/runtime/pack-foxtrot-l.mjs --index web SendRoot/WWW
```

`--index` přidá `INDEX.HTM`, který z adresy PLC otevře tento web. Nepoužívej ho, pokud chceš zachovat úvodní stránku WebMakeru. Projekt se sdílenými knihovnami potřebuje jako třetí argument jejich složku.
