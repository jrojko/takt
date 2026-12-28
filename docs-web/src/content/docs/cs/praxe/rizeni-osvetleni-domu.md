---
title: Řízení osvětlení domu
slug: cs/rizeni-osvetleni-domu
description: Od časové sekvence v ST a Taktu k úplné deklarativní aplikaci s inteligentními tlačítky, skupinami a hierarchií světel.
---

Schodiště už má tlačítko dole. Teď potřebujeme přidat druhé nahoře. Světlo v chodbě svítí příliš krátce a při úklidu by mělo jít rozsvítit natrvalo. Dlouhý stisk hlavního tlačítka v obývacím pokoji má zhasnout celou místnost. A u vchodu se hodí kontrolka, zda někde v domě nezůstalo rozsvíceno.

To všechno lze naprogramovat v ST. Otázkou je, co se stane, když se za rok změní požadavky. Bude nutné prohledat všechny programy, funkční bloky a podmínky, nebo stačí upravit místo, kde je dané světlo zapojeno?

**Cílem Taktu je oddělit implementaci chování komponenty od sestavování aplikace.** Chceme na jednom místě deklarovat, čím se světlo ovládá, co spíná, jak se chová a jak souvisí s ostatními světly. Nemá být potřeba doplňovat obsluhu každého tlačítka do hlavní smyčky.

Například ve skutečné instalaci můžeme schodišťové osvětlení zapojit takto:

```takt verify=fragment
TimedLight stairs = {
    button = IO.StairsLowerButton || IO.StairsUpperButton,
    relay = IO.StairsLight,
    timeout = 45s,
    gracePeriod = 30s
};
```

A v kořenovém programu zůstane jediná cyklická operace:

```takt verify=fragment
[Cycle]
void Takt() { house.Takt(); }
```

K tomu se postupně dopracujeme. Nejde o nový druh procesu PLC ani o automatické vykonávání všech metod pojmenovaných `Takt`. Volání je pořád explicitní; jeho příjemcem je složená aplikace.

## Co má dům umět

| Prostor | Světelné okruhy | Ovládání |
| --- | --- | --- |
| Obývací pokoj | Hlavní, stojací lampa, dekorativní LED | Nezávislé přepínání; dlouhým stiskem hlavního tlačítka zhasne celá místnost |
| Kuchyň | Hlavní, pracovní deska | Stejné skupinové chování |
| Chodba | Stropní světlo | Automatické vypnutí po 60 s, varování a trvalý režim |
| Schodiště | Jeden okruh | Stejné časované chování, 45 s, tlačítko dole i nahoře |
| Vchod | Kontrolka | Aktivita libovolného světla; centrální vypnutí domu |

Běžné světlo přepínáme při **stisku**, nikoli při uvolnění. Dlouhý stisk hlavního tlačítka má vypnout skupinu bez zbytečného rozsvícení hlavního světla. Časované světlo umožní naopak dlouhým stiskem trvalé rozsvícení.

Vstupy považujeme za odrušené logické signály z obrazu PLC. Výstupy reprezentují povely relé, ne potvrzení fyzického svitu. Centrální `AllOff` je úrovňový povel s nejvyšší prioritou po dobu držení. Nejde o bezpečnostní funkci.

## Od časovače k popisu časového průběhu

Začněme menší samostatnou úlohou, bez skupin a bez trvalého režimu. Náběh tlačítka rozsvítí světlo na minutu. Pak světlo třikrát varovně zabliká: jedna sekunda tmy, dvě sekundy svitu. Po posledním bliknutí následuje 30 sekund souvislého svitu. Nový stisk průběh restartuje, `stop` jej zruší.

Varovná bliknutí mají být dostatečně pomalá, aby byla dobře patrná i s běžnými LED zdroji. Konkrétní časy si může instalace zvolit jinak.

[![Časový průběh normálního svitu, tří tmavých intervalů a ochranné doby; logická aktivita neklesá v tmavých intervalech.](/generated/cs/diagrams/house-lighting-timing.svg)](/generated/cs/diagrams/house-lighting-timing.svg)

