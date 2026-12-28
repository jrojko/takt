---
title: Methods, functions and parameters
slug: metody-a-volani
description: Values, output arguments, default values and stack limits.
implementation: [pamet-a-platformy, generovani-xpro]
sidebar: { order: 130 }
grammars: [methodDecl, functionDecl, parameters, arguments, argument, valueArgumentDoc, outputArgumentDoc, optionalParameterDoc]
diagnostics: [TK1001, TK2001, TK2008, TK2058, TK2059, TK4001, TK4006, TK4007, TK4008, TK4009, TK4010, TK4015, TK4016, TK4017, TK4019, TK4020, TK5002, TK5007]
related: [hodnota-stav-a-metoda, vyrazy-operatori, komponenty-a-porty, rozhrani, spoluprace-s-iec, platformy-plc, hromadne-volani-metod, atributy-taktu, preprocesor]
sources: [TaktCompiler/Takt.g4, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs, TaktCompiler/src/Takt.Compiler/Compilation.cs]
---

A method is a named piece of code that belongs to a program or a type; a free function belongs to a file or a namespace. The declaration determines the parameters it accepts and the type of its result, if any. A call passes arguments corresponding to these parameters.

```takt verify=full
void ScaleInto(int sample, out int result) { result = sample * 3; }

program
{
    int value = 7;

    void Takt()
    {
        ScaleInto(value, out int triple);
        // triple = 21
    }
}
```

The second parameter `result` is marked `out` in the declaration. The argument `out int triple` creates a local variable to which the method writes its result.

## Syntax

![Method declaration](/generated/syntax/methodDecl.svg "Method · Declaration")
![Declaration of a free function](/generated/syntax/functionDecl.svg "Free function · Declaration")
![List of parameters](/generated/syntax/parameters.svg "Declaration parameters")
![List of arguments](/generated/syntax/arguments.svg "Call arguments")
![Call argument](/generated/syntax/argument.svg "Call argument")

## Declaration and calls

