# Distribution

What is released, how it is numbered and what must hold before publishing. No packages are published yet. The obstacles are in the [open points](open-points.md#publishing-obstacles).

## Packages

Each package is released separately. It contains the licence, a README with installation, update and removal, and third-party notices if it has any.

| Package | File | For whom | Source of the version |
| --- | --- | --- | --- |
| `compiler` | `takt-<version>-win-x64.zip`: `takt.exe`, examples, the offline handbook in both languages | everyone who writes in Takt | the parameter `-TaktVersion` |
| `mosaic` | `takt-automation-<version>-win-x64.zip`: `TaktAutomation.exe` and `TaktBridge.dll` | compilation of `.takt` directly in Mosaic, automation | `TaktAutomation.csproj`, the plugin has its own number in `TaktBridge.rc` |
| `vscode` | `takt-workbench-<version>.vsix` | editor | `package.json` of the extension |
| `designer` | `takt-web-designer-<version>-win-x64.zip` with its own `esbuild` | design of a web for the PLC | `TaktWeb/designer/package.json` |
| `homeassistant` | `takt-homeassistant-<version>.zip` | Home Assistant | `manifest.json` of the integration |
| `handbook` | `takt-handbook-pdf.zip`: the handbook as a PDF in English and Czech | printing | belongs to the compiler from the same commit |

TaktAutomation and Bridge are in one package on purpose, because they talk by a protocol that changes on both sides at once. The web runtime has no package of its own: it is inside `takt.exe` and the Designer.

**Not released:** `testing`, `TaktFuzz`, tests, `TaktHA/tools`, the test hook `m1tool` and the Bridge variant `EmptyHashList`. They serve only development and have no stable interface. The web handbook is deployed as a web, not as a package.

## Build and check

The prerequisites are in [development](development.md#environment). The compiler also needs the libraries from Mosaic 2026.1, because it tries to compile all bundled examples. The PDF needs Chrome or Edge.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File packaging\Make-Packages.ps1 -TaktVersion <version>
```

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File packaging\Test-Packages.ps1
```

[Make-Packages.ps1](../../packaging/Make-Packages.ps1) saves the packages and `SHA256SUMS.txt` to `out\packages`. The option `-Only compiler,vscode` builds only the chosen ones. It installs nothing and does not change `TaktAutomation\out\publish`, from which the installed Bridge may run. Only a clean tree is used for a release, otherwise the script warns. Empty `out\packages` before a release so that no older versions stay in it.

[Test-Packages.ps1](../../packaging/Test-Packages.ps1) unpacks the packages to a temporary folder and verifies:

| Area | Check |
| --- | --- |
| Contents | required files and licences, no files made by Teco, debug symbols, logs or paths from this computer, checksums |
| Compiler | a run without .NET installed, compilation of an example, rejection of an incorrect program |
| TaktAutomation | installation, update and removal of Bridge in a substitute folder, rejection of an unknown Mosaic |
| VS Code | installation of the extension into a temporary profile |
| Web Designer | a start outside the repository, server pages, packing of a web |
| Home Assistant | loading of the integration from an empty configuration folder; needs `TaktHA\.venv` |

The check does not replace an installation into a real Mosaic, a run in a PLC or a trial on a computer without development tools.

## Versioning

- Each component has its own version `major.minor.patch`. Only a component that changed since its last release is raised.
- Until version 1.0 an incompatible change raises the middle number, other changes the last one. The [CHANGELOG](../../CHANGELOG.md) says what is incompatible, together with how to convert.
- A number that was released is not used again. A compiler package built without `-TaktVersion` has the number `0.4.0-dev` and is not meant for a release.
- A build of the compiler from the sources without a package reports `1.0.0` and the commit. It is the default value of .NET, not a release.
- The versions of the language (`0.3-draft`), of the export catalog, of the command protocol and the `schemaVersion` of configurations are separate. They are raised by the rules in [architecture](architecture.md#interfaces-that-must-stay-in-step).
- Recommended Git tags: `takt-v0.4.0`, `takt-automation-v0.9.0`, `takt-workbench-v0.1.0`, `web-designer-v0.1.0`, `takt-homeassistant-v0.9.0`.
- The version of the compiler is in the header of `.mos`. A new version therefore changes `TaktRevision`, and the program, the web and the catalog must be uploaded together.

## Compatibility of components

| Pair | Rule | What happens on a mismatch |
| --- | --- | --- |
| TaktAutomation and Bridge | only from one package | the command ends with an error and does nothing |
| Bridge and Mosaic | Mosaic versions whose hash Bridge knows | the installer rejects an unknown version |
| compiler and TaktAutomation | the check after a build and the allowed folders need the TaktAutomation of the same release | the build in Mosaic ends with an error |
| Takt Workbench and compiler | the extension may be newer or older | some hints are missing, the compiler gives the diagnostics |
| Takt Workbench and TaktAutomation | the extension checks the version of TaktAutomation | an older one than it needs is reported and only browsing and editing work |
| Home Assistant and compiler | the integration must know the version of the catalog, the current one is 3 | the integration rejects the catalog, the entities are unavailable |
| Web Designer and compiler | from the same commit | a web packed by the Designer can differ from the web from a build; an older compiler packs a web with `"language": "en"` in Czech, an older Designer reports the key as not allowed |
| web page and program in the PLC | from one build | the page writes nothing |

Order when you update the whole set: the Home Assistant integration, TaktAutomation with Bridge, the compiler, the VS Code extension and the Designer, and finally a new build and upload of the program.

## Licence of Takt

The project is under the Apache License 2.0 with an exception for generated programs and examples ([D-123](../../TaktCompiler/docs/design-decisions.md#d-123-licence-and-publisher)). Three files in the root of the repository are the only source; the build scripts copy them to every package and `Test-Packages.ps1` compares them:

| File | Contents |
| --- | --- |
| [LICENSE](../../LICENSE) | the unchanged text of the Apache License 2.0 |
| [LICENSE-EXCEPTION.md](../../LICENSE-EXCEPTION.md) | the permission to use and distribute generated output, the examples and the samples in the handbook under any terms |
| [NOTICE](../../NOTICE) | the copyright and the terms of the .NET runtime in `takt.exe` |

The publisher of the VS Code extension and the vendor in the properties of the programs is Takt, with the identifier `takt-lang`.

## Third-party parts

The source is what really gets into the package, not only the direct dependencies.

| Package | Part | Licence | Terms and state |
| --- | --- | --- | --- |
| `compiler` | .NET 10 runtime | `coreclr` on Windows [.NET Library License](https://github.com/dotnet/core/blob/main/license-information-windows.md), the others MIT | May be distributed as part of a program, but the recipient must accept equally strict terms for this part and it cannot be put under a licence that requires publishing the sources. The texts are included and `NOTICE` states the terms. |
| `compiler` | ANTLR 4 runtime | BSD-3-Clause | text included |
| `mosaic` | NuGet libraries (StreamJsonRpc, MessagePack, MCP SDK and their dependencies) | MIT, Apache-2.0 | `Make-Packages.ps1` creates the list and the texts from the packages really used. An unknown licence stops the build. |
| `mosaic` | static Visual C++ runtime code in `TaktBridge.dll` | Visual Studio terms | may be distributed as part of a program |
| `mosaic` | the Mosaic COM interfaces used by `TaktBridge.dll` (the sources do not contain their declarations) | **undetermined** | **an obstacle to publishing** the package; for the sources see the [open points](open-points.md) |
| `vscode` | ELK.js | EPL-2.0 | an unchanged file, the text and a link to the sources included |
| `designer` | esbuild and Go in it | MIT, BSD-3-Clause | texts included |
| `homeassistant` | parts of the EPSNET protocol from `ocervinka/ha-epsnet` | MIT | text included |
| `handbook`, web | the fonts Inter and JetBrains Mono | OFL-1.1 | text included |
| web | Astro, Starlight, Expressive Code, Pagefind | MIT | the build of the web creates `licenses/THIRD-PARTY-NOTICES.txt` |

The ANTLR generator, test libraries, `railroad-diagrams` (CC0) and Home Assistant are used only in development and are not distributed. Mosaic files, its `.mlb` libraries and project templates are never distributed. The `.tdd` and `.tod` files in example 08 are our own reduced substitutes.

The weather forecast widget reads [Open-Meteo](https://open-meteo.com/en/terms) at run time. Free access is only for non-commercial use and the data require an attribution.
