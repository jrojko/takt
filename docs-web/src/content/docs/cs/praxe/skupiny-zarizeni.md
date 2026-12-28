---
title: Jedním povelem na více zařízení
slug: cs/skupiny-zarizeni
description: Povely, souhrnné dotazy a celé skupiny vystupující jako jedna komponenta.
---

Osvětlení místnosti má tři světla. Po změně scény jim chceš nastavit společný jas. Na displeji zase stačí počet rozsvícených světel. Obě úlohy používají stejné pole, ale první **rozesílá povel**, druhá **sbírá výsledky**.

## Nastav scénu a zjisti výsledek

~~~takt verify=full
global bool applyScene;
global int sceneLevel;
global int sceneReads;
global int litCount;

type Light
{
    int brightness;
    void SetBrightness(int level) { brightness = level; }
    bool IsOn() { return brightness > 0; }
}

program
{
    Light[3] lights;

    int ReadScene()
    {
        sceneReads++;
        return sceneLevel;
    }

    void Takt()
    {
        if (rising(applyScene))
            lights.SetBrightness(ReadScene());

        litCount = count(lights.IsOn());
    }
}
~~~

Při stisku se scéna přečte jednou, takže všechna tři světla dostanou stejnou hodnotu. `count` pak projde výsledky dotazu `IsOn()` a vrátí počet. Pokud každé světlo potřebuje jinou hodnotu, zůstaň u [`for`](/cs/cyklus-for/) nebo [`foreach`](/cs/cyklus-foreach/): uvnitř můžeš výpočet přizpůsobit prvku. Pokud chceš jen vědět, zda **něco** svítí, použij `any(lights.IsOn())`.

## Jedna skupina, různé typy

Skupina nemusí být pole totožných zařízení. Pole referencí na rozhraní může spojit i dvě různé implementace. Příjemce povelu pak nemusí vědět, zda se vypíná světlo, nebo ventilátor.

~~~takt verify=full
global bool stopRequested;
global bool lampCommand;
global bool fanCommand;

interface IStoppable
{
    void Stop();
}

type Lamp : IStoppable
{
    out bool onCommand;
    void Stop() { onCommand = false; }
}

type Fan : IStoppable
{
    ref bool runCommand;
    void Stop() { runCommand = false; }
}

type Zone
{
    ref IStoppable[] devices;
    void StopAll() { devices.Stop(); }
}

program
{
    Lamp lamp = { onCommand = &lampCommand };
    Fan fan = { runCommand = &fanCommand };
    Zone zone = { devices = [&lamp, &fan] };

    void Takt()
    {
        if (stopRequested)
            zone.StopAll();
    }
}
~~~

`devices.Stop()` použije implementaci každého prvku v pořadí pole. Prvky nekopíruje a nové komponenty nevytváří. Ukázka popisuje běžný povel aplikace, ne bezpečnostní zastavení ani potvrzení, že se fyzické zařízení opravdu zastavilo. I když se povely vydají v jednom cyklu, metody neproběhnou paralelně a nemá smysl z toho odvozovat současný náběh fyzických výstupů.

## Předávej místnost jako jediné osvětlení

Dosud máme **pole** a pracujeme s jeho jednotlivými prvky. Ovladač chodby ale může používat stejný kontrakt pro jedno světlo i pro celou místnost. Předáme mu proto jedinou referenci na rozhraní. Porovnej `ref ILighting single = &lamp;` pro jedno světlo a `ref ILighting room = &lamps;` pro celé pole. Obě reference mají stejný typ. Ve druhém případě překladač vytvoří skupinovou implementaci rozhraní, tzv. adaptér.

~~~takt verify=full
interface ILighting
{
    void SetOn(bool state);
    [Aggregate(any)] bool IsOn();
}

type Lamp : ILighting
{
    bool running;
    void SetOn(bool state) { running = state; }
    bool IsOn() { return running; }
}

global bool request;
global bool roomLit;

program
{
    Lamp[3] lamps;
    ref ILighting room = &lamps;

    void Takt()
    {
        room.SetOn(request);
        roomLit = room.IsOn();
    }
}
~~~

U `room.SetOn(request)` se příkaz rozešle všem. U `room.IsOn()` atribut na rozhraní vyjadřuje rozhodnutí autora: místnost je rozsvícená, pokud svítí **aspoň jedno** světlo. Pokud nepotřebuješ předávat skupinu jako jeden objekt, adaptér nepřidávej; napiš `any(lamps.IsOn())` přímo.

Atribut `[Aggregate(any)]` tedy určuje chování automaticky vytvořené skupinové implementace hodnotové metody `IsOn()`. Kód ovladače pracuje s jednou referencí bez ohledu na počet připojených světel. Přesná pravidla vysvětlují [rozhraní a skupiny komponent](/cs/rozhrani/#pole-jako-jediná-komponenta).

Navazující úplná aplikace: [řízení osvětlení domu](/cs/rizeni-osvetleni-domu/). Stejnou hierarchii tam využiješ pro vypnutí, agregaci i cyklické vykonávání.
