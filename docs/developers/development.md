# Development

## Environment

Development takes place on Windows. The compiler alone can be built and tested without Mosaic and without a PLC.

| What | What for |
| --- | --- |
| .NET SDK 10 ([global.json](../../TaktCompiler/global.json) sets the version) | compiler, TaktAutomation |
| Java 11 or newer in `JAVA_HOME` or `PATH` | generating the parser |
| Node.js 22.23.4 or newer and npm 10 or newer | VS Code extensions, web, handbook |
| Visual Studio 2022 or 18 with C++ for x86 and the Windows SDK | TaktBridge, the test hook |
| Python 3; for TaktHA the version that the current Home Assistant requires, 3.14.2 or newer for 2026.12 | tests in the simulator, TaktFuzz, TaktHA |
| PowerShell 7 (`pwsh`) | one test of TaktHA, preparing a working copy in `testing`; without it the test is skipped |
| Mosaic 2026.1 | compilation to machine code, the simulators and the build of TaktBridge |

Setup of a fresh clone:

```powershell
npm ci
npm ci --prefix docs-web
dotnet build TaktCompiler\Takt.slnx
python -m venv TaktHA\.venv
TaktHA\.venv\Scripts\python -m pip install homeassistant
```

Only the tests of the integration and `verify.ps1` need the last two commands. The first build downloads packages and the ANTLR jar, later ones run without a network.

Windows PowerShell does not run scripts until they are allowed. That is why the commands here use `-ExecutionPolicy Bypass`, which holds only for the process they start. Before you start a script directly (`.\name.ps1`), allow it in the open window:

```powershell
Set-ExecutionPolicy -Scope Process Bypass -Force
```

## What to run when

| Change | Check |
| --- | --- |
| compiler | `dotnet test TaktCompiler\Takt.slnx` |
| generated code | also a run of the affected programs in a simulator |
| TaktAutomation, TaktBridge | their tests by the [description](takt-automation.md) and `TaktBridge\build.cmd` |
| VS Code extensions | `npm test`, before a release `npm run test:host` |
| web | `node --test TaktWeb\runtime\plc-provider.test.js`, `node TaktWeb\designer\test-core.mjs` |
| handbook | in `docs-web` `npm run check:examples` and `npm run build` |
| anything before a merge | `powershell -NoProfile -ExecutionPolicy Bypass -File .\verify.ps1` |

[verify.ps1](../../verify.ps1) installs nothing, uploads nothing and does not need a PLC. It restores the .NET packages by itself and downloads those that are missing. But it needs the whole setup above and Visual Studio with C++; without them it ends with an error. A `SKIP` line does not mean success: verify the skipped part separately or state it as not verified.

### Reference outputs

`tests/Takt.Tests/Golden` contains outputs that passed the simulator. After an intentional change:

```powershell
$env:TAKT_UPDATE_GOLDEN = '1'; dotnet test TaktCompiler\tests\Takt.Tests; Remove-Item Env:TAKT_UPDATE_GOLDEN
```

Every difference has to be read and explained. A difference in `.mos` means a different program in the PLC and a new run in a simulator.

### Simulators

```powershell
cd TaktCompiler
.\tests\Integration\Run-All.ps1 -Programs Toggle,Bits -Mode Run
```

The run uses only `127.0.0.1` and for F2 it starts a new simulator each time. [testing](../../testing/README.md) describes where to get the templates for K and L, [MosaicL and the simulators](../../TaktCompiler/docs/mosaicl-and-simulator.md) the manual procedure.

- Read related values with one request (`get_many`), otherwise they can come from different cycles.
- Classify a failure first: the compiler, the test or the environment. A test is not edited just to pass.
- After a fix of the compiler repeat the unit tests and all affected programs.

**A real PLC** is used only with the consent of its owner and on a dedicated device. The variable `TAKT_TEST_PLC` passes the address; no test has it filled in.

### When something is verified

The state `Verified` in the [catalog of constructs](../../TaktCompiler/docs/language-constructs/README.md) requires all of the following:

1. A concrete check of a running test covers each described rule; using the construct is not enough.
2. The checks passed on the verified commit and the entry names the target.
3. Unit tests are enough only for rules that act at compile time.

“Implemented” therefore does not say that the behaviour on a PLC was tried. What remains is in the [open points](open-points.md).

## A new language construct

