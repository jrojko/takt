# Changes

An overview of the whole repository. Each component has its own version ([rules](docs/developers/distribution.md#versioning)). The sources are public, no packages have been released yet.

## In preparation: the first public release

| Component | Prepared version |
| --- | --- |
| Compiler `takt` | 0.4.0 ([changes](TaktCompiler/tools/dist/CHANGELOG.md)) |
| TaktAutomation / TaktBridge | 0.9.0 / 0.8.1 |
| Takt Workbench (VS Code) | 0.1.0 ([changes](TaktWorkbench/CHANGELOG.md)) |
| Web Designer | 0.1.0 |
| Takt integration for Home Assistant | 0.9.0 |

- **Compiler:** the Takt language for Foxtrot 2, CP-1000 and CP-1001, source files for Mosaic, a common export of values and commands for the web and Home Assistant.
- **TaktAutomation and TaktBridge:** compilation of `.takt` directly in Mosaic, a check after the build, simulators, upload to an allowed PLC, its HALT and RUN, control from the command line and over MCP. They support Mosaic 2026.1(3).
- **Takt Workbench:** one extension for VS Code for Mosaic projects, Structured Text, xPRO and Takt.
- **Web Designer:** design, packaging and upload of web pages for the PLC, in English and Czech.
- **Takt for Home Assistant:** entities by the catalog that the compiler creates and the integration downloads from the PLC, direct writes of common commands.
- **Handbook** in English and Czech, on the web, offline and as a PDF.
- **Licence:** the [Apache License 2.0](LICENSE) with an [exception for generated programs and examples](LICENSE-EXCEPTION.md). The .NET runtime in `takt.exe` has its own terms ([NOTICE](NOTICE)). Takt is used [at your own risk](README.md#use-at-your-own-risk); Teco has nothing to do with it and gives no support for it.
- **Build from the sources:** TaktBridge and the packages need an installed Mosaic 2026.1, because the build reads the declarations of its interfaces from it. The compiler does not need it.
