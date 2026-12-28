---
title: Spolupráce s IEC a Mosaicem
slug: cs/spoluprace-s-iec
description: Import IEC funkcí, funkčních bloků, globálů a I/O, export Taktu do ST.
---

Takt může používat funkce a funkční bloky IEC z projektu Mosaic a může také vystavit svůj typ jako funkční blok pro ST. V ukázce je `timer` instance bloku `TON`. Volání nastavuje jeho pojmenované vstupy a následující příkaz čte výstup `Q` z téže instance.

```takt verify=fragment
// TON musí být popsaný knihovnou nebo ST zdrojem projektu.
program
{
    TON timer;
    bool request;
    bool done;

    void Takt()
    {
        timer(IN: request, PT: 300ms);
        done = timer.Q;
    }
}
```

## Syntaxe

![Externí deklarace IEC symbolu](/generated/cs/syntax/externDecl.svg "Externí deklarace IEC symbolu")

Deklarace `extern` se vztahuje pouze ke globálnímu symbolu, který už je zaveden v projektu. Funkce a funkční bloky se importují z deklarací Mosaicu; používají [obecnou syntaxi volání](/cs/metody-a-volani/) s pravidly pro konkrétní druh IEC symbolu.

## Co Takt čte

| Položka `.taktproj` | Vstup |
| --- | --- |
| `libraries` | Rozhraní IEC POU z knihoven Mosaic `.mlb` |
| `iecSources` | ST deklarace `FUNCTION_BLOCK`, `FUNCTION`, `VAR_GLOBAL`, `TYPE … STRUCT` a části konfigurace |
| `symbols` | Externí soubor `.symbols.json` s dalšími typovanými IEC globály |
| `ioConfig` | Alias I/O z IOConfiguratoru, zpřístupněný jako `IO.<alias>` |
| `iecPrograms` | ST programy volané z P0 v explicitním pořadí |
| `mosaicProject` | Kontext otevřeného nebo explicitně zadaného projektu, mimo jiné pro obsazenost procesů |

