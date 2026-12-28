---
title: Procesní atributy
slug: cs/procesni-atributy
description: Vstupy Foxtrotu, rozložení práce mezi cykly, inicializace a řízení úloh přes Tasks.
---

Procesní atribut říká, **kdy má Foxtrot zavolat metodu kořenového programu**. Například `[Cycle]` ji zařadí do hlavního cyklu P0, zatímco `[ColdRestart]` ji připojí ke vstupu pro studený restart. Některé atributy nepřidělují vlastní proces, ale vkládají obsluhu do inicializace nebo do obálky P0.

~~~takt source=examples/handbook/Processes.takt
~~~

## Kdy se spouští

| Zápis | Kde běží | Kdy se metoda zavolá |
| --- | --- | --- |
| `[Startup]` | Uvnitř P58 | Po statické inicializaci a před restartovacím vstupem. |
| `[WarmRestart]` | P62 | Při teplém restartu. |
| `[ColdRestart]` | P63 | Při studeném restartu. |
| `[CycleStart]` | Uvnitř P0 | Před cyklickými metodami Taktu. |
| `[Cycle]` | P0 | V každém hlavním cyklu. |
| `[CycleEnd]` | Uvnitř P0 | Po cyklických metodách Taktu, před explicitně připojenými IEC programy. |
| `[Phase1]` | P1 | Ve fázi 1 ze čtyř cyklů. |
| `[Phase2]` | P2 | Ve fázi 2 ze čtyř cyklů. |
| `[Phase3]` | P3 | Ve fázi 3 ze čtyř cyklů. |
| `[Phase4]` | P4 | Ve fázi 4 ze čtyř cyklů. |
| `[Every400ms]` | P5 | Nativní časový proces s periodou 400 ms. |
| `[Every3200ms]` | P6 | Nativní časový proces s periodou 3 200 ms. |
| `[Every25600ms]` | P7 | Nativní časový proces s periodou 25 600 ms. |
| `[Every204800ms]` | P8 | Nativní časový proces s periodou 204 800 ms. |
| `[Every1638400ms]` | P9 | Nativní časový proces s periodou 1 638 400 ms. |
| `[Task]` | Jeden z P10–P40 | V cyklech, pro které je úloha povolená. |
| `[EndCycle]` | P64 | V samostatném nativním vstupu na konci cyklu. |

## Syntaxe

![Atributy v hranatých závorkách](/generated/cs/syntax/attributes.svg "Atributy v hranatých závorkách")

