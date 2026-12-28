---
title: Wiring a component, from the simulator to I/O
slug: zapojeni-komponenty
description: Create a component and connect it first to variables and then to Mosaic aliases.
sidebar: { order: 40 }
related: [typovane-porty-a-io, komponenty-a-porty, prvni-projekt, udalosti-v-praxi, cyklus-a-reaktivita]
sources: [TaktCompiler/docs/io-import.md, examples/08-io-from-ioconfigurator/IoImport.taktproj, examples/08-io-from-ioconfigurator/IoImport.takt]
---

I want to copy the state of a button to an output and count its presses. The component needs to know **the type and the way of access**, not the alias of a module. First I will connect three ordinary variables and try the behavior in the simulator. Then I will connect a real input and output to the same component. The algorithm does not change.

## 1. Write and wire the component without hardware

```takt verify=full
type Signal
{
    in bool button;
    out bool relay;
    ref int presses;
    bool previous;

    void Takt()
    {
        if (button && !previous)
        {
            presses++;
        }
        relay = button;
        previous = button;
    }
}

global bool testButton;
global bool testRelay;
global int total;

program
{
    Signal panel = {
        button = testButton,
        relay = testRelay,
        presses = total
    };

    [Cycle]
    void Takt()
    {
        panel.Takt();
    }
}
```

| Declaration | Role in the example | What the connection means |
| --- | --- | --- |
| `in bool button;` | The component may read the state but does not overwrite the button. | `panel.button` reads `testButton` directly. The value is not copied when wiring. |
| `out bool relay;` | The component computes and writes a command for the output. | The write goes to `testRelay`. In Takt, `out` can also be read, but the command you read back is no confirmation from the physical device. |
| `ref int presses;` | The component reads and changes a counter managed by the program. | `presses++` changes `total` directly. It is the same stored value, not a result copied on return from the method. |
| `bool previous;` | State needed to recognize a rising edge. | It belongs to the instance `panel`; nobody binds it. A second instance has its own past state. |

For scalars, both `out` and `ref` allow reading and writing. In a design, use them to express the role: `out` for a place where the component delivers a result, `ref` for a deliberately shared value. This is neither the C# `out` parameter with a mandatory first assignment nor a grant of exclusive access. For references to whole components or interfaces use `ref`, see [port references](/typovane-porty-a-io/).

An initializer **connects** an instance; by itself it does not run a single pass of any method. At run time the binding is fixed. The root `[Cycle]` is an entry point into a PLC process, whereas `panel.Takt()` is an explicit call of an ordinary method. Without it, the logic of the component does not run.

## 2. Verify the whole path on variables in memory

Save the program as `Signal.takt` and try `takt check Signal.takt` and `takt build Signal.takt`. Then use the [simulator procedure from the first project](/prvni-projekt/). After the start, watch the debugging symbols `G_testButton`, `G_testRelay` and `G_total`. Start from zero and let a cycle run after every change of the input.

| Action | `testButton` | `testRelay` | `total` |
| --- | --- | --- | --- |
| Initial state | `false` | `false` | 0 |
| Press | `true` | `true` | 1 |
| Hold for further cycles | `true` | `true` | 1 |
| Release | `false` | `false` | 1 |
| Another press | `true` | `true` | 2 |

The output follows the input, but the counter grows only on the transition from `false` to `true`. The example does not deal with contact bounce. It does not count a pulse that the program never catches when reading. The counter is an ordinary `int`, not a retentive value or a counter with an automatic reset.

If the test reveals a problem, fix the logic here, before a physical output is connected. A design rule: if someone else writes to `testRelay` or `total`, they change **the same** memory. For a physical output, therefore, choose a single writer and evaluate several requests in one place. A port by itself does not guard an owner, does not decide between requests and does not ensure an atomic write across processes.

## 3. Use the aliases from the Mosaic project