A method declaration is a member of a `program` or `type`. Takt does not support overloading: the compiler rejects two declarations of the same name in the same scope (error [TK1001](/diagnostika-taktu/#tk1001)).

## Types of parameters and the result

A parameter is a scalar, an enumeration, a string or a structure.

| Declaration | What the method or function gets |
| --- | --- |
| `T value` | A copy of the value. |
| `ref T value` | A reference to the original place. |
| `out T value` | A reference to a place for writing the result. |

For `ref` and `out`, the type of the place must match exactly, for a string also in capacity. Neither the declaration of an `in` parameter nor a parameter that is an array, an instance or an interface is allowed (error [TK2008](/diagnostika-taktu/#tk2008)); `in` belongs to [ports](/typovane-porty-a-io/).

Required parameters precede optional ones. A default value is determined by a constant expression for a value parameter of a scalar, enumeration or string type.

The return type is `void`, a scalar, an enumeration or a string; interface methods do not return a string. A compound result of a structure type can be passed through an `out` parameter. The compiler does not check that the called method actually writes to the `out` target.

## Positional and named arguments

A positional argument selects a parameter by its place in the list. A named argument uses the name from the declaration and can be in a different order than the parameters.

~~~takt verify=full
int Window(int start, int end, int step = 1) { return (end - start) / step; }
program
{
    void Takt()
    {
        int a = Window(10, 30, 2);
        int b = Window(10, end: 30, step: 2);
        int c = Window(
            step: 2,
            end: 30,
            start: 10,
        );
    }
}
~~~

![Positional and named value argument](/generated/syntax/valueArgumentDoc.svg "Passing a value argument")

| Notation | How the arguments are assigned |
| --- | --- |
| `Window(10, 30, 2)` | By the order of parameters: `start = 10`, `end = 30`, `step = 2`. |
| `Window(10, end: 30, step: 2)` | `start` gets the first argument; the other two are assigned by name. |
| `Window(step: 2, end: 30, start: 10)` | All are assigned by name. The result is 10 in all three cases. |

Positional arguments must precede named ones. The first named argument must therefore not be followed by an unnamed one, as in `Window(start: 10, 30)`. The name must correspond to the declaration including letter case. One parameter cannot be given twice, not even once by position and then by name (error [TK4015](/diagnostika-taktu/#tk4015)). For example, `Window(10, start: 20, end: 30)` gives `start` twice.

For Takt methods and functions, `ref` and `out` are always passed by position and the modifier must correspond to the declaration (error [TK4007](/diagnostika-taktu/#tk4007)). The different rules for [IEC calls](/spoluprace-s-iec/) do not apply to ordinary Takt calls.

## Output arguments: `out`

An `out` parameter does not pass a copy of a value. The caller provides a place into which the method or function can write a result in addition to its ordinary return value.

~~~takt verify=full
bool TryRead(out int sample) { sample = 21; return true; }
program
{
    bool enabled;
    int accepted;

    void Takt()
    {
        int existing = 0;
        TryRead(out existing);
        TryRead(out int fresh);
        TryRead(out _);

        if (enabled && TryRead(out var value) && value > 0)
            accepted = value;
    }
}
~~~

![Passing a target or declaring a new local](/generated/syntax/outputArgumentDoc.svg "Output argument out")

| Notation | Where the result is written |
| --- | --- |
| `out existing` | To an existing writable place, such as a variable or an array element. |
| `out int fresh` | To a new local variable declared directly in the call. |
| `out var value` | To a new local variable; the type is taken from the `out` parameter. In the example it is `int`. |
| `out _` | To temporary storage, unless `_` is a visible name. If a writable variable `_` exists, it is the target. |

An existing target must be writable (error [TK4016](/diagnostika-taktu/#tk4016)) and must have exactly the type of the parameter, for a string including its capacity (error [TK2001](/diagnostika-taktu/#tk2001)). For example, `out short` cannot be passed to a parameter `out int` just because a `short` value can otherwise be widened to `int`.

A new variable can be declared in a separate Takt call, or in a call that is the condition of an ordinary `if` or a part of a `&&` chain in that condition. After a separate call, the new local is visible until the end of the enclosing block. The other arguments of **the same call** do not see the new name yet. After the call it is visible in the further operands of `&&`, in both branches of the `if` and after the condition until the end of the enclosing block. This declaration is not allowed with `||`, `!`, `?:` or in the condition of a `while` (error [TK4020](/diagnostika-taktu/#tk4020)). This limits the declaration of a new local, not the passing of an already existing target.

:::caution[A skipped call is not a value that was read]
When `enabled` is false, the short circuit of `&&` skips `TryRead` and the new local `value` stays at the default value `0`. That does not confirm that a zero was read. Even for a call that was performed, the compiler does not check that the method really wrote to the `out`. In the example, the return value of `TryRead` serves to recognize success.
:::

## Default values and order

### Which parameter gets a default value

A default value belongs to a parameter, not to the order of arguments. In the declaration it has the form `typeName Identifier = constantExpression`. It can be used for a scalar (including an enumeration) or a string passed by value, not for `ref`, `out` or a structure (error [TK2058](/diagnostika-taktu/#tk2058)). All required parameters must precede the optional ones (error [TK2059](/diagnostika-taktu/#tk2059)).

~~~takt verify=full
int Scale(int sample, int gain = 2, int offset = 1)
{
    return sample * gain + offset;
}
program
{
    void Takt()
    {
        int a = Scale(10);              // 21
        int b = Scale(10, offset: 5);   // 25
        int c = Scale(10, 3, 5);        // 35
        int d = Scale(10);              // 21 again
    }
}
~~~

![Declaration of an optional parameter](/generated/syntax/optionalParameterDoc.svg "Parameter with a default value")

| Notation | `sample` | `gain` | `offset` |
| --- | --- | --- | --- |
| `Scale(10)` | 10 | default 2 | default 1 |
| `Scale(10, offset: 5)` | 10 | default 2 | 5 |
| `Scale(10, 3, 5)` | 10 | 3 | 5 |

By position, only the end of the list can be left out. Naming `offset` makes it possible to skip the optional `gain`, but the required `sample` must always be given (error [TK4019](/diagnostika-taktu/#tk4019)). In a call through an interface, the default value is taken from the declaration of the interface; in a direct call, from the declaration of the concrete method.

An omitted argument never takes over a value from a previous call. When the generated code uses a preset parameter block, it restores the default value even after an early return. Library calls and the passing of arguments to an event handler fill the block in.

### In which order arguments are evaluated

First the receiver of the method is determined, then the effects of the arguments are preserved in the order in which they are written. Names determine **where** the values belong, not **when** they are computed.

~~~takt verify=full
int Combine(int first, int last) { return 100 * first + last; }
program
{
    int state = 10;
    int packed;

    int Next() { state++; return state; }

    void Takt()
    {
        packed = Combine(last: Next(), first: Next());
    }
}
~~~

If `state = 10` before the call, the first `Next()` gives the value 11 for `last` and the second gives 12 for `first`. The function `Combine` gets `first = 12` and `last = 11`, so it returns 1211.

When storing parameters, the compiler may reorder pure arguments if this does not change the effects of the call. But in `Combine(first: state, last: Next())`, the old value of `state` is captured before `Next()`, which can change it. If the exact order of several pure reads matters, such as two registers changed by another process, each read can be done by a separate statement into a local variable.

## Conditional calls: `[Conditional]`

The attribute `[Conditional(TRACE)]` says that a call of the method is put into the build only where the symbol `TRACE` is active. What decides is the state of the symbol **at the place of the call**, not at the place of the method declaration. It is not a run-time condition like `if`.

~~~takt verify=full
global int lastTrace;

[Conditional(TRACE)]
void Trace(int value) { lastTrace = value; }

program
{
#define TRACE
    [Cycle]
    void DebugStep() { Trace(1); } // The call is compiled.

#undef TRACE
    [Cycle]
    void NormalStep() { Trace(2); } // The call is not inserted.
}
~~~

In the example, `1` is written to `lastTrace`. `Trace(2)` is type-checked, but the method is not called from this place in the resulting code. The attribute takes a single positional symbol, here `TRACE` (error [TK5007](/diagnostika-taktu/#tk5007)). Symbols both from the file and from the build settings are described in [preprocessor](/preprocesor/).

:::caution[The computation of arguments can disappear together with the call]
If the symbol is not active, neither the receiver (including its index) nor the arguments are evaluated at run time. This also applies to a [group call](/hromadne-volani-metod/). A computation placed before the conditional call is evaluated regardless of the state of the symbol.
:::

The attribute can be used on an ordinary method or a free function returning `void`. It belongs neither on a method named `Takt`, nor on another automatic process entry point, nor on a program phase handler. It cannot be used on an interface method or its implementation, or on an event handler (error [TK5002](/diagnostika-taktu/#tk5002)).

## Call depth

Direct and indirect recursion is forbidden, even through an interface (error [TK4009](/diagnostika-taktu/#tk4009)). The exception is a [tree of instances](#a-tree-of-instances). Every nesting in progress uses up a part of the budget, including a group adapter and some library functions. You can flatten a structure that is too deep by calling the methods of nested instances from a higher level. Details and the differences between F2, K and L are described in the [platform profile](/platformy-plc/). Calls of IEC blocks follow [different passing rules](/spoluprace-s-iec/).

### A tree of instances

A method may call itself in another instance if the calls between the bound instances form no cycle. Bindings are known at compile time, so the compiler checks the tree and counts its depth towards the limit of calls:

```takt verify=full
type Zone
{
    ref Zone[] children;
    bool local;
    bool lit;

    void Collect()
    {
        lit = local;
        foreach (ref Zone child in children)
        {
            child.Collect();
            lit = lit | child.lit;
        }
    }
}

program House
{
    Zone house = { children = [&hall, &kitchen] };
    Zone hall = { children = [] };
    Zone kitchen = { children = [] };

    void Takt() { house.Collect(); }
}
```

A leaf has an empty array. A node that is its own descendant is an error even if a condition limits the calls at run time (error [TK4009](/diagnostika-taktu/#tk4009)). A node listed under two parents is called twice.

For `void` methods on a whole group of instances, see [calling methods on groups](/hromadne-volani-metod/), especially the evaluation of shared arguments.

Guide: [value, state and method](/hodnota-stav-a-metoda/).