Procesní atribut patří na bezparametrickou metodu `void` v kořenovém `program` (chyba [TK5002](/cs/diagnostika-taktu/#tk5002)). Procesní atribut nesmí mít argumenty (chyba [TK5007](/cs/diagnostika-taktu/#tk5007)). Používá [obecnou syntaxi atributů](/cs/atributy-taktu/). Přímé volání označené metody nevytváří proces ani nečeká na jeho čas: tělo metody se vykoná ihned v kontextu volajícího procesu.

### Vstup hlavního cyklu `[Cycle]`, `Takt()`

Není-li v programu žádná metoda s `[Cycle]`, může P0 tvořit neanotovaná bezparametrická metoda `void Takt()` kořene. Jakmile existuje explicitní `[Cycle]`, implicitní vstup se nepřidá. Více metod stejného pevného procesu se uvnitř tohoto procesu volá v pořadí deklarace.

Program s jinými procesními vstupy může P0 vynechat, pokud nepotřebuje žádnou z jeho obsluh. Samotné obsluhy `[CycleStart]` či `[CycleEnd]` však stačí k vytvoření P0 i bez cyklické metody. `Takt()` v běžné komponentě není implicitní procesní vstup.

## Fázové procesy `[Phase1]` až `[Phase4]`

Fázové atributy rozkládají pomocnou práci mezi **čtyři po sobě jdoucí cykly PLC**. Každý z procesů P1 až P4 běží jednou za čtyři cykly, ale v jiném z nich. Nejsou to čtyři úseky uvnitř jednoho průchodu P0. Je-li definovaný P0, běží v každém z nich.

~~~takt verify=full
program
{
    int scans;
    int groundRuns;
    int firstRuns;
    int secondRuns;
    int summaryRuns;

    void Takt() { scans++; }

    [Phase1] void UpdateGround()  { groundRuns++; }
    [Phase2] void UpdateFirst()   { firstRuns++; }
    [Phase3] void UpdateSecond()  { secondRuns++; }
    [Phase4] void UpdateSummary() { summaryRuns++; }
}
~~~

Následující rozpis začíná cyklem, v němž běží P1; nejde o číslování od restartu ani o pořadí uvnitř jednoho cyklu.

| Cyklus v opakující se čtveřici | Hlavní cyklus | Navíc běží |
| --- | --- | --- |
| 1 | `Takt()` | P1: `UpdateGround()` |
| 2 | `Takt()` | P2: `UpdateFirst()` |
| 3 | `Takt()` | P3: `UpdateSecond()` |
| 4 | `Takt()` | P4: `UpdateSummary()` |
| Poté znova 1 | `Takt()` | P1: `UpdateGround()` |

Po jedné čtveřici se `scans` zvýší o čtyři, každý fázový čítač o jedničku. Pokud některá fáze není použitá, ostatní kvůli tomu neběží častěji. Více metod s týmž fázovým atributem poběží **v téže fázi**, ne v různých cyklech.

:::caution[Fáze není časovač]
Mezi dvěma spuštěními stejné fáze uplynou čtyři cykly, ale jejich délka se může měnit. Fáze se hodí k rozložení pomocných výpočtů, ne k měření pevné periody. Pro časovou periodu slouží nativní `[Every…ms]` z tabulky nebo [časové výrazy](/cs/casove-sekvence/) tam, kde se má čas vyhodnotit v běžné logice.
:::

### Časové procesy `[Every…ms]`

Čísla v názvech atributů označují pevné periody nativních procesů P5 až P9. Například `[Every400ms] void UpdateStatistics() { … }` přiřadí metodu k P5. Nejde o volání jednou za určitý počet cyklů ani o atribut s libovolnou hodnotou v argumentu.

<span id="povolení-samostatné-úlohy-task-tasks"></span>

## Samostatné úlohy `[Task]` a `Tasks`

`[Task]` zaregistruje metodu jako nativní úlohu, jejíž povolení lze za běhu měnit. Překladač vybere proces a připraví vstup **jednou při překladu**. Za běhu už `Tasks` žádné procesy nevytváří, jen čte a mění jejich aktivační bity. Je to globální symbol překladače, ne objekt, který by se deklaroval nebo vytvářel.

~~~takt verify=full
program
{
    bool refreshRequested;
    int refreshCount;
    int diagnosticCount;

    void Takt()
    {
        if (refreshRequested && !Tasks.Refresh.Enabled)
        {
            refreshRequested = false;
            Tasks.Refresh.Enable();
        }
    }

    [Task]
    void Refresh()
    {
        refreshCount++;
        Tasks.Refresh.Disable();
    }

    [Task]
    void Diagnose()
    {
        diagnosticCount++;
    }
}
~~~

### Přidělení čísla procesu při překladu

Překladač prochází metody s `[Task]` v pořadí deklarace a každé přidělí nejnižší dosud volné číslo v rozsahu **P10–P40**. Přeskakuje procesy nedostupné na cíli nebo obsazené známým IEC kódem. Přidělení je vidět ve výstupu překladače (`task Refresh: P10 (%S25.1)` pro první volný P10). Počet volných míst není za běhu možné zvětšit.

| Obsazení před překladem ukázky | `Refresh` | `Diagnose` |
| --- | --- | --- |
| P10 a P11 jsou volné | P10 | P11 |
| P10 je obsazený IEC, P11 a P12 jsou volné | P11 | P12 |

Jedno jméno úlohy znamená jednu metodu kořene a jeden přidělený proces. `[Task]` nelze kombinovat s dalším atributem, který téže metodě přiděluje nativní proces (chyba [TK5007](/cs/diagnostika-taktu/#tk5007)). Vyčerpání rozsahu brání překladu (chyba [TK4028](/cs/diagnostika-taktu/#tk4028)). Číslo se po změně pořadí metod nebo obsazenosti může posunout; jméno `Tasks.Refresh` zůstává stejné. Výpočet adres bitů uvádí [implementace procesů](/cs/implementace-procesu/).

### Povolení, zákaz a stav úlohy

| Zápis | Účinek |
| --- | --- |
| `Tasks.Refresh.Enable()` | Nastaví příznak povolení pro plánování následujícího cyklu. Metodu samo nezavolá. |
| `Tasks.Refresh.Disable()` | Zruší povolení. Běžící volání tím nepřeruší. |
| `Tasks.Refresh.Enabled` | Vrátí aktuální hodnotu příznaku jako `bool`. Neříká, zda úloha právě běží nebo již skončila. |

V ukázce požadavek `refreshRequested` povolí úlohu `Refresh`; po zpracování se `Refresh` sama zakáže, takže bez dalšího požadavku se nespustí znovu. Kdyby se `Diagnose` povolila, zůstala by aktivní i po svém návratu, protože nemá vlastní `Disable()`. Její příznak je na `Refresh` nezávislý. Po restartu jsou aktivační bity vynulované; případné opětovné povolení zajistí program.

:::caution[Povolení není fronta ani okamžité volání]
Opakované `Tasks.Refresh.Enable()` stále nastavuje tentýž bit. Dva požadavky uložené jen v tomto bitu neznamenají dvě budoucí spuštění. Pro každý jednotlivý požadavek je potřeba vlastní aplikační čítač nebo fronta. Naproti tomu přímý zápis `Refresh();` vykoná metodu ihned a nečeká na nativní proces.
:::

`Tasks` se používá také uvnitř komponenty; odkazované jméno úlohy ale musí existovat v kořenovém programu dané aplikace. Úloha není hodnota ani reference, kterou by šlo předat parametrem. Neznámá úloha, chybné volání nebo použití místo běhové operace není přípustné (chyba [TK2111](/cs/diagnostika-taktu/#tk2111)). Vlastnost `Enabled` je pouze ke čtení (chyba [TK3014](/cs/diagnostika-taktu/#tk3014)).

<span id="obálka-p0-a-společný-stav"></span>

## Inicializace a obálka P0: `[Startup]`, `[CycleStart]`, `[CycleEnd]`

Start a běžný cyklus nejsou jeden sled metod, který se celý opakuje. Horní část schématu zobrazuje start s inicializací a jedním restartovacím vstupem; dolní část rozlišuje, co se stane **uvnitř generovaného P0** a co PLC plánuje samostatně.

[![Pořadí při startu a v hlavním cyklu: P58 se statickou inicializací a Startup, P62 nebo P63, potom opakovaný cyklus s obálkou P0, samostatnými procesy a P64.](/generated/cs/diagrams/process-lifecycle.svg)](/generated/cs/diagrams/process-lifecycle.svg)

### Co se spouští jednou při inicializaci

P58 je interní vstup překladače, ne uživatelský atribut. Nastaví statický stav, vazby a instance; poté v témže P58 zavolá `[Startup]` nebo `on startup`. Restartovací obsluha v P62 či P63 řeší následný krok podle druhu restartu. Stejná metoda může mít oba restartovací atributy, pokud má být její chování pro oba vstupy stejné.

### Co se opakuje v P0 a co je mimo něj

`[CycleStart]` proběhne před cyklickými metodami Taktu a `[CycleEnd]` po nich. Každou z těchto obsluh i `[Startup]` zastupuje nejvýš jedna bezparametrická metoda `void` kořene (jiná než `Takt`), nebo odpovídající blok `on cycleStart`, `on cycleEnd` či `on startup`. Více obsluh téže fáze není přípustných (chyba [TK5007](/cs/diagnostika-taktu/#tk5007)).

~~~takt verify=full
program
{
    int prepared;
    int processed;
    int published;

    [Startup]    void Prepare() { prepared = 10; }
    [CycleStart] void Read()    { prepared++; }
                 void Takt()    { processed = prepared * 2; }
    [CycleEnd]   void Finish()  { published = processed; }
}
~~~

Po inicializaci má `prepared` hodnotu 10. V prvním P0 ji `Read()` zvýší na 11, `Takt()` vypočte 22 a `Finish()` uloží 22 do `published`. V dalším P0 se znovu volají jen `Read()`, `Takt()` a `Finish()`, nikoli `Prepare()`.

`[CycleEnd]` končí **cyklickou část Taktu v P0**, nikoli celý cyklus PLC. `[EndCycle]` je naopak samostatný nativní vstup P64. Explicitní seznam `iecPrograms` běží uvnitř generovaného P0 až za `[CycleEnd]`. Pořadí vůči jinému, samostatně konfigurovanému IEC vstupu P0 z tohoto seznamu neplyne.

Procesy sdílejí tutéž instanci kořenového programu. Je-li jeden proces přerušen jiným, může druhý vidět rozpracovanou změnu, například jen část naplněného pracovního bufferu. Oddělený proces sám nezaručuje samostatná data ani atomickou aktualizaci.

## Soužití s IEC a konfigurací Mosaicu

Překladač konfiguraci Mosaicu nepřepisuje. Obsazené pevné procesy IEC mimo P0 nesmí Takt znovu použít; u `[Task]` naopak přejde na další volné číslo. Kolize, nedostupný proces nebo vyčerpaný fond úloh brání přiřazení (chyba [TK4028](/cs/diagnostika-taktu/#tk4028)).

Související: [Implementace procesů](/cs/implementace-procesu/), [Kořenový program a konfigurace](/cs/konfigurace-programu/) a [Spouštění metod v praxi](/cs/spousteni-a-atributy-v-praxi/).