1. In the **Mosaic IOConfigurator**, set and save the actual aliases of the channels. One must be a digital input, the other a digital output; giving them names that merely look like it is not enough.
2. Add `ioConfig` to your `.taktproj`. For example, if the Takt folder and the Mosaic project folder are next to each other, use `"ioConfig": "../MyProject/IOConfigurator"`. It is a path relative to the `.taktproj`; it can also point directly to `config.xml`. Choose the Takt target according to the actual target of your Mosaic project. Changing `target` by itself does not set up hardware or communication.
3. Run `takt io MujProgram.taktproj`. Find the exact alias, IEC type and direction. `in` means read-only, `out` means both reading and writing. `public` and `publicAPI` from the IOConfigurator are separate publishing flags, not a change of direction. For local reading and writing, a valid alias is enough for Takt.
4. Replace only the bindings in the root program. When the IOConfigurator reports `IO.Button` as `BOOL in` and `IO.Lamp` as `BOOL out`, the wiring looks like this. The type `Signal` stays the same; the declarations `testButton` and `testRelay` are no longer needed:

```takt verify=fragment
global int total;

program
{
    Signal panel = {
        button = IO.Button,
        relay = IO.Lamp,
        presses = total
    };

    [Cycle]
    void Takt()
    {
        panel.Takt();
    }
}
```

These are actual names in the test configuration in the repository, not default names of any installation. In a copy of the repository you can verify them without hardware:

```powershell
takt io examples\08-io-from-ioconfigurator\IoImport.taktproj
takt build examples\08-io-from-ioconfigurator\IoImport.taktproj
```

The `IoImport` project shows direct access in addition to bindings and loads a test `IOConfigurator`. Its own simulation project without modules needs the replacement `IoImport_config.st`, which describes the same symbols for Mosaic. Do **not** add it to a real project, because there `CONFIG.ST` is managed by the IOConfigurator. The commands `takt io` and `takt build` neither write to the PLC configuration nor upload the program.

Takt derives the types and paths of aliases from the saved `config.xml` and the device descriptions `.tdd` and `.tod`. It does not derive them from an old generated `CONFIG.ST`, and you do not need to compute an address by hand for a binding. `BOOL` corresponds to `bool`, `INT` to `short` and `REAL` to `float`. For example, `IO.Ch1Count` from the project above has the type `short`. A binding to `in short` can be a direct reference; `in int` uses an implicit value conversion on reading. The writable ports `out` and `ref` still require an exact type match. Imported IEC names are looked up without regard to case; Takt's own identifiers are case-sensitive.

## Behavior parameters belong to the wiring of an instance

When you reuse a component, it is not only the I/O bindings that can change. You can also set initial values of data members directly in the initializer of the instance. For example, for the timed light from [controlling the lighting of a house](/rizeni-osvetleni-domu/) you can set `timeout = 45s` for the stairs and a different value for the hall. Both lights use the same algorithm.

Declare a shared immutable value that should be available at compile time (such as the number of elements of a fixed array) with `const`. Store a value that should differ between instances or change at run time in a data member, or bring it in through an `in` port. If it is to be set when the application is composed, the data member can be set in the initializer. When reading a computed input, on the other hand, the expression is evaluated again each time. See [constants and static checks](/konstanty-a-staticke-podminky/) and [ports](/typovane-porty-a-io/).

## 4. Distinguish the command, the image and the actual state

:::caution[A command to an output is not feedback]
In ordinary cyclic processing, Takt works with the Mosaic I/O images. A write through a port changes a variable in the output image; it does not force an immediate transfer to the bus and does not prove that a relay has really switched. If you need feedback, bring it in through another `in` port from a suitable separate input. When the physical signal is updated depends on the PLC cycle, the configured communication and the module; the declaration of a port does not change it.
:::

Before moving on from the simulator, check the direction, the type and the actual wiring of the channels, and the expected state at startup and when communication is lost. A change of the wiring diagram should not be hidden inside a type. Test only on equipment that is separate or explicitly released for testing, not on a live output that can set a machine in motion.

**Verification of the examples:** the variant in memory and the same type bound to the aliases of the test configuration both passed the check and the compilation to xPRO for the targets F2, K and L. In the repository, the related scenario `IoImport` has recorded simulation tests for F2 and K, 9/9 each. This guide is neither a new verification of a particular module nor a measurement of the response on a physical PLC.

Reference: [types and binding rules](/typovane-porty-a-io/) and [component declarations](/komponenty-a-porty/). Next: [how a component announces a change](/udalosti-v-praxi/).