### ST: časovače a stav

V ST není nutné vytvářet samostatný časovač pro každé bliknutí. Jeden časovač změří základní dobu svitu, druhý varování a doběh. Z jeho `ET` odvodíme jednotlivá časová okna.

```text source=examples/handbook/house-lighting/TimedSequence.st
```

Program musí udržovat stav fáze, explicitně resetovat první časovač při novém požadavku a popsat okna, ve kterých má být relé sepnuto. První vzorek tlačítka záměrně nevyrobí fiktivní hranu. V tomto ST řešení se při restartu začne první časovač znovu měřit následující cyklus; světlo svítí už od stisku.

### Takt: časový průběh jako výraz

```takt source=examples/handbook/house-lighting/TimedSequence.takt
```

Výraz přímo popisuje požadovaný průběh. `pulse` vyjadřuje souvislý svit, `delay` tmavou prodlevu, `blink` střídá fáze a `repeat` omezuje počet opakování. `then` je složí za sebe. `triggered` řeší aktivaci i restart. Když ve stejném cyklu přijde nový stisk i `stop`, `until` stisk spotřebuje a výstup zhasne.

`blink(2s, 1s)` začíná svitem a `repeat(..., 2)` končí po druhém poklesu. Proto před něj vkládáme první tmavou prodlevu a za něj poslední prodlevu a svit. Poslední dvě sekundy varování a dalších třicet sekund svitu tvoří jediný `pulse(32s)`. Tím po celou dobu zůstane výstup zapnutý i v okamžiku přechodu z varování do doběhu.

Časy jsou nominální. Přechody `then` se provádějí až při dalším vyhodnocení a PLC vzorkuje čas v cyklu; výsledky ST a Taktu nemusí mít totožný počet mezilehlých vzorků. Viz [časové signály a sekvence](/cs/casove-sekvence/).

Tato jednoduchá ukázka má záměrně jiný význam nového stisku než konečná komponenta. U ní budeme podle provozního režimu světlo vypínat nebo trvale rozsvěcet. Časová sekvence je stavební prvek, nikoli celá aplikace.

## Všechna světla mají společný kontrakt

Osvětlení domu bude obsahovat jednoduchá i časovaná světla, ale také celé místnosti. Zvenčí s nimi chceme pracovat stejně. Potřebujeme tři operace:

```takt source=examples/handbook/house-lighting/HouseLighting.takt region=contract
```

`IsOn()` zjišťuje logickou aktivitu. `Off()` vypíná. `Takt()` provede jeden krok komponenty. Při adaptaci pole na `ILight` se příkazy rozesílají členům v pořadí indexů a `[Aggregate(any)]` určuje, že pro kladný výsledek dotazu stačí aktivita jediného člena. Adaptér si nevytváří kopie instancí ani vlastní kopie jejich stavu.

### Obyčejné světlo

```takt source=examples/handbook/house-lighting/HouseLighting.takt region=light
```

Tlačítko i relé jsou součástí jednoho kontraktu komponenty. Obyčejné světlo nepotřebuje vlastní časovač ani vazbu na konkrétní místnost. Když se použije v několika instalacích, mění se jeho porty, ne jeho algoritmus.

V této ukázce slouží hodnota výstupního portu zároveň jako logický stav. Předpokládáme, že výstup nikdo další nezapisuje. Detektor `rising` má vlastní implicitní stav pro každou instanci.

## Inteligentní hlavní světlo a skupinové vypnutí

Krátký stisk hlavního tlačítka má ovládat hlavní světlo. Dlouhý stisk má zhasnout i ostatní světla v místnosti. Na první pohled stačí na náběhu přepnout a po jedné sekundě zhasnout skupinu. Pokud však hlavní světlo nesvítí a stojací lampa ano, hlavní světlo by při dlouhém stisku na sekundu zbytečně svítilo.

