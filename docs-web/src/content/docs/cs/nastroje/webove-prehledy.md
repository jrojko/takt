---
title: Popis webového přehledu
slug: cs/webove-prehledy
description: Formát webview.json pro vlastní stránku, která čte zabalené stavy a posílá číselné povely.
---

Webový přehled je starší způsob, jak připojit vlastní stránku, například z WebMakeru. Překladač zabalí stavy do 32bitových čísel, přidělí kódy povelů a popíše obojí v metadatech. Stránku samotnou nevytváří. Pro nový web použij [kontrakty](/cs/kontrakty-entit/) a [Web Designer](/cs/web-designer/).

Popis ulož jako `*.webview.json` a uveď ho v projektu v poli [`webViews`](/cs/taktproj/#web-a-home-assistant):

```json
{
  "name": "web_ground_floor",
  "command": "web_cmd",
  "ui": { "title": "Ground floor" },
  "groups": [
    { "name": "lights", "kind": "lights", "commandBase": 4096,
      "items": [ { "symbol": "GroundFloor.hall", "ui": { "room": "hall" } }, { "symbol": "GroundFloor.kitchen" } ] },
    { "name": "windows", "kind": "bits",
      "items": [ { "symbol": "GroundFloor.windows[0]" }, { "symbol": "IO.OK101" } ] },
    { "name": "blinds", "kind": "commands", "commandBase": 0, "commandMember": "cmd",
      "items": [ { "symbol": "GroundFloor.z101", "state": "GroundFloor.z101.position", "field": "z101" } ] },
    { "name": "cycles", "kind": "field", "symbol": "GroundFloor.cycles" }
  ]
}
```

## Klíče

| Klíč | Význam |
| --- | --- |
| `name` | Jméno zveřejněné struktury a souboru `<name>.web.json`. |
| `command` | Jméno proměnné typu `UINT`, do které stránka zapisuje kód povelu. |
| `groups[].name` | Jméno pole se stavem. |
| `groups[].kind` | Druh skupiny, viz níže. |
| `groups[].commandBase` | První kód povelů. Povinný u `lights` a `commands`. |
| `groups[].commandMember` | Celočíselný člen, do kterého se povel zapíše. Povinný u `commands`. |
| `items[].symbol` | Vstup nebo výstup `IO.<jméno>`, globální proměnná nebo cesta od programu, například `GroundFloor.windows[0]`. |
| `items[].state`, `items[].field` | U `commands`: vlastní pole se stavem a jeho jméno. |
| `ui` | Libovolná data pro stránku. Překladač je jen přenese. |

## Druhy skupin

Pořadí položky `n` se u kódů počítá od nuly, není-li uvedeno jinak.

| `kind` | Položky | Stav | Povely |
| --- | --- | --- | --- |
| `bits` | `bool` | Bit `n` v poli `<skupina>`, po 32 položkách `<skupina>2` a další | – |
| `lights` | Světlo se členem `state` nebo zapisovatelný `bool` | Jako `bits` | Pro n-tou položku **od jedné**: zapnout `commandBase + n·16 + 1`, vypnout `commandBase + n·16 + 2` |
| `commands` | Instance komponenty | Volitelné pole podle `state` | `commandBase + n·16` až `+ 15`; do `commandMember` se zapíše 0 až 15 |
| `field` | Jedna skalární hodnota v `symbol` | Pole `<skupina>` s nezměněnou hodnotou | – |

Kódy si nepočítej ručně. Stránka je má číst z vygenerovaného `<name>.web.json`, který obsahuje i `revision` ke kontrole [shody s programem](/cs/public-a-integrace/#připoj-klienta-k-výstupům-téhož-překladu). Adresy v něm nejsou, ty jsou v `.pub`.

## Chování za běhu

Povel se provede před hlavní metodou programu a proměnná povelu se vynuluje. Stavy se zabalí na konci cyklu. Zapnutí světla zapisuje přímo stav, takže opakovaný povel světlo nepřepne zpátky.

:::caution[Povely se mohou ztratit]
Povel nemá pořadové číslo ani potvrzení. Dva rychlé zápisy se mohou přepsat. Kde na tom záleží, použij kontrakty.
:::

## Co překladač kontroluje

Existenci symbolů, jejich typy a zapisovatelnost, kolize jmen a překrytí rozsahů kódů (chyba [TK5012](/cs/diagnostika-taktu/#tk5012)). Neplatný JSON ohlásí jako chybu projektu (chyba [TK0100](/cs/diagnostika-taktu/#tk0100)). Skupina `commands` pracuje jen s komponentami Taktu, ne s funkčními bloky ze ST.
