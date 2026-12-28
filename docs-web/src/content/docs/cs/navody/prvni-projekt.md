---
title: První projekt a překlad
slug: cs/prvni-projekt
description: Vlastní program v pěti krocích, od zápisu po soubory pro Mosaic a první stisk tlačítka.
---

První program přepíná lampu: každý stisk tlačítka ji rozsvítí, nebo zhasne. Tlačítko i lampa jsou zatím jen proměnné v simulovaném PLC, takže nepotřebuješ centrální jednotku, I/O modul ani knihovnu. Stejnou lampu v dalších návodech spustíš v simulátoru, nahraješ do PLC a připojíš k webu a Home Assistantu.

## 1. Připrav nástroje

Potřebuješ překladač `takt`, Mosaic 2026.1 a editor, který ukládá text v UTF-8. Postup je v návodu [Instalace nástrojů](/cs/instalace-nastroju/). V terminálu ověř, že se překladač spustí:

```powershell
takt --version
```

## 2. Založ složku pro Takt

Do prázdné pracovní složky ulož [zdroj FirstCycle.takt](/generated/examples/FirstCycle.takt.txt) a [projekt FirstCycle.taktproj](/generated/examples/FirstCycle.taktproj.txt), nebo si je vytvoř podle následujících ukázek. Odkazy nabízejí čistý text, proto po stažení odstraň koncové `.txt`: výsledné názvy musí být `FirstCycle.takt` a `FirstCycle.taktproj`.

```takt source=examples/handbook/FirstCycle.takt
```

`global` vytvoří proměnnou viditelnou z programu. `program` je kořen aplikace, `[Cycle]` označuje metodu vykonávanou v hlavním cyklu PLC. PLC tuto metodu volá pořád dokola, mnohokrát za sekundu.

Podmínka `rising(button)` platí jen v cyklu, ve kterém se tlačítko změnilo z `false` na `true`. Bez ní by se lampa po dobu držení přepínala v každém cyklu. `lamp = !lamp` obrátí stav lampy a ten zůstane až do dalšího stisku.

Projektový soubor říká, který zdroj přeložit a kam uložit výsledek. `F2` znamená Foxtrot 2, zde pro simulovaný projekt řady I.

```json source=examples/handbook/FirstCycle.taktproj
```

## 3. Zkontroluj a vygeneruj xPRO

V PowerShellu otevřeném v pracovní složce spusť:

```powershell
takt check FirstCycle.taktproj
takt build FirstCycle.taktproj
```

První příkaz provede kontrolu bez generování kódu. Druhý vytvoří `out/FirstCycle.mos` a `out/FirstCycle.files`. První soubor je xPRO zdroj pro Mosaic, druhý je seznam zdrojů a jejich pořadí. V tomto projektu je na seznamu jediný soubor. Při chybě najdeš význam kódu `TK…` v [diagnostice](/cs/diagnostika-taktu/).

Překladač Taktu teď skončil; do simulátoru ani do PLC ještě nic nenahrál.

## 4. Přelož a vyzkoušej v Mosaicu

1. V Mosaicu založ samostatný zkušební projekt pro **Foxtrot 2 (například CP-2000)**. Nepřidávej druhou uživatelskou cyklickou úlohu: hlavní proces `P 0` zajišťuje generovaný zdroj Taktu.
2. Zkopíruj do složky projektu soubor `FirstCycle.mos` a přidej jej do zdrojů projektu. Soubor `.files` je pomůcka pro pořadí, nikoli zdroj k překladu.
3. Přelož celý projekt v Mosaicu. Připoj se k **simulátoru** projektu, nahraj zkompilovaný uživatelský program a zkontroluj, že je simulátor v režimu **RUN**.
4. V ladění vyhledej `G_button` a `G_lamp`. V mapě se jména mohou zobrazit velkými písmeny. Zkus tuto posloupnost:

| Krok | `G_button` | `G_lamp` |
| --- | --- | --- |
| Po startu | `false` | `false` |
| Stisk | `true` | `true` |
| Držení | `true` | `true` |
| Uvolnění | `false` | `true` |
| Druhý stisk | `true` | `false` |

Podrobný postup v simulátoru, i bez okna Mosaicu, je v dalším návodu [Spuštění v simulátoru a hledání chyb](/cs/simulator-a-hledani-chyb/).

## 5. Vyzkoušej něco navíc

Změň podmínku na `if (falling(button))` a celý postup od `takt build` zopakuj. Lampa se teď přepne až při uvolnění tlačítka.

## Kam dál

- [Spuštění v simulátoru a hledání chyb](/cs/simulator-a-hledani-chyb/): co dělat, když se program nepřeloží nebo dělá něco jiného, než čekáš.
- [Co se děje v jednom cyklu](/cs/prvni-cykly-plc/): proč na `rising` tolik záleží.
- [Lampa jako komponenta Toggle](/cs/komponenta-toggle/): stejné chování pro libovolný počet lamp bez kopírování kódu.
