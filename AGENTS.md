# Rules for the whole repository

Takt is a language and a set of tools for Tecomat Foxtrot PLCs. The [README](README.md) has a map of the repository, [docs](docs/README.md) has the documentation for developers. Before a change, read the part that applies:

- [architecture](docs/developers/architecture.md) before you change an interface between components,
- [semantics](docs/developers/semantics.md) before you change the behaviour of the language,
- [platform](docs/developers/platform.md) before you change the generated code or the work with Mosaic,
- [open points](docs/developers/open-points.md) before you call something a bug or call it finished.

## Principles

- An incorrect program must not compile. The compiler rejects a form that the backend cannot handle safely with TK9001.
- Do not change the semantics of the language, diagnostic codes or file formats in passing. Propose the change and wait for the decision of the project owner.
- Record a decision with its reason in [design-decisions.md](TaktCompiler/docs/design-decisions.md). D numbers never change and are never used again.
- The output of the compiler is deterministic. It does not depend on the path, the time or the language of the computer.
- Generate xPRO only by the verified [conventions](TaktCompiler/docs/xpro-backend-plan.md). Measure new behaviour first.
- The build, the gate and the upload of a program must not need Python or Node.js.
- Do not change the expected result of a test or the specification to hide a bug.

## Build and tests

```powershell
dotnet build TaktCompiler\Takt.slnx
dotnet test TaktCompiler\Takt.slnx
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify.ps1
```

`verify.ps1` is the common check without Mosaic and a PLC. A `SKIP` line is not a success. It needs the complete setup of the environment. [Development](docs/developers/development.md) describes the prerequisites, the simulators and how to renew the reference outputs. Always say at the end what did not run.

## Real PLCs and installations of others

- Do not upload to a real PLC, write to it or restart it without explicit consent that names the device. The same holds for a live Home Assistant.
- Tests use `127.0.0.1`. Only `TAKT_TEST_PLC` passes the address of a dedicated PLC; do not write it into files.
- Only the user changes `plc.allowedTargets`, `hooks.allowedRoots` and `mcp.allowedRoots`.
- The installed Bridge uses `TaktAutomation\out\publish` directly. Publish there only on purpose.
- Files made by Teco (`.mlb` from an installation, schemas, project templates), passwords, addresses of homes and personal data do not belong in the repository.

## Line endings and encoding

The repository stores files byte for byte (`* -text` in `.gitattributes`); Git converts nothing for you.

- Write Mosaic sources `*.st`, `*.ST`, `*.mos`, `*.mak` **with CRLF**, new ones too.
  Mosaic compiles a `.st` file with LF only as an empty one. Tools write LF by default,
  so check the line endings after you create a file (for example `git ls-files --eol`, column `w/`).
- Keep the line endings of an existing file; some files are mixed.
  Do not rewrite a whole file to another style because of a small edit.
- UTF-8 files that Mosaic reads (including `.takt` in Mosaic projects) must start with a BOM.
- Some files are in Windows-1250 (for example `*.mlb`, the configuration of IOConfigurator);
  do not read or write them as UTF-8.
- After an edit by a script, check that `git diff --numstat` matches the real change.

## Compatibility

- An older `.taktproj` project must still compile. Describe an incompatible change in the [CHANGELOG](TaktCompiler/tools/dist/CHANGELOG.md) together with how to convert a project.
- Change a format that another component reads on all sides at once. If an old client would misread it, raise the version of the format.
- Home Assistant entity identifiers and web identifiers are permanent.
- Do not rename `TaktCompiler/docs/xpro-backend-plan.md`; every generated file refers to it.

## Documentation and languages

- A rule has one place, everything else refers to it. The text describes the current state, not the course of the work.
- English is the primary language: documentation for developers, comments in the code, diagnostics and source texts of the tools. Czech is a translation and exists for the handbook, the user interfaces and the README files for users (`README.cs.md` or a section in the same file).
- Edit the handbook by the [instructions for authors](docs-web/AGENTS.md). A change of the language or a tool belongs in the same commit as the change of the handbook, in all languages the handbook has. Technical names, examples and diagnostics must be the same in all versions.
- Add to a claim about behaviour on a PLC where it was verified.

## Releasing components

Each component has its own version. Raise only those that changed and record the change in the CHANGELOG. The [procedure](docs/developers/development.md#release) publishes nothing outside the computer; the owner does the publishing.
