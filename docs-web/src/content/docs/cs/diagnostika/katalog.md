---
title: Diagnostika překladače
slug: cs/diagnostika-taktu
description: Všechny kódy kompilátoru Taktu, původní znění, příčiny a postupy opravy.
tableOfContents: { minHeadingLevel: 2, maxHeadingLevel: 2 }
---

Začni prvním hlášením, které vysvětluje problém. Chyba v syntaxi může způsobit několik následných hlášení: po její opravě spusť kontrolu znovu. Formát výpisu je například:

```text
Example.takt(4,17): error TK2004: constant value 300 is out of the range of 'byte'
```

Odkazy v kapitolách uvádějí závažnost a kód přímo u popsané příčiny; viz [jak číst hlášení v úvodu](/cs/#jak-číst-hlášení-tkxxxx). Řádky a sloupce se počítají od 1. Kód `TK…` je stabilní identifikátor; původní anglické šablony pocházejí přímo z překladače. Zástupné údaje `{0}`, `{1}` atd. překladač doplňuje podle místa a okolností. U šablony tvořené jen `{0}` se celý text sestavuje v místě, kde byla chyba zjištěna.

| Výstup | Co z něj číst |
| --- | --- |
| `takt check` | Diagnostiky načtení projektu, syntaxe a sémantiky. |
| `takt build` | Navíc diagnostiky při převodu do mezireprezentace a generování xPRO. |
| Graf závislostí | Může upozornit na neprůhledné závislosti, které běžnou kompilaci nezastaví. |
| Mosaic | Vlastní hlášení Mosaicu nejsou kódy Taktu. Pokud chyba vznikla při překladu xPRO v Mosaicu, otevři jeho protokol. |

**Chyba** zastaví sestavení; **varování** upozorňuje na chování nebo omezení, přestože překlad může pokračovat. Kód lze zadat přímo do vyhledávání. [Strojově čitelný katalog](/generated/cs/diagnostiky.json) obsahuje navíc cesty k definicím a vazby na témata.

## Zápis a předzpracování

### TK0001

**Neočekávaný token.** Překladač očekává jinou část zápisu; podle kontextu vypíše očekávané tokeny. Pokud je zvýrazněn až další řádek, zkontroluj předchozí středník a párování závorek.

### TK0002

**Nepřípustný znak.** V identifikátoru použij znaky ASCII, například `stavR` místo `stavŘ`. Český text ponech v komentáři nebo řetězci.

### TK0003

**Neplatné číslo nebo jednotka.** `0b102` obsahuje číslici mimo dvojkovou soustavu; použij `0b10` pro dvojku nebo desítkový zápis `102` pro sto dva. U zápisu `500msx` oprav jednotku na `500ms`. Viz [celočíselné literály](/cs/skalarni-typy/#celočíselné-literály).

Chybný zápis:

```takt verify=body expect=TK0003
int number = 0b102;
```

Možná oprava:

```takt verify=body
int number = 0b10;
```

### TK0004

**Neukončený řetězec.** Doplň koncové uvozovky a ověř, zda je předchozí zpětné lomítko omylem nezměnilo v součást obsahu.

### TK0005

**Neukončený blokový komentář.** Doplň koncové `*/`. Blokové komentáře se nevnořují; první `*/` ukončuje právě čtený komentář.

### TK0006

**Literál je příliš velký už při zpracování zápisu.** Prefixový zápis `0x1_0000_0000` přesahuje 32 bitů; desítkový zápis má jinou mez syntaktického zpracování. Přetypování neplatný literál neopraví. Jiná situace je platně zapsaná hodnota, která se nevejde do cílového typu (chyba [TK2004](#tk2004)). Viz [typ a rozsah literálů](/cs/skalarni-typy/#celočíselné-literály).

Chybný zápis:

```takt verify=body expect=TK0006
uint number = 0x1_0000_0000;
```

Možná oprava:

```takt verify=body
uint number = 0xFFFF_FFFF;
```

### TK0007

**Příliš dlouhá doba.** `600h` je 2 160 000 000 ms, tedy více než kladné maximum typu `time`. Použij dobu v podporovaném rozsahu, nebo dlouhý interval představ jinak.

### TK0008

**Neplatný rozměr pole.** Délka `int[0]` není kladná; u `int[5..1]` je dolní mez větší než horní. Zvol kladnou délku nebo uspořádané meze podle skutečných indexů.

### TK0009

**Zdrojový soubor nelze číst.** Zkontroluj cestu, dostupnost a práva; konkrétní důvod pochází z chyby čtení souboru. Pokud zdroj uvedený v konfiguraci projektu vůbec neexistuje, může selhat už načtení projektu (chyba [TK0100](#tk0100)).

### TK0010

**Neplatné datum či denní čas.** Týká se literálů i konstantních složek konstruktorů kalendářních hodnot. `@2026-02-29` oprav na skutečné datum: 29. únor 2026 neexistuje.

Chybný zápis:

```takt verify=body expect=TK0010
date day = @2026-02-29;
```

Možná oprava:

```takt verify=body
date day = @2026-02-28;
```

### TK0011

**Chybná skladba časového literálu.** Každou jednotku použij nejvýše jednou od největší k nejmenší, například `2min1s` místo `1s2min`. Zápis musí dát celé milisekundy, takže `0.1ms` nevytvoří dobu typu `time`.

### TK0012

**Neplatný raw řetězec.** U víceřádkového zápisu určuje odsazení koncových uvozovek základ odsazení obsahu. Je-li některý řádek posunutý příliš doleva, srovnej ho nebo posuň koncový oddělovač. Viz [řetězce](/cs/retezce-kodovani/).

### TK0013

**Chyba preprocesoru.** Zkontroluj název direktivy, výraz podmínky a párování. Samostatné `#else` není platná větev: musí náležet dřívějšímu `#if` uzavřenému `#endif`.

### TK0014

**Aktivní `#error`.** Překlad zastavil autor zdroje, například při nepodporované kombinaci voleb. Oprav nastavení, jež vybralo tuto větev, podle připojené zprávy; direktivu nemaž jen proto, aby překlad prošel.

### TK0015

**Aktivní `#warning`.** Text napsal autor zdroje, například aby odlišil simulaci od překladu pro PLC. Zkontroluj podmínku preprocesoru a zvolený režim.

### TK0016

**Neplatná interpolace řetězce.** Zkontroluj oddělovače, uzavření vloženého výrazu a stav po případném zdvojení složených závorek. Zápis může být syntakticky správný, ale překladač přesto odmítne nepodporovaný typ výrazu (chyba [TK2072](#tk2072)) nebo jeho formát (chyba [TK2073](#tk2073)).

### TK0017

**Neplatná šablona JSON.** Zkontroluj zakončení šablony, vyvážení oddělovačů a místa vložených výrazů. Tato chyba patří zápisu šablony, ne obsahu zprávy načtené za běhu.

## Projekt a Mosaic

### TK0100

**Projekt nebo některý jeho vstup nelze načíst.** Podle textu zkontroluj projektový soubor, položky `sources`, `iecSources` a `iecPrograms`, knihovny, katalogy symbolů, konfiguraci I/O nebo cestu k projektu Mosaicu. Chybějící zdroj přidej do složky uvedené v projektu nebo oprav jeho cestu; cesty se obvykle vyhodnocují vůči adresáři projektu. Viz [první projekt](/cs/prvni-projekt/).

### TK0101

**Nastavení Mosaicu neodpovídá očekávanému zveřejnění proměnných.** Text určí problém s exporty `.pub`, `.pux` (V3, UTF-8), `.exp` nebo posíláním dat do PLC. Ohlásí také zkrácené jméno pro posílání souborů (`shortedsend`) s částí delší než 8 znaků: PLC má jména 8.3 a Ctrl+F9 posílání souborů přeruší chybou. Oprav příslušnou volbu v projektu Mosaicu; Takt ji nepřepíše.

## Jména a symboly

### TK1001

**Opakovaná deklarace.** Například dvě deklarace `type Meter { }` ve stejném jmenném prostoru zavádějí jeden symbol dvakrát. Deklarace sluč nebo jednu přejmenuj. Podpisy s odlišným seznamem parametrů nejsou způsob, jak v Taktu přetížit vlastní metodu.

Chybný zápis:

```takt expect=TK1001
type Meter { } type Meter { } program { }
```

Možná oprava:

```takt verify=full
type Meter { } type Gauge { } program { }
```

### TK1002

**Jméno není v aktuálním kontextu dostupné.** Doplň deklaraci, oprav velikost písmen u jména z Taktu, nebo použij kvalifikovaný název. U lokální proměnné zkontroluj, zda se použití nachází ve správném bloku.

### TK1003

**Typ není nalezen.** U `Lamp l;` zkontroluj deklaraci typu, zařazení souboru do projektu a jeho jmenný prostor. Nestačí, že podobně pojmenovaná hodnota existuje.

### TK1004

**Jméno odkazuje na více kandidátů.** Doplň kvalifikaci, např. `Home.Lamp` místo `Lamp`, pokud stejný název zpřístupňuje více importů.

### TK1005

**Nenalezený jmenný prostor či IEC knihovna.** Oprav cestu v `using` nebo zajisti, aby projekt načítal odpovídající knihovnu. Shoda názvu souboru a názvu použitého knihovního prostoru není zaručena.

### TK1006

**Nesprávný druh symbolu.** Deklarovaný typ, jmenný prostor nebo jiný symbol používáš na místě, kde je potřeba jiný druh, například typ `Lamp` jako hodnotu. Použij konkrétní proměnnou nebo instanci.

### TK1007

**Člen neexistuje.** U `value.speed` porovnej jméno členu s typem objektu, příslušným rozhraním nebo položkami výčtu; dynamické hledání členů za běhu se neprovádí.

### TK1008

**Vyhrazené jméno vestavěného typu.** Zvol vlastní jméno místo `int`, `byte` apod. Je-li použití odmítnuto už gramatikou, překladač ohlásí neočekávaný symbol (chyba [TK0001](#tk0001)).

### TK1009

**Deklarace `extern` nemá protějšek.** Zkontroluj, zda je odpovídající IEC globální proměnná v načteném katalogu nebo importu I/O a zda sedí jméno. Deklarace `extern` proměnnou sama nevytváří.

### TK1010

**Jedno jméno označuje deklaraci i jmenný prostor.** Přejmenuj některou z větví, např. místo `type House` použij `type HouseController`, pokud už máš `namespace House`.

### TK1011

**Lokální jméno je použito v aktuálním nebo nadřazeném bloku.** `int a = 1; { int a = 2; }` nevytvoří novou vnořenou proměnnou stejného jména. Přejmenuj ji nebo, pokud chceš měnit původní proměnnou, napiš `a = 2;`.

Chybný zápis:

```takt verify=body expect=TK1011
int a = 1; { int a = 2; }
```

Možná oprava:

```takt verify=body
int a = 1; { a = 2; }
```

### TK1012

**Importovaný typ IEC není reprezentovatelný.** Zpráva jmenuje nepodporovaný typ a symbol. Je-li to možné, vytvoř na straně IEC adaptér, který předá hodnotu v typu podporovaném Taktem se známým rozsahem a jednotkami.

### TK1013

**Cyklus mezi aliasy typů.** Rozvaž řetězec aliasů tak, aby vedl ke konkrétní deklaraci typu. Vzájemné odkazy bez základního typu nelze rozřešit.

## Typy, hodnoty a konstanty

### TK2001

**Chybí povolený implicitní převod.** Například přiřazení proměnné `int` do `short` potřebuje úmyslné zúžení. Zvaž širší cílový typ; jinak použij [explicitní převod](/cs/typove-konverze/) jen pokud odpovídá požadovanému chování při ztrátě rozsahu či přesnosti.

### TK2002

**Binární operátor pro dvojici typů neexistuje.** Například `true + 1` není aritmetika s číslem 1. Pokud opravdu potřebuješ číselný příspěvek logické hodnoty, vyjádři ho podmínkou `(flag ? 1 : 0) + 1`.

### TK2003

**Nevhodný operand unárního operátoru.** `flag++` pro `bool` nedává smysl. Chceš-li logickou hodnotu přepnout, napiš `flag = !flag;`. Viz [inkrementace a dekrementace](/cs/inkrementace-dekrementace/).

### TK2004

**Konstanta je mimo rozsah typu.** Například `byte mask = 300;` se nevejde do `byte`. Vyber širší typ nebo změň hodnotu; konstantu nezachrání přidání přetypování na tentýž úzký typ.

Chybný zápis:

```takt verify=body expect=TK2004
byte mask = 300;
```

Možná oprava:

```takt verify=body
ushort mask = 300;
```

### TK2005

**Chybí metoda rozhraní.** Do komponenty doplň požadovanou metodu nebo odstraň rozhraní, jehož kontrakt komponenta nemá plnit.

### TK2006

**Existující metoda nesplňuje podpis rozhraní.** Srovnej návratový typ a typy i režimy parametrů. Například metodu požadovanou jako `bool IsOn()` nemůže implementovat `int IsOn()`.

### TK2007

**Za dvojtečkou komponenty není rozhraní.** Nahraď omylem uvedený typ rozhraním. Takt seznamem rozhraní nezavádí dědění mezi komponentami.

### TK2008

**Nepodporovaná konstrukce.** Rozhodující je konkrétní část zprávy, ne historické číslo verze v anglické šabloně. Například místo lokální instance komponenty použij členskou instanci se staticky známým umístěním. Další omezení může odhalit až generování xPRO (chyba [TK9001](#tk9001)).

### TK2009

**Rozhraní použité jako hodnota.** Rozhraní nemá samostatné hodnotové uložení. Použij vazbu `ref` na existující komponentu, která rozhraní implementuje.

### TK2010

**`program` použitý jako typ.** Kořenový program je konfigurace aplikace, ne šablona dalších instancí. Opakovaně použitelnou část přesuň do `type`.

### TK2011

**Cyklické vnoření hodnot.** Typ nemůže přímo ani nepřímo obsahovat další vlastní instanci, například `struct S { S s; }`. Přeruš řetězec vnoření. Předem musí být známá konečná velikost.

### TK2012

**Chybějící délka pole.** U běžné pevné deklarace zadej délku, např. `int[2]` místo `int[]`. Odvození počtu a použití délky specifická pro referenční pole nelze přenést na běžná pole.

### TK2013

**Podmínka není `bool`.** `if (count)` podmínku samo nevytvoří. Vyjádři účel porovnáním, např. `if (count != 0)`.

Chybný zápis:

```takt verify=body expect=TK2013
int count = 0; if (count) { }
```

Možná oprava:

```takt verify=body
int count = 0; if (count != 0) { }
```

### TK2014

**Kopie komponenty přiřazením.** Komponenta má vlastní identitu, stav a vazby. Měň jednotlivá data nebo pracuj s referencí na existující instanci místo `a = b;` pro celé komponenty.

### TK2015

**Výraz nemá hodnotu.** Výsledek `void` nevkládej do přiřazení ani mezi operandy. Zavolej metodu jako příkaz, případně změň její podpis, pokud má výsledek vracet.

### TK2016

**Rozhraní je uvedeno vícekrát.** Oprav seznam za dvojtečkou tak, aby jedno rozhraní bylo uvedeno jen jednou, včetně případů, kdy dva názvy ukazují na tutéž deklaraci.

### TK2017

**Hodnotu nelze indexovat.** Zkontroluj typ vlevo od hranaté závorky. Indexuj pole nebo příslušnou indexovatelnou hodnotu; pro člen struktury použij jméno členu.

### TK2018

**Konstantní index je mimo meze.** U `int[2] values;` má `values[2]` neplatný index; použij 0 nebo 1. U explicitních mezí vycházej z deklarace. Statická diagnostika není slíbená kontrola všech dynamických indexů za běhu.

### TK2019

**Nevhodná iterace `foreach`.** Zpráva upřesní, zda chybí vhodné pole, podporovaný prvek nebo souhlas typů a režimu iterace. Ověř typ zdroje i proměnné iterace; samotný skalár seznamem prvků není.

### TK2020

**Index pole není celé číslo.** Logickou hodnotu nebo položku výčtu nepoužívej jako index bez vyjádření významu. Použij celočíselnou proměnnou odpovídající mezím pole.

### TK2022

**Dělení konstantní nulou.** Oprav jmenovatel ve výrazu, např. ve `10 / (3 - 3)`. U proměnného jmenovatele ošetři nulovou hodnotu v logice programu; toto hlášení zpracovává jen nulu známou v překladu.

### TK2023

**Explicitní převod není podporován.** Místo `(int)flag` pro `bool` použij `flag ? 1 : 0`, pokud chceš dostat číslo 0 nebo 1. Viz [pravidla konverzí](/cs/typove-konverze/#co-se-při-převodu-stane).

### TK2024

**Starý zápis explicitního převodu.** `int(measured)` nahraď `(int)measured`. Volání vestavěné funkce či vícesložkového konstruktoru se tím nemění.

Chybný zápis:

```takt verify=body expect=TK2024
float measured = 21.75; int value = int(measured);
```

Možná oprava:

```takt verify=body
float measured = 21.75; int value = (int)measured;
```

### TK2025

**Nepřípustný podkladový typ výčtu.** `enum Mode : float { A }` změň například na `enum Mode : byte { A }`, pokud rozsah hodnot stačí.

### TK2026

**Hodnota položky výčtu je mimo rozsah.** U `enum Mode : byte { A = 255, B }` by `B` automaticky dostalo 256. Stanov jiné hodnoty, nebo zvol širší podkladový typ.

### TK2027

**Neplatný počet bitů posunu.** Konstanta musí ležet v rozsahu 0 až 31. `value << 32` nepředstavuje posun do dalšího slova; zvol jiný postup, potřebuješ-li výsledek přes více slov.

### TK2028

**Člen není ve struktuře povolen.** Metody, porty a instance komponent nepatří do `struct`. Strukturu používej pro data, logiku a vazby dej do komponenty.

### TK2029

**Kapacita řetězce není v rozsahu 1 až 255 bajtů.** `string[256]` nedeklaruje delší buffer. Zkrať zprávu, rozděl ji nebo zvaž jinou reprezentaci podle příjemce.

### TK2030

**Literál nelze uložit ve zvoleném kódování.** `ascii"č"` nelze zakódovat do ASCII. Pokud příjemce očekává UTF-8, použij `utf8"č"` a zajisti kapacitu pro jeho bajty. Viz [řetězce a kódování](/cs/retezce-kodovani/).

Chybný zápis:

```takt verify=body expect=TK2030
string text = ascii"č";
```

Možná oprava:

```takt verify=body
string[3] text = utf8"č";
```

### TK2031

**Počet indexů neodpovídá počtu rozměrů.** Zkontroluj deklarovaný tvar a poskytni jeden index na každý použitý rozměr podle syntaxe příslušného pole.

### TK2032

**Větve `?:` nemají společný typ.** Sjednoť typ hodnot v obou větvích. `flag ? 1 : "off"` smíchá číslo s textem; vracej buď dvě čísla, nebo dva řetězce.

### TK2033

**`static assert` vyžaduje konstantní `bool`.** Kontrolu založenou na hodnotě vstupu PLC přesuň do běžného kódu. Statické tvrzení vyhodnocuje překladač ještě před vznikem programu.

### TK2034

**Statické tvrzení je nepravdivé.** Změň konfiguraci nebo konstanty tak, aby platil autorem uvedený předpoklad; je-li v tvrzení vlastní zpráva, použij ji jako vodítko.

### TK2035

**Nevhodný argument introspekční operace.** Řiď se tím, co požaduje zpráva; např. `countof(value)` se skalární proměnnou nemá délku pole, kterou by bylo možné vrátit.

### TK2036

**Konstanty závisejí samy na sobě.** V `const int A = B; const int B = A;` chybí nezávislá hodnota. Jeden z odkazů nahraď konstantním výrazem bez cyklu.

### TK2037

**Text konstanty přesahuje kapacitu.** `const string[1] Name = "ab";` oprav zvětšením kapacity nebo zkrácením textu. Počítej bajty ve zvoleném kódování.

### TK2038

**Konstanta patří typu, ne instanci.** Použij jméno deklarujícího typu místo jména instance, přes kterou se snažíš konstantu načíst.

### TK2039

**`static if` nelze rozhodnout při překladu.** Použij konstantní výraz typu `bool`, nebo pro hodnotu dostupnou až za běhu použij běžné `if`.

### TK2040

**Neplatná deklarace členu `readonly`.** Na rozdíl od pokusu zapsat do platného členu jen pro čtení (chyba [TK3014](#tk3014)) je zde problém už v deklaraci. Podle doplněného textu uprav druh členu nebo kombinaci modifikátorů.

## Výrazy, časování a zpracování dat

### TK2041

**Stavová operace nemá vlastní stav instance.** Použij ji v metodě komponenty nebo kořenového programu, v němž může překladač uchovávat stav mezi voláními. Volná funkce a metoda exportu `[IecExport]` tento kontext neposkytnou.

### TK2042

**Detekce hrany nedostala jediný poziční `bool`.** Místo `falling(1)` použij `falling(alarm)` pro signál typu `bool`, případně vlož explicitní porovnání.

### TK2043

**Vzorkování očekává jeden skalár nebo řetězec.** Například `changed(values)` pro celé pole není podporováno. Vzorkuj konkrétní prvek nebo odvozenou souhrnnou hodnotu.

### TK2044

**`firstCycle()` je použito mimo běhový výraz programu.** Používej je v kódu, který se vykonává v aplikaci s kořenovým `program`, ne v deklaraci konstanty.

### TK2045

**`firstCycle()` nemá parametry.** Podmínku odděl do výrazu, např. `firstCycle() && ready`, místo předávání `ready` jako argumentu.

### TK2046

**Neplatné hromadné volání nad polem.** Hromadně lze volat metodu `void` bez parametrů `ref` a `out` nad adresovatelným polem a pouze jako příkaz. Pro samostatné návratové hodnoty použij výslovnou iteraci.

### TK2047

**Agregace nebo projekce nesplňuje požadavky operace.** Zpráva rozliší např. chybějící `empty:` u možného prázdného pole, nepodporované stavové výrazy v projekci nebo prvky odkazující na různá pole. Nejprve oprav zdroj a typ projekce, potom rozhodni, co mají znamenat prázdná data.

### TK2048

**Neplatná vlastnost nebo práce s ní.** Zkontroluj povolený typ, právě jeden getter, nejvýš jeden setter a způsob přiřazení. Například vlastnost bez getteru není platná deklarace.

### TK2049

**Časová operace nedostala platný interval nebo signál.** Interval v požadovaném místě musí být kladná konstanta typu `time`; například `every(0ms)` nahraď `every(1s)`, pokud má událost nastávat po sekundě.

Chybný zápis:

```takt verify=body expect=TK2049
bool wake = every(0ms);
```

Možná oprava:

```takt verify=body
bool wake = every(1s);
```

### TK2050

**Událost nebo její obsluha je použita v nepodporovaném kontextu.** Událost vyvolává deklarující komponenta pomocí `emit`. Obsluhu deklaruj v kořenovém programu a zkontroluj její podpis i to, zda překladač umí zdroj události vyhledat už při překladu.

### TK2051

**Hodnota i obě meze rozsahu musí mít společný uspořádaný typ.** Sjednoť typy před použitím `in`; nemíchej například čas a řetězec.

### TK2052

**Konstantní rozsah má obrácené meze.** `value in 9..1` není sestupná množina; oprav zápis na `value in 1..9`, pokud má vyjadřovat uzavřený interval.

Chybný zápis:

```takt verify=body expect=TK2052
int value = 7; bool valid = value in 9..1;
```

Možná oprava:

```takt verify=body
int value = 7; bool valid = value in 1..9;
```

### TK2053

**Vlevo od testu členství musí být skalár nebo řetězec.** Porovnej konkrétní pole struktury nebo jednotlivý prvek, ne celý složený objekt.

### TK2054

**Výběr bitového rozsahu nemá podporovaný typ vlevo.** Použij `byte`, `word` nebo `dword`. Převod na bitový typ zvol podle šířky a významu reprezentace.

### TK2055

**Neplatný bitový index nebo meze.** Jeden bit vybírej celočíselným indexem, obě meze rozsahu uveď konstantně. Není dovoleno vybírat za běhu skupinu proměnlivé šířky tímto zápisem.

### TK2056

**Bitový rozsah se nevejde do šířky typu nebo je obrácený.** Oprav meze tak, aby dolní nebyla větší než horní a obě patřily mezi platné indexy. Například pro osmibitový `byte` jsou platné indexy 0 až 7.

### TK2057

**Zapisovaná hodnota se do bitového rozsahu nevejde.** Použij celé číslo v rozsahu uvedeném ve zprávě. Pro širší hodnotu změň výběr bitů nebo ji nejprve zpracuj podle zamýšleného významu.

### TK2058

**Výchozí argument nelze přiřadit tomuto parametru.** Výchozí hodnotu použij u podporovaného hodnotového parametru; `ref` ani `out` nemohou jako náhradu dostat konstantu.

### TK2059

**Povinný parametr stojí za nepovinným.** Zápis `void Set(int a = 0, int b)` uprav např. na `void Set(int b, int a = 0)`. Zkontroluj pořadí při stávajících pozičních voláních.

### TK2060

**`var` nemá typově určitelný inicializátor.** Místo `var count;` napiš `var count = 0;`, případně deklaruj typ výslovně.

Chybný zápis:

```takt verify=body expect=TK2060
var count;
```

Možná oprava:

```takt verify=body
var count = 0;
```

### TK2061

**Typ výsledku nelze použít pro tuto deklaraci `var`.** Výraz sám typ má, ale daný druh hodnoty či uložení nelze tímto zápisem odvodit. Použij deklaraci podporovaného tvaru a podle potřeby výslovný typ.

### TK2062

**`typedef` má nepodporovaný základ.** Použij vestavěný číselný nebo bitový typ; strukturu či komponentu deklaruj konstrukcí určenou pro daný druh.

### TK2063

**Neplatný inicializátor členu výčtu.** Hodnota musí být konstantní celé číslo nebo hodnota vlastního výčtu. Nepřebírej ji za běhu ani přímo z cizího výčtu.

### TK2064

**Pravý operand členství v poli není vhodné pole.** Použij adresovatelné pole skalárů nebo řetězců. Členství objektů se neodvozuje z rovnosti struktur nebo komponent.

### TK2065

**Větve výrazu `switch` nepokrývají všechny možnosti.** Doplň úplný rozklad podporovanými vzory nebo jedinou univerzální větev `_` na konci.

### TK2066

**Výraz `switch` nemá jednoznačný typ výsledku.** Uprav hodnoty větví nebo potřebný převod napiš přímo v odpovídající větvi, aby výsledky měly společný podporovaný typ.

### TK2067

**Vestavěná funkce potřebuje jiný typ prvního argumentu.** Například funkce se znaménkem či reálné matematické funkce nepřijímají stejné typy jako operace nad celočíselnými mezemi. Oprav typ podle rozsahu a jednotek hodnoty, ne jen libovolným přetypováním; zpráva říká, jaké typy volání čeká.

### TK2069

**Dolní mez `clamp` je větší než horní.** Oprav pořadí nebo hodnotu mezí. Jde o problém známý při překladu; správné pořadí mezí počítaných za běhu musí zajistit program.

### TK2070

**Neplatná volba rozměru pole.** Číslo rozměru musí být poziční, celočíselné, konstantní a v rozsahu daného pole. První rozměr označuje 0.

### TK2071

**Konstantní záporná hodnota argumentu řetězcové metody.** Zpráva určí, zda jde například o index nebo délku. Oprav konstantu a prověř vstup, je-li tato hodnota počítaná až za běhu.

### TK2072

**Nepodporovaný typ v interpolaci.** Místo celé struktury uveď konkrétní členy nebo hodnotu nejdřív převedenou do podporovaného textového tvaru.

### TK2073

**Formát není vhodný pro typ nebo kontext.** `F0` až `F9` patří k hodnotám `float` a `double`; `D1` až `D9` formátuje celé číslo mimo JSON. Změň skutečný typ hodnoty nebo zvol formát platný v daném kontextu.

### TK2074

**Vložený výraz není platná hodnota pro šablonu JSON.** Zvol řetězec, `bool`, celé číslo nebo výčet; pro reálné číslo udej `F0` až `F9`. Struktura není samostatný vložený skalár.

### TK2075

**JSON zpráva může přesáhnout kapacitu řetězce.** Příliš dlouhý výsledek se změní na prázdný řetězec, nepoužije se neplatný oříznutý JSON. Zvětši kapacitu, zkrať pole zprávy, nebo použij `string[N tracked]` a výsledek zkontroluj.

### TK2076

**Interpolovaný text se určitě nevejde.** Už vypočtené minimum je větší než kapacita cíle. Zvětši kapacitu řetězce nebo zkrať pevnou část a počítej s případným ořezem.

### TK2077

**Konstantní JSON se nevejde.** Velikost je při překladu známá. Oprav deklarovanou kapacitu nebo zmenši samotný JSON místo spoléhání na ořez.

### TK2078

**Chybná operace s JSON.** Ověř název operace, počet a druh argumentů a běhový kontext. Například `json.deserialize` očekává výslednou strukturu nebo pole; pro jednu hodnotu použij vhodný `json.tryGet` či `json.parse`.

### TK2079

**Místo nemůže převzít hodnotu z JSON.** Pro `out` použij existující zapisovatelnou proměnnou nebo jiný tvar povolený pro konkrétní operaci. Připojený text určí chybu typu či adresovatelnosti.

### TK2080

**Typ se v tomto místě nedá převést na JSON nebo načíst z JSON.** Podle zprávy uprav konkrétní člen nebo mezilehlou reprezentaci; ne každá datová struktura Taktu je současně formát výměny.

### TK2081

**Neplatné mapování JSON.** Zkontroluj jména a cesty mapovaných členů. Mapování musí být jednoznačné; oprav konfliktní nebo nedostupný člen podle připojeného důvodu.

### TK2082

**Neplatná cesta JSON.** Oprav tvar a segment uvedený v hlášení. U `json.tryGet` musí být cesta známá při překladu jako konstantní řetězec.

### TK2083

**Neplatný atribut pro JSON.** Podívej se, zda atribut stojí na podporovaném druhu deklarace a zda má odpovídající argumenty. Překladač do zprávy připojí konkrétní omezení.

### TK2084

**Rozměr pole nebo kapacita řetězce není celočíselná konstanta.** Je-li `n` běhová proměnná, `int[n]` pomocí ní neurčí velikost. Použij známou konstantu nebo jiný podporovaný tvar rozhraní.

### TK2085

**Počet cílů a hodnot vícenásobného přiřazení se liší.** Každému cíli přiřaď jednu hodnotu; nejde o hromadné přiřazení téže hodnoty všem cílům.

### TK2086

**Nevhodný cíl vícenásobného přiřazení.** Použij proměnnou, datový člen nebo prvek. Nastavení vlastnosti či bitového výběru přesuň do samostatného příkazu.

### TK2087

**Jeden cíl je v témže vícenásobném přiřazení uveden dvakrát.** Odstraň nadbytečný zápis nebo ho udělej samostatně, pokud mají být obě operace skutečně vykonány.

### TK2088

**Alias nemíří na správný druh symbolu.** Text říká, jaký druh je očekávaný. Uprav kvalifikované jméno cíle nebo zvol jiný druh deklarace aliasu.

## Reaktivita, události a skupiny

### TK2089

**`triggered` očekává událost, nikoliv trvající úroveň.** Pro reakci na nově aktivní vstup použij `rising(input)`. Má-li řízení trvat po celou dobu úrovně, zvol mechanismus určený pro úroveň.

### TK2090

**Modifikátor nebyl připojen k reaktivnímu výrazu.** Použij podporovanou operaci, například `pulse`, `delay`, `rising` či `every`. Modifikátor sám nezmění obyčejný `bool` v reaktivní stav.

### TK2091

**Modifikátor je uvnitř operandu jiného reaktivního výrazu.** Přesuň `triggered`, `until` či `while` na povolenou vnější úroveň, nebo rozlož chování do více samostatných výrazů.

### TK2092

**`triggered` a `while` nelze kombinovat.** Rozhodni, zda má běh startovat událostí, nebo být řízen úrovní. Potřebuješ-li obě podmínky, odděl spouštění a další logiku.

### TK2093

**Opakovaný nebo špatně uspořádaný modifikátor.** Piš nejvýš jeden od každého druhu v pořadí `triggered`, `until`, `while` a nekombinuj `triggered` a `while` v témže výrazu (chyba [TK2092](#tk2092)).

### TK2094

**`repeat` používá konečný zdroj, který se sám neznovuaktivuje.** Opakuj vhodný znovu nastávající zdroj, ne výsledek vyčerpaného `pulse`, `delay`, `repeat` nebo konečného `then`.

### TK2095

**Počet opakování není platná konstanta.** Použij celé číslo od 0 do 2 147 483 647. Je-li počet známý až za běhu, modeluj ho vlastním stavem a počitadlem.

### TK2096

**`on repeat` potřebuje zdroj události.** Pro trvající `bool` použij `if`, nebo vytvoř událost `rising(…)`, pokud má reakce nastat jen při hraně.

### TK2097

**Konečný reaktivní výraz proběhne jen poprvé za život instance.** Bez příslušného znovuspuštění běží od okamžiku, kdy se k němu provádění poprvé dostane. Připoj spouštěč nebo úroveň, pokud se má aktivovat opakovaně.

### TK2098

**Všechny iterace sdílejí jeden reaktivní stav.** Je-li pro každý kanál potřeba jiný stav, vyčleň každý kanál do vlastní instance nebo používej explicitně oddělené stavy místo stejného výrazu ve smyčce.

### TK2099

**Jiná než poslední fáze `then` se sama neukončí.** Před poslední fázi patří pouze konečné fáze, jinak by se provádění k další vůbec nemuselo dostat.

### TK2100

**Neplatná deklarace `signal`.** Místní `signal` vyžaduje reaktivní inicializátor a nesmí být deklarovaný v hlavičce `for`. Obyčejná hodnota `bool` nevytváří snímek reaktivní operace.

### TK2101

**Komponenta neimplementuje událost slíbenou rozhraním.** Doplň událost vyžadovanou kontraktem, nebo změň seznam skutečně implementovaných rozhraní.

### TK2102

**Událost komponenty nemá signaturu požadovanou rozhraním.** Srovnej parametry a jejich režimy; pouhá shoda jména události nestačí.

### TK2103

**Neplatný kontrakt `[Aggregate]`.** Text upřesní nevhodný cíl, návratový typ nebo agregující operaci. Pro skupinu zvol agregaci s odpovídajícím typem výsledku a smysluplným chováním.

### TK2104

**Skupina nemůže vystupovat jako jedna instance rozhraní.** Metody nesmějí mít parametry `ref` ani `out` a ty, které vracejí hodnotu, potřebují `[Aggregate]`. Jinak pracuj s prvky jednotlivě.

### TK2105

**Minimální či maximální hodnota prázdné skupiny není definovaná.** Sestavování grafu odhalilo, že konkrétní vazba skupiny pro `min` nebo `max` nepředává ani jeden prvek. Přidej prvky nebo zvol jiné chování, které dává smysl i bez nich.

### TK2106

**Nepovolený inicializátor referenčního členu programu.** Rozlišuj inicializaci vlastní vazby programu od běžného přiřazení hodnoty. Uprav druh reference a cíl podle textu zprávy.

### TK2107

**Délka konstantního pole neodpovídá počtu zadaných hodnot.** Uveď přesný počet položek: `const int[2] Limit = [1];` potřebuje druhou hodnotu, nebo délku 1.

Chybný zápis:

```takt expect=TK2107
const int[2] Limit = [1]; program { }
```

Možná oprava:

```takt verify=full
const int[2] Limit = [1, 2]; program { }
```

### TK2108

**Konstantní pole není uložené jako zapisovatelná proměnná.** Čti jednotlivé prvky. Pro kopii, vazbu nebo předání celého pole použij běžné datové pole podporované danou operací.

### TK2109

**Chybný počet nebo režim argumentů kalendářní operace.** Konstruktorem předávej jednotlivé složky pozičně v požadovaném počtu; pro jednovstupovou konverzi použij podporovaný převod.

### TK2110

**Časová základna vyžaduje běhový kontext.** Přesuň výraz s `Cycle` nebo `elapsed(…)` z konstantního výpočtu do prováděného kódu. Některé hodnoty navíc potřebují kořenový program.

### TK2111

**Nesprávné použití nativních úloh `Tasks`.** `Tasks` je vyhrazené jméno, ne proměnná. Použij deklarovanou úlohu a její platný člen: `Tasks.Name.Enabled`, `Tasks.Name.Enable()` nebo `Tasks.Name.Disable()`. Viz [procesní atributy](/cs/procesni-atributy/).

### TK2112

**Nepřípustné řetězené přiřazení.** V samostatném příkazu lze řetězit jen jednoduché `=` a zapisovatelné cíle stejného skalárního typu. Řetězce, složené operátory a výběr jednotlivých bitů nebo výřezů patří do samostatných přiřazení. Viz [řetězené přiřazení](/cs/prikazy-prirazeni/#řetězené-přiřazení).

~~~takt verify=body expect=TK2112
int a = 0;
short b = 0;
a = b = 1;
~~~

### TK2113

**Typ proměnné závisí sám na sobě.** Mez pole nebo kapacita řetězce se počítá z proměnné nebo členu, jehož typ má teprve určit. Délku uveď číslem nebo samostatnou konstantou.

~~~takt verify=full expect=TK2113
global int[countof(values)] values;
program { }
~~~

Možná oprava:

~~~takt verify=full
const int Count = 4;
global int[Count] values;
program { }
~~~

## Vazby, inicializátory a zápis

### TK3001

**Nevázaná reference instance.** V inicializátoru doplň vazbu na konkrétní existující cíl. Deklarace portu v komponentě říká, co musí připojit ten, kdo instanci zakládá.

### TK3002

**Vazba vyžaduje adresu, ale výraz ji neposkytuje.** Porty `out` a `ref` a jiné kontexty reference potřebují adresovatelné místo. Vypočtený výraz lze použít jen pro port `in`; u něj `&` vynech.

### TK3003

**Zapisovatelná reference míří na cíl jen pro čtení.** Připoj zapisovatelnou proměnnou nebo změň režim rozhraní na čtení, pokud komponenta zápis opravdu nepotřebuje. Jiný druh nezapisovatelného cíle upřesní zpráva.

### TK3004

**Typy ve vazbě si neodpovídají.** Vazba neslouží jako převod hodnoty. Uprav typ úložiště nebo portu, případně použij mezilehlou proměnnou vhodného typu.

### TK3005

**Člen je v inicializátoru uveden dvakrát.** Ponech jednu počáteční hodnotu či vazbu, např. `{ level = 2 }` místo `{ level = 1, level = 2 }`.

### TK3006

**Inicializátor uvádí neexistující člen.** Oprav jméno podle deklarace typu. Při běžném přístupu k neexistujícímu členu mimo inicializátor překladač použije jiné hlášení (chyba [TK1007](#tk1007)).

### TK3007

**Počáteční hodnota není konstantní.** Pokud ji určuje běhová proměnná, přesuň přiřazení do vykonávaného kódu. Nezaměň inicializační fázi s běžným cyklem PLC.

### TK3008

**Inicializátor pole nemá předepsaný počet prvků.** Uprav délku nebo seznam vědomě; nespoléhej, že zbývající prvky explicitního seznamu překladač automaticky doplní.

### TK3009

**Vazba míří na později deklarovaný cíl.** Uspořádej závislé deklarace v pořadí vyžadovaném zprávou: nejprve cíl, potom instance či člen, který se na něj odkazuje.

### TK3010

**Nesprávný inicializátor pole referencí.** Použij seznam vazeb jako `[&a, &b]`, nikoliv seznam běžných hodnot `[a, b]`.

### TK3011

**Operátor `&` je na neplatném místě.** Používej ho v kontextu, kde se reference očekává, a s adresovatelným cílem; výraz jako `&(a + b)` dočasné úložiště nevytvoří. Vypočtený vstupní port navazuj běžným výrazem bez `&`.

### TK3012

**Objektový inicializátor se pokouší inicializovat nevhodný cíl.** Použij inicializátor odpovídající deklarovanému typu, například skalární výraz pro skalár, nikoliv seznam přiřazení členů `{ … }`.

### TK3013

**Lokální reference nemá cíl.** Při deklaraci ji hned navaž na existující proměnnou. Reference není prázdná adresa určená k pozdějšímu připojení.

### TK3014

**Cíl není zapisovatelný.** Neměň hodnotu portu `in int input;` pomocí `input++;`. Použij místní kopii, nebo zapisovatelný port, pokud odpovídá rozhraní komponenty. Viz [inkrementace a dekrementace](/cs/inkrementace-dekrementace/).

Chybný zápis:

```takt expect=TK3014
type Meter {
    in int input;
    void Takt() { input++; }
}
program { }
```

Možná oprava:

```takt verify=full
type Meter {
    in int input;
    void Takt() { int value = input; value++; }
}
program { }
```

### TK3015

**Levá strana přiřazení není úložné místo.** Například `(a + b) = 2;` nemá proměnnou, do které by šlo zapsat. Přiřaď nové číslo konkrétní proměnné.

## Příkazy, volání a procesy

### TK4001

**Ne všechny cesty vracejí hodnotu.** Doplň `return` pro zbývající větve nebo přesuň společný návrat před konec metody. `void` použij jen tehdy, když volající výsledek nepotřebuje.

### TK4002

**`return` neodpovídá podpisu.** `return;` je bez hodnoty; `return x;` vyžaduje návratový typ a kompatibilní hodnotu. Slaď příkaz s tím, co metoda veřejně slibuje.

### TK4003

**Příkaz skoku nemá příslušnou řídicí konstrukci.** Například `continue;` patří dovnitř smyčky. Pokud chceš opustit metodu, použij platný `return` místo neexistujícího cíle skoku.

### TK4004

**Volný hodnotový výraz není příkaz.** Místo samotného `x + 1;` napiš `x += 1;`, pokud chceš `x` změnit. Jako samostatný příkaz lze použít i inkrementaci, dekrementaci nebo volání.

### TK4005

**Přiřazení je na místě hodnotového výrazu.** Místo `int y = (x += 2);` napiš `x += 2;` a potom `int y = x;`. Viz [cyklus for](/cs/cyklus-for/) a [inkrementace a dekrementace](/cs/inkrementace-dekrementace/).

Chybný zápis:

```takt verify=body expect=TK4005
int x = 1; int y = (x += 2);
```

Možná oprava:

```takt verify=body
int x = 1; x += 2; int y = x;
```

### TK4006

**Nesouhlasí počet argumentů.** Porovnej volání s podpisem a zkontroluj, zda nevoláš jinou funkci stejného názvu nebo nesprávnou variantu vestavěné operace.

### TK4007

**Chybí nebo je nesprávný režim předávání.** K odpovídajícímu parametru použij správný modifikátor, například `ref value` pro referenční parametr. Samotné doplnění modifikátoru nestačí, pokud cíl není zapisovatelný.

### TK4008

**Cíl volání není metoda ani funkce.** Prověř, který symbol se opravdu našel. Hodnota `int count` se nedá zavolat jako `count()`; má-li jít o metodu, použij její jméno nebo kvalifikaci.

### TK4009

**Přímá nebo nepřímá rekurze.** Zpráva ukazuje cyklus volání, a pokud vede přes reference, také instance (`through instances`). Ve stromu instancí to znamená, že je uzel svým vlastním potomkem: oprav vazbu jednoho z nich. Chyba může vzniknout i tehdy, když vypočtený vstupní port čte hodnotu, která zpětně závisí na témže portu. Přepiš cyklus na iteraci, explicitní stav mezi cykly PLC nebo jiný postup s konečnou hloubkou volání.

### TK4010

**Volání přesahují limit cíle.** Projdi vypočtený řetězec a zkrať nejhlubší cestu. Jde o omezení konkrétní platformy PLC, ne o velikost souboru nebo syntaktický počet závorek.

### TK4011

**Překladač našel více kořenových programů.** Ponech jeden `program` v dané aplikaci a sdílenou logiku vyčleň do komponent nebo knihovny.

### TK4012

**Implicitní cyklický vstup má nesprávný podpis.** Pokud má metoda `Takt` v kořenovém `program` být automatický vstup, deklaruj `void Takt()` bez parametrů. Viz [procesní atributy](/cs/procesni-atributy/).

### TK4013

**Port kořenového programu nemá kdo připojit.** `program` nemá vnějšího vlastníka. Přesuň běžný port do komponenty; vlastní inicializovatelný `ref` členu rozhraní má odlišná pravidla.

### TK4014

**Nesprávné volání nebo použití členu IEC funkčního bloku.** Používej pojmenované vstupy a povinné `VAR_IN_OUT` předávej v příslušném volání jako `name: ref variable`. Takový člen se nepřiřazuje jako běžný člen instance.

### TK4015

**Neplatný pojmenovaný argument.** Zkontroluj jméno v podpisu, jeho pořadí vůči pozičním argumentům a zda parametr není vyplněn dvakrát.

### TK4016

**Argument `ref` nebo `out` není zapisovatelná proměnná.** Použij uloženou hodnotu, do které se smí zapsat; nepředávej literál, výpočet nebo člen jen pro čtení.

### TK4017

**Skutečná hloubka volání uvnitř IEC není známá.** Výpočet počítá jedno volání IEC jako jednu úroveň, nezná ale jeho vnitřek. Zkontroluj reálný řetězec v Mosaicu a nech rezervu vzhledem k limitu cíle.

### TK4018

**Export do ST může překročit hloubku volání.** Takt zná svou část cesty od exportovaného typu, ne předcházející úrovně v programu ST. Ověř celý řetězec v projektu Mosaicu nebo zkrať volání pod exportem.

### TK4019

**Chybí povinný argument.** Doplň argument pro parametr jmenovaný ve zprávě. Zadané pojmenované argumenty ostatních parametrů ho nenahrazují.

### TK4020

**Deklarace proměnné v `out` je v nepovoleném kontextu.** Použij samostatné volání, přípustnou podmínku `if` či její řetězec `&&`, nebo deklaruj proměnnou předem.

### TK4021

**Selektor příkazu `switch` není skalár.** Přepínej podle konkrétní skalární hodnoty, např. členu struktury či hodnoty výčtu, ne podle celého pole nebo struktury.

### TK4022

**Hodnota `case` není překladová konstanta.** Nahraď běhovou proměnnou konstantou nebo použij řetězec podmínek `if`, pokud má porovnání záviset na aktuálních datech.

### TK4023

**Více větví používá stejnou hodnotu `case`.** Porovnej výsledné hodnoty konstant, nejen text. Například `case 2:` a `case 1 + 1:` nejsou dvě různé možnosti.

Chybný zápis:

```takt verify=body expect=TK4023
int x = 0; switch (x) { case 2: break; case 1 + 1: break; }
```

Možná oprava:

```takt verify=body
int x = 0; switch (x) { case 2: break; case 3: break; }
```

### TK4024

**Příkaz `switch` má více větví `default`.** Nech jen jednu výchozí větev a uvnitř ní případně rozhodni o podrobnějším chování.

### TK4025

**Sekce může doběhnout bez ukončení.** Přidej `break;`, `return` nebo jiný platný explicitní výstup. Záměrný přechod do následující sekce napiš `nobreak;`, neponechávej ho implicitně.

### TK4026

**`nobreak` nevede do následující sekce.** Umísti ho jako poslední příkaz nejvyšší úrovně sekce, za kterou následuje další sekce. V poslední větvi použij vhodný explicitní výstup.

### TK4027

**Graf nedokáže určit všechny synchronní závislosti.** Například volání do neprůhledného kódu nemusí mít úplný popis vedlejších účinků. Neber chybějící hranu v grafu jako důkaz nezávislosti; ověř kód nebo knihovní kontrakt.

### TK4028

**Nativní proces nejde přidělit.** Na daném cíli může být proces nedostupný, obsazený existujícím kódem IEC nebo vyčerpaný fond P10–P40 pro `[Task]`. Uprav rozvržení procesů nebo zvolený proces, nikoli libovolně jejich pořadí. Pokud samotný podpis metody s atributem nesplňuje požadavky, překladač ji odmítne ještě jako neplatnou deklaraci (chyba [TK5002](#tk5002)). Viz [procesní atributy](/cs/procesni-atributy/) a [generování xPRO](/cs/implementace-procesu/).

## Atributy a zveřejnění

### TK5001

**Neznámý atribut.** Zkontroluj přesný název a velikost písmen. Podobně pojmenovaná anotace z jiného jazyka tím v Taktu platný význam nezíská.

### TK5002

**Atribut nepatří na tento druh deklarace nebo podpis.** Například `[Cycle] void Tick(int value)` není platný vstup procesu. Použij bezparametrickou metodu `void` v kořenovém programu; hodnotu může číst ze stavu programu.

Chybný zápis:

```takt expect=TK5002
program {
    [Cycle] void Tick(int value) { }
}
```

Možná oprava:

```takt verify=full
program {
    [Cycle] void Tick() { }
}
```

### TK5003

**Typ `[IecExport]` nemá požadovaný vstup.** Přidej právě odpovídající metodu `void Takt()` bez argumentů, má-li typ fungovat jako exportovaný blok.

### TK5004

**Člen exportovaného typu nesplňuje kontrakt IEC.** Zpráva upřesní konkrétní člen či konstrukci. Veřejné rozhraní zjednoduš na podporované IEC typy a přesuň nepodporované členy mimo export.

Vypočítávanou vazbu vstupního portu lze použít u komponenty Taktu. Port exportovaný pomocí `[IecExport]` vyžaduje adresovatelné datové místo.

### TK5005

**Dva exporty tvoří stejné vnější IEC jméno.** Nestačí odlišit `Mode` a `mode`: IEC nerozlišuje velikost písmen. Přejmenuj jeden z exportů.

### TK5006

**Dvě zveřejněné PLC proměnné mají kolidující jméno.** Zkontroluj i jména generovaná pro prvky polí a členy struktur. Odliš je více než velikostí písmen.

### TK5007

**Atribut má nesprávné argumenty nebo kombinaci.** Oprav počet, typ a hodnoty či konflikt s dalším atributem. Například kombinace `[Task] [Cycle]` na stejné metodě je neplatná.

Chybný zápis:

```takt expect=TK5007
program {
    [Task] [Cycle] void Worker() { }
}
```

Možná oprava:

```takt verify=full
program {
    [Task] void Worker() { }
}
```

### TK5009

**Zvolený člen nelze zveřejnit tímto atributem.** Podporovaný cíl závisí na konkrétním atributu. Prověř globální proměnnou či datový člen podporovaného typu; u struktury nebo pole použij pravidla daného směru zveřejnění.

### TK5010

**Identifikátor entity Home Assistant je už použit.** Nastav jedinečný identifikátor; odlišný zobrazovaný název sám kolizi identifikátoru neřeší.

### TK5011

**Nevhodný atribut Home Assistant.** Oprav typ či místo deklarace nebo odstraň konfliktní druhý atribut. Připojený text určí, kterou vlastnost entity nelze ze symbolu vytvořit.

### TK5012

**Neplatný webový přehled.** Hlášení může vzniknout při generování, i když kontrola samotného jazyka projde. Oprav kolidující jména, cesty k hodnotám, skupiny nebo konfiguraci příkazů podle uvedené zprávy.

### TK5013

**Neplatný profil exportovaného zařízení.** Oprav deklaraci `[Device]` podle uvedené příčiny. Profil může vyžadovat konkrétní vlastnosti nebo příkazy, které na typu chybějí.

### TK5014

**Neplatný člen exportu.** Detail určuje například duplicitní jméno vlastnosti nebo povelu, nesprávný typ členu nebo chybějící setter u `[Control]`. U příkazu zkontroluj také návratový typ a předávání argumentů.

### TK5015

**Neplatné meze číselné vlastnosti.** `Min` a `Max` musí být hodnoty použitelné pro typ vlastnosti a dolní mez nesmí být větší než horní.

### TK5016

**Instanci nelze zveřejnit zvoleným způsobem.** Podle detailu oprav typ instance, duplicitní ID, členění pole nebo rozdílné přiřazení téže instance do segmentů pro web a Home Assistant.

### TK5017

**Neznámý exportní segment.** Oprav název segmentu u zveřejňované instance nebo jej přidej do konfigurace projektu. Hlášení uvádí názvy segmentů, které projekt zná.

### TK5018

**Nelze sestavit paměťové rozložení exportu.** Hlášení určí, zda některá vlastnost nemá ověřené rozložení, nebo data segmentu překračují kapacitu délky v hlavičce. V druhém případě rozděl vlastnosti mezi více segmentů.

### TK5019

**Export přesahuje limit webové stránky.** Foxtrot přečte pro jednu stránku nejvýše 8 KiB dat tohoto typu. Je-li příliš velký jednotlivý segment, rozděl jej. Přesahuje-li limit až součet segmentů, nenačítej je všechny na jedné stránce.

### TK5020

**Instanci nelze publikovat strategií `full`.** Celý blok instance lze číst jen tehdy, mají-li jeho členy ověřené paměťové rozložení. Detail označí překážku; pro takovou instanci použij strategii `split`.

### TK5021

**Ověření exportu po sestavení v Mosaicu selhalo.** Příkaz `mosaic-verify` vypíše konkrétní důvod místo pevné šablony. Příčinou může být nečitelný projekt, chybějící nebo neaktuální mapa Mosaicu nebo neshoda sestavení, symbolu či velikosti. Má-li přeložený program jinou revizi než katalog, Mosaic v něm nechal starší kód; použij **Přeložit vše**. Použij výstupy Taktu a Mosaicu z téhož sestavení, oprav příčinu v hlášení a program nahraj do PLC až po úspěšném ověření.

## Generování xPRO

### TK9001

**Konstrukce není podporována cílem xPRO či jednou z etap generování.** Stejný kód má více šablon podle místa vzniku. Například omezení může vzniknout při adresování nebo při emisi adaptéru. Rozhodující je konkrétní konstrukce ve zprávě; změň její vyjádření nebo použij podporovanou alternativu, ne pouze jiný název.

### TK9002

**Výraz potřebuje více než osm úrovní vyhodnocovacího zásobníku.** Překladač se snaží výraz rozdělit sám; pokud to nestačí, rozděl výpočet na příkazy a mezivýsledky. Zachovej pořadí vyhodnocení a podmíněnost volání, zejména u logických výrazů.
