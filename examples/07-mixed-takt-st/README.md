# 07 – A mixed Takt + ST project

The type `LightFB` is written in Takt and marked `[IecExport]`. The existing ST program `prgUser` (`Export_user.st`) calls it
as an ordinary `FUNCTION_BLOCK` with two instances; the Takt program uses the same type internally.

| File | Contents |
|---|---|
| `Export.takt` | the exported type and the Takt program |
| `Export_user.st` | the existing ST code of the project (globals, `PROGRAM prgUser`) |
| `Export.taktproj` | `"iecSources"` (ST files) and `"iecPrograms"` (ST programs called from the cycle) |

## Build

```powershell
takt build Export.taktproj
```

Output in `out\` in the order for the project (`Export.files`):

1. `Export.decl.mos` – the declarations the adapter refers to (globals, parameter blocks),
2. `Export.iec.st` – the **ST adapter**: `FUNCTION_BLOCK LightFB` (`in` → `VAR_INPUT`, `out` → `VAR_OUTPUT`, state in `VAR`,
   the body in `{ASM}`),
3. `Export_user.st` – a copy of the ST source (CRLF, final line end),
4. `Export.mos` – xPRO; the cycle `P 0` calls `Main.Takt()` and then `prgUser`, `P 58` calls the initialization of `prgUser`.

The order is required: the Mosaic assembler cannot resolve a reference to a symbol declared in a later file.

## Rules of `[IecExport]`

The type must have `void Takt()` without parameters; ports only `in`/`out` of built-in types (no `ref`). The name must not contain `__`,
members must not be named like ST keywords, and the type must not contain Takt instances, published members or local arrays
(otherwise TK5003/TK5004/TK9001). Other methods are not exported to ST.

**Verified:** the same program (`TaktCompiler/tests/verify/Export.takt`) on F2 (11/11) and K (11/11). This example passed the test
`test_export.py` on the F2 simulator.
