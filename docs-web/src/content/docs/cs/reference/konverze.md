---
title: Typové konverze
slug: cs/typove-konverze
description: Přetypování zápisem (Typ)hodnota, včetně převodů na text.
---

Typová konverze převádí hodnotu do jiného typu. Implicitní konverzi vybere překladač, například při přiřazení do širšího číselného typu. U explicitní konverze určuje cílový typ zápis `(Typ)výraz`. V ukázce `(int)measured` převede 21,75 na 21.

```takt verify=body
float measured = 21.75;
int whole = (int)measured;
string label = (string)whole;
int sample = (int)label;
int scaled = (int)(measured * 10);
```

## Syntaxe a vazba

![Explicitní typová konverze](/generated/cs/syntax/explicitCast.svg "Explicitní typová konverze")

![Cílový typ konverze](/generated/cs/syntax/castTarget.svg "Cílový typ konverze")

`(int)x + y` převádí jen `x`. Převod součtu se píše `(int)(x + y)`. U pojmenovaného typu parser rozlišuje přetypování od seskupení podle následujícího operandu; například `(a) - b` zůstává odčítání.

## Co se při převodu stane

- Převod reálného čísla na celé zkracuje směrem k nule: `(int)2.9` dává `2`.
- Kontrolovaná konstanta `(byte)300` je mimo rozsah. Zúžení nekonstantního celočíselného operandu v tomto příkladu ponechá spodních osm bitů: pro vstup 300 je výsledkem 44.
- `bool` se nepřevádí číselným přetypováním na číslo ani opačně. Číselný nebo logický výsledek lze zapsat například jako `value != 0` nebo `flag ? 1 : 0`.
- Podporované skalární typy lze převádět také na `string` a zpět. Převod na text není překódování už existujících bajtů.

```takt verify=body
int sample = 300;
byte low = (byte)sample; // 44
```

Naproti tomu `(byte)300` překladač odmítne, protože operand je konstantní.

Konstantní výsledek se musí vejít do cílového typu (chyba [TK2004](/cs/diagnostika-taktu/#tk2004)). Ani zápis se závorkami nepovolí převod mezi nekompatibilními typy (chyba [TK2023](/cs/diagnostika-taktu/#tk2023)).

<span id="kdy-závorky-nejsou-potřeba"></span>

## Implicitní převody

Překladač implicitně rozšiřuje číselné hodnoty bez ztráty potřebné informace. Celé konstanty navíc přijme v užším nebo jinak znaménkovém typu, pokud se do něj vejdou, a v `float` jen při přesné reprezentovatelnosti.

| Z | Implicitně na |
| --- | --- |
| `byte` | `ushort`, `short`, `uint`, `int`, `float`, `double`, `word`, `dword` |
| `sbyte` | `short`, `int`, `float`, `double` |
| `short` | `int`, `float`, `double` |
| `ushort` | `uint`, `int`, `float`, `double`, `word`, `dword` |
| `int` | `double` |
| `uint` | `double`, `dword` |
| `float` | `double` |
| `word` | `dword` |
| `date` | `dt` (půlnoc daného dne) |
| `string[N]` | `string[M]` kopírováním hodnoty s oříznutím; pro odkaz musí typ souhlasit |

Dva operandy mají společný typ, jen když se jeden z nich implicitně převede na druhý. Dvojice `byte` a `sbyte`, `sbyte` a `ushort`, `short` a `ushort` nebo `short` a `uint` ho nemají (chyba [TK2002](/cs/diagnostika-taktu/#tk2002)); jeden operand převeď výslovně, například `(int)b + sb`.

U dvou celočíselných konstant, které se vejdou do typu té druhé, je společný typ ten širší, při stejné šířce ten se znaménkem. `(int)1 - (uint)2` je proto `int` s hodnotou −1.

Mezi běhovými `int` a `uint` se implicitní společný typ nehledá přes třetí typ. Explicitní převod obou operandů na `double` zachová všechny 32bitové celočíselné hodnoty. Přiřazení s nepovoleným implicitním převodem překladač odmítne (chyba [TK2001](/cs/diagnostika-taktu/#tk2001)).

## Přehled dalších explicitních převodů

- **Celé a bitové typy:** změna šířky znamená spodní bity cíle u běhové hodnoty; mezi 32bitovým `int` a `uint` se zachovají bity s jiným výkladem. U konstant se místo tichého přetočení hlídá rozsah.
- **Čísla s plovoucí čárkou:** převod na celý typ zkracuje k nule. Pokud běhová hodnota není reprezentovatelná, konkrétní výsledek není zaručen. Převod na `float` zaokrouhluje na formát REAL.
- **Čas:** `time` a `tod` při převodu na celé číslo používají milisekundy, `date` a `dt` sekundy (`dt` zaokrouhluje na celé sekundy). Převod na `date` ponechá příslušný den o půlnoci. Z `dt` lze získat `date` nebo `tod`; přímé převody mezi samotným datem a denním časem nejsou podporovány.
- **Výčty a nominální skalární typy:** převod mezi výčtem a celým číslem použije podkladovou hodnotu. Nominální skalár lze převádět mezi jeho vestavěným podkladem a příslušnými číselnými/bitovými typy podle pravidel podkladu. Dva různé výčty či dva různé nominální typy vyžadují mezikrok.
- **Text:** `(string)x` z podporované skalární hodnoty nebo výčtu vytvoří výsledek `string[80]`. Opačný převod text interpretuje jako skalár nebo podkladovou hodnotu výčtu. Nedochází k automatické změně kódování; formátování s danou přesností popisují [řetězcové šablony](/cs/retezce-kodovani/#interpolace-a-formát). Textový převod není obecnou validací zprávy ani parserem protokolu.

```takt verify=body expect=TK2004
byte small = (byte)300;
```

Implementaci konverzí popisuje [vazba a typová kontrola](/cs/vazba-a-typova-kontrola/).
