---
title: Cílové platformy a omezení PLC
slug: cs/platformy-plc
description: Profily F2, K a L, hloubka volání, paměť a omezení cílového prostředí.
---

Cíl projektu určuje profil generovaného programu pro Foxtrot. Profily F2, K a L se liší mimo jiné limity hloubky volání a některými vlastnostmi běhového prostředí. Cíl se nastavuje v položce `target` souboru `.taktproj`, nikoli deklarací v Taktu.

```json
{
  "name": "Controller",
  "target": "F2",
  "sources": ["Controller.takt"],
  "output": "out"
}
```

Úspěšný překlad pro F2 i K potvrzuje průchod kontrolami obou profilů, nikoli stejnou rezervu zásobníku ani vlastnosti programu za běhu.

## Rozpočet volání

| Cíl projektu | Symbol | Limit cyklického řetězce | Limit statické inicializace |
| --- | --- | --- | --- |
| `F2` | `FOXTROT_2` | 17 | 24 |
| `K` | `FOXTROT_K` | 16 | 16 |
| `L` | `FOXTROT_L` | 24 | 24 |

Kořenová metoda volaná z procesu se počítá jako první úroveň. Přeložené volání IEC POU zabere nejméně jednu úroveň, jeho vnitřní hloubku Takt obecně nezná; při malé rezervě překladač upozorní na možnou skutečnou hloubku vyšší než odhad (varování [TK4017](/cs/diagnostika-taktu/#tk4017)). Pokud už známá hloubka překročí limit, překladač sestavení odmítne (chyba [TK4010](/cs/diagnostika-taktu/#tk4010)). U knihovny zabírá část hloubky i vstup ze ST. Rozpočty jsou hodnoty kontroly překladače, ne záruka celkové velikosti libovolného řetězce rámců.

:::caution[Paměť vnořených volání překladač nehlídá]
Na K a L může program v mezích hloubky přesto skončit chybou PLC `E-93-80 Stack pointer overrange`, když mají vnořené metody mnoho lokálních proměnných nebo dlouhé řetězce. Velká data ukládej do členů komponenty.
:::

## Sestavení není běhové ověření

`check` typově zkontroluje zdroj a některé meze cíle. `build` provádí i generování xPRO, takže může odmítnout další konstrukce:

| Omezení cíle | Kdy se ohlásí |
| --- | --- |
| Pole instancí s portem typu pole referencí s odvozenou délkou | `check` (chyba [TK9001](/cs/diagnostika-taktu/#tk9001)) |
| Jedna metoda implementující shodné metody více rozhraní | `check` (chyba [TK9001](/cs/diagnostika-taktu/#tk9001)) |
| Vnořená komponenta nebo lokální pole v typu s `[IecExport]` | `check` (chyba [TK9001](/cs/diagnostika-taktu/#tk9001)) |
| `retain` s počáteční hodnotou nebo zveřejněním | `build` (chyba [TK9001](/cs/diagnostika-taktu/#tk9001)) |
| Člen přes referenci na typ, který nemá v programu žádnou instanci | `build` (chyba [TK9001](/cs/diagnostika-taktu/#tk9001)) |
| Kolize zveřejněného jména se jménem IEC | `build` (chyba [TK9001](/cs/diagnostika-taktu/#tk9001)) |
| Příliš hluboký inicializační řetězec | `build` (chyba [TK4010](/cs/diagnostika-taktu/#tk4010)) |
| Chybný popis webového přehledu | `build` (chyba [TK5012](/cs/diagnostika-taktu/#tk5012)) |

Dva dynamické indexy v samostatných rozměrech skalárního pole mohou projít; není to totéž co dvě navazující indexace přes pole instancí.

Pro hluboký výraz emitor může uložit části do pomocných míst. Pokud výraz stále vyžaduje víc než osm úrovní vyhodnocovacího zásobníku, sestavení selže (chyba [TK9002](/cs/diagnostika-taktu/#tk9002)). Limit vyhodnocení výrazu je nezávislý na hloubce volání metod. Příliš mnoho velkých dočasných řetězců může vyčerpat paměť rámců i u programu, který limitem hloubky projde, zejména na K. `*.layout.json` a mapa Mosaicu pomohou ověřit rozložení, čas a spotřeba zásobníku se ověřují měřením na zamýšleném cíli.

### Reálná porovnání a NaN

Konstantní reálná porovnání vždy používají IEEE 754. V režimu `"realComparisons": "platform"` operace používají cílové instrukce jako ST a NaN se může chovat jinak. Simulátory K a L mají vlastní odchylky (`==`, `<=`, `>=` s NaN mohou dát `true`, `!=` `false`). Výsledek simulátoru nemusí odpovídat fyzickému PLC stejného profilu.

Na CP-1001 se výpočet, který opustí rozsah reálného typu, nechová podle IEEE 754: místo nekonečna může vyjít NaN a převod NaN nebo nekonečna mezi `float` a `double` dává chybnou hodnotu. Výsledek, na kterém záleží, ověř hned po výpočtu pomocí [`IsFinite`](/cs/skalarni-typy/#meze-typu-minvalue-maxvalue-a-další-vlastnosti).

### Doba cyklu a systémový čas

Časové detektory se aktualizují při vyhodnocení. Blokující smyčka může prodloužit cyklus až za limit watchdogu. Při výpočtu `time` se běhové přetečení automaticky nesaturuje. `Cycle.Now` není čas RTC.
<span id="dostupnost-a-ověření-procesů"></span>

### Dostupnost procesů

Generátor podporuje nativní procesy P0–P40 a P62–P64 podle [přiřazení procesních atributů](/cs/procesni-atributy/).
### Překlad a nahrání v Mosaicu

Výstup xPRO překládá a nahrává Mosaic. Úspěšné vytvoření souboru `.mos` není potvrzení, že PLC přešlo do režimu RUN. Generované zdrojové komentáře nejsou krokování ve zdroji Taktu.

Projekt bez kořenového programu je knihovna. Export do ST nepřebírá plánovač ST ani jeho rozpočet nad rámec známého vstupu. Každý build má přesně jeden cíl; podmíněně překládané varianty vyžadují samostatná sestavení.
