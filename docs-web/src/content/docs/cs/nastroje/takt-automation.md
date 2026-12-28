---
title: TaktAutomation a TaktBridge
slug: cs/takt-automation
description: Ovládání Mosaicu z příkazové řádky, překlad Taktu přímo v Mosaicu, simulátor, nahrání do PLC a nástroje pro agenty.
---

Mosaic sám nenabízí příkazovou řádku pro projekty řad K a L ani neumí číst Takt. Tyto dva nástroje to doplňují:

| Nástroj | Co je | K čemu slouží |
| --- | --- | --- |
| **TaktBridge** | Plugin `TaktBridge.dll` uvnitř Mosaicu | Zpřístupní soubory `.takt` jako zdroje projektu, před překladem spustí nastavené programy (hooky) a přijímá příkazy z téhož počítače. |
| **TaktAutomation** | Program `TaktAutomation.exe` | Příkazová řádka, server MCP pro agenty, spouštění hooků a instalace Bridge. |

Grafické okno Mosaicu musí při překladu běžet; TaktAutomation ho umí sám spustit. Verze obou nástrojů patří k sobě.

## Sestavení z repozitáře

Potřebuješ .NET SDK 10 a pro plugin Visual Studio 2022 nebo novější s nástroji C++ pro x86, Windows SDK a nainstalovaný Mosaic 2026.1. Sestavení čte rozhraní pluginu z jeho `Mosaic.exe`; je-li jinde než ve výchozí složce, nastav cestu k němu v proměnné `MB_MOSAIC_EXE`. Z kořene repozitáře:

```powershell
cmd /c TaktBridge\build.cmd
```

```powershell
.\TaktAutomation\publish.bat
```

Ve složce `TaktAutomation\out\publish` jsou pak oba soubory. Zvol jejich umístění předem: Mosaic bude `TaktAutomation.exe` spouštět přímo odtud. Když ho přesuneš, instalaci Bridge zopakuj.

## Instalace Bridge

Zavři Mosaic a zadej složku, ve které leží `Mosaic.exe`:

```powershell
TaktAutomation.exe bridge install --mosaic "C:\Program Files (x86)\Teco\Mosaic 2026.1\Application"
```

**Změní se** jen tato složka: přibude `TaktBridge.dll` a `TaktBridge.json` s cestou k `TaktAutomation.exe`. Předchozí verze pluginu zůstane jako `.bak`. Do registru se nic nezapisuje. Pokud složka patří správci, Windows si vyžádají potvrzení.

| Příkaz nebo volba | Význam |
| --- | --- |
| `bridge status [--mosaic <složka>]` | Verze pluginu, platnost nastavení a otisk Mosaicu. |
| `bridge uninstall --mosaic <složka>` | Odstraní plugin, jeho zálohu a nastavení. Mosaic nesmí běžet. |
| `--dll <soubor>` | Nainstaluje plugin z jiného místa než vedle `TaktAutomation.exe`. |
| `--accept-unknown-mosaic` | Dovolí instalaci do verze Mosaicu, kterou Bridge nezná. |

:::caution[Neznámá verze Mosaicu]
Bridge pracuje s vnitřním rozhraním Mosaicu a ověřený je jen s verzí 2026.1(3). `--accept-unknown-mosaic` použij jedině na zkušební instalaci. Ovládání simulátoru a PLC zůstane vypnuté i s touto volbou.
:::

## Kontrola instalace

```powershell
TaktAutomation.exe doctor --mosaic "C:\Program Files (x86)\Teco\Mosaic 2026.1\Application" --group C:\Projects\House.mpr
```

`doctor` projde běžící Mosaic, plugin, nastavení, povolené složky a konfigurace projektů. Končí kódem `0` bez nálezu a `1` s nálezem.

## Překlad Taktu v Mosaicu

Konfigurace `takt.automation.json` říká, co se má před překladem spustit. Pro Takt vypadá takto:

