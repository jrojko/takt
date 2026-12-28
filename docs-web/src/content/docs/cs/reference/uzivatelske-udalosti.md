---
title: Synchronní události
slug: cs/uzivatelske-udalosti
description: Deklarace a vyvolání událostí void a bool, odběr z instancí i polí a události v rozhraních.
---

Synchronní událost propojí instanci, která něco oznámí nebo požádá o zpracování, s jednou či více obsluhami v kořenovém programu. Instance své odběratele nemusí znát. Jakmile její metoda provede `emit`, zavolají se příslušné obsluhy a až pak metoda pokračuje. Událost se neukládá na později ani nečeká na další cyklus PLC.

## Deklarace události `event`

Deklarace určuje jméno události, typy předávaných hodnot a to, zda mají obsluhy vracet výsledek.

~~~takt verify=members
event Changed(int value);
event bool Confirm;
~~~

![Deklarace synchronní události](/generated/cs/syntax/eventDeclaration.svg "Deklarace synchronní události")
![Hodnotové parametry události nebo obsluhy](/generated/cs/syntax/eventParameters.svg "Parametry události nebo obsluhy")
![Jeden hodnotový parametr](/generated/cs/syntax/eventParameter.svg "Hodnotový parametr události nebo obsluhy")

| Zápis | Výsledek obsluhy | Které obsluhy se zavolají | Výsledek `emit` |
| --- | --- | --- | --- |
| `event Changed(int value);` nebo `event void Changed(int value);` | Bez hodnoty | Všechny přihlášené obsluhy v pořadí deklarace | Bez hodnoty |
| `event bool Confirm;` | `bool` | V pořadí deklarace až po první obsluhu, která vrátí `true` | `true`, pokud některá obsluha vrátila `true`; jinak `false` |

