---
title: Paměťový model a cíle Foxtrot
slug: cs/pamet-a-platformy
description: Uložení dat, reference, rámce a měřené limity pro F2, K a L.
---

V datové struktuře se dvě sousední logické hodnoty vejdou do jednoho bajtu. Číselný člen není automaticky zarovnaný na sudou adresu.

```takt verify=full
struct Stav
{
    bool ready;
    bool active;
    short limit;
}

static assert(sizeof(Stav) == 3);

program { void Takt() { } }
```

V tomto příkladu má `ready` bit 0 a `active` bit 1 v bajtu 0. `limit` začíná v bajtu 1 a zabírá dva bajty. Příklad ověřuje velikost pravidlem kompilátoru, nikoliv bezprostředním měřením z PLC.

## Kde data žijí

| Druh dat | Doba života a reprezentace |
| --- | --- |
| Globály, kořen programu, členy instancí | Statická data PLC. Nativní procesy sdílejí jeden `__root`. Hodnoty a vazby vyžadující inicializaci připravuje P58; není to samostatná aplikační instance. |
| Lokální proměnné a pomocné hodnoty | Rámec Y navázaný na volání. `XProEmitter.Frame` sdílí vhodné buňky mezi metodami a podle životnosti; instrukce `LINK` nepřiděluje vždy plnou velikost sdílené struktury. |
| Parametry a výsledek | Generované bloky parametrů jsou statické; překladač hlídá synchronní rekurzi a před vnořeným voláním zachytí živé argumenty. Skalární výsledek se předává v A0. |
| Reference | Odkaz na existující úložiště, nikoli nová instance. `bool` potřebuje bitovou adresu (`LDIB`/`WRIB`); ostatní skaláry používají bajtovou adresu a instrukci odpovídající velikosti. |
| Rozhraní | Reference nese adresu instance a čísla návěští implementovaných metod. Nepřímé volání používá `CAI`. |
| Pole referencí s odvozenou délkou v komponentě | Skrytý člen drží úložiště; popis pole nese adresu a počet prvků. Nejde o dynamicky přidělované pole na haldě. |
| Konstantní pole podporovaných skalárů | Obsah je ve výstupu v kódové paměti. Zápis ani reference na prvek nejsou povoleny; nejde o běžné proměnné pole jen s atributem. |

Netvoř si závěry o fyzické adrese z názvu proměnné nebo z očekávání z C#. `X` ve volací konvenci je báze instance; stejné písmeno v označení oblastí I/O Mosaicu má jiný význam.

### Rozložení datových typů

- Za sebou deklarované členy `bool` obsazují bity od nuly, po osmi pokračují dalším bajtem. Pole, vnořené struktury a ostatní členy začínají na novém bajtu. Pole `bool` má bitové prvky od začátku bajtu a velikost zaokrouhlenou na celé bajty. Za polem začíná další člen opět na novém bajtu.
- `byte`/`sbyte`: 1 B, `short`/`ushort`: 2 B, `int`/`uint`/`float`/`time`/`tod`: 4 B, `date`/`dt`/`double`: 8 B. `date` a `dt` používají reprezentaci LREAL v sekundách od 1970, `tod` milisekundy od půlnoci. Výčet má úložiště podkladového typu.
- `string[N]` má kapacitu N bajtů textu a další bajt pro ukončení. Sledovaný `string[N tracked]` přidává i bajt příznaků. Jeho skutečnou velikost není možné odvodit z počtu znaků. Viz [řetězce a kódování](/cs/retezce-kodovani/).
- Pravidla `sizeof`, fyzický layout v Mosaicu a množina typů bezpečných pro **konstantní offsety** nejsou totéž. Například samostatný `bool` dává v `sizeof` 1, ale ve struktuře obvykle zabere jediný bit. `sizeof` odmítá některé neověřené layouty; test `SizeofLayoutTests.cs` má i příklady, kde neznámou kombinaci odmítne.

### Dva způsoby výpočtu offsetu členu

Výchozí emise nepředpokládá, že zná všechny offsety před sestavením. Pro člen přístupný přes referenci použije rozdíl adres členu a báze vzorové instance. Tento offset se uloží v P58 a přičítá při pozdějších přístupech. Bitový člen potřebuje práci v bitech.

Volba projektu `constantOffsets` při ověřeném tvaru struktury dovolí použít přímou konstantu místo čtení buňky. Je **ve výchozím stavu vypnutá**. Pravidlo v `StructLayout.cs` je empirické, nikoli výrobcem garantované ABI. `*.layout.json` uvádí očekávané buňky zveřejněných zrcadel a vzorových struktur; po překladu v Mosaicu se hodnoty porovnávají s mapou. Při neshodě se výstup s konstantními offsety nesmí nahrát. Pro typy bez ověřeného pravidla, například IEC struktury nebo sledované řetězce, optimalizaci nelze mechanicky aplikovat.

## Cílové profily a dvě různé meze

| Cíl | Význam | Limit volání z běžného procesu | Limit inicializačního řetězce |
| --- | --- | ---: | ---: |
| F2 | Foxtrot 2, řada I | 17 | 24 |
| K | CP-1000 | 16 | 16 |
| L | CP-1001 | 24 | 24 |

Hodnoty jsou meze v `CompilationOptions`, ne příslib, že se při této hloubce vejde libovolně velký rámec. U K je 16 konzervativní ověřená hodnota. U L experiment X12 uvádí i závislost na velikosti rámce (řetězec s rámci po 100 B při 24 úrovních prošel, s 200 B nikoli). Nepřenášej tyto výsledky automaticky na jiné verze PLC nebo Mosaicu.

**Zásobník vyhodnocení výrazu** má nezávislou hranici osmi úrovní. Backend může hluboký výraz přepsat na pomocné hodnoty v rámci. Tím snižuje okamžitou hloubku vyhodnocení, ale rámec může narůst. Pokud se výraz ani po přepisu nevejde do osmi úrovní, sestavení skončí (chyba [TK9002](/cs/diagnostika-taktu/#tk9002)).

Při diagnostice odděl překlad od běhu: F2 používá MosaicL a samostatný simulátor, K a L překlad a simulátor v GUI Mosaicu. U integračních měření rozlišuj sestavení, běh simulátoru a fyzický PLC. Podklady pro layout a rámce jsou v `docs/design-decisions.md` (D-003, D-004, D-042, D-043, D-056, D-061, D-075, D-083) a v regresích `FrameSizeTests.cs`, `SizeofLayoutTests.cs` a `ConstantOffsetTests.cs`.
