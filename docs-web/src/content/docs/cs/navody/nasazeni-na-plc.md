---
title: Příprava a nasazení na PLC
slug: cs/nasazeni-na-plc
description: Od simulátoru ke skutečnému Foxtrotu krok za krokem, s tím, co který krok v PLC změní.
---

Program z [prvního projektu](/cs/prvni-projekt/) přepíná proměnnou. Teď ho připojíš ke skutečnému tlačítku a výstupu a nahraješ do PLC. Předpokládá se zkušební PLC, u kterého znáš zapojení a kde náhlá změna výstupu nikoho neohrozí.

:::caution[Nahrání zastaví běžící program]
Po dobu nahrávání PLC neřídí. Výstupy mohou změnit stav a restart může vynulovat všechny proměnné. U provozního zařízení si nejdřív ujasni, co se stane s každým výstupem, a nech ho hlídat člověkem, který může zařízení bezpečně vypnout.
:::

## Předpoklady

- Program ověřený [v simulátoru](/cs/simulator-a-hledani-chyb/).
- Projekt Mosaicu pro přesný typ centrální jednotky s nastaveným hardwarem.
- Záloha projektu, který v PLC právě běží. Je to cesta zpět; na to, že zdrojové soubory získáš z PLC, se nespoléhej.

## 1. Zvol cíl

V `.taktproj` nastav `target` podle řady PLC: `F2` pro Foxtrot 2, `K` pro CP-1000, `L` pro CP-1001. Typ centrální jednotky v projektu Mosaicu musí odpovídat; Takt ho sám nemění. Rozdíly mezi řadami popisuje kapitola [Cílové platformy](/cs/platformy-plc/).

**V PLC se nic nemění.**

## 2. Připoj vstup a výstup

V IOConfiguratoru Mosaicu pojmenuj použitý vstup a výstup, například `Button` a `Lamp`. V `.taktproj` uveď složku jeho konfigurace:

```json
"ioConfig": "../MyProject/IOConfigurator"
```

Ověř, že Takt vidí stejná jména a správný směr. Vstup má ve výpisu `in`, výstup `out`:

```powershell
takt io FirstCycle.taktproj
```

V programu pak místo zkušebních proměnných použij jména pod `IO`:

```takt verify=fragment
if (rising(IO.Button))
    IO.Lamp = !IO.Lamp;
```

Neexistující jméno, zápis do vstupu i duplicitní označení najde už `takt check`. Podrobnosti jsou v kapitole [Symboly a I/O](/cs/symboly-a-io/).

**V PLC se nic nemění.** Zapojení svorek ale překladač nezkontroluje; jméno `Lamp` na svorce čerpadla je pro něj v pořádku.

## 3. Přelož

1. Spusť `takt check` a `takt build`, nebo přelož projekt přímo v Mosaicu s [TaktBridge](/cs/nastroje-a-mosaic/#přímé-sestavení-s-taktbridge).
2. V Mosaicu použij **Přeložit vše**. Překlad musí skončit bez chyb.
3. Má-li projekt web, export pro Home Assistant nebo soubor `<jméno>.layout.json`, musí projít i `takt mosaic-verify`. S TaktBridge se spustí sám. Při neshodě rozložení program nenahrávej (chyba [TK5021](/cs/diagnostika-taktu/#tk5021)).

**V PLC se nic nemění.**

## 4. Rozhodni o restartu

| Restart | Co se stane s proměnnými | Kdy ho zvolit |
| --- | --- | --- |
| Studený | Všechny se vrátí na počáteční hodnoty, i `retain`. | První nahrání a změna deklarací `retain`. |
| Teplý | `retain` zůstane, ostatní se nastaví znovu. | Běžná aktualizace, když se `retain` nemění. |
| Bez restartu | Nic se nenastaví a v paměti zůstanou hodnoty starého programu na adresách nového. | Pro nový program Taktu nepoužívej. |

Po změně deklarací `retain` se na zachování hodnot nespoléhej, ani u proměnných, které zůstaly stejné. Důležité hodnoty si předem poznamenej. **Online změnu programu** pro Takt nepoužívej, její účinek na stav komponent není ověřený.

## 5. Nahraj

### Z Mosaicu

Připoj se k PLC, zkontroluj adresu a typ jednotky a nahraj program obvyklým způsobem. Je-li v projektu zapnuté automatické posílání souborů do PLC, přenese Mosaic i obsah `SendRoot`, tedy web a katalog.

### Příkazem TaktAutomation

Pro CP-1001 umí nahrání i příkazová řádka. Jinou řadu odmítne.

1. Do `%LOCALAPPDATA%\TaktAutomation\settings.json` ručně doplň adresu PLC, do kterého smí nástroj nahrávat. Adresa v ukázce je vymyšlená:

```json
{ "schemaVersion": 1, "plc": { "allowedTargets": ["192.0.2.22:61682"] } }
```

2. Otevři projekt v Mosaicu, zapni v něm komunikaci s PLC a zkontroluj cíl. Příkaz jen čte:

```powershell
TaktAutomation plc status
```

3. Přelož a z výpisu si vezmi `buildId`:

```powershell
TaktAutomation build --all
```

4. Nahraj právě toto sestavení:

```powershell
TaktAutomation plc deploy <buildId> --target-address 192.0.2.22 --restart cold --method standard
```

Nástroj odmítne jiný než poslední úspěšný překlad, adresu mimo seznam, PLC jiného typu i projekt s povolenými online změnami. Úplný popis je v kapitole [TaktAutomation](/cs/takt-automation/#fyzické-plc).

**Co se v PLC změní:**

| Co | Změna |
| --- | --- |
| Program | Nahradí se celý. Původní v PLC nezůstane. |
| Řízení | Po dobu nahrávání stojí, potom proběhne zvolený restart. |
| Proměnné | Podle tabulky restartů. |
| Soubory ze `SendRoot` | Stejnojmenné soubory v PLC se přepíšou. Ostatní zůstanou. |

## 6. Ověř

1. PLC je v režimu **RUN** a nehlásí chybu.
2. Doba cyklu má dostatečnou rezervu proti limitu nastavenému v projektu. Program, který limit překročí, PLC zastaví.
3. Stisk tlačítka přepne výstup, držení ani uvolnění ho nemění.
4. Po vypnutí a zapnutí napájení se PLC vrátí do stavu, který čekáš. Zkus to dřív, než zařízení opustíš.

Skutečný Foxtrot 2 ani CP-1000 zatím vyzkoušené nebyly, viz [Kompatibilita](/cs/kompatibilita/). Na nich testuj o to pečlivěji.

## Jak se vrátit

Otevři zálohu předchozího projektu, přelož ji a nahraj stejným postupem se studeným restartem. Patří-li k programu web nebo Home Assistant, nahraj i soubory z jejího `SendRoot`; klienti jinak ohlásí jinou revizi a nic nezapíšou.

Další krok je [vlastní web na PLC](/cs/web-na-plc/).
