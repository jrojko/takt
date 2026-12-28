# TaktCompiler

The Takt compiler for Tecomat Foxtrot. The frontend in C# loads projects and decides the meaning of declarations and expressions. The backend generates xPRO and helper ST, which Mosaic compiles. The [VS Code extension](../TaktWorkbench/README.md) uses the same compiler.

| I need | Where to start |
| --- | --- |
| To learn the language or check a notation | [Web handbook](https://takt.rojko.cz/) · [sources and build](../docs-web/README.md) |
| To find the grammar and the real behaviour | [Takt.g4](Takt.g4) generates the parser; [Takt.ebnf](Takt.ebnf) describes the structure. The [language reference](../docs-web/src/content/docs/reference) decides the meaning; the [catalog](docs/language-constructs/README.md) has the state and the reasons of individual constructs. |
| To change the compiler | [Architecture](../docs/developers/architecture.md) · [development procedures](../docs/developers/development.md) · [reasons of decisions](docs/design-decisions.md) · [xPRO conventions](docs/xpro-backend-plan.md) |
| To compile an example and verify it on a target | [Overview of examples](../examples/automation/README.md) · [Mosaic and the simulators F2, K and L](docs/mosaicl-and-simulator.md) |
| To connect the Web Designer and Home Assistant | [Contract definitions](docs/takt-contract-specification.md) · [outputs and format of the catalog](docs/export-catalog.md) |
| To build the distribution package | [Make-Dist.ps1](tools/Make-Dist.ps1) · [contents of the package](tools/dist/README.md) · [changes of versions](tools/dist/CHANGELOG.md) |

The main handbook has [one source in Markdown](../docs-web/src/content/docs/cs). The [compiler package](tools/dist/README.md) contains its offline edition with the start page `handbook/README.md`. [docs](docs) has the technical background for development.

## Build and check

You need .NET SDK 10 and Java 11 or newer to generate the ANTLR parser. Run the commands from this folder:

```powershell
dotnet build Takt.slnx
dotnet test Takt.slnx --filter "FullyQualifiedName!~Mosaic_simulator_integration"
dotnet run --project src\Takt.Cli -- dump-ast ..\examples\handbook\FirstCycle.takt
```

On Windows [build.bat](build.bat) builds the compiler to src/Takt.Cli/bin/Debug/net10.0/takt.exe. Ordinary unit tests do not need a PLC. Integration runs may need Mosaic and the tools or templates described in the [guide to the simulators](docs/mosaicl-and-simulator.md).

[BuiltinMembers.cs](src/Takt.Compiler/Builtins/BuiltinMembers.cs) maintains the built-in members of types. The command takt builtin-members returns the catalog as JSON; takt editor-members uses it for completion in VS Code.
