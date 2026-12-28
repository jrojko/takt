---
title: Slovník Taktu a PLC
slug: cs/slovnik
description: Praktický slovník pojmů z Taktu, Foxtrotu a Mosaicu.
---

Hledáš, co znamená **IR**, **I/O** nebo **xPRO**? Otevři samostatný [přehled zkratek a formátů](/cs/zkratky-taktu/). V textu webové příručky má každý výskyt známé zkratky v běžném textu krátkou nápovědu: najeď na ni myší nebo ji otevři kliknutím či klepnutím.

## Běh automatu

| Pojem | Co znamená v praxi |
| --- | --- |
| PLC a Tecomat Foxtrot | PLC je programovatelný automat. **Tecomat Foxtrot** je rodina automatů, pro kterou Takt vytváří výstup. |
| Mosaic | Vývojové prostředí Teco. Překládá výsledný projekt, simuluje ho a nahrává do automatu. |
| Cíl překladu | Profil Taktu (`F2`, `K`, `L`), podle něhož se volí podporované instrukce a omezení. Není to pokyn k nahrání programu. Viz [cílové platformy](/cs/platformy-plc/). |
| Simulátor | Simulovaný cíl Mosaicu. Umožňuje ověřit logiku bez fyzických vstupů a výstupů, nenahrazuje ale zkoušku na konkrétním PLC. |
| Cyklus PLC | Pravidelný průchod hlavním procesem. Jeho délka se může měnit. Smyčka `for` uvnitř metody sama nepřejde do dalšího cyklu. |
| Proces PLC | Vykonávací jednotka Foxtrotu, například hlavní cyklus P0 nebo proces restartu. Procesní atribut přiřadí metodu vybranému procesu. Viz [procesní atributy](/cs/procesni-atributy/). |
| Programový hák | Místo, které volá generovaný program Taktu: například `[Startup]` po inicializaci nebo `[CycleStart]` v obálce hlavního cyklu. Není totéž co samostatný nativní proces. |
| Obraz I/O | Hodnoty vstupů a povelů na výstupy, se kterými pracuje běžný cyklický program. Přepsaný výstupní obraz není důkaz změny fyzického zařízení. Viz [zapojení komponenty](/cs/zapojeni-komponenty/). |
| Watchdog | Dohled nad dobou běhu; příliš dlouhý cyklus, třeba kvůli čekání ve smyčce, může zastavit běh programu. Viz [omezení PLC](/cs/platformy-plc/). |

## Restart a uchování stavu

### Teplý restart

Program se spustí znovu, ale **remanentní hodnoty se záměrně znovu neinicializují**. Běžný stav se inicializuje; teplý restart tedy není pokračování od rozdělaného příkazu ani zachování všech proměnných. V Taktu mu odpovídá proces P62 a atribut `[WarmRestart]`. Například uložený počet kusů může zůstat, ale běžný příznak „právě čekám na čidlo“ je třeba znovu sestavit. Viz [remanentní deklarace a ověření na simulátoru](/cs/deklarace-a-inicializace/) a [procesy Taktu](/cs/procesni-atributy/).

### Studený restart

Program se spustí s novou inicializací, která se na rozdíl od teplého restartu vztahuje i na remanentní data. V Taktu mu odpovídá proces P63 a atribut `[ColdRestart]`. Nezaměňuj jej s prvním běžným cyklem po inicializaci ani s hákem `[Startup]`.

### Remanence

Vybrané hodnoty mají být uchovány přes teplý restart. V podporovaných deklaracích se pro tento účel používá `retain`. Co přežije výpadek napájení nebo nahrání pozměněného programu, je jiná otázka: záleží mimo jiné na cíli a způsobu obnovy hodnot.

:::caution[Teplý restart není záloha]
Zejména u Foxtrotu CP‑10xx při úpravě programu zkontroluj, zda se neposunulo rozložení remanentních proměnných. Zachovaná hodnota na stejné adrese může po překladu patřit jiné proměnné. Foxtrot 2 používá odlišný mechanismus obnovy podle jmen. Podrobnosti: [Teco k zachování dat při změně programu](https://support.tecomat.cz/dotaz/lze-prehrat-program-tak-aby-nedoslo-k-poskozeni-dat) a [Teco k RETAIN u Foxtrotu první generace](https://support.tecomat.cz/dotaz/zalohovani-retain-ve-foxtrot-v1).
:::

## Součásti programu

| Pojem | Co znamená v praxi |
| --- | --- |
| Komponenta / instance | `type` popisuje stav, metody a porty. Instance je jedno konkrétní použití typu s vlastními daty a zapojením. |
| Kořenový program | Volitelná jediná deklarace `program` v projektu. Skládá instance a určuje vstupy do procesů. |
| Port / vazba | Port je pojmenované, typované místo pro komunikaci komponenty. Vazba říká, kterou uloženou hodnotu nebo instanci port použije. Port není nutně fyzická svorka. |
| Rozhraní | Sada signatur metod a událostí bez vlastního uloženého stavu. Volající nemusí znát konkrétní typ zařízení. |
| Reference | Odkaz na původní uloženou hodnotu či instanci, nikoli nová kopie. Pravidla se liší pro lokální referenci, port a pole referencí. Viz [reference v jazyce](/cs/reference/). |
| Agregace | Jeden údaj vypočtený z více prvků. Například `any(lamps.IsOn())` zjišťuje, zda svítí alespoň jedna lampa. |
| Adaptér skupiny | Překladačem vytvořené spojení, díky němuž lze celé pole předat jako jediné rozhraní. Odlišuj ho od přímého příkazu nad polem. |
| Hrana / úroveň | Úroveň trvá, například stisknuté tlačítko. Hrana je přechod mezi pozorovanými vzorky; ne každá fyzická změna musí být zachycena. |
| Synchronní událost | `emit` spustí připojené obsluhy během téhož volání. Neposílá zprávu do fronty na příští cyklus. |
| Implicitní stav | Paměť, kterou překladač přidá například pro `rising`, aby měl s čím porovnat nový vzorek. Patří konkrétnímu místu ve zdroji a instanci. |

## Překlad a výstup

| Pojem | Co znamená v praxi |
| --- | --- |
| Diagnostika | Zpráva překladače s kódem `TK…`, například chyba nebo varování. Původní znění a vysvětlení najdeš v [katalogu](/cs/diagnostika-taktu/). |
| Parser | Část překladače, která ze zápisu skládá strom programu. Sám ještě nerozhoduje, zda kombinace typů dává smysl. |
| Binding | Vyhledání jmen, určení typů a kontrola pravidel jazyka. Není totéž jako vazba portu v programu. |
| Lowering | Převod z typově zkontrolovaného programu na jednodušší kroky. Například z `foreach` vzniká průchod s čítačem a skoky. |
| Backend | Část překladače, která z mezikroků vytváří kód pro konkrétní cíl. V Taktu je jejím cílovým zápisem xPRO. |
| xPRO | Nízkoúrovňový zdroj pro Mosaic. Mezi Takt a program nahraný do PLC vstupuje ještě překlad a sestavení v Mosaicu. Viz [generování xPRO](/cs/generovani-xpro/). |
