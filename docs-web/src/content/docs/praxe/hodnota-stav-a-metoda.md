---
title: Value, state and method
slug: hodnota-stav-a-metoda
description: When a value is copied and where data belongs between the steps of a program.
sidebar: { order: 15 }
related: [prvni-cykly-plc, reaktivita-v-praxi, metody-a-volani, struktury, komponenty-a-porty]
---

In a PLC you often read a value from a sensor, process it and store the result for the next cycle. For every piece of data, try asking two questions: **should it survive to the next call?** and **should a change also apply to the original value?** The answers decide where you write the data and how you pass it.

## Keep a value only as long as you need it

If a room temperature is stored in tenths of a degree, the number `215` means 21.5 °C. Put an intermediate result into a local variable. Store the last value, to which the program wants to return in the next cycle, in a data member of the program. Group several values that belong together, such as a temperature and a flag saying that it is valid, into a `struct`.

```takt verify=full
struct Reading
{
    short tenths = 200;
    bool valid;
}

global Reading fallback = { valid = true };
global Reading last;

program
{
    void Takt()
    {
        last = fallback;
        last.tenths = 215;      // This does not change fallback.
    }
}
```

`fallback` is a template, `last` is its copy. Changing `last.tenths` does not alter the template. In this example, the copy is deliberately created again in the next pass. If you wanted to keep the last actual measurement, the statement that updates it would belong under a condition that a new measurement has arrived.

## The type determines which values fit

For a count in the range 0 to 255 you can use `byte`. If you need its highest value, write `byte.MaxValue`. It is the same number as 255 and has the type `byte`. This notation helps when you want the code to refer to the limit of the type rather than to a deliberately chosen limit of the device. In contrast, `reading.IsFinite` tests one particular measured value of type `float` or `double`. In the first case there is a **type** name before the dot, in the second the value you want to test. Details are in [numeric constants and tests](/skalarni-typy/#type-limits-minvalue-maxvalue-and-other-properties).

## Do not put immutable tables into the state of every instance

You can write the conversion of a digit to a display bit mask, or another fixed conversion, as a [constant table](/konstanty-a-staticke-podminky/#constant-tables). Its contents are in code memory, and a table declared in a type is shared by all instances. Only the particular input value and possibly the result belong in the state of a component. If the contents of the table are to change at run time (for example calibration points set by an operator), use an ordinary data array.

## Separate a computation from the place where you store its result

`Scale` takes a number and returns a computed result. It does not need to know any particular sensor or global variable. `ScaleInto`, on the other hand, writes to a given variable through `out`. For a single simple result, `return` is usually enough; writing through `out` is useful, for example, when you return a success flag in addition to the result.

```takt verify=full
int Scale(int sample, int gain = 2) { return sample * gain; }

program
{
    int value;
    int result;

    void Takt()
    {
        result = Scale(value);
        ScaleInto(value, out int triple);
        result += triple;
    }

    void ScaleInto(int sample, out int result) { result = Scale(sample, gain: 3); }
}
```

Imagine `value = 10`: the function first returns `20`, the method stores `30` into the local `triple`, and together `result` equals `50`. If you marked the number as an ordinary parameter instead of `out`, the method would only change its own copy.

As soon as **each device** needs its own state and its own methods, use a component (`type`), not a structure with copied data. Two rooms can have the same type, but their state, ports and edge memory are separate. You will see this when [wiring a component](/zapojeni-komponenty/).

Reference: [structures and copying](/struktury/), [parameters and calls](/metody-a-volani/). Continue with [a press and a persistent fault](/reaktivita-v-praxi/).