O zapnutí proto v tomto jediném případě rozhodneme až při uvolnění.

| Výchozí stav hlavního světla | Ostatní světla | Stisk | Krátké uvolnění | Dlouhý stisk |
| --- | --- | --- | --- | --- |
| Zhasnuto | Všechna zhasnuta | Zapne hlavní | Beze změny | Zhasne místnost |
| Rozsvíceno | Libovolný stav | Zhasne hlavní | Beze změny | Zhasne místnost |
| Zhasnuto | Některé aktivní | Zapnutí odloženo | Zapne hlavní | Zhasne místnost bez rozsvícení hlavního |

První řádek je zvoleným kompromisem: v úplně tmavé místnosti chceme okamžitou odezvu na náběh, takže dlouhý stisk ji nejprve rozsvítí a potom zhasne. Nečekáme na uvolnění každého stisku jen kvůli možnosti dlouhého stisku.

Místnost navrhneme jako komponentu, která zahrnuje hlavní světlo a jediné pole referencí na ostatní světla. Nepotřebujeme zvláštní seznam pro skupinové vypínání a další pro cyklické vykonávání. Pro dům je místnost rovněž `ILight`.

```takt source=examples/handbook/house-lighting/HouseLighting.takt region=room
```

`pending` znamená, že jsme rozhodnutí o rozsvícení odložili. `armed` znamená, že jsme skutečně pozorovali náběh aktuálního stisku, takže dlouhá akce smí proběhnout. Díky `duration` můžeme délku dlouhého stisku měnit parametrem. Detektory vyhodnotíme v každém cyklu; port `button` čteme jen jednou, protože může být připojen na vypočítávaný výraz.

V `others` jsou skutečné instance, ne jejich kopie. Vykonáme je před hlavním světlem. Když se ve stejném cyklu stiskne vedlejší tlačítko a nastane dlouhé skupinové vypnutí, vyhrává skupinové vypnutí. `Off()` zároveň zruší případné odložené rozsvícení.

## Časované světlo, které lze ponechat rozsvícené

Na chodbě nechceme pokaždé rozsvěcet trvale. Při běžném průchodu se světlo vypne samo. Když ale na chodbě potřebujeme pracovat, rozsvítíme ho dlouhým stiskem. A pokud světlo začne varovat během práce, stačí tlačítko stisknout ještě jednou.

| Stav před stiskem | Význam stisku |
| --- | --- |
| Vypnuto | Okamžitě rozsvítí, spustí časování; při držení po nastavenou dobu přejde do trvalého režimu |
| Normální automatický svit | Vypne |
| Varování (i právě tmavá fáze) | Přepne do trvalého svitu |
| Ochranná doba po varování | Přepne do trvalého svitu |
| Trvalý svit | Vypne |

Zavedení těchto pravidel už vyžaduje rozlišovat provozní režimy. Není cílem Taktu odstranit každý stavový automat: **stav popisující chování aplikace je legitimní, stav sloužící pouze k výrobě blikajícího signálu můžeme přenechat reaktivní sekvenci.**

```takt source=examples/handbook/house-lighting/HouseLighting.takt region=timed
```

Kód má tři odpovědnosti:

- Rozhoduje o provozním režimu na základě stisku a jeho délky. `armed` dovolí dlouhý stisk jen při skutečném zapnutí; dlouhým držením vypínacího stisku se světlo znovu nerozsvítí.
- Měří nastavitelné doby `timeout` a `gracePeriod` pomocí `Cycle.Now` a `elapsed(started)`. Vestavěné intervaly `pulse`, `delay` a `blink` musí být kladné konstanty typu `time`, proto pro libovolně nastavitelné doby nepíšeme `pulse(timeout)`.
- Varování vyjadřuje jedinou sekvencí. `while` ji aktivuje při vstupu do režimu `Warning` a při odchodu ukončí případný rozběhnutý průběh. Přirozené dokončení se projeví jako `warning.Completed` a nový vstup do `Warning` sekvenci vynuluje. Příznak čteme jen v režimu `Warning`. Do `Grace` přejdeme ve stejném cyklu, ve kterém skončí poslední impuls, takže relé mezi fázemi zůstane zapnuté.

