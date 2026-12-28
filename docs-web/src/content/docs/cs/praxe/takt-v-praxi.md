---
title: Takt v praxi
slug: cs/takt-v-praxi
description: Průvodce jazykem od prvního cyklu po spolupráci komponent.
---

Už umíš program přeložit a spustit. Teď si na několika obyčejných úlohách ukážeme, jak ho navrhnout: co zjišťovat v každém cyklu, co si pamatovat a jak spolu nechat mluvit části programu, které o sobě nemusejí vědět.

Pokud zatím nemáš běžící smyčku programu, začni [prvním projektem](/cs/prvni-projekt/). Tady můžeš číst popořadě, nebo si vybrat problém, který právě řešíš.

## Od vstupu k reakci

1. **[Co se děje v jednom cyklu](/cs/prvni-cykly-plc/).** Jedno tlačítko a dvě různá zadání: nechat kontrolku svítit po dobu držení, nebo jedním stiskem změnit její stav.
2. **[Hodnota, stav a metoda](/cs/hodnota-stav-a-metoda/).** Rozliš dočasnou hodnotu od paměti programu a kopii od zápisu do původního místa.
3. **[Stisk a trvající porucha](/cs/reaktivita-v-praxi/).** Rozliš krátký a dlouhý stisk bez dvojité akce. Rozsviť kontrolku až po potvrzení poruchy, ale epizodu zapiš jen jednou.
4. **[Čekání bez zastavení cyklu](/cs/casovani-v-praxi/).** Hlídej odpověď, obnovuj displej a sestav světelnou signalizaci, zatímco zbytek programu dál běží.

## Od jedné komponenty k celé instalaci

5. **[Zapojení komponenty od simulátoru k I/O](/cs/zapojeni-komponenty/).** Nejprve připoj obyčejné proměnné a zkus chování, potom změň jen zapojení na aliasy Mosaicu.
6. **[Jak komponenta oznámí změnu](/cs/udalosti-v-praxi/).** Senzor oznámí novou hodnotu dvěma příjemcům. Panel naopak předá potvrzení jen prvnímu zájemci.
7. **[Jedním povelem na více zařízení](/cs/skupiny-zarizeni/).** Nastav scénu pro místnost, zjisti, jestli někde svítí, a rozhodni, jestli má místnost vystupovat jako jediné zařízení.

8. **[Kdy se kód spustí](/cs/spousteni-a-atributy-v-praxi/).** Rozliš vstup do procesu, běhovou podmínku a ladicí volání, které může při překladu zmizet.

9. **[Řízení osvětlení domu](/cs/rizeni-osvetleni-domu/).** Úplná aplikace a její protějšek v ST: inteligentní tlačítka, varovná sekvence, hierarchie skupin a změny požadavků bez úpravy hlavní smyčky.

V návodu hledáš **proč a kdy**. V [jazykové referenci](/cs/lexikalni-stavba/) hledáš **přesný zápis a pravidla**. Například průvodce ukazuje, proč odlišit stisk od drženého tlačítka; reference říká, co přesně vrátí `rising` při prvním vzorku.
