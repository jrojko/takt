---
title: Typované porty a vazby na I/O
slug: cs/typovane-porty-a-io
description: Deklarace a zapojení portů in, out a ref, včetně vazeb na I/O Mosaicu.
---

Port je člen komponenty, jehož zdroj nebo cíl určuje až zapojení konkrétní instance. Může vést na obyčejnou proměnnou, na jinou komponentu nebo na kanál PLC. Obecný tvar inicializátoru popisuje oddíl [Instance a inicializátor](/cs/komponenty-a-porty/#instance-a-inicializátor). Tato kapitola určuje, co lze uvést na pravé straně položky portu.

<span id="deklarace-a-vazba"></span>
<span id="směr-portu-in-out-ref"></span>

<span id="vazba-a-typ"></span>

## Přístup a typ portu `in`, `out`, `ref`

~~~takt verify=members
in bool button;
out bool relay;
ref int presses;
~~~

![Deklarace portu uvnitř typu](/generated/cs/syntax/componentPortDoc.svg "Deklarace portu uvnitř typu")

| Deklarace | Přístup | Co představuje vazba |
| --- | --- | --- |
| `in bool button;` | Jen čtení. | Datové místo nebo vypočítávaná hodnota. |
| `out bool relay;` | Čtení i zápis. | Zapisovatelné datové místo, kam komponenta předává výsledek. |
| `ref int presses;` | Čtení i zápis; u komponenty nebo rozhraní přístup ke členům. | Sdílené zapisovatelné místo, instance komponenty nebo implementace rozhraní. |

Položky inicializátoru pojmenovávají vlevo port a vpravo jeho vazbu. Všechny porty instance musejí být zapojené (chyba [TK3001](/cs/diagnostika-taktu/#tk3001)).

Datovým cílem může být skalár, výčet, řetězec nebo struktura. Odkaz na komponentu nebo rozhraní vyžaduje `ref`. Port může být také jednorozměrné pole od nuly, například `in bool[2] buttons;` nebo `ref Signal[] panels;`. Pole portů neukládá kopie navázaných dat ani nevytváří instance; jednotlivé položky se zapojují samostatně. Při délce uvedené v deklaraci musí počet položek souhlasit (chyba [TK3008](/cs/diagnostika-taktu/#tk3008)); u `[]` délku určí vazba. Instance uložené v poli instancí nemohou mít port s referenčním polem odvozené délky. Podrobnosti viz [pole referencí](/cs/reference/#pole-referencí).

V deklaraci portu uvnitř `type` nelze doplnit `= inicializátor`. Zvláštní tvar s inicializátorem přímo v deklaraci je vyhrazen pro port `ref` na rozhraní v [kořenovém programu](/cs/konfigurace-programu/) (chyba [TK2106](/cs/diagnostika-taktu/#tk2106)).

## Přímá a vypočítávaná vazba

~~~takt verify=fragment
Signal north = { button = northButton, relay = northRelay, presses = northTotal };
Signal south = { button = southButton && enabled, relay = southRelay, presses = southTotal };
~~~

Při přímé vazbě `button = northButton` se čte totéž datové místo `northButton`. Při vypočítávané vazbě `button = southButton && enabled` se výraz vyhodnocuje v kontextu, kde je instance zapojená, a to **při každém čtení portu**, nikoli při inicializaci. Předání vypočítávané vazby do dalšího portu `in` původní kontext nemění.

Vypočítávaná vazba je dostupná pro skalární a řetězcové porty `in`, včetně prvků jejich portových polí. Řídí se běžnými implicitními převody. Struktura vyžaduje přímou vazbu. Vypočítávaný port není adresovatelný: explicitní `&` žádnou buňku nevytvoří (chyba [TK3011](/cs/diagnostika-taktu/#tk3011)). Cyklus závislostí mezi vypočítávanými porty nebo metodami je rekurze (chyba [TK4009](/cs/diagnostika-taktu/#tk4009)); dlouhý řetězec může překročit limit volání (chyba [TK4010](/cs/diagnostika-taktu/#tk4010)). Adaptér `[IecExport]` vypočítávané vstupy nepodporuje (chyba [TK5004](/cs/diagnostika-taktu/#tk5004)).

Pro `out` a `ref` je přímá vazba jediná možnost. Cílem je například proměnná, datový člen či prvek pole s konstantním indexem, nikoli výsledek výrazu (chyba [TK3002](/cs/diagnostika-taktu/#tk3002)). Typ se musí shodovat přesně, u řetězce i v kapacitě a režimu (chyba [TK3004](/cs/diagnostika-taktu/#tk3004)); `ref` rozhraní se může navázat na jeho implementaci. U jednoduché přímé vazby je `&` volitelné, v seznamu referencí se používá zápis `[&a, &b]`. Vazbu nelze za běhu přesměrovat.

:::caution[Port out nespravuje vlastní výstupní proměnnou]
Zápis do `relay` mění přímo `northRelay`. Port nezaručuje, že je komponenta jediný zapisovatel, a `out` nevyžaduje první přiřazení jako stejnojmenný parametr C#. Do portu `in` nelze zapisovat (chyba [TK3014](/cs/diagnostika-taktu/#tk3014)) a I/O vstup nelze navázat na zapisovatelný port (chyba [TK3003](/cs/diagnostika-taktu/#tk3003)).
:::

<span id="import-aliasů-io"></span>

## Import aliasů `IO` a nastavení `ioConfig`

Fyzický vstup a výstup se připojí stejným zápisem jako proměnné. V této variantě instance `panel` čte tlačítko a zapisuje do výstupního obrazu, ale počítadlo dál sdílí s obyčejnou proměnnou `total`.

~~~takt verify=fragment
Signal panel = { button = IO.Button, relay = IO.Lamp, presses = total };
~~~

Alias se typuje z uloženého `config.xml` a popisů zařízení `.tdd` a `.tod`. Importované názvy jsou necitlivé na velikost písmen. Příznaky `public` a `publicAPI` ze souborů Mosaicu nemění směr.

`ioConfig` v `.taktproj` přijímá adresář IOConfiguratoru nebo cestu k `config.xml`; relativní cesta vychází z adresáře projektu. `takt io` vypisuje katalog bez zápisu do PLC.

Nečitelná konfigurace nebo neplatná cesta může způsobit chybu při načítání (chyba [TK0100](/cs/diagnostika-taktu/#tk0100)). Alias se může objevit v katalogu, ale jeho nepodporovaný typ IEC překladač odmítne při použití (chyba [TK1012](/cs/diagnostika-taktu/#tk1012)).

## Přístup k obrazu I/O

Běžný cyklus pracuje s I/O obrazem. Zápis do výstupního obrazu není potvrzení fyzického stavu ani vynucení okamžitého přenosu. Vazba sama nezajišťuje výhradní přístup ani atomicitu mezi procesy.

Praktická ukázka: [Zapojení komponenty od simulátoru k I/O](/cs/zapojeni-komponenty/).
