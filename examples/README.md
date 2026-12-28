# Takt examples

| What I want to try | Where to start |
| --- | --- |
| A first program, a particular construct or a comparison with ST | [handbook](handbook): the sources of the web handbook, including the [first cycle](handbook/FirstCycle.taktproj) and [lighting control](handbook/house-lighting/README.md). |
| Self-contained learning projects of the distribution package | [01–09](01-toggle/README.md): a toggle switch, a timer, groups, arrays, Public and HA, web views, Takt with ST, I/O import and a library for ST. The examples with Public and WebView show a different interface than the new contracts. |
| The smallest current demo of contracts from the web and HA | [ContractDemo](contracts/README.md): a small example for checking the new contract and its deployment on the L series. |
| Open a simulated house in the Designer and run it with HA | [CP1001House](CP1001House/README.md): a dashboard, pages, lights, blinds, thermostats and measurements. No physical I/O. |
| Building Takt directly in Mosaic and exporting a library | [Project1Takt](CP1001Projects/Project1Takt/README.md) and [Project1TaktLib](CP1001Projects/Project1TaktLib/README.md). |
| Working in VS Code with a simulator | [vscode](vscode/README.md): a build, an upload and a run from the editor. |
| Find the input of a regression test | [TaktCompiler/tests/verify](../TaktCompiler/tests/verify) contains the test projects. [ExportPilot](CP1001Projects/ExportPilot/README.md) covers the older export. |

**npm run check:examples** in [docs-web](../docs-web/README.md) checks that the handbook examples compile. Changes of run-time behavior belong to integration tests. Do not move an example used by a test without changing the test as well.

The examples are in English. The [Czech handbook](../docs-web/src/content/docs/index.md) explains the same programs in Czech.

You may copy the examples into your project and distribute them under any terms, without mentioning Takt ([exception](../LICENSE-EXCEPTION.md)).