Implementaci ST překládá Mosaic. Takt z deklarací zná vstupy, výstupy, `VAR_IN_OUT`, typy a symboly, ne vykonávání těla. Soubor ST tedy může projít kontrolou Taktu a selhat až při překladu Mosaicem. Pokud jméno odkazuje na více kandidátů IEC, překladač volání odmítne (chyba [TK1004](/cs/diagnostika-taktu/#tk1004)). Při hledání importovaných jmen IEC se velikost písmen nerozlišuje. U vlastních jmen Taktu se rozlišuje.

## Volání funkcí a bloků

### Instance funkčního bloku

`TON timer;` deklaruje jednu instanci funkčního bloku, `TON[3] timers;` pole tří instancí. Deklarace patří mezi datové členy. Vstupy se předávají pouze jménem; bez argumentu pro `VAR_INPUT` si vstup ponechá dosavadní hodnotu. Při volání se zachytí instance a argumenty, teprve poté se zapisuje do vstupů. Výstupy jsou přístupné jako členy a jejich čtení další volání neprovádí. Inicializátor `{ … }` pro FB není povolen.
### Argumenty IEC funkce

Vstupy funkce se předávají buď všechny pozičně, nebo všechny jmény, a žádný nelze vynechat. Takt nepřebírá výchozí hodnoty argumentů IEC funkcí a nedovolí míchat obě strategie (chyba [TK4015](/cs/diagnostika-taktu/#tk4015)).
### Předání místa `VAR_IN_OUT`, `ref`

Argument `VAR_IN_OUT` se předává s `ref`, například `dev(state: ref state, start: request)`. U FB je příslušný argument povinný při každém volání a předává přesně typované zapisovatelné datové místo; člen bloku pro `VAR_IN_OUT` není dostupný ke čtení ani přiřazení (chyba [TK4014](/cs/diagnostika-taktu/#tk4014)). Argument, který není zapisovatelným místem, překladač odmítne (chyba [TK4016](/cs/diagnostika-taktu/#tk4016)), stejně jako chybějící nebo přebytečné `ref` (chyba [TK4007](/cs/diagnostika-taktu/#tk4007)). Toto je mimo jiné cesta pro strukturu či pole, které nelze předat vstupem hodnotou.
### Typy na hranici IEC

Podporovány jsou IEC `BOOL`, `SINT`, `USINT`/`BYTE`, `INT`, `UINT`, `DINT`, `UDINT`, `REAL`, `LREAL`, `TIME`, `TIME_OF_DAY`, `DATE`, `DATE_AND_TIME`, `WORD`, `DWORD`, `STRING[n]` a známá pole či struktury. Nepodporovaný typ, např. `CALENDAR`, blok jako vstup nebo nepovolený způsob přenosu složeného typu, se může projevit až při použití (chyba [TK1012](/cs/diagnostika-taktu/#tk1012)).

Nativní [řetězcové metody](/cs/retezce-kodovani/) používají bajty a indexy od nuly; ručně přepisovaný ST výraz nemusí mít stejnou sémantiku indexování. Datum a čas z hodin PLC vrací například funkce IEC ze SysLib, `dt measured = GetDateTime();`. `Cycle.Now` je systémový čítač pro intervaly, ne datum z hodin PLC.

### Externí globální symboly `extern`

ST `VAR_GLOBAL` může být přímo viditelný; explicitní `extern T x;` pouze ověří deklaraci a odkazuje na existující symbol, nepřiděluje paměť. Konstantní IEC globály a fyzické I/O vstupy nejsou zapisovatelné.

## Takt volaný ze ST

### Export funkčního bloku `[IecExport]`

`[IecExport] type X { … }` poskytne ST `FUNCTION_BLOCK X`: porty `in` a `out` se promítnou do `VAR_INPUT` a `VAR_OUTPUT`, datové členy do `VAR`, `void Takt()` se stane tělem FB. Typ musí mít bezparametrickou metodu `void Takt()` (chyba [TK5003](/cs/diagnostika-taktu/#tk5003)). Deklarace musí splnit omezení exportu, například pro typy portů (chyba [TK5004](/cs/diagnostika-taktu/#tk5004)), a jeho vygenerované IEC jméno nesmí kolidovat (chyba [TK5005](/cs/diagnostika-taktu/#tk5005)). Nelze exportovat volnou IEC `FUNCTION`.

| V typu s `[IecExport]` | Diagnostika |
| --- | --- |
| Atribut na něčem jiném než `type` | (chyba [TK5002](/cs/diagnostika-taktu/#tk5002)) |
| Jiný tvar metody než `void Takt()` | (chyba [TK5003](/cs/diagnostika-taktu/#tk5003)) |
| Port `ref` nebo port jiného než vestavěného typu | (chyba [TK5004](/cs/diagnostika-taktu/#tk5004)) |
| Detektor jako `rising` nebo `elapsed` | (chyba [TK2041](/cs/diagnostika-taktu/#tk2041)) |
| Vnořená komponenta Taktu nebo lokální pole v metodě | (chyba [TK9001](/cs/diagnostika-taktu/#tk9001)) |
| Jméno s `__`, člen pojmenovaný klíčovým slovem ST, zveřejněný člen | až při `build` (chyba [TK9001](/cs/diagnostika-taktu/#tk9001)) |

:::caution[Exportovaný typ volej z jediné úlohy]
Dvě úlohy Mosaicu by sdílely paměť pro parametry a mohly si ji přepsat. Překladač takové použití nepozná.
:::

V knihovně bez `program` plánuje běh ST a kapacita volání zahrnuje i vstup ze ST. V aplikaci slíbené pořadí P0 platí pro výslovný seznam `iecPrograms`, ne pro jiný nezávislý vstup v Mosaicu. Takt konfiguraci `.mcf` čte kvůli kolizím, nepřepisuje ji. Viz [procesy](/cs/procesni-atributy/) a [zveřejňování proměnných](/cs/atributy-a-integrace/).