1. **Decision.** Describe the meaning and the edge cases exactly and record them among the [decisions](../../TaktCompiler/docs/design-decisions.md). If the construct needs new xPRO behaviour, verify that by an experiment first (see below).
2. **Grammar.** `Takt.g4`, and in parallel `Takt.ebnf`, from which the diagrams are made. A limit that can be expressed in the semantics does not belong in the grammar: the diagnostic then shows the exact place.
3. **AST.** `Ast/Nodes.cs`, `AstBuilder`, `AstPrinter`.
4. **Semantics.** `Binding/SemanticAnalyzer.*`. The bound tree must carry everything the next phase needs.
5. **IR.** Preferably existing nodes. A new node has to be added to `XProEmitter.Walk.cs`, `Depth` and `AddressDepth`, otherwise a use is lost or the stack overflows.
6. **Emitter.** Only by the [xPRO conventions](../../TaktCompiler/docs/xpro-backend-plan.md).
7. **Tests.** Syntax, each diagnostic with its code, line and column, a reference output and a program in `tests/verify` with the run-time test `tests/Integration/test_<name>.py`.
8. **Editor.** The grammar in `TaktWorkbench/syntaxes`, for built-in members the catalog `BuiltinMembers`.
9. **Documentation.** The handbook in all languages it has, the catalog of constructs, the CHANGELOG. State what really ran.
10. **TaktFuzz.** The reference model and the generator, or an entry among the uncovered areas.

### An experiment with xPRO

First compile the smallest equivalent in ST and read what the ST compiler creates. If there is no equivalent, write xPRO by hand by [X9](../../TaktCompiler/tests/Integration/probes/X9-link-call-storage/README.md) and run it on F2 and K. The result belongs in [platform](platform.md) with the extent of its validity, the source in `tests/Integration/probes`.

## A new diagnostic

1. A descriptor in `SemanticErrors.cs` (or at the phase it belongs to) with the next free code in the range by [D-014](../../TaktCompiler/docs/design-decisions.md#d-014-diagnostics). Codes do not change and are not used again.
2. An English text that says what is wrong and what to do about it. The position points to the narrowest place.
3. A test with the code and the position.
4. A row in [diagnostics.md](../../TaktCompiler/docs/diagnostics.md) and an explanation in the handbook catalog. Without it the build of the handbook ends with an error.

## Rules for code

- In C# warnings are errors and development dependencies are limited to ANTLR and packages the project already uses.
- Takt names are compared ordinally, IEC names through `IecNameComparer`. Never by the culture of the environment.
- Output is ordered by the source or ordinally, numbers are formatted invariantly.
- The build, the gate and the upload must not need Python or Node. Those belong only in tests, the web and the handbook.
- Comments in the code are in English and refer to a D decision where a solution is surprising.
- After a change of `TaktWeb/runtime` run `node TaktWeb\runtime\build-runtime.mjs`.

## Documentation

- One rule has one place. The [overview](semantics.md) says which.
- Carry a change of an English handbook chapter over to Czech and confirm the translation ([procedure](../../docs-web/README.md#languages)), otherwise the build ends with an error.
- Texts for users are in `docs-web` by the [instructions for authors](../../docs-web/AGENTS.md). Technical texts are in this folder and in `TaktCompiler/docs`, in English only.
- Write the current state and the reason, not the course of the work. Git and the CHANGELOG hold the history.
- A claim that is not verified is marked so and gets a row in the [open points](open-points.md). A closed point is deleted and its result goes where it belongs.

## Release

The project owner releases. Preparation:

1. Go through the publishing obstacles in the [open points](open-points.md#publishing-obstacles).
2. Run `verify.ps1 -Browser`, the simulator tests for F2 and for K, `npm run test:host`.
3. Raise the version only for components that changed ([rules](distribution.md#versioning)) and add to the [CHANGELOG](../../CHANGELOG.md).
4. Build and check the packages by [distribution](distribution.md#build-and-check).

The compiler version is in the header of `.mos`, so a new version also changes the `TaktRevision` of the same program.

For your own Mosaic, TaktAutomation and Bridge can also be built without a package: `TaktBridge\build.cmd` and then `TaktAutomation\Publish.ps1`.

**Mind `out\publish`:** the installed Bridge starts the host directly from there. Publishing therefore changes Mosaic on this computer at once.