:::caution[Zhasnuté relé není vždy vypnuté světlo]
Během varovné tmavé fáze musí `IsOn()` zůstat `true`. Jinak by kontrolka u vchodu lhala a skupina by nedokázala rozlišit vypnutý okruh od právě běžící sekvence. Metoda proto čte provozní režim, nikoliv `relay`.
:::

Při souběhu stisku a časového přechodu nejdřív zpracujeme stisk podle dosavadního režimu. Centrální vypnutí má přednost před oběma akcemi. Příznak `permanentOnLongPress` řídí dlouhý stisk; potvrzení varování funguje i tehdy, když jej vypneme. `warningEnabled=false` vypne celý varovný doběh, světlo po `timeout` zhasne rovnou. Parametry v tomto příkladu volíme tak, aby `timeout > longPressTime > 0ms` a `gracePeriod > 0ms`.

## Sestavení celé instalace

[![Hierarchie: dům s centrálním ovládáním, skupina přízemí, dvě místnosti s vlastními vedlejšími světly a časovaná chodba a schodiště.](/generated/cs/diagrams/house-lighting-hierarchy.svg)](/generated/cs/diagrams/house-lighting-hierarchy.svg)

Na úrovni domu potřebujeme vykonat světla, obsloužit centrální vypnutí a aktualizovat signalizaci. Ani tato logika nemusí být v kořenovém programu. Můžeme ji znovu použít jako komponentu pro libovolně sestavenou skupinu světel.

```takt source=examples/handbook/house-lighting/HouseLighting.takt region=installation
```

V tomto návrhu je centrální vypnutí aplikováno až po cyklickém zpracování všech světel. Má tak přednost i před stiskem, který PLC pozoruje ve stejném cyklu. Všechny detektory se přesto vzorkují. Zrušené a odložené akce se po uvolnění `AllOff` samy neobnoví. Posuzujeme konečný obraz výstupů, nikoliv přechodné hodnoty uvnitř výkonného kódu P0.

### Úplná konfigurace domu

Pro spustitelný příklad bez konfigurace hardware používáme strukturu `HousePins`, dostupnou v globálu `pins`. Její položky zastupují aliasy I/O, které jsou v reálné instalaci vytvořeny v IOConfiguratoru. Všechny jsou `bool` a vstupy i výstupy mají stejná jména jako seznam aliasů v `IO.csv`.

```takt source=examples/handbook/house-lighting/HouseLighting.takt region=house
```

Tady je důležitý rozdíl. Tlačítko stojací lampy je připojeno přímo v deklaraci `livingLamp`. Místnost zná vlastní hlavní tlačítko a relé, svoje vedlejší okruhy i dobu dlouhého stisku. Časované schodiště má dva fyzické vstupy spojené výrazem přímo v inicializátoru.

