---
title: Spuštění v simulátoru a hledání chyb
slug: cs/simulator-a-hledani-chyb
description: Jak první program spustit v simulátoru, přečíst hlášení překladače a najít chybu, kterou překladač nevidí.
---

Program z [prvního projektu](/cs/prvni-projekt/) teď spustíš bez PLC a naučíš se rozlišit tři druhy chyb: ty, které najde Takt, ty, které najde Mosaic, a ty, které nenajde nikdo, protože program je správně zapsaný, ale dělá něco jiného, než má.

## Předpoklady

- Hotový `FirstCycle.takt` a `FirstCycle.taktproj`, `takt check` končí `check: OK`.
- Mosaic 2026.1.
- Pro spouštění z VS Code navíc nástroje z kroků 4 a 5 [instalace](/cs/instalace-nastroju/).

## 1. Vyber simulátor

Každá řada PLC má jiný simulátor. Zvol ten, který odpovídá PLC, pro které program píšeš.

| Řada | Simulátor | Překlad v Mosaicu |
| --- | --- | --- |
| Foxtrot 2 (`F2`) | samostatný program `Tecomat.exe`, součást Mosaicu | v okně Mosaicu i příkazem `MosaicL.exe` |
| CP-1000 (`K`), CP-1001 (`L`) | simulátor **Mosaic PLC** vestavěný v Mosaicu | jen v okně Mosaicu |

