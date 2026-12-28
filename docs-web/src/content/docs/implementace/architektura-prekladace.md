---
title: Compiler architecture
slug: architektura-prekladace
description: Inputs, intermediate results and the boundaries of the individual layers of the compiler.
sidebar: { order: 10 }
grammars: [compilationUnit]
related: [formalni-gramatika, vazba-a-typova-kontrola, generovani-xpro, integrace-mosaicu]
sources: [docs/developers/architecture.md, docs/developers/development.md, TaktCompiler/docs/xpro-backend-plan.md, TaktCompiler/src/Takt.Syntax/SyntaxParser.cs, TaktCompiler/src/Takt.Compiler/Compilation.cs, TaktCompiler/src/Takt.Compiler/IR/IrLowering.cs, TaktCompiler/src/Takt.Backend.XPro/XProBackend.cs, TaktCompiler/src/Takt.Cli/Program.cs, TaktCompiler/tests/Takt.Tests/CodeGen/CodeGenTests.cs]
---

When compilation fails, first find out in which layer. On a small program, you can look step by step at the syntax tree, the result of type checking, the intermediate representation and the generated xPRO.

```sh
takt dump-ast Sample.takt
takt check Sample.takt
takt dump-ir Sample.takt
takt build Sample.takt --target F2 -o out
```

The file `Sample.takt` is in the chapter [xPRO generation](/generovani-xpro/), including the actual outputs.

## Five projects, five responsibilities

| Project | Accepts | Returns or creates |
| --- | --- | --- |
| `Takt.Syntax` | Text and a set of preprocessor symbols | An immutable AST with positions, and diagnostics. The internal ANTLR tree does not cross the boundary of the layer. |
| `Takt.Interop.Mosaic` | The project, `.mlb` libraries, ST, catalogs and the I/O configuration | Sources, a catalog of IEC symbols and information about the Mosaic project. |
| `Takt.Compiler` | The AST, the IEC catalog and the target options | Symbols, types, bound bodies (bound tree), a dependency graph, a process plan and IR. |
| `Takt.Backend.XPro` | IR and the emission settings | xPRO text and, where applicable, declarations, ST adapters, a PUBLIC mirror and a layout manifest. |
| `Takt.Cli` | Command arguments or a request of the editor or Mosaic | Joins the phases, prints diagnostics and writes the outputs in the requested format. |

`Compilation.FromSources` calls the preprocessor and the parser for the individual files. A syntax error in any file stops the analysis of the whole program, so that missing declarations do not give rise to misleading semantic errors. A successful AST does not mean a type-correct program. A successful `check`, in turn, does not mean that the given construct passes the backend or the following compilation in Mosaic. Neither `build` nor `check` uploads anything to a PLC.

### What gets into IR

The semantic layer distinguishes a type, a value and a writable place. It disambiguates symbols, records conversions and assigns arguments to parameters. Lowering represents a body as statements, labels and jumps; `IrPlace` denotes a place, `IrExpr` an expression. Later phases no longer have to guess which identifier or call variant the source referred to.

For example, a conditional expression can be expressed by jumps and a temporary value. The opposite branch is thus not entered at run time. In a call, on the other hand, exactly what has to survive the evaluation of the following arguments is stored. For more detail see [binding and type checking](/vazba-a-typova-kontrola/) and [xPRO generation](/generovani-xpro/).

### How to verify decisions

| Level | What it proves | Where to look |
| --- | --- | --- |
| Lexical and syntax tests | Tokens, available alternatives, exactness of positions, the shape of the AST | `tests/Takt.Tests/Syntax/` |
| Semantic tests | A type result or a particular diagnostic, name binding and the dependency graph | `tests/Takt.Tests/Semantics/` |
| Import and CLI tests | Inputs from Mosaic, the command interface and the project format | `tests/Takt.Tests/Interop/`, `tests/Takt.Tests/Cli/` |
| IR and xPRO regressions | The intended choice of instructions and the match of generated files with the reference outputs | `tests/Takt.Tests/CodeGen/`, `tests/Takt.Tests/Golden/` |
| Integration on the target | Only here, passing the build in Mosaic and the behavior in a simulator or PLC | Targeted verification projects in `TaktCompiler/tests/verify/` |

The compiler build uses .NET 10 and, for generating the parser, Java; the particular SDK version is prescribed by `global.json`. The usual start in `TaktCompiler/` is `dotnet build Takt.slnx` and `dotnet test tests/Takt.Tests`. For more detail see [optimization and verification](/optimalizace-a-overeni/) and [helper run-time code](/behove-pomocne-rutiny/). Golden outputs are not updated to make an unexpected difference disappear. First it has to be explained whether the representation, the order of evaluation or the ABI has changed.

## Where to look for the cause

- `src/Takt.Syntax/SyntaxParser.cs` and the [formal grammar](/formalni-gramatika/): an error before the AST is created.
- `src/Takt.Compiler/Compilation.cs` and `src/Takt.Compiler/Binding/`: a valid form with an invalid meaning.
- `src/Takt.Compiler/IR/IrLowering.cs` and `src/Takt.Backend.XPro/XProBackend.cs`: a difference between checking and generating.
- `docs/design-decisions.md`: valid decisions and their reasons.

References to the source in this part use paths inside the project repository. To work with them, open a checkout of the revision given in the handbook. The conventions of the generated code are described in `docs/xpro-backend-plan.md`, the procedure for a new construct in `docs/developers/development.md` in the root of the repository.
