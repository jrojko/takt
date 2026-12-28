# 09 – Takt as a library for an ST program

The main program is written in ST and runs in a task of the configuration of the Mosaic project. The Takt project has no `program`, only types
marked `[IecExport]` – it is a **library** (D-057). The ST program uses them as ordinary function blocks.

| File | Contents |
|---|---|
| `Library.takt` | the exported types `EdgeCounter` and `Blinker`, the free function `Lib.Clamp`, globals |
| `Library_user.st` | the ST program `prgUser` with instances of `EdgeCounter` and `Blinker` |
| `Library_config.st` | the task configuration: the task `FreeWheeling` runs `prgUser` |
| `Library.taktproj` | a project without `"iecPrograms"` (the task configuration controls the cycle) |

## Build

```powershell
takt build Library.taktproj
```

Output in `out\` in the order for the project (`Library.files`):

1. `Library.public.st` – the mirror of the published global `Lib.published`,
2. `Library.decl.mos` – declarations (globals, parameter blocks),
3. `Library.iec.st` – the **ST declarations of the function blocks** `EdgeCounter` and `Blinker` (the body in `{ASM}`),
4. `Library_user.st`, `Library_config.st` – copies of the ST sources,
5. `Library.mos` – xPRO: the methods and **only `P 58`** with the initial values of globals. **`P 0` is not generated** – the task
   configuration controls the cycle.

In a real Mosaic project, put `.public.st`, `.decl.mos` and `.iec.st` before the ST files that use the exported types,
and `.mos` after them. The assignment of the program to a task belongs to the `.mcf` of the project (on the K series, the Mosaic GUI rejects
a second `CONFIGURATION` in another file).

## Rules of a library

* A project without `program` must have at least one `[IecExport]` type (otherwise TK4011).
* A library has no `"iecPrograms"` (TK0100) and no web views (TK5012).
* Call depth = `Takt()` of the exported type + 1 level of the ST program; with a reserve below 2 levels, the warning TK4018.
* Call an exported type from one task only (see the handbook, chapter "Interoperability with IEC and Mosaic").

**Verified:** the same program (`TaktCompiler/tests/verify/Library`) on F2 (12/12) and K (12/12), test `test_library.py`.
