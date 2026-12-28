---
title: Name binding and type checking
slug: vazba-a-typova-kontrola
description: From declarations and symbols to the bound tree, initialization and the call graph.
sidebar: { order: 20 }
grammars: [declaration, typeName, initializer]
related: [architektura-prekladace, formalni-gramatika, generovani-xpro, pamet-a-platformy, diagnostika-taktu]
sources: [TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Lookup.cs, TaktCompiler/src/Takt.Compiler/Binding/TypeRules.cs, TaktCompiler/src/Takt.Compiler/Binding/BoundNodes.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs, TaktCompiler/src/Takt.Compiler/Analysis/DependencyBuilder.cs, TaktCompiler/src/Takt.Compiler/Analysis/CallGraph.cs, TaktCompiler/tests/Takt.Tests/Semantics/DependencyGraphTests.cs]
---

The following statement calls a function with the parameters `first` and `second`. Naming the arguments does not swap the order of their evaluation.

```takt verify=full
global int position;

int Next()
{
    position += 1;
    return position;
}

int Pair(int first, int second)
{
    return first * 10 + second;
}

program
{
    void Takt()
    {
        position = 0;
        position = Pair(second: Next(), first: Next());
    }
}
```

The binder assigns the first `Next()` to the parameter `second`, the other to the parameter `first`. Lowering keeps the order in which they are written: the result is 21, not 12. When an address is used (e.g. `ref pole[i]`), not only the order of the calls matters, but also the moment when the target element is determined.

## Passes of the binder

1. **Declarations of units and namespaces.** Top-level symbols are collected, including types, functions, globals and constants. `using` is verified. Declaring constants and signatures early allows array dimensions and other types to refer to them.
2. **Signatures and members.** Data types, aliases, interfaces, components and the signatures of methods and functions are compiled. Cycles in data structures and instances, the implementation of interfaces, the program root and attributes are checked.
3. **Static values and bindings.** The values of enumerations, constants and default arguments are evaluated. The initializers of structures, globals, arrays and ports are bound; for the members of the program, in the declared order. The declared event handlers are connected.
4. **Bodies.** The binder compiles expressions and statements in the correct scope and verifies access to places, compatibility of types and the control flow. `BoundConversion` carries the decision about a conversion; the rules themselves are in `TypeRules.cs`.
5. **The whole program.** Published names are checked. For a program without errors so far, calls, recursion and depth are evaluated. The computation for the initialization chain P58 has its own limit.

### Why there is more than one representation of the graph

The type view answers the question of which implementation a call at a given place *can* select. The instance graph can narrow the set of addressees by the actual static binding of ports, references and interfaces. An event edge expresses a synchronous call of a handler; a change of a `Tasks` flag is another relation than a direct call of a method. The resulting graph is useful both for checking recursion and for display in a development tool. If the result is confusing, compare `DependencyBuilder.cs` with the tests `DependencyGraphTests.cs` and `UnboundReferenceRecursionTests.cs`; do not rely just on the similarity of the diagram to an ordinary object graph.

### Names that look the same

Takt preserves letter case. IEC import has its own comparer that folds the case of ASCII letters; it neither renames Takt symbols nor follows the rules of the current locale. Besides the import, there is another boundary: the xPRO assembler does not distinguish letter case, so the backend must map different Takt names to target names that do not collide. These two checks have different purposes.

### Where to make a change

| Question | Decided by |
| --- | --- |
| Can the notation be parsed at all? | `Takt.g4`, `AstBuilder` |
| Which symbol does a name denote? | `SemanticAnalyzer.Lookup.cs`, `IecScope.cs` |
| Is it possible to read a value, assign it or pass it by reference? | `SemanticAnalyzer.Expressions.cs`, `SemanticAnalyzer.Statements.cs`, `TypeRules.cs` |
| What is a port bound to and when is the initial state written? | `SemanticAnalyzer.Initializers.cs`, then `IrLowering.cs` and the [generation of processes](/implementace-procesu/) |
| Has the depth been exceeded, or has recursion arisen? | `Analysis/`, `CheckCalls()`, the limits in the [memory model](/pamet-a-platformy/) |

In tests, it is good to distinguish a valid program from a notation that expects a particular code and position. A nonzero return code alone is not enough for a negative example. The codes and explanations are in the [diagnostics](/diagnostika-taktu/).
