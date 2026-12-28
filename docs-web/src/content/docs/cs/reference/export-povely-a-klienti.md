---
title: Jak PLC přijímá povely z webu a Home Assistantu
slug: cs/export-povely-a-klienti
description: Předání a potvrzení povelu, čtení stavu po změně a pravidla pro vlastní klienty.
---

Běžný povel, který jen přiřadí hodnotu, zapíše web i Home Assistant [přímo do proměnné](/cs/kontrakty-entit/#přímé-zápisy-z-webu-a-home-assistantu). Tato kapitola popisuje cestu přes schránku. Používají ji výpočty, podmínky, volání, členy s `[Checked]`, skupiny a zařízení se staršími profily.

Klient při ní nepřepíše hodnotu, ze které se zobrazuje stav. Pošle do PLC **povel**: požadavek na změnu vlastnosti s `[Control]` nebo na zavolání metody s `[Command]`. PLC jej zkontroluje a provede příslušný setter nebo metodu. U žaluzie může potvrdit přijetí cílové polohy dřív, než do ní pohon dojede.

## Předání a potvrzení povelu

PLC drží v `TaktCommand` vyhrazenou schránku Home Assistantu a výchozí dvě schránky pro web. Nastavení
`commands.webMailboxes` v projektu určuje jejich počet od jedné do šesti. Adresy a ID příkazů platí pro aktuální
sestavení. `TKBIND.JS` uvádí schránky v `commands.mailboxes` a `commands.protocol` má hodnotu 2. Katalog HA
popisuje vlastní schránku v `mailbox` s `protocol = 2`.

| Pole | Použití |
| --- | --- |
| `claim`, `owner` | Web zapíše náhodný nenulový token do volné schránky. Jakmile jej PLC vrátí v `owner`, smí klient schránku použít na jeden povel během tří sekund. |
| `boot`, `ticket` | PLC poskytne identifikátor svého běhu a číslo očekávaného požadavku. Po zpracování nebo vypršení rezervace změní `ticket`. |
| `epoch`, `grant`, `token` | Klient převezme `boot` a `ticket` a připojí token. HA si pro svůj povel vytvoří token bez rezervace. |
| `rev`, `cmd`, `arg1 … argN` | Klient zapíše revizi programu, ID povelu a nejvýše šest netextových argumentů. |
| `seq` | Pořadí povelu je `ack + 1`. Po hodnotě 65535 následuje 1. |
| `ack`, `ackTicket`, `ackToken`, `result` | PLC zapíše pořadí, číslo a token zpracovaného požadavku a jeho výsledek. Klient ověří všechna tři pole identity i `boot`. |

Web po rezervaci zapíše pole od `epoch` po `seq` jedním POSTem na `TKCMD.XML`. HA zapíše tentýž rozsah jedním
přenosem EPSNET. PLC ověří identitu, revizi, ID a argumenty před provedením. Po zpracování uvolní rezervaci,
vynuluje vstupní pole a argumenty nastaví na `NaN`. Opožděný vstup se starou identitou potvrzení nepřepíše.

| `result` | Význam |
| ---: | --- |
| 0 | Od startu PLC nebyl zpracován žádný povel. |
| 1 | Povel přijat, setter nebo metoda zavolány. |
| 2 | Povel patří jinému sestavení. |
| 3 | Neznámé ID nebo povel instance, která není vybraná pro tohoto klienta. |
| 4 | Potřebný argument chybí nebo není konečné číslo. |
| 5 | Argument je mimo `Min`/`Max` vlastnosti nebo mimo rozsah typu. |
| 6 | Argument pro celé číslo nebo `bool` má desetinnou část. |

Pokud HA i web pošlou povel ve stejném cyklu, PLC obslouží nejprve HA a potom web v pořadí schránek.
Zápis téže vlastnosti z obou kanálů proto skončí hodnotou z webu.

:::caution[Po odeslání čekej na potvrzení stejného požadavku]
Po ztrátě potvrzení mohl povel v PLC už proběhnout. Klient v takovém případě oznámí nejistý výsledek
a povel automaticky neopakuje.
:::

## Čtení stavu po povelu a po restartu

Po potvrzení povelu má smysl přečíst stav hned, i když se [značka změny](/cs/export-rozlozeni-a-konfigurace/#segmenty-a-obnova-dat) nezměnila. Přímé čtení přes EPSNET může už vrátit novou hodnotu. Webserver může až do obnovy segmentu vracet svou dřívější odpověď, takže samotné potvrzení nezaručuje čerstvá data.

Přenosové hodnoty nejsou remanentní: po restartu vycházejí ze stavu programu po inicializaci. Revize se restartem nemění. Schránky se vyprázdní a identifikátor běhu se odvodí z hodin PLC. Je třeba počítat s možností stejného identifikátoru při opakování času. Po obnovení spojení klient znovu načte hodnoty a nepoužije dřívější značku.

## Povel pro polohu a natočení žaluzie

`set_position(position[, tilt])` žádá o nastavení polohy a případně úhlu lamel. Samostatná vlastnost `[Control("tilt")]` dovolí Home Assistantu změnit úhel bez zadání polohy. Má-li žaluzie pouze dvouparametrový `set_position`, integrace při změně úhlu předá i právě čtenou polohu. Pokud metoda tuto polohu použije jako nový cíl, může tím zastavit probíhající pohyb.

## Vlastní webová stránka nebo klient

Webová stránka si načte vazby z `TKBIND.JS` (`window.TaktExport`) a hodnoty z datových XML šablon. Před dekódováním hodnot nebo zápisem povelu musí ověřit, že používá vazby pro aktuální sestavení PLC. Pole `TaktRevision` má v XML jméno odvozené od adresy; pokud ho stránka podle svých vazeb nenajde, zachází s tím stejně jako s jinou revizí. Jinak by mohla číst nebo zapisovat na nesprávných adresách.

Pro odeslání používá POST na `TKCMD.XML` s typem `application/x-www-form-urlencoded`. Jména a hodnoty polí se kódují samostatně, oddělují znakem `&` a čísla mají desetinnou tečku. Klient má v jedné schránce jen jeden rozpracovaný požadavek a před dalším čeká na potvrzení.

Pro Home Assistant je připravená integrace TaktHA. Vlastní klient EPSNET vychází z aktuálního `entities.json` verze 2 a z popisu `TaktCompiler/docs/export-catalog.md`. [Praktický návod](/cs/spolecny-export-v-praxi/) ukazuje připojení obou rozhraní.

:::caution[Schránka nechrání celou paměť PLC]
Obsluha povelů kontroluje jen požadavky, které skutečně přijdou přes schránku. Přihlášený uživatel webserveru může mít přístup i k adresám, které stránka nenabízí. Přístup k PLC omez účty v projektu Mosaicu a sítí; komunikační rozhraní PLC nevystavuj přímo do internetu.
:::