```json
{
  "schemaVersion": 1,
  "hooks": {
    "beforeCompile": [
      {
        "id": "takt",
        "run": "C:\\Tools\\takt\\bin\\takt.exe",
        "args": ["mosaic-frontend", "FirstCycle.taktproj"],
        "protocol": "taktFrontend"
      }
    ]
  }
}
```

1. Soubor ulož do složky projektu Mosaicu, vedle jeho `.plc`.
2. Složku s projekty povol. Dokud to neuděláš, Mosaic projekt s hookem nepřeloží:

   ```powershell
   TaktAutomation.exe allow-root C:\Projects
   ```

3. Soubory `.takt` zařaď do projektu Mosaicu v pořadí podle kapitoly [Překladač, projekt a Mosaic](/cs/nastroje-a-mosaic/#přímé-sestavení-s-taktbridge).
4. Použij **Přeložit**. Chyby Taktu se objeví mezi zprávami Mosaicu. Po úspěšném překladu se sám spustí `takt mosaic-verify`.

:::caution[Povoluj jen složky s vlastními projekty]
Hook je libovolný program, který se spustí s tvými právy při každém překladu. Povolením složky dovolíš hooky ve všech projektech pod ní, i v těch, které do ní někdo přidá později.
:::

| Příkaz | Význam |
| --- | --- |
| `allow-root <složka>` | Povolí hooky ve složce a pod ní. |
| `deny-root <složka>` | Povolení odebere. |
| `roots` | Vypíše povolené složky. |

## Konfigurace hooků

`takt.automation.json` může ležet na dvou místech, i na obou zároveň. Pak se nejdřív spustí hooky skupiny, potom projektu.

| Umístění | Platí pro | Od čeho se počítají relativní cesty |
| --- | --- | --- |
| vedle `.mpr` | všechny projekty skupiny | složka skupiny: pro `House.mpr` je to `House\` |
| vedle `.plc` | jeden projekt | složka projektu |

Události jsou dvě: `beforeCompile` před překladem a `afterSuccessfulBuild` po úspěšném překladu. Hooky `afterSuccessfulBuild` se spouštějí jen po překladu z příkazové řádky, VS Code nebo MCP, ne po tlačítku v Mosaicu.

| Pole | Význam | Výchozí |
| --- | --- | --- |
| `id` | Jméno hooku ve zprávách. | povinné |
| `run` | Spouštěný program. Spouští se přímo, bez příkazového řádku a hledání v `PATH`. | povinné |
| `args` | Pole argumentů. | `[]` |
| `cwd` | Pracovní složka. | složka, od které se počítají cesty |
| `env` | Další proměnné prostředí. | – |
| `timeoutMs` | Nejdelší běh. Potom se program ukončí i s procesy, které spustil. | 30 000 |
| `onFailure` | `fail` překlad zastaví, `warn` jen upozorní. | `fail` |
| `protocol` | Jak se čte výsledek: `exitCode`, `json` nebo `taktFrontend`. | `json` |
| `reload` | Vzory souborů, které má Mosaic po změně znovu načíst. | – |
| `projects` | Jen u skupiny: kterých projektů se hook týká. | všechny |

V hodnotách lze použít `${groupDir}`, `${projectDir}`, `${env:JMENO}`, po překladu i `${manifestFile}` se souhrnem výsledku. Znak dolaru zapiš `$$`. Neznámé pole je chyba. V jednom překladu smí být jediný hook `taktFrontend`.

- **`exitCode`:** `0` znamená úspěch. Řádky ve tvaru `soubor(řádek,sloupec): error KÓD: text` Mosaic ukáže jako své zprávy.
- **`json`:** program zapíše výsledek do souboru z proměnné prostředí `MOSAIC_HOOK_RESULT`. Zadání najde v `MOSAIC_HOOK_REQUEST`.
- **`taktFrontend`:** jen pro `takt mosaic-frontend`.

Výstupy hooků jsou v `%LOCALAPPDATA%\TaktAutomation\logs\hooks`.

## Uživatelské nastavení

`%LOCALAPPDATA%\TaktAutomation\settings.json` upravuješ ručně, kromě povolených složek hooků. Všechno je nepovinné.

```json
{
  "schemaVersion": 1,
  "hooks": {
    "allowedRoots": ["C:\\Projects"],
    "defaultTimeoutMs": 30000,
    "phaseTimeoutMs": { "beforeCompile": 60000, "afterSuccessfulBuild": 120000 }
  },
  "mcp": { "allowedRoots": ["C:\\Projects"] },
  "cli": { "buildTimeout": "300s", "simulatorTimeout": "900s" },
  "plc": { "allowedTargets": ["192.0.2.22:61682"] },
  "language": "en"
}
```

| Klíč | Význam | Bez nastavení |
| --- | --- | --- |
| `hooks.allowedRoots` | Složky, ve kterých se smějí spouštět hooky. | žádné |
| `hooks.defaultTimeoutMs`, `hooks.phaseTimeoutMs` | Limit jednoho hooku a celé fáze. | hodnoty z příkladu |
| `mcp.allowedRoots` | Projekty, které smí měnit agent přes MCP. | žádné |
| `cli.buildTimeout`, `cli.simulatorTimeout` | Jak dlouho čekat na překlad a na simulátor. | hodnoty z příkladu |
| `plc.allowedTargets` | Skutečná PLC, do kterých se smí nahrávat. | žádná |
| `language` | Jazyk hlášení, `"en"` nebo `"cs"`. | podle jazyka Windows |

Hlášení nástroje i Bridge jsou anglicky nebo česky. Bez `language` dostanou česká a slovenská Windows češtinu a ostatní angličtinu. Přednost má proměnná prostředí `TAKT_AUTOMATION_LANGUAGE` s hodnotou `en` nebo `cs`. Bridge čte nastavení při startu Mosaicu. Názvy a popisy nástrojů MCP jsou vždy anglicky. Použitý jazyk ukáže `doctor`, který ohlásí i neznámou hodnotu.

## Příkazy

| Příkaz | Význam |
| --- | --- |
| `instances` | Běžící Mosaicy s Bridge. |
| `info` | Stav Mosaicu: otevřený projekt, probíhající operace, otevřený dialog. |
| `start --mosaic <složka>` | Spustí Mosaic. Volby: `--group <.mpr>`, `--project <název>`, `--dismiss-startup-dialogs` a `--monitor primary`, `secondary`, pořadí nebo název obrazovky. |
| `project open <.mpr> [--project <název>]` | Otevře skupinu a projekt. |
| `project select <název>`, `project info`, `project close` | Přepne, popíše nebo zavře projekt. |
| `build [--all] [--changed <soubor>…] [--no-wait]` | Přeloží otevřený projekt. `--all` odpovídá volbě **Přeložit vše**. `--changed` nejdřív načte soubory změněné mimo Mosaic. |
| `build for <.mpr> <název>` | Přeloží projekt, jen pokud je právě ten otevřený. Přijímá stejné volby. |
| `build status <buildId>`, `build list [--limit <n>]` | Výsledky posledních překladů. |
| `diagnostics [<buildId>]` | Zprávy překladu. |
| `editor reload <soubor>…` | Načte do otevřených editorů obsah z disku. **Neuložené úpravy v nich se ztratí.** |
| `editor current` | Který editor je v Mosaicu otevřený, s jeho čísly `hwnd` a `pid`. |
| `editor restore --editor-window <hwnd> --editor-pid <pid> --instance <id>` | Vrátí fokus editoru z `editor current`. Používá ho rozšíření VS Code. |
| `cancel <operationId>` | Zruší operaci, která to dovoluje. |
| `quit` | Ukončí Mosaic. |
| `mcp [--verbose]` | [Server MCP](#nástroje-pro-agenty-mcp). |

Běží-li víc Mosaiců, vyber jeden volbou `--instance <id>`, `--pid <pid>` nebo `--group <.mpr>`. Čekání omezí `--timeout`, například `300s`, `5m` nebo `1500ms`.

`--json` vypíše jediný dokument `{"schemaVersion", "ok", "command", "result", "error"}`. Výsledek překladu obsahuje mimo jiné `buildId`, `outcome`, `diagnostics` a velikost programu `codeBytes`.

### Návratové kódy

| Kód | Význam | Co udělat |
| --- | --- | --- |
| `0` | úspěch | |
| `1` | vnitřní chyba, u `doctor` nález | Přečti zprávu a záznam v `%LOCALAPPDATA%\TaktAutomation\logs`. |
| `2` | chybné zadání nebo víc Mosaiců | Uprav příkaz, vyber instanci. |
| `3` | Mosaic nenalezen, nepodporovaná funkce | Spusť Mosaic, srovnej verze nástrojů. |
| `4` | překlad skončil chybami | Oprav program. |
| `5` | překlad zastavil hook | Přečti jeho zprávu. |
| `6` | překlad prošel, následná kontrola ne | Program nenahrávej. |
| `7` | vypršelo čekání, operace **běží dál** | Zjisti stav podle ID, příkaz neopakuj. |
| `8` | přerušeno | |
| `9` | výsledek není jistý | Ověř skutečný stav, než zkusíš cokoli dalšího. |
| `10` | Mosaic je zaneprázdněný, čeká na odpověď v dialogu nebo má otevřený jiný projekt | Podívej se do Mosaicu. |
| `11` | nepovoleno nastavením nebo kontrolou cíle | Důvod je ve zprávě. |

Příkaz, který něco mění, se odesílá jednou a nikdy sám neopakuje.

## Simulátor

Platí pro řady K a L, jejichž simulátor běží uvnitř Mosaicu. Projekt musí mít v Mosaicu zvolený simulátor, jinou možnost příkazy odmítnou.

`<buildId>` vypíše příkaz `build`. Poslední příkaz čte proměnnou `global int count`.

```powershell
TaktAutomation.exe build
```

```powershell
TaktAutomation.exe simulator connect
```

```powershell
TaktAutomation.exe simulator deploy <buildId> --restart cold --method standard
```

```powershell
TaktAutomation.exe simulator read G_count
```

| Příkaz | Význam |
| --- | --- |
| `simulator status [--operation <id>]` | Stav spojení a zavedeného programu, případně jedné operace. |
| `simulator connect` | Zapne komunikaci. Mosaic přitom uloží všechny otevřené soubory. |
| `simulator deploy <buildId>` | Nahraje poslední úspěšný překlad. Pokud už je nahraný, studený nebo teplý restart s `--method standard` ho jen zastaví a znovu spustí. |
| `simulator run --restart <typ>`, `simulator halt` | Spustí nebo zastaví zavedený program. Studený nebo teplý restart běžící program nejdřív zastaví, `none` ho nechá běžet dál. |
| `simulator read <jméno>…` | Přečte číselné proměnné podle [jmen v mapě](/cs/nastroje-a-mosaic/#jména-ve-vygenerovaném-kódu). Umí celá čísla od 8 do 32 bitů a reálná čísla, neumí `bool`, řetězce ani pole. Nejvýše 200 jmen najednou. |

| Volba | Hodnoty |
| --- | --- |
| `--restart` (povinná) | `cold` vynuluje všechny proměnné, `warm` zachová remanentní, `none` nic nevynuluje, takže v paměti zůstanou hodnoty starého programu. |
| `--method` (povinná u `deploy`) | `standard` nahraje celý program a po dobu nahrávání ho zastaví. `online` jen zjistí, že změnu za běhu nelze provést. |
| `--if-online-unavailable` | Co udělat u `online`: `fail` skončí, `standard` nahraje celý program. |
| `--if-program-name-differs` | V PLC je program jiného jména: `fail` (výchozí) nic nenahraje, `replace` ho nahradí. |
| `--no-run` | Program po nahrání zůstane zastavený. |
| `--no-wait` | Na výsledek nečeká a vrátí ID operace. |

## Fyzické PLC

:::caution[Nahrání zastaví řízení]
Běžící PLC se po dobu nahrávání zastaví. Nejdřív projdi návod [Příprava a nasazení na PLC](/cs/nasazeni-na-plc/).
:::

Adresu PLC nejdřív sám doplň do `plc.allowedTargets`. Příkaz k tomu záměrně neexistuje. Potom:

```powershell
TaktAutomation.exe plc status
```

```powershell
TaktAutomation.exe plc deploy <buildId> --target-address 192.0.2.22 --restart cold --method standard
```

Volby `--restart`, `--if-program-name-differs`, `--no-run` a `--no-wait` znamenají totéž co u simulátoru, `--method` smí být jen `standard`. S programem se přenesou i soubory `SendRoot`.

Před nahráním se ověří, že:

1. adresa je v seznamu povolených,
2. projekt v Mosaicu míří na tutéž adresu a má vypnutou volbu „Povolit 'Online změny'“,
3. jde o poslední úspěšný překlad a jeho soubory se od té doby nezměnily,
4. na adrese odpovídá centrální jednotka, pro kterou je projekt určený. Podporovaná je CP-1001.

Komunikaci s PLC zapni v Mosaicu sám. Po nahrání nástroj zkontroluje stav PLC a přítomnost souborů ze `SendRoot`. Obsah porovná jen u malých souborů, větší z CP-1001 stáhnout neumí. Kód `9` znamená, že výsledek ověřit nešlo: zkontroluj PLC, než nahrávání zopakuješ.

Program v PLC můžeš zastavit a znovu spustit:

```powershell
TaktAutomation.exe plc halt --target-address 192.0.2.22
```

```powershell
TaktAutomation.exe plc run --target-address 192.0.2.22 --restart warm
```

Adresa a centrální jednotka se ověří jako u nahrání. Nejdřív v Mosaicu vypni komunikaci s PLC, jinak PLC příkaz odmítne. Restart běžícího programu ho asi na 5 sekund zastaví.

## Nástroje pro agenty (MCP)

`TaktAutomation.exe mcp` je server MCP přes standardní vstup a výstup. Pro Claude Code ho zapiš do `.mcp.json` v kořeni projektu:

```json
{
  "mcpServers": {
    "mosaic": {
      "type": "stdio",
      "command": "C:\\Takt\\TaktAutomation\\out\\publish\\TaktAutomation.exe",
      "args": ["mcp"]
    }
  }
}
```

VS Code čte `.vscode/mcp.json` se stejným obsahem pod klíčem `servers`.

| Nástroj | Vstupy | Odpovídá příkazu |
| --- | --- | --- |
| `mosaic_list_instances` | – | `instances` |
| `mosaic_project_info` | – | `project info` |
| `mosaic_open_project` | `groupPath`, `projectName?` | `project open` |
| `mosaic_close_project` | – | `project close` |
| `mosaic_build` | `all?`, `changedFiles?`, `timeoutSeconds?` | `build` |
| `mosaic_build_result` | `buildId` | `build status` |
| `mosaic_build_diagnostics` | `buildId`, `maxItems?` | `diagnostics` |
| `mosaic_simulator_status` | – | `simulator status` |
| `mosaic_simulator_operation` | `operationId` | `simulator status --operation` |
| `mosaic_simulator_connect` | `timeoutSeconds?` | `simulator connect` |
| `mosaic_simulator_deploy` | `buildId`, `restart`, `method`, `ifOnlineUnavailable?`, `ifProgramNameDiffers?`, `run?`, `timeoutSeconds?` | `simulator deploy` |
| `mosaic_simulator_run` | `restart`, `timeoutSeconds?` | `simulator run` |
| `mosaic_simulator_halt` | `timeoutSeconds?` | `simulator halt` |
| `mosaic_simulator_read` | `names` | `simulator read` |

Mosaic lze u všech kromě prvního vybrat pomocí `instanceId`, u většiny i `groupPath`. Otevřít, přeložit, zavřít a ovládat simulátor smí agent jen u projektů pod `mcp.allowedRoots`. Nahrávat do skutečného PLC, instalovat Bridge ani měnit povolené složky přes MCP nejde.
