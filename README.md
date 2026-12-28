# Takt

[Česky](README.cs.md)

**Documentation:** <https://takt.rojko.cz/> ([in Czech](https://takt.rojko.cz/cs/))

Takt is a programming language for **Tecomat Foxtrot** PLCs with a syntax close to C#. You compose a program from components with state, ports and methods, and you decide what runs in the PLC cycle.

```csharp
type Toggle
{
    in  bool button;
    out bool lamp;

    void Takt()
    {
        if (rising(button))
            lamp = !lamp;
    }
}
```

The `takt` compiler creates source files for **Mosaic**, the development environment made by Teco. Mosaic compiles them to machine code and uploads them to the PLC, so Takt complements Mosaic and does not replace it. Both languages can be combined in one project: Takt uses libraries and blocks in Structured Text, and ST can use types from Takt.

Besides the compiler there is an extension for VS Code, a plugin for Mosaic, an editor of web pages for the PLC and an integration for Home Assistant.

> **Status:** the first public release is being prepared. No packages are available yet. Only the CP-1001 has been tried as a real PLC, the other series in a simulator. For the exact state see [compatibility](docs-web/src/content/docs/zacatek/kompatibilita.md).

## Use at your own risk

- **Teco has nothing to do with this project.** Takt is an independent project and not a product of Teco a. s. Teco has not reviewed or approved it, is not responsible for it and does not provide support for it. Please do not contact Teco about problems with Takt.
- **The author gives no warranty either.** Takt is provided as is. To the extent permitted by law, the author is not liable for any damage caused by its use, including damage to equipment or property and loss of data, and is not obliged to provide support, fixes or further versions.
- **You are responsible for what runs in your PLC.** A PLC controls real equipment. Check and test each program before you upload it, and do not rely on Takt where a fault could endanger people or property.

The binding wording is in sections 7 and 8 of the [licence](LICENSE).

## What you need

- 64-bit Windows,
- [Mosaic 2026.1](https://www.tecomat.com/) with its own licence from Teco,
- a Foxtrot 2, CP-1000 or CP-1001 PLC; the simulator in Mosaic is enough to start,
- to build from source, .NET SDK 10 and Java 11 or newer.

## First project

```powershell
dotnet build TaktCompiler\Takt.slnx
```

```powershell
TaktCompiler\src\Takt.Cli\bin\Debug\net10.0\takt.exe build examples\01-toggle\Toggle.taktproj
```

This creates `examples\01-toggle\out\Toggle.mos`, which you add to a Mosaic project. The whole way to a running simulator is in [First project and build](docs-web/src/content/docs/navody/prvni-projekt.md). Add the other tools as described in [Installing the tools](docs-web/src/content/docs/navody/instalace-nastroju.md).

**Handbook:** <https://takt.rojko.cz/> has guides, the language reference and explanations of all diagnostics; its sources are in [docs-web](docs-web/src/content/docs). The compiler package includes it for offline reading.

## Contents of the repository

| Folder | Contents |
| --- | --- |
| [TaktCompiler](TaktCompiler/README.md) | the `takt` compiler, grammar, libraries, technical documentation and tests |
| [examples](examples/README.md) | examples from the first program to a web and Home Assistant |
| [docs-web](docs-web/README.md) | sources of the English and Czech handbook |
| [TaktWorkbench](TaktWorkbench/README.md) | the VS Code extension for Mosaic projects and Takt |
| [TaktBridge](TaktBridge/README.md) | the plugin for Mosaic |
| [TaktAutomation](TaktAutomation/README.md) | control of Mosaic from the command line and over MCP |
| [TaktWeb](TaktWeb/docs/README.md) | Web Designer and the browser runtime |
| [TaktHA](TaktHA/README.md) | the integration for Home Assistant |
| [TaktFuzz](TaktFuzz/README.md), [testing](testing/README.md) | development and test tools, not released |

[Contributing](CONTRIBUTING.md) · [Changes](CHANGELOG.md) · [Developer documentation](docs/README.md)

## Licence

Takt is under the [Apache License 2.0](LICENSE). Programs that you create with Takt are yours: the [exception for generated programs and examples](LICENSE-EXCEPTION.md) lets you use and distribute them under any terms, with the parts of Takt inserted by the compiler and with code copied from the examples and the handbook. The released `takt.exe` also contains the .NET runtime of Microsoft under its own terms ([NOTICE](NOTICE)). Third-party components and their licences are listed in [distribution](docs/developers/distribution.md#third-party-parts).
