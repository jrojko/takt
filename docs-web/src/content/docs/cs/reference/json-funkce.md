---
title: Čtení a zápis JSON
slug: cs/json-funkce
description: Typované mapování, validace, kódování a serializace bez dynamického objektového stromu.
---

Funkce `json` čtou text přímo do deklarovaných proměnných nebo zapisují strukturu či pole jako text. Nevytvářejí dynamický objektový strom. `json.parse` vybírá hodnoty podle mapování; následující zápis čte jediný klíč do proměnné `temperature`.

```takt verify=body
string[80] packet = utf8"{\"temperature\":21}";
int temperature;
bool received = json.parse(packet, { "temperature": out temperature }, encoding: "utf8");
```

Hodnota se zapíše až po ověření celé zprávy. Pokud `json.parse` vrátí `false`, proměnná `temperature` zůstane beze změny. Cíle musí být deklarované před voláním; zápis `out int x` zde není přípustný (chyba [TK2078](/cs/diagnostika-taktu/#tk2078)).

## Syntaxe

![Volání parse, tryGet, deserialize a serialize](/generated/cs/syntax/jsonCalls.svg "Volání vestavěných funkcí JSON")

![Volitelný poslední argument čtečky](/generated/cs/syntax/jsonEncodingOption.svg "Kódování vstupu")

![Mapování: objekt s alespoň jednou položkou a volitelnou koncovou čárkou](/generated/cs/syntax/jsonObjectMap.svg "Výběr položek objektu")

![Povinný a nepovinný klíč, vnořené mapování a cíle s out](/generated/cs/syntax/jsonMapEntry.svg "Klíč, cíl a výchozí hodnota")

## Čtení a zápis

| Zápis | Co zpracuje | Výsledek |
| --- | --- | --- |
| `json.parse(source, { "key": out x, … })` | Objekt vybraný mapováním | `bool` |
| `json.tryGet(source, "a.b[2]", out x)` | Jedinou hodnotu na konstantní cestě | `bool` |
| `json.deserialize(source, out value)` | Strukturu nebo jednorozměrné pole podle typu cíle | `bool` |
| `json.serialize(value)` | Adresovatelnou strukturu nebo pole | `string` |

Čtečky vracejí `true` po úspěšném ověření a zápisu; `false` značí chybu čtení. Volání mimo běhový kód není přípustné (chyba [TK2078](/cs/diagnostika-taktu/#tk2078)). `json` je kontextové jméno; vlastní symbol stejného jména má přednost. Cesta je klíč oddělený tečkou nebo index od nuly, např. `[0].x`; klíč s tečkou lze zapsat jako `["a.b"]`. Záporné indexy, zástupné znaky a filtry nejsou podporovány (chyba [TK2082](/cs/diagnostika-taktu/#tk2082)).

## Mapování a typy `json.parse` a `json.deserialize`

`"key": out target` vyžaduje klíč a kompatibilní typ. Zápis `"key"?: out target` označuje nepovinnou položku. Pokud klíč chybí, proměnná `target` zůstane beze změny. Zápis `"key"?: out target = 0` místo toho nastaví skalární cíl na konstantní výchozí hodnotu. Hodnota `null` není chybějící položka. Vnořené mapování lze psát přímo `"outer": { "inner": out value }`. Chybějící nepovinný objekt nevyžaduje položky uvnitř, ale umožní jejich výchozí hodnoty. Neznámé klíče se validují a přeskočí.

Pole má bez další volby potřebný přesný počet prvků. `"values": out samples, count: out used` přijme do kapacity pole proměnný počet; nevyužité prvky se nemění. Proměnná `used` musí mít celočíselný typ s rozsahem, který pojme kapacitu pole. Nadbytečný prvek je chyba, ne tiché oříznutí. Deserializace struktury vyžaduje každý neignorovaný člen. Částečnou aktualizaci vyjadřuje mapování v `json.parse`. Typ bez podporované reprezentace v JSON nelze použít (chyba [TK2080](/cs/diagnostika-taktu/#tk2080)). Mapování také nesmí mít neplatný či zjevně překrývající se cíl nebo opakovaný klíč (chyba [TK2081](/cs/diagnostika-taktu/#tk2081)). Klíče se po dekódování escape sekvencí porovnávají s rozlišením velikosti písmen.

| Cílový typ | Přijímaný JSON |
| --- | --- |
| `bool` | `true`, `false` |
| Celočíselný typ | Bez desetinné části a exponentu, v rozsahu typu |
| `float`, `double` | Číslo v rozsahu; extrémní podtečení může dát nulu |
| `string[N]` | Řetězec, výsledné bajty se musejí vejít |
| Výčet | Deklarovaná číselná hodnota, u `[Flags]` kombinace deklarovaných bitů |
| Nominální skalár | Podle podkladového typu |
| Jednorozměrné pole a struktura Taktu | Pole a objekt s odpovídajícími členy |

Časové typy, IEC bitové řetězce, vícerozměrná pole, IEC struktury a struktura bez serializovatelných členů se nepřijímají. Reálný převod nemusí mít v posledním bitu stejný výsledek jako parser na PC.

## Kódování vstupu `encoding`

Výchozí je Windows‑1250, nezávisle na projektu `stringLiteralEncoding`. Všechna tři čtecí volání přijmou na konci `encoding: "utf8"` nebo `encoding: "cp1250"` (případně rozpoznané ekvivalentní názvy). Je to literál, ne proměnný argument. Vstupní bajty musejí být v uvedeném kódování: řetězec ho sám nenese. UTF-8 režim validuje sekvence, přijímá řádné náhradní dvojice v escape zápisu a výstup ukládá v UTF-8. Režim Windows‑1250 odmítá znak mimo svou kódovou stránku. Zakončovací nulu nelze v řetězci uložit jako součást hodnoty. Kapacita a pozice chyb jsou vždy **bajty**, ne znaky.

## Stav čtení `json.error` a `json.errorPosition`

| `JsonError` | Důvod |
| --- | --- |
| `None` | Úspěch |
| `Syntax` | Neplatný JSON nebo vstup není jediná hodnota |
| `Type` | Jiný typ, např. `null` místo čísla |
| `Range` | Rozsah hodnoty, výčtu nebo kódování |
| `Missing` | Chybí povinný klíč nebo prvek |
| `Capacity` | Cíl je příliš malý nebo vstup `tracked` byl zkrácen |
| `Depth` | Více než 32 vnořených polí a objektů |
| `Duplicate` | Opakovaný mapovaný klíč |

`json.error` a `json.errorPosition` jsou čtecí vlastnosti posledního čtení; pozice od nuly ukazuje na bajt, při úspěchu a bez konkrétní pozice je −1. Syntaxe celého dokumentu má přednost před chybami cílových položek. Duplicita se hlídá u hledaných klíčů, ne u všech neznámých údajů. `JsonError` vzniká v programu využívajícím čtecí část JSON.

## Serializace `json.serialize`

Výsledek `serialize` je text struktury či pole v pořadí deklarace. Argument má být opakovaně čitelný (proměnná, člen, prvek s jednoduchým indexem). `json.serialize` nemá argument `encoding:` a nepřekóduje text uložený v proměnných.

## Atributy členů `[JsonName]`, `[JsonFormat]` a `[JsonIgnore]`

| Atribut | Účinek na člen struktury |
| --- | --- |
| `[JsonName("key")]` | Člen se v JSON jmenuje `"key"`. |
| `[JsonFormat("F2")]` | Reálný člen se zapisuje se dvěma desetinnými místy. |
| `[JsonIgnore]` | Člen se vynechá při čtení i zápisu. |

Všechny serializované reálné členy potřebují formát. Neplatné použití atributů nebo kolizi klíčů překladač odmítne (chyba [TK2083](/cs/diagnostika-taktu/#tk2083)).

## JSON šablona `json $"""…"""`

Samostatnou hodnotu lze vložit do JSON šablony `json $$"""{{x}}"""`. Doplňované řetězce se escapují, okolní JSON šablona je ověřena při překladu. Nevejde-li se celá zpráva, výsledek je prázdný, u sledovaného cíle lze zkontrolovat `Truncated`. Pokud odhadnutá délka zprávy přesahuje kapacitu cíle, překladač upozorní na možnost prázdného výsledku (varování [TK2075](/cs/diagnostika-taktu/#tk2075)). Serializace nemění poslední stav čtení.

:::caution[Paměť a souběh]
Vstup je nejvýš 255 bajtů a čtečka používá sdílené buffery. Dvouprůchodový zápis brání částečné aktualizaci při chybě zprávy, ne přerušení jiným procesem. Proto čtečky nejsou bezpečné při souběhu nativních procesů, které se mohou navzájem přerušit.
:::
