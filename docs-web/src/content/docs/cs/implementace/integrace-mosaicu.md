---
title: Integrace překladače s Mosaicem
slug: cs/integrace-mosaicu
description: Vstupy IEC, import I/O, ST adaptéry, režim knihovny a nativní build.
---

Pokud Takt nevidí alias ze skutečného projektu, první diagnostický krok není hádat jeho adresu, ale vypsat, co kompilátor načetl:

```sh
takt io MyProject.taktproj
takt check MyProject.taktproj --absolute-diagnostics
```

První příkaz vypíše aliasy z IOConfiguratoru s typem, směrem a původní cestou. Druhý ověří jejich použití v programu. Obojí je odlišné od kontroly reálného fyzického vstupu v PLC.

## Vstupy: co přeložit a co jen načíst

| Zdroj | K čemu se používá |
| --- | --- |
| `.taktproj` | Určí zdroje, cíl, vazby na IEC, výstup a další nastavení. Načítá se jako JSON s komentáři a koncovými čárkami. |
| `.mlb` v `libraries` | `MlbReader` čte deklarace v části `__DECL` (Windows-1250), nikoli implementaci knihovny. Pořadí hledání: `libraryPaths`, složka projektu, její `LocalLib`, instalace Mosaicu. |
| `iecSources` | Deklarace vybraných IEC struktur, globálů, funkcí a FB se importují z ST zdrojů; ST nadále překládá Mosaic. Seznam `iecPrograms` musí odkazovat na programy deklarované ve zdrojích `iecSources`. |
| `*.symbols.json` | Ruční popis symbolů, např. globálů nebo I/O bez IOConfiguratoru. Dvojí definice stejného aliasu z katalogu a IOConfiguratoru je chyba. |
| `.PLC`, `.mcf` | `.PLC` pomáhá ověřit nastavení publikace; `.mcf` je jedním ze vstupů pro zjištění obsazenosti procesů. Nejde o výstupy generátoru Taktu. |

Názvy IEC se porovnávají case-insensitive. Neznámý typ z IEC deklarace může být odmítnut až při použití (chyba [TK1012](/cs/diagnostika-taktu/#tk1012)). Projekt se špatnou cestou ke zdroji se nemusí načíst (chyba [TK0100](/cs/diagnostika-taktu/#tk0100)). Neúplné nastavení návaznosti na Mosaic může místo toho vyvolat varování a nechat překlad pokračovat (varování [TK0101](/cs/diagnostika-taktu/#tk0101)).

### Jak vznikne alias I/O

Import vychází z `IOConfigurator/config.xml` a doprovodných popisovačů `.tdd` a slovníků `.tod`. Generovaný `CONFIG.ST` může být starší než skutečná konfigurace, proto z něj import nečte. Šablona názvu objektu se doplní o rack (včetně offsetu rozhraní), pozici a případně kanál. Typ aliasu se dohledá po segmentech cesty od objektu k jednotlivým členům. Vypnutá zařízení se přeskočí.

Rozsah objektů `#x6000–#x6FFF` označuje vstup, `#x7000–#x7FFF` výstup. Překladač používá deklarovaný PLC alias, nikoli odhadnutou fyzickou adresu. Konfiguraci při importu nemění. Regrese `IoConfiguratorTests.cs` má syntetická data a volitelné ověření proti skutečnému projektu; výsledky implementačního průzkumu v `docs/io-import.md` odlišují shodu katalogu, sestavení v Mosaicu a běh na F2 a K.

### Smíšený program a knihovna

`[IecExport]` dává ST volat komponentu přes vygenerovaný adaptér `FUNCTION_BLOCK` s tělem `{ASM}`. Strukturu adaptérů a spojení s xPRO musí přijmout ST překladač i assembler; prosté připsání druhé sekce `#pou` ke stejnému ST typu tuto roli nesplní. Z tohoto důvodu záleží na správném pořadí [generovaných souborů](/cs/generovani-xpro/).

Projekt s vlastním `program` může explicitně volat ST programy z `iecPrograms` uvnitř P0. Potřebná volání `__InstanceInit__` jsou v init řetězci; překladač je generuje jen tehdy, když podle dostupných deklarací vzniknou, aby se nespojovalo neexistující návěští. Knihovní režim bez vlastního programu ponechá plánování ST programům Mosaicu a negeneruje P0 pro cyklus Taktu. Pro globály a vazby může stále vzniknout P58. V takovém režimu nesmí projekt používat `iecPrograms`, protože je nemá odkud explicitně volat.

## Nativní překlad v Mosaicu

`TaktBridge.dll` registruje `.takt` jako zdroj pro Mosaic. Před čtením zdrojů běží hook `beforeCompile`; adaptér Taktu dostane `MOSAIC_HOOK_REQUEST` a `MOSAIC_HOOK_RESULT` a předá hlavní xPRO včetně seznamu vstupních souborů. Parametry prostředí patří integraci, nejsou běžnou náhradou `takt build`.

1. Je-li potřebný volitelný soubor `.public.st`, `.decl.mos` nebo `.iec.st`, projekt jej musí zahrnout ve správném pořadí. Hook nemění za uživatele seznam v `.mak`; při chybě ohlásí požadovanou změnu.
2. Vytvořené soubory musejí u tohoto zapojení ležet v projektové složce. `MosaicProjectFiles` zapíše pouze změněný obsah, aby přenačtení beze změny nezneplatnilo čerstvý překlad.
3. Nativní frontend vrací xPRO do aktuálního sestavení; v této chvíli ještě není ověřen běh aplikace. Integrace s editorem a sestavením nenahrazuje kontrolu konfigurace PLC ani volbu mezi simulátorem a fyzickým cílem.

Podrobnosti mostu jsou v `docs/developers/takt-bridge.md`. Pro F2 je integrační postup s MosaicL a samostatným simulátorem, pro K a L je potřeba GUI Mosaicu; testovací skript `tests/Integration/Run-Integration.ps1` používá pro tyto řady MosaicAuto. Překlad Taktu mimo Windows neověří kroky Mosaicu, načtení výsledného programu ani jeho běh.