Výraz `pins.StairsLowerButton || pins.StairsUpperButton` se vyhodnotí při každém čtení portu `in`. Uplatní se zkrácené vyhodnocování `||`, takže při stisknutém dolním tlačítku už horní vstup výsledek neovlivní. Pokud držíme jedno tlačítko a stiskneme druhé, výsledná úroveň se nezmění a nevznikne nová hrana. Viz [přímé a vypočítávané vazby](/cs/typovane-porty-a-io/#přímá-a-vypočítávaná-vazba).

Pole `groundLights` a `houseLights` obsahují různá světla a skupiny. Adaptér na `ILight` dovoluje předat celé pole jako jedinou komponentu. `house.Takt()` tedy explicitně vyvolá zpracování celé hierarchie. `Off()` a `IsOn()` používají stejnou strukturu, ne další seznamy konkrétních výstupů. Studený restart volá `house.Off()`.

**V kořenovém programu není žádný algoritmus obsluhy jednotlivých tlačítek.** Jména fyzických vstupů a výstupů se nevyskytují v tělech vykonávaných metod. Přidání okruhu znamená vytvořit komponentu a zařadit ji do její skupiny, nikoliv doplnit další obsluhu do `Takt()`.

:::caution[Členství a funkční vztah nejsou vždy totéž]
V ukázce `Room.others` vyjadřuje členství v místnosti, společné vykonávání a společné vypnutí. Každé světlo smí mít právě jedno místo v hierarchii vykonávání. Pokud jedno světlo patří i do jiné funkční skupiny (například večerní scény), může být ve skupině pro povely, ale nesmí být odtud znovu voláno `Takt()`. Překladač obecně nededuplikuje reference v poli. Viz [hromadné volání metod](/cs/hromadne-volani-metod/) a [rozhraní a skupiny](/cs/rozhrani/).
:::

## Stejné řešení v klasickém ST

V ST použijeme běžné funkční bloky `fbLight`, `fbGroupLight`, `fbGesture` a `fbTimedLight`. `fbGesture` sdílí detekci hran a dlouhého stisku mezi bloky, jednoduchá světla žádný časovač nepotřebují. `fbLight` a `fbGroupLight` používají `VAR_IN_OUT` pro práci se společným stavem relé. Skupinový blok vrací povel `GroupOff`, který hlavní program rozdistribuuje na ostatní světla.

Finální časovaný funkční blok používá pojmenované vstupy a tři standardní časovače `TON`. Namísto uměle složitého automatu pro jednotlivá bliknutí využívá okna `ET` druhého časovače.

```text source=examples/handbook/house-lighting/HouseLighting.st region=timed
```

Kořenový ST program sestaví stejné okruhy. Pořadí je zvolené tak, aby skupinové vypnutí mělo přednost nad vedlejší hranou. `AllOff` předává jako blokaci všem blokům. Výsledný stav signalizace počítá z logické aktivity časovaných okruhů a hodnot běžných světel.

```text source=examples/handbook/house-lighting/HouseLighting.st region=house
```

Ve verzi ST funkční bloky oddělují chování světel a při volání přijímají i výrazy, například společnou úroveň schodišťových tlačítek. Kořenový program určuje, které bloky zavolat, které výstupy společně vypnout a které hodnoty zahrnout do výrazu pro kontrolku. Když přidáme vedlejší okruh, upravíme v tomto zapojení všechna tři místa.

Objektově orientované implementace ST mohou použít rozhraní a vlastní skupinové komponenty. Takt pro stejné zapojení nabízí typované vazby, vypočítávané vstupy, reaktivní sekvence a skupinové adaptéry přímo v jazyce.

## Když se změní požadavky

Změna aplikace po dokončení je nejlepší test její architektury. Tady je několik běžných požadavků, které se dají vyřídit přímo v konfiguraci:

| Požadavek | Úprava v Taktu |
| --- | --- |
| Chodba má svítit dvě minuty | V inicializátoru `hall` nastav `timeout = 120s` |
| Po varování máme mít minutu na potvrzení | Změň `gracePeriod = 60s` |
| V chodbě nemá světlo varovně blikat | Přidej `warningEnabled = false` |
| Dlouhý stisk kuchyně má trvat dvě sekundy | V `kitchen` nastav `longPressTime = 2s` |
| Schodiště bude mít třetí tlačítko | Rozšiř výraz `button` o další `\|\|` |
| Další dekorativní okruh v obýváku | Deklaruj `Light` s vlastními porty, přidej jeho referenci do `livingRoom.others` |

Poslední případ je zvlášť důležitý. Nové světlo dostane svoji deklaraci (zde pro skutečné aliasy):

```takt verify=fragment
Light decoration = {
    button = IO.DecorationButton,
    relay = IO.DecorationLight
};
```

Deklaraci umístíme před místnost a rozšíříme její existující seznam:

```takt verify=fragment
Room livingRoom = {
    button = IO.LivingMainButton,
    relay = IO.LivingMainLight,
    others = [&livingLamp, &livingLed, &decoration]
};
```

Tím je nový okruh zařazen do cyklického zpracování, skupinového vypnutí místnosti, hierarchie přízemí a domu i do signalizace u vchodu. Není nutné přidávat další člen do zvláštního seznamu `controls`, nový logický člen do výpočtu kontrolky ani další řádek do výkonné smyčky.

Jiná situace by byla, kdyby tlačítko kuchyně mělo vypínat také chodbu, ale chodba měla nadále patřit přímo do přízemí. Pak je vhodné rozšířit komponentu o samostatnou funkční vazbu pro povel vypnutí, ne přidat chodbu do dvou skupin, které ji obě vykonávají. Takové rozšíření je další úloha při návrhu knihovní komponenty, nikoliv důvod znovu rozptýlit obsluhu I/O do hlavního programu.

Změna charakteru blikání je v aktuální komponentě změnou knihovní sekvence, protože její fáze používají konstantní intervaly. Pokud má mít každý okruh jiný průběh, je potřeba navrhnout další parametrizaci či variantu komponenty; nepředstíráme, že libovolný časový výraz lze dosadit do `pulse` nebo `blink`.

## Vyzkoušej celý projekt

Zdrojové bloky v této kapitole jsou vložené přímo z úplných zdrojových souborů, nikoli udržované kopie. Pro simulaci stáhni zdroj a odpovídající projekt. Na webu jsou kódové soubory poskytovány s příponou `.txt`; při uložení ji odeber.

| Soubor | Obsah |
| --- | --- |
| [HouseLighting.takt](/generated/examples/house-lighting/HouseLighting.takt.txt) | Všechny typy, simulované I/O a kořenový program |
| [HouseLighting.taktproj](/generated/examples/house-lighting/HouseLighting.taktproj.txt) | Projekt pro překlad cíle F2 |
| [HouseLighting.st](/generated/examples/house-lighting/HouseLighting.st.txt) | Úplný ST protějšek včetně všech funkčních bloků |
| [FakeIO.st](/generated/examples/house-lighting/FakeIO.st.txt) | Globální symboly pro ST simulaci |
| [TimedSequence.takt](/generated/examples/house-lighting/TimedSequence.takt.txt) · [TimedSequence.st](/generated/examples/house-lighting/TimedSequence.st.txt) | Samostatné menší příklady časové sekvence |
| [IO.csv](/generated/examples/house-lighting/IO.csv.txt) | Seznam požadovaných aliasů a směrů |
| [README.md](/generated/examples/house-lighting/README.md.txt) | Přesná pravidla, postup připojení a scénáře ověření |

V adresáři se soubory `HouseLighting.takt` a `HouseLighting.taktproj` spusť aktuální překladač:

```sh
takt build HouseLighting.taktproj -o out
```

Pro reálné připojení nahradíme simulovanou strukturu skutečnými aliasy `IO.` a v projektu nastavíme `ioConfig`. Knihovní komponenty ani cyklický program se nemění. Postup importu a mapování je v [zapojení komponenty](/cs/zapojeni-komponenty/) a [typovaných portech a I/O](/cs/typovane-porty-a-io/).

Při zkoušce v simulátoru nejprve nech program zpracovat cyklus se všemi vstupy vypnutými. Přepínej tlačítka, zkoušej dlouhý stisk a pozoruj skutečné průběhy výstupů. Zvláště ověř tmavou varovnou fázi, překryv obou tlačítek schodiště a centrální vypnutí během odloženého rozsvícení. Připravené testovací scénáře pokrývají také časové hranice a opakované spuštění.

Smyslem výsledné aplikace není co nejkratší zdrojový kód. Je jím možnost změnit chování domu tam, kde je příslušná komponenta zapojena, a nemuset kvůli tomu znovu studovat algoritmy zbytku aplikace.
