---
title: Enumerations, typedef and alias
slug: vycty-a-aliasy
description: Enumerations, nominal types and aliases of types and static places.
sidebar: { order: 14 }
grammars: [enumDecl, nominalTypeDecl, typeAliasDecl]
diagnostics: [TK1001, TK1013, TK2025, TK2026, TK2036, TK2062, TK2063, TK2088]
related: [jmena-a-prostory, skalarni-typy, typove-konverze, konstanty-a-staticke-podminky]
implementation: [vazba-a-typova-kontrola]
sources: [TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Aliases.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs, TaktCompiler/tests/Takt.Tests/CodeGen/EnumFlagsTests.cs, TaktCompiler/tests/Takt.Tests/CodeGen/NominalTypeTests.cs]
---

`enum` creates a type with named values, `typedef` creates a new scalar type over an existing representation, and `alias` adds a name for an existing type or place without creating a new type or variable.

| Declaration | What it introduces | New type identity |
| --- | --- | --- |
| `enum Position : byte { Stop, Up }` | An enumeration of named values | Yes |
| `typedef float Celsius;` | A nominal scalar type | Yes |
| `alias RowId = ushort;` | Another name of a type | No |
| `alias second = values[1];` | Another name of an existing place | No |

None of these declarations creates a variable by itself.

## Enumerations: `enum`

```takt verify=full
enum Position : byte { Stop, Up, Down, Preset = 5, Service }

global Position request = Position.Up;
```

![Enumeration enum](/generated/syntax/enumDecl.svg "Enumeration enum")

The underlying type is `sbyte`, `byte`, `short`, `ushort`, `int` or `uint`; without a specification, `int` is used. The first value without an explicit assignment is 0, and each further one is one higher than the previous (`Position.Service` in the example is 6). An explicit value can be a constant integer expression or a value of the same enumeration; inside the definition, a simple member name means the underlying number, and the qualified `Position.Up` the enumeration type. Forward references are possible but must not create a cycle of dependencies (error [TK2036](/diagnostika-taktu/#tk2036)).

Assignments and comparisons require values of the same enumeration. An integer requires an [explicit conversion](/typove-konverze/), for example `(Position)n`; it does not test whether a named member corresponds to the result. The default value has the underlying value zero, even if no member gives it a name. In contact with IEC, the underlying representation is passed.

In an enumeration declaration, the compiler rejects an unsupported underlying type (error [TK2025](/diagnostika-taktu/#tk2025)), a value outside its range (error [TK2026](/diagnostika-taktu/#tk2026)), a disallowed kind of initializer (error [TK2063](/diagnostika-taktu/#tk2063)) and a repeated member name (error [TK1001](/diagnostika-taktu/#tk1001)).

### Flags: `[Flags]`

```takt verify=full
[Flags]
enum Alarm : byte { None = 0, Fire = 1, Door = 2, All = Fire | Door }

program
{
    Alarm active;
    void Takt()
    {
        active.Set(Alarm.Fire);
        if (active.HasAll(Alarm.All))
            active.Clear(Alarm.Door);
    }
}
```

Values of an enumeration marked `[Flags]` can be combined with the operators `& | ^ ~`. For example, `Alarm.Fire | Alarm.Door` is again of type `Alarm`. Inversion flips all bits of the underlying type, even unnamed ones. `active.HasAny(Alarm.Fire | Alarm.Door)` returns `true` if at least one of these flags is set. `active.HasAll(Alarm.All)` requires all flags in the mask. For an empty mask, the first test returns `false` and the second `true`. The statements `active.Set(...)`, `active.Clear(...)`, `active.Toggle(...)` and the assignments `|=`, `&=`, `^=` change a writable target and do not return a value. They capture both the target and the original value before evaluating the mask.

## Nominal scalar types: `typedef`

```takt verify=full
typedef float Celsius;
typedef float Pascal;

global Celsius temperature = (Celsius)21.5;
global Pascal pressure = (Pascal)101325.0;
```

![Nominal type typedef](/generated/syntax/nominalTypeDecl.svg "Nominal type typedef")

`Celsius` and `Pascal` have the same representation, but assignments, parameters, ports and interfaces require an identical type identity. The variable `pressure` therefore cannot be assigned directly to `temperature`. A [type alias](#type-alias-alias), in contrast, would keep the identity of the original type. The underlying type can be a built-in numeric scalar, `word` or `dword`, including a transparent alias of one of them. No other underlying type can be used (error [TK2062](/diagnostika-taktu/#tk2062)). A conversion between different nominal types requires an intermediate step through a built-in type. Equality is allowed between identical nominal types; numeric underlying types also allow relational comparisons, addition and subtraction. Addition and subtraction keep the nominal type. In interoperation with IEC, the underlying type decides; `typedef` adds neither an algebra of units nor a check of a physical range.

## Type alias: `alias`

A type alias is a second name for an existing type. In the example, `selected` and `raw` have exactly the same type; the assignment needs no conversion.

```takt verify=full
alias RowId = ushort;

program
{
    RowId selected = 12;
    ushort raw;
    void Takt() { raw = selected; }
}
```

![Common form of the declaration of a type or place alias](/generated/syntax/typeAliasDecl.svg "Alias of a type or a place")

`RowId[2]` means the same as `ushort[2]`. `alias Label = string[12];` allows `Label[2]` to be written for two strings. An alias of a fixed array already contains its shape. A type alias belongs at the top level or in a namespace; it can be used even before its declaration, but a cycle of aliases must not arise (error [TK1013](/diagnostika-taktu/#tk1013)).

## Place alias: `alias`

A place alias denotes the same target as the original path, not a copy of the value. An assignment to `second` thus changes `values[1]` directly.

```takt verify=body
int[2] values = [10, 20];
alias second = values[1];
second = 25; // values[1] is now 25
```

After `=` there is a path to a value instead of a type name. The path can lead, for example, to a variable, a member, an array element or a bit; the index of an element or bit must be constant. The alias takes over both the type and the writability of the target. Writing under the new name is possible only when the original target can be written too. A constant can only be read. Neither a method call nor a computed property is a static path.

A place alias and a [reference](/reference/) both make it possible to work with the same value. An alias is another name of a statically determined path; a local reference, in contrast, can also capture a run-time index when the declaration is executed.

A place can also be a bit or a slice of bits of a register with constant bounds: `alias mode = status[4..7];`. The path is evaluated in the scope of the alias declaration. A local alias is available from its declaration on; a member alias is a private name in the code of the type, not a member accessible as `instance.Alias`. The target must be valid and statically determined already at the declaration of the alias, even if the alias is never used (error [TK2088](/diagnostika-taktu/#tk2088)).

How the compiler maintains type identity is shown in [binding and type checking](/vazba-a-typova-kontrola/).