Událost může být členem komponenty nebo kořenového programu. Bezparametrická deklarace může být s prázdnými závorkami i bez nich: `event Changed();` a `event Changed;` jsou rovnocenné. Parametry mají stejná typová pravidla jako [hodnotové parametry metod](/cs/metody-a-volani/), ale nesmějí být `ref` ani `out` a nesmějí mít výchozí hodnotu (chyba [TK2050](/cs/diagnostika-taktu/#tk2050)).

## Vyvolání události `emit`

~~~takt verify=fragment
emit Changed(value: reading);
bool handled = emit Confirm();
~~~

![Vyvolání synchronní události](/generated/cs/syntax/eventEmission.svg "Vyvolání synchronní události")
![Poziční a pojmenovaný argument události](/generated/cs/syntax/eventArgument.svg "Argument události")

`emit` vyvolá událost deklarovanou v typu právě běžící instance, nikoli událost z jiné instance (chyba [TK2050](/cs/diagnostika-taktu/#tk2050)). Závorky jsou povinné i bez argumentů. Poziční argumenty odpovídají pořadí parametrů. Pojmenované argumenty, například `value: reading`, se řídí názvy v deklaraci události; po prvním pojmenovaném argumentu musí být pojmenované i všechny následující.

Všechny argumenty se vyhodnotí jednou v pořadí zápisu, i když se nezavolá žádná obsluha. Každá zavolaná obsluha dostane stejné zachycené hodnoty. Pokud první obsluha změní proměnnou `reading`, druhá stále dostane původní hodnotu argumentu `value`.

Samostatný příkaz `emit Confirm();` zachovává pravidlo ukončení po prvním `true`, jen zahodí výsledek. Vyvolání události `void` nelze použít tam, kde se očekává hodnota (chyba [TK2015](/cs/diagnostika-taktu/#tk2015)).

## Připojení obsluhy `on`

Deklarace `on sensor.Changed(int sample)` připojí obsluhu pouze k události `Changed` na instanci `sensor`. Jiná instance stejného typu ji tím nezíská.

~~~takt verify=fragment
on sensor.Changed(int sample) { last = sample; }
on racks[1].sensor.Changed(int sample) { backup = sample; }
~~~

![Deklarace obsluhy synchronní události](/generated/cs/syntax/eventSubscription.svg "Deklarace obsluhy synchronní události")
![Statická cesta ke zdroji události](/generated/cs/syntax/eventSourcePath.svg "Statická cesta ke zdroji události")

Obsluha se deklaruje mezi členy kořenového programu. Nejde o příkaz, kterým by se odběr zapínal za běhu. Cesta začíná členem kořenového programu a může pokračovat přes vlastněné instance, staticky vázané reference `ref` a prvky polí vybrané konstantními indexy. Výpočet indexu za běhu ani lokální reference do této cesty nepatří. Zdrojem odběru nemůže být instance komponenty s atributem `[IecExport]` (chyba [TK2050](/cs/diagnostika-taktu/#tk2050)).

Tělo obsluhy je jeden příkaz nebo blok. Počet a typy hodnotových parametrů odpovídají deklaraci události (chyba [TK2050](/cs/diagnostika-taktu/#tk2050)); jména se mohou lišit. V ukázce se parametr události jmenuje `value`, zatímco obsluha používá `sample`. Obsluhy téže instance se volají v pořadí deklarace `on`, i když k ní vedou různě zapsané cesty, například jedna přímo a druhá přes `ref`.

<span id="odběr-pole-zdrojů-a-index-prvku"></span>
<span id="jedna-obsluha-pro-všechny-prvky-pole"></span>

Stejnou obsluhu lze připojit ke všem instancím v poli. Obsluha může dostat i index instance, která událost vyvolala. Zápis a příklad jsou v kapitole [Události nad polem](/cs/hromadny-odber-udalosti/).

Synchronní řetězec se nesmí rekurzivně vrátit do téhož kódu. Například pokud obsluha `sensor.Changed` znovu zavolá metodu vysílající tuto událost, vznikne cyklus volání (chyba [TK4009](/cs/diagnostika-taktu/#tk4009)).

## Oznámení všem odběratelům: `event void`

~~~takt verify=full
type Sensor
{
    event Changed(int value);
    void Publish(int reading) { emit Changed(reading); }
}

program
{
    Sensor sensor;
    int last;
    int updates;

    on sensor.Changed(int sample) { last = sample; }
    on sensor.Changed(int sample) { updates++; }

    void Takt() { sensor.Publish(42); }
}
~~~

Při každém volání `sensor.Publish(42)` se nejprve uloží `42` do `last` a pak se zvýší `updates`. Obě obsluhy proběhnou před návratem z `Publish`. Obsluha může své tělo ukončit příkazem `return;`, ale další obsluha se tím nepřeskočí.

<span id="konzumovatelná-událost"></span>
<span id="ukončení-odběru-po-prvním-true-u-event-bool"></span>

## Předání požadavku první úspěšné obsluze: `event bool`

~~~takt verify=full
type Panel
{
    event bool Confirm;
    bool Send() { return emit Confirm(); }
}

program
{
    Panel panel;
    bool pending = true;
    bool handled;
    int fallbackCalls;

    on panel.Confirm
    {
        if (!pending) return false;
        pending = false;
        return true;
    }

    on panel.Confirm
    {
        fallbackCalls++;
        return false;
    }

    void Takt() { handled = panel.Send(); }
}
~~~

Obsluha vracející `false` předá příležitost další obsluze. Jakmile jedna vrátí `true`, zbývající se při tomto vyvolání nespustí. Neodpojí se však od události: příští `emit` začne opět od první obsluhy. V ukázce při prvním volání `Send` první obsluha vynuluje `pending`, druhá se neprovede a `handled` dostane `true`. Při dalším volání první vrátí `false`, druhá zvýší `fallbackCalls` a `handled` dostane `false`. Bez odběratelů vrací `emit` také `false`.

:::caution[`false` nevrací zpět provedené změny]
Druhá obsluha zvýší `fallbackCalls`, i když vrátí `false`. Návratová hodnota rozhoduje o pokračování řetězce, ne o tom, zda se změny provedené v obsluze zachovají. Pro oznámení, které mají dostat všichni odběratelé, je určena událost `void`.
:::

## Událost v rozhraní

Rozhraní může deklarovat událost stejným zápisem jako komponenta. Přes staticky svázanou referenci na toto rozhraní se obsluha připojí ke konkrétní instanci, ne ke všem komponentám, které rozhraní implementují.

~~~takt verify=full
interface ISource { event Changed(int value); }

type Sensor : ISource
{
    event Changed(int reading);
    void Publish(int reading) { emit Changed(reading); }
}

program
{
    Sensor sensor;
    ref ISource source = &sensor;
    int last;

    on source.Changed(int sample) { last = sample; }

    void Takt() { sensor.Publish(42); }
}
~~~

Implementující typ musí událost sám deklarovat (chyba [TK2101](/cs/diagnostika-taktu/#tk2101)). Typ výsledku (`void` nebo `bool`) i typy parametrů v daném pořadí musí odpovídat rozhraní (chyba [TK2102](/cs/diagnostika-taktu/#tk2102)). Jména parametrů odpovídat nemusejí: v ukázce patří `value` rozhraní, `reading` komponentě a `sample` obsluze. Vyvolání patří vždy emitující instanci; reference `source` slouží jen k určení zdroje odběru.

[Synchronní události v praxi](/cs/udalosti-v-praxi/) ukazují, jak předat změnu více příjemcům nebo dát jednomu z nich přednost.

## Reakce na běhový detektor: příkaz `on`

Stejné slovo `on` označuje i příkaz uvnitř metody. Na rozdíl od deklarace `on sensor.Changed` se tento příkaz k ničemu nepřihlašuje. Když k němu metoda dojde, vyhodnotí detektor a při výsledku `true` provede tělo. Například `on rising(button) Press();` má stejný účinek jako `if (rising(button)) Press();`.

~~~takt verify=fragment
on rising(button) Press();
on repeat(every(10s), 3) { ticks++; }
~~~

![Příkaz on v těle metody](/generated/cs/syntax/detectorStatement.svg "Příkaz on s běhovým detektorem")
![Detektory, které lze použít v hlavičce on](/generated/cs/syntax/detectorCall.svg "Detektor v hlavičce on")

| Hlavička | Kdy se provede tělo |
| --- | --- |
| `on rising(button)` | Při pozorovaném přechodu `button` z `false` na `true`. |
| `on falling(button)` | Při pozorovaném přechodu `button` z `true` na `false`. |
| `on changed(reading)` | Když se nový vzorek `reading` liší od předchozího. |
| `on after(active, 800ms)` | Jednou, při prvním vyhodnocení po dosažení intervalu; znovu až po pozorovaném `false` a dalším trvání `true`. |
| `on every(10s)` | Při prvním vyhodnocení po uplynutí periody; více zmeškaných period nevyvolá více provedení najednou. |
| `on repeat(every(10s), 3)` | Při každém z prvních tří výsledků `true` detektoru `every(10s)`. |

Argumenty jsou poziční. Hlavička používá přímo vestavěný detektor a nepřijímá modifikátory `triggered`, `until` ani `while`; modifikovaný výraz může být v podmínce `if`. Argument `eventExpression` u `repeat` musí popisovat jednotlivé výskyty, ne jen logickou úroveň, jako je samotná proměnná `button` (chyba [TK2096](/cs/diagnostika-taktu/#tk2096)). Povolené výrazy a pravidla pro `count` jsou v oddílu [Počítání impulsů](/cs/casove-sekvence/#počítání-impulsů-repeat).

### Detektor jako spouštěč synchronní události

Detektor zjistí, **kdy** nastala změna na vstupu. Jeho reakce může obsahovat `emit`, které zavolá **připojené obsluhy**. V příkladu se při pozorované náběžné hraně `button.down` vyvolá `Pressed`. Obsluha v programu zvýší `presses` ještě před návratem z `button.Sample()`.

~~~takt verify=full
type Button
{
    bool down;
    event Pressed;

    void Sample()
    {
        on rising(down) emit Pressed();
    }
}

program
{
    Button button;
    bool input;
    int presses;

    on button.Pressed { presses++; }

    void Takt()
    {
        button.down = input;
        button.Sample();
    }
}
~~~

:::caution[Bez vzorku není co oznámit]
Pokud se `Sample()` neprovede, detektor vstup nečte. Ani první vzorek s hodnotou `true` sám nevytvoří náběžnou hranu. Podrobnosti jsou v kapitole [Vzorkování, hrany a implicitní stav](/cs/cyklus-a-reaktivita/).
:::
