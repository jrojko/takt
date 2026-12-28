---
title: Vlastní komponenta Toggle
slug: cs/komponenta-toggle
description: Náběžná hrana, stav instance a deklarativní vazby portů v malém ověřitelném projektu.
---

V [prvním projektu](/cs/prvni-projekt/) přepíná stisk tlačítka jednu lampu. Druhá lampa by znamenala podmínku zkopírovat a přejmenovat v ní proměnné. Přesuň proto přepínání do komponenty `Toggle`: ta si pamatuje stav, počítá stisky a teprve při vytvoření instance se dozví, které tlačítko a kterou lampu obsluhuje.

## Zapojení a stav

1. `Toggle` má port `in bool input` pro čtení a port `out bool output`, kterým může zapisovat do navázané proměnné.
2. `previous` drží stav vstupu z předchozího cyklu. Podmínka `input && !previous` rozpozná přechod `false → true`. `state` pak změní hodnotu a `count` se zvýší. Totéž umí vestavěné `rising(input)`; tady je porovnání rozepsané, aby bylo vidět, co si instance pamatuje.
3. `Toggle toggle = { input = button, output = lamp }` nezkopíruje dva booleany jednou provždy. Připojí porty instance ke globálním proměnným. Tuto dvojici můžeš vyměnit bez změny kódu komponenty.
4. PLC vykonává cyklus kořenového programu. Volání `toggle.Takt()` v něm je **výslovné**. Téhož jména v komponentě si PLC samo nevšímá.

```takt source=examples/01-toggle/Toggle.takt
```

Komponenta používá vlastní stav mezi průchody cyklem. To samo o sobě neznamená retenci po restartu. Dvě instance stejného typu mají samostatný stav; pouze jejich deklarované vazby určují, které signály čtou a mění.

## Sestavení a kontrola

Stáhni [zdroj Toggle.takt](/generated/examples/Toggle.takt.txt) a [projekt Toggle.taktproj](/generated/examples/Toggle.taktproj.txt) do nové složky. Textovým kopiím po stažení odeber koncové `.txt`. Pokud bys oba projekty uložil vedle sebe, editor může při spuštění kontroly nabídnout výběr. Spusť:

```powershell
takt check Toggle.taktproj
takt build Toggle.taktproj
```

V `out/Toggle.files` je jediný zdroj `Toggle.mos`. Použij postup z [prvního projektu](/cs/prvni-projekt/#4-přelož-a-vyzkoušej-v-mosaicu), ale v samostatném zkušebním projektu nebo jako náhradu původního `.mos`. Nepřidávej oba zdroje najednou: každý obsahuje vlastní hlavní cyklus.

Po čerstvém startu simulátoru zkus tuto posloupnost. Mezi kroky počkej, až PLC provede cyklus.

| Krok | `G_button` | `G_lamp` | `G_presses` |
|---|---:|---:|---:|
| Výchozí stav | `false` | `false` | 0 |
| První stisk | `true` | `true` | 1 |
| Držení tlačítka | `true` | `true` | 1 |
| Uvolnění | `false` | `true` | 1 |
| Druhý stisk | `true` | `false` | 2 |

> **Zkus typovou kontrolu:** v kopii smaž z inicializátoru `output = lamp` a znovu spusť `takt check`. Překladač odmítne instanci s nenavázaným portem (chyba [TK3001](/cs/diagnostika-taktu/#tk3001)). Jeden typ komponenty můžeš použít na více místech, ale každá instance musí mít vlastní platné zapojení.

Další krok: [podrobnosti o portech](/cs/typovane-porty-a-io/) nebo [práce v editoru a ladění](/cs/vscode/).
