---
title: Namespaces, using and name lookup
slug: jmena-a-prostory
description: Declaring namespaces, the reach of using and the order of name lookup.
sidebar: { order: 4 }
grammars: [namespaceDecl, usingDirective, qualifiedName]
diagnostics: [TK1001, TK1002, TK1003, TK1004, TK1005, TK1007, TK1010, TK5005, TK5006]
related: [lexikalni-stavba, klicova-slova-a-identifikatory, konfigurace-programu, deklarace-a-inicializace, vycty-a-aliasy]
implementation: [vazba-a-typova-kontrola]
sources: [TaktCompiler/Takt.g4, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Lookup.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs]
---

A namespace groups declarations under a common name. In the example, the `using` directive makes the members prefixed with `Building.Heating` available, so the code can use plain `Comfort`.

```takt verify=full
using Building.Heating;

namespace Building.Heating
{
    const int Comfort = 22;
}

program
{
    int measured;
    bool demand;
    void Takt() { demand = measured < Comfort; }
}
```

## Syntax

![Declaration of a namespace `namespace`](/generated/syntax/namespaceDecl.svg "Namespace declaration `namespace`")

![The `using` directive](/generated/syntax/usingDirective.svg "The `using` directive")

![A name composed of parts separated by dots](/generated/syntax/qualifiedName.svg "Qualified name")

## Namespaces: `namespace`

Declarations with the same namespace path belong to the same namespace even in different files. For example, two blocks `namespace Building.Heating { … }` complement each other in the result. A path can have several parts separated by dots. A `namespace` block is at the top level of a file and does not contain another `namespace` block. Declarations outside such a block belong to the global namespace.

## Qualified names and the `using` directive

From the outside, the constant from the example can be referred to as `Building.Heating.Comfort`. The directive `using Building.Heating;` makes direct members of the namespace, such as `Comfort`, available under their simple names. A `using` at the top level applies to the whole file, including its `namespace` blocks. Inside a block it applies only in that block, not in another block of the same namespace.

The target of `using` can also be an [IEC library](/spoluprace-s-iec/) that is already attached. The directive itself does not add a file or a library to the project. If neither such a namespace nor such a library exists, the compiler rejects the directive (error [TK1005](/diagnostika-taktu/#tk1005)).

## How a name is looked up

1. Local variables and parameters.
2. Members of the current instance.
3. The namespace, from the inner to the outer.
4. Namespaces made available by the `using` directive.
5. Other imported IEC symbols.

The compiler stops at the first level at which it finds candidates; the order of `using` directives does not matter. The rules for the order of local declarations are described in [Variables and initialization](/deklarace-a-inicializace/).

A name can neither be declared twice in the same scope (error [TK1001](/diagnostika-taktu/#tk1001)) nor used in conflict with a namespace (error [TK1010](/diagnostika-taktu/#tk1010)). The compiler distinguishes a name that was not found (error [TK1002](/diagnostika-taktu/#tk1002)), an unknown type (error [TK1003](/diagnostika-taktu/#tk1003)) and several equally applicable candidates (error [TK1004](/diagnostika-taktu/#tk1004)). A qualified name tells the individual candidates apart.

### A qualified name inside a namespace

For a dotted notation, only its **first part** is looked up in the order above, and the nearest match applies. Inside `namespace A`, `B.x` therefore denotes `A.B.x` if the namespace `A.B` exists. If `x` is missing in it, the compiler rejects the name (error [TK1007](/diagnostika-taktu/#tk1007)) and does not search further in a more distant namespace `B`.

The directive `using A;` makes declarations from `A` available, not nested namespaces: it does not find the namespace `A.B` under the name `B` (error [TK1002](/diagnostika-taktu/#tk1002)).

## Names from IEC

For imported IEC globals, POUs, structures and I/O symbols, names are compared without regard to letter case. `TON`, `Ton` and `ton` thus denote the same IEC symbol; a Takt symbol of the same name takes precedence. I/O symbols are accessible under the root `IO`: under an alias or a path according to the imported catalog. If the name of an IEC parameter coincides with a reserved word of Takt, a different letter case can be used, e.g. `IN:`.

Letter case is not distinguished in an export: a generated external IEC name must not collide with another name (error [TK5005](/diagnostika-taktu/#tk5005)). Collisions of PUBLIC names are judged in the same way (error [TK5006](/diagnostika-taktu/#tk5006)).

The compiler does not merge globals of the same name in the same namespace:

```takt verify=full expect=TK1001
namespace Controls { global int state; }
namespace Controls { global int state; }
```

The implementation of lookup and of merging declarations is described in [binding and type checking](/vazba-a-typova-kontrola/).
