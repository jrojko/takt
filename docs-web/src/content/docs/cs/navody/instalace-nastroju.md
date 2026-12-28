---
title: Instalace nástrojů a kontrola prostředí
slug: cs/instalace-nastroju
description: Které nástroje pro co potřebuješ, jak je nainstalovat a jak ověřit, že spolu mluví.
---

Na první program stačí překladač a Mosaic. Ostatní nástroje přidej, až je budeš potřebovat: žádný z nich nemění, co program v PLC dělá.

| Chci | Potřebuji |
| --- | --- |
| Napsat a přeložit program | překladač `takt` |
| Spustit ho v simulátoru nebo v PLC | navíc **Mosaic 2026.1** |
| Doplňování a chyby přímo v editoru | navíc VS Code a rozšíření **Takt Workbench** |
| Překládat a spouštět Mosaic z VS Code nebo z příkazové řádky | navíc **TaktAutomation** a **TaktBridge**, pro VS Code i **Takt Workbench** |
| Navrhnout web hostovaný na PLC | navíc **Web Designer** a Node.js |
| Ovládat zařízení z Home Assistantu | navíc integraci **Takt** v Home Assistantu |

## Předpoklady

- Počítač s 64bitovými Windows a právo instalovat programy.
- Přesné verze a to, na čem je co vyzkoušené, shrnuje [tabulka kompatibility](/cs/kompatibilita/). Podívej se do ní hlavně kvůli řadě PLC a verzi Mosaicu.
- Pokud nemáš hotové balíčky, potřebuješ úplný checkout repozitáře Takt a nástroje pro sestavení. Jsou uvedené u jednotlivých kroků.

## 1. Mosaic

Nainstaluj [Mosaic 2026.1](https://www.tecomat.cz/index.php/sw-nastroje/mosaic-programovani-plc/mosaic-ke-stazeni-aktualni-verze) od firmy Teco. Rozsah licence a potřebu licenčního klíče určuje výrobce; Takt na nich nic nemění.

**Ověření:** Mosaic se spustí a ve složce instalace je podsložka `LIB` s knihovnami, například `C:\Program Files (x86)\Teco\Mosaic 2026.1\LIB`. Překladač v ní sám hledá knihovny `.mlb`.

## 2. Překladač takt

**Z balíčku.** Rozbal archiv překladače pro Windows x64 do trvalé složky, například `C:\Tools\takt`. Program `bin\takt.exe` nepotřebuje nainstalovaný .NET. Přidej složku `bin` do proměnné `PATH` svého účtu a otevři nový terminál.

**Z repozitáře.** Nainstaluj .NET SDK 10 a Javu 11 nebo novější a postupuj podle oddílu [Sestavení překladače](/cs/nastroje-a-mosaic/#sestavení-překladače).

**Ověření:**

```powershell
takt --version
```

Vypíše se verze, označení jazyka a otisk sestavení. Když PowerShell příkaz nenajde, zkus plnou cestu:

```powershell
& 'C:\Tools\takt\bin\takt.exe' --version
```

## 3. VS Code

Nainstaluj [VS Code](https://code.visualstudio.com/Download) 1.100 nebo novější. Rozšíření **Takt Workbench** je soubor `.vsix`. Nainstaluješ ho v **Extensions** volbou **Install from VSIX…**. Pokud balíček nemáš, vytvoří ho v kořeni repozitáře `npm ci` a `npm run package`; potřebují Node.js 22 nebo novější.

Překladač rozšíření najde v `PATH`. Pokud tam není, zadej jeho absolutní cestu v uživatelském nastavení:

```jsonc
{
  "taktWorkbench.takt.compilerPath": "C:\\Tools\\takt\\bin\\takt.exe"
}
```

**Ověření:** otevři složku s projektem `.taktproj`, potvrď důvěru složce a z palety příkazů spusť **PLC: Zkontrolovat projekt Taktu**. Úloha skončí bez chyb. Podrobnosti jsou v kapitole [VS Code](/cs/vscode/).

## 4. TaktAutomation a TaktBridge

Tento krok potřebuješ pro překlad `.takt` přímo v Mosaicu, pro spouštění z VS Code a pro automatické ověření webu a katalogu Home Assistantu.

1. Nainstaluj **.NET 10 Runtime** pro x64.
2. Ulož `TaktAutomation.exe` a `TaktBridge.dll` do jedné trvalé složky, například `C:\Tools\TaktAutomation`. Z repozitáře je sestavíš podle [návodu pro vývojáře](/cs/takt-automation/#sestavení-z-repozitáře).
3. Zavři Mosaic a nainstaluj Bridge do jeho složky `Application`:

```powershell
& 'C:\Tools\TaktAutomation\TaktAutomation.exe' bridge install --mosaic 'C:\Program Files (x86)\Teco\Mosaic 2026.1\Application'
```

4. Povol složku se svými projekty. Bez toho se při překladu nic nespustí a překlad projektu s Taktem skončí chybou:

```powershell
& 'C:\Tools\TaktAutomation\TaktAutomation.exe' allow-root C:\Projects
```

:::caution[Povolená složka spouští cizí příkazy]
Každý projekt v povolené složce může při překladu spustit program uvedený ve svém `takt.automation.json`. Povol jen složku, do které ukládáš vlastní projekty, nikdy ne složku se staženými soubory ani celý disk.
:::

**Ověření:** příkaz `doctor` zkontroluje instalaci Bridge, nastavení i spuštěný Mosaic. Bez problémů skončí kódem 0:

```powershell
& 'C:\Tools\TaktAutomation\TaktAutomation.exe' doctor --mosaic 'C:\Program Files (x86)\Teco\Mosaic 2026.1\Application'
```

Bridge zná otisk ověřené verze `Mosaic.exe`. Jinou verzi instalátor odmítne; co s tím, popisuje [instalace Bridge](/cs/takt-automation/#instalace-bridge).

Rozšíření VS Code tuto instalaci najde samo; oba programy i s cestami ukazuje jeho pohled **Nástroje**.

## 5. Web Designer a Home Assistant

Tyto nástroje nainstaluj, až na ně přijde řada: Web Designer v návodu [Vlastní web na PLC](/cs/web-na-plc/), integraci v návodu [Zařízení v Home Assistantu](/cs/home-assistant-v-praxi/).

## Aktualizace

Každý nástroj má vlastní verzi a aktualizuje se samostatně. Balíček v souboru `README.md` popisuje i odinstalaci.

| Nástroj | Postup |
| --- | --- |
| Překladač | Rozbal novou verzi do nové složky a uprav cestu v `PATH`, v `taktWorkbench.takt.compilerPath` (pokud ho používáš) a v `takt.automation.json`. Nekompatibilní změny jsou v `CHANGELOG.md`. |
| Rozšíření VS Code | Nainstaluj nový soubor `.vsix` stejně jako poprvé a znovu načti okno. |
| TaktAutomation a TaktBridge | Zavři Mosaic, nahraď oba soubory ve stejné složce a zopakuj `bridge install`. |
| Web Designer | Ukonči server a nahraď celou složku. Projekty ani nastavení v ní nejsou. |
| Integrace Home Assistantu | Nahraď celou složku a restartuj Home Assistant. |

Aktualizuješ-li vše, začni integrací a TaktAutomation, potom vyměň překladač. Nakonec projekt znovu přelož a nahraj program, web a katalog společně.

## Kam dál

Pokračuj [prvním projektem](/cs/prvni-projekt/). Když některý krok nevyšel, podívej se do [řešení problémů](/cs/reseni-problemu/).
