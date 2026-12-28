---
title: Zařízení v Home Assistantu
slug: cs/home-assistant-v-praxi
description: Připojení lampy z prvního projektu do Home Assistantu a ověření, že se stav shoduje s PLC.
---

Tentýž atribut, který lampu nabídl [webu](/cs/web-na-plc/), ji nabídne i Home Assistantu. Adresy ani seznam entit do něj neopisuješ: integrace si katalog stáhne přímo z PLC a po každé změně programu si ho obnoví.

## Předpoklady

- Program s lampou označenou `[Expose]` a projekt z návodu [Vlastní web na PLC](/cs/web-na-plc/). Samotné stránky pro Home Assistant nepotřebuješ.
- Home Assistant, ke kterému smíš přidat vlastní integraci a který vidí PLC po síti. Komunikace používá UDP, výchozí port je `61682`.
- Zálohu Home Assistantu.

## 1. Nastav katalog

V `.taktproj` jsou důležité dvě položky:

```json
"homeAssistant": { "controllerId": "first_cycle", "name": "First cycle" },
"export": { "haDirectory": "SendRoot/TAKT" }
```

`controllerId` odlišuje jedno PLC od druhého a spolu s označením zařízení tvoří trvalou identitu entity. Zvol ho jednou. Po změně by Home Assistant založil nové entity a historie i automatizace by zůstaly u starých.

Přelož projekt v Mosaicu. **Očekávaný výsledek:** po úspěšné kontrole `takt mosaic-verify` leží v `SendRoot\TAKT` soubor `ENTITIES.JSN`.

**Home Assistant ani PLC se zatím nemění.**

## 2. Nahraj program a katalog

Nahraj program spolu se `SendRoot` podle [návodu k nasazení](/cs/nasazeni-na-plc/#5-nahraj). V PLC musí být soubor `//TAKT/ENTITIES.JSN` ze stejného překladu jako běžící program.

## 3. Nainstaluj integraci

1. Zkopíruj složku `custom_components/takt` z balíčku integrace (v repozitáři je ve `TaktHA`) do `custom_components` v konfigurační složce Home Assistantu, obvykle `/config/custom_components/takt`.
2. Restartuj Home Assistant. Po dobu restartu neběží žádná automatizace.

Při pozdější aktualizaci nahraď celou složku a znovu restartuj. Nejdřív aktualizuj integraci, teprve potom nahraj program přeložený novějším překladačem: starší integrace nemusí nový katalog přečíst a entity by byly nedostupné.

## 4. Přidej PLC

V **Nastavení → Zařízení a služby → Přidat integraci** vyber **Takt** a zadej IPv4 adresu PLC. Port `61682`, stanici `1` a interval čtení `5` sekund ponech, pokud nemáš důvod k jinému nastavení.

**Očekávaný výsledek:** objeví se přepínač **Kitchen lamp** se skutečným stavem lampy.

## 5. Ověř

1. Přepni lampu v Home Assistantu. V ladění Mosaicu se změní `G_lamp` a změnu ukáže i web.
2. Stiskni tlačítko. Home Assistant změnu zobrazí nejpozději po uplynutí intervalu čtení.
3. Zastav PLC. Entita musí být nedostupná.
4. Změň v programu název na `Lamp above the table`, přelož a nahraj. Název se v Home Assistantu změní bez restartu a entita zůstane tatáž.

## Když se zařízení neobjeví

| Příznak | Co ověřit |
| --- | --- |
| PLC nemá soubor `//TAKT/ENTITIES.JSN` | Přenesl se `SendRoot`? Je v projektu `export.haDirectory`? |
| Katalog patří k jinému překladu | Nahraj program i katalog z jednoho překladu. |
| Nelze se připojit | Adresa, port a stanice; smí Home Assistant posílat na PLC UDP? Běží PLC v RUN? |
| Integrace v seznamu není | Leží soubory přímo v `custom_components/takt` a proběhl restart? |
| Entita je nedostupná po nahrání programu | Počkej na další čtení. Trvá-li to, je v PLC katalog z jiného překladu. |

:::caution[Home Assistant není bezpečnostní prvek]
Povel může přijít kdykoli, i opakovaně nebo ve chvíli, kdy ho zařízení nemá poslechnout. Meze, blokování a chování při výpadku spojení řeš v programu PLC.
:::

Formáty, všechny druhy entit a zápis hodnot do PLC popisuje [referenční kapitola integrace](/cs/home-assistant/).
