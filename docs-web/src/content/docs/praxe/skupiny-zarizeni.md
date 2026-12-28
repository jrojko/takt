---
title: One command for several devices
slug: skupiny-zarizeni
description: Commands, summary queries and whole groups acting as a single component.
sidebar: { order: 60 }
related: [hromadne-volani-metod, agregace-a-hromadne-operace, rozhrani, atributy-taktu, zapojeni-komponenty, rizeni-osvetleni-domu]
sources: [TaktCompiler/docs/language-constructs/group-operations-and-aggregation.md]
---

The lighting of a room has three lights. After a change of scene you want to set a common brightness for them. For a display, on the other hand, the number of lights that are on is enough. Both tasks use the same array, but the first one **distributes a command** and the second one **collects results**.

## Set a scene and find out the result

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

On a press, the scene is read once, so all three lights get the same value. `count` then goes through the results of the `IsOn()` query and returns their number. If every light needs a different value, stay with [`for`](/cyklus-for/) or [`foreach`](/cyklus-foreach/): inside them you can adapt the computation to the element. If you only want to know whether **anything** is on, use `any(lights.IsOn())`.

## One group, different types

A group does not have to be an array of identical devices. An array of references to an interface can combine two different implementations. The recipient of a command then does not need to know whether a light or a fan is being turned off.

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

`devices.Stop()` uses the implementation of each element in array order. It does not copy elements or create new components. The example describes an ordinary application command, not a safety stop or a confirmation that a physical device has really stopped. Even if commands are issued in one cycle, the methods do not run in parallel, and it makes no sense to infer from this that physical outputs change at the same moment.

## Pass a room as a single light

So far we have an **array** and work with its individual elements. But the controller of a hall can use the same contract for one light and for a whole room. So we pass it a single reference to an interface. Compare `ref ILighting single = &lamp;` for one light and `ref ILighting room = &lamps;` for a whole array. Both references have the same type. In the second case, the compiler creates a group implementation of the interface, a so-called adapter.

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

With `room.SetOn(request)`, the command is distributed to all. With `room.IsOn()`, the attribute on the interface expresses a decision of the author: the room is lit if **at least one** light is on. If you do not need to pass the group as one object, do not add an adapter; write `any(lamps.IsOn())` directly.

The attribute `[Aggregate(any)]` thus determines how the automatically created group implementation of the value method `IsOn()` behaves. The code of the controller works with one reference regardless of the number of connected lights. The exact rules are explained in [interfaces and groups of components](/rozhrani/#an-array-as-a-single-component).

A complete application follows: [controlling the lighting of a house](/rizeni-osvetleni-domu/). There you will use the same hierarchy for turning off, aggregation and cyclic execution.