Simulátor neověří zapojení, časování skutečných vstupů ani dobu cyklu. Odlišně se chová i v několika krajních případech, například u [porovnání s NaN](/cs/platformy-plc/#reálná-porovnání-a-nan).

## 2. Spusť program

Vyber si jednu ze tří cest. Výsledek je stejný.

### V okně Mosaicu

Postupuj podle [kroku 4 prvního projektu](/cs/prvni-projekt/#4-přelož-a-vyzkoušej-v-mosaicu).

### Z VS Code

Tato cesta je pro řady K a L. V repozitáři je připravený projekt `examples/vscode/TaktToggle` pro CP-1000 a vestavěný simulátor. Obsahuje [komponentu Toggle](/cs/komponenta-toggle/) a počítadlo cyklů `DemoCycles`.

1. Zkopíruj složku `TaktToggle` mezi své projekty a v `takt.automation.json` nastav `run` na absolutní cestu ke svému `takt.exe`.
2. Povol složku příkazem `TaktAutomation allow-root`, pokud už povolená není.
3. Otevři ve VS Code `TaktToggle.code-workspace`, potvrď důvěru složce a ve stavovém řádku klikni na **Spustit v simulátoru**.

Rozšíření [Takt Workbench](/cs/vscode/) spustí Mosaic, projekt přeloží, nahraje do simulátoru se studeným restartem a potvrdí režim RUN. Že program opravdu běží, poznáš podle rostoucího počítadla:

```powershell
TaktAutomation simulator read G_DemoCycles
```

Příkaz spusť dvakrát. Druhá hodnota musí být vyšší.

### Z příkazové řádky pro Foxtrot 2

Repozitář obsahuje skripty, které bez okna Mosaicu založí zkušební projekt, přeloží ho a nahrají do lokálního simulátoru. Jinou adresu než `127.0.0.1` skript pro nahrání odmítne. Spouštěj je z kořene repozitáře ve Windows PowerShellu. První příkaz povolí skripty, které Windows PowerShell jinak nespustí, a platí jen pro otevřené okno:

```powershell
Set-ExecutionPolicy -Scope Process Bypass -Force
takt build examples\handbook\FirstCycle.taktproj -o C:\Work\first-f2
.\testing\simulator\New-TestProject.ps1 -Dir C:\Work\first-f2 -Sources FirstCycle.mos -Name FirstCycle
.\testing\simulator\Invoke-MosaicL.ps1 -ProjectDir C:\Work\first-f2 -Opts '-sl','-ttr'
.\testing\simulator\Start-F2Simulator.ps1
.\testing\simulator\Deploy-Ttr.ps1 -ProjectDir C:\Work\first-f2 -Plc 127.0.0.1:41700
```

Překlad musí skončit řádkem `EXITCODE=0` a nahrání slovem `(RUN)`. Adresy proměnných najdeš v mapě, tady `G_BUTTON` na `R 0.0` a `G_LAMP` na `R 0.1`:

```powershell
Select-String -Path C:\Work\first-f2\Sysgen\*.map -Pattern 'G_BUTTON|G_LAMP'
```

Stiskni tlačítko zápisem jedničky do bitu 0 a přečti bajt `R0`. Pomocný klient potřebuje Python 3:

```powershell
python .\testing\simulator\epsnet_test.py 127.0.0.1:41700 writeb R 0 0 1
python .\testing\simulator\epsnet_test.py 127.0.0.1:41700 read R 0 1
```

Výpis `03` znamená stisknuté tlačítko i rozsvícenou lampu. Po uvolnění (`writeb R 0 0 0`) zůstane `02`: tlačítko je nahoře a lampa svítí dál. Simulátor ukončíš příkazem `.\testing\simulator\Start-F2Simulator.ps1 -Stop`.

## 3. Chyba, kterou najde Takt

Zkus v kopii programu napsat místo přiřazení porovnání:

```takt verify=full expect=TK4004
global bool button;
global bool lamp;

program
{
    [Cycle]
    void Takt()
    {
        if (rising(button))
            lamp == !lamp;
    }
}
```

```text
FirstCycle.takt(10,13): error TK4004: only an assignment, increment, decrement or a call can be used as a statement
```

Hlášení čti zleva: soubor, řádek a sloupec, závažnost, kód a popis. Porovnání samo nic nezmění, proto ho překladač jako samostatný příkaz nepovolí (chyba [TK4004](/cs/diagnostika-taktu/#tk4004)). Oprav `==` na `=`.

Další časté chyby v tomto programu:

| Zápis | Co překladač zjistí |
| --- | --- |
| `Lamp = !lamp;` | Velikost písmen rozhoduje, jméno `Lamp` neexistuje (chyba [TK1002](/cs/diagnostika-taktu/#tk1002)). |
| `lamp = 1;` | Číslo není logická hodnota, patří sem `true` (chyba [TK2001](/cs/diagnostika-taktu/#tk2001)). |

Oprav vždy první chybu a kontrolu zopakuj; další bývají jen jejím následkem. S chybou `takt build` nevytvoří žádný soubor. V `out` ale může ležet výsledek dřívějšího úspěšného sestavení, tak ho do Mosaicu nepřenášej omylem.

## 4. Chyba, kterou najde až Mosaic

Když `takt build` projde a Mosaic přesto ohlásí chybu, bývá příčina v projektu Mosaicu: chybějící zdroj, špatné pořadí nebo jiná knihovna. Porovnej seznam zdrojů projektu s `<jméno>.files`. Vygenerovaný soubor neupravuj, při dalším sestavení se přepíše. Konkrétní příznaky řeší [Řešení problémů](/cs/reseni-problemu/).

## 5. Chyba, kterou nenajde nikdo

Tento program je zapsaný správně, a přesto nefunguje, jak má:

```takt verify=full
global bool button;
global bool lamp;

program
{
    [Cycle]
    void Takt()
    {
        if (button)
            lamp = !lamp;
    }
}
```

V simulátoru po stisku lampa bliká a po uvolnění zůstane náhodně svítit, nebo ne. Postup hledání je vždy podobný:

1. **Řekni přesně, co čekáš.** „Jeden stisk změní lampu jednou.“
2. **Najdi hodnotu, která tomu odporuje.** Přidej počítadlo `global int changes;` a zvyš ho vedle změny lampy. Po jednom stisku má být 1, ale roste, dokud tlačítko držíš.
3. **Zeptej se, kolikrát se řádek provede.** `Takt()` běží v každém cyklu a `button` je celou dobu `true`.
4. **Oprav příčinu a zopakuj stejný pokus.** S `rising(button)` se počítadlo zvýší jednou.

Proměnné hledej v Mosaicu pod vygenerovanými jmény: `global int changes` je `G_changes`, člen programu `toggle.count` je `__root~toggle~count`. Úplný přehled je v oddílu [Jména ve vygenerovaném kódu](/cs/nastroje-a-mosaic/#jména-ve-vygenerovaném-kódu). Po řádcích Taktu krokovat nelze, Mosaic krokuje vygenerovaný xPRO.

## Jak poznáš, že je hotovo

- Program je v režimu RUN.
- Posloupnost stisk, držení, uvolnění a druhý stisk dává hodnoty z [tabulky prvního projektu](/cs/prvni-projekt/#4-přelož-a-vyzkoušej-v-mosaicu).
- Umíš najít `G_lamp` v mapě nebo v ladění.

Další krok je [nasazení na PLC](/cs/nasazeni-na-plc/).
