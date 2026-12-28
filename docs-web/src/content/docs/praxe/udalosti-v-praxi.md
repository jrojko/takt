---
title: How a component announces a change
slug: udalosti-v-praxi
description: Passing a measurement to several recipients and passing a confirmation to exactly one handler.
sidebar: { order: 50 }
related: [zapojeni-komponenty, skupiny-zarizeni, uzivatelske-udalosti, cyklus-a-reaktivita, procesni-atributy]
sources: [TaktCompiler/docs/language-constructs/events.md]
---

A sensor is to detect a change of a value. A display wants to show it and diagnostics wants to count the changes. But the sensor does not need to know about either of them. It is enough if it announces what it found; the root program decides on the recipients when wiring.

| Question | Tool | What really happens |
| --- | --- | --- |
| Has the input being observed just changed? | `changed` or `rising` | The running method compares two observed samples. |
| Whom should I tell what I found? | `event` and `emit` | The running method calls the subscribed handlers right away. |
| Who starts the method itself? | For example `[Cycle]` | The entry into a process is determined by the PLC. |

## A change must not tie the sensor to the display

The detector finds a change of a local value. The event turns it into a public result of the component and passes one value without the component knowing the recipient. The first sample only establishes the history. Adding a second subscriber changes neither the detector nor its state.

~~~takt verify=full
global int sensorInput;
global int lastReading;
global int updates;

type Sensor
{
    in int reading;
    event ReadingChanged(int value);

    void Sample()
    {
        if (changed(reading))
            emit ReadingChanged(reading);
    }
}

program
{
    Sensor sensor = { reading = sensorInput };
    void Takt() { sensor.Sample(); }

    on sensor.ReadingChanged(int value) { lastReading = value; }
    on sensor.ReadingChanged(int value) { updates++; }
}
~~~

In this example, `emit` first stores the new value and then increases the counter. Both happen before `Sample` returns. If `Sample` did not run, nobody would look for the change, nor would it be worked out later.

| Step | Input | Handlers |
| --- | ---: | --- |
| First call | 10 | Nothing is emitted. |
| Second call | 10 | Nothing is emitted. |
| Third call | 14 | `lastReading = 14`, then `updates++`. |

If you overwrite the value several times during one cycle and emit several times, the handlers are called several times. Conversely, changes before a reading are not unfolded into several events. For a physical pulse shorter than the sampling, use a suitable input mechanism, not a mere `emit`.

## Consumption: who handles the confirmation?

When a confirmation is to be taken by exactly one recipient, `event bool` is useful. In this example, the order of subscriptions is also the priority: an active alarm gets the confirmation before a page with a message.

~~~takt verify=full
global bool key;
global bool alarmPending;
global bool pagePending;
global bool accepted;

type Panel
{
    event bool Confirm;
    bool Send() { return emit Confirm(); }
}

program
{
    Panel panel;
    void Takt()
    {
        if (rising(key))
            accepted = panel.Send();
    }

    on panel.Confirm()
    {
        if (!alarmPending) return false;
        alarmPending = false;
        return true;
    }

    on panel.Confirm()
    {
        if (!pagePending) return false;
        pagePending = false;
        return true;
    }
}
~~~

| State at the press | Result of `Send` | What changes |
| --- | :---: | --- |
| Both the alarm and the page are waiting | true | Only the alarm is confirmed. |
| Only the page is waiting | true | The first handler returns `false`; the page is confirmed. |
| Nothing is waiting | false | Nothing is confirmed. |

`false` is not an error, only a way of passing the opportunity to the next subscriber. It does not undo side effects of an earlier handler. If a message is to be delivered to everyone, use a non-consumable event, not a chain with a `true` return value.

:::caution[An event handler does not wait for the next cycle]
Both examples are **synchronous**: the time the subscribers take counts toward the time of the process in which the emitter runs. For work that is really deferred, pass a request through state or a queue, depending on whether requests may be merged.
:::

Reference: [declarations, subscription paths and the order of handlers](/uzivatelske-udalosti/). Next: [controlling groups of devices](/skupiny-zarizeni/).
