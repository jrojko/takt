# Platform: what is measured

Behaviour of Foxtrot, Mosaic and the simulators that Teco does not document or describes differently. Each finding says where it holds.

| Mark | Where it was measured |
| --- | --- |
| **F2** | the standalone simulator `Tecomat.exe` 2.6, series I (Foxtrot 2) |
| **K**, **L** | the simulator built into Mosaic 2026.1, CP-1000 and CP-1001 |
| **CP-1001** | a real PLC, HW 2.8, SW B.4 |

The Mosaic compiler is MosaicL 25.1.1.9 everywhere, for K and L Mosaic 26.1. **A real Foxtrot 2 was never measured** and none of the measurements on this page were made on a real CP-1000. **Assumption** marks what we only infer from the measurements. Other firmware can behave differently.

## Limits of the targets

| Limit | F2 | K | L | Evidence |
| --- | --- | --- | --- | --- |
| call depth in the cycle that the compiler allows | 17 | 16 | 24 | [Compilation.cs](../../TaktCompiler/src/Takt.Compiler/Compilation.cs), [D-023](../../TaktCompiler/docs/design-decisions.md#d-023-call-depth) |
| measured overflow | the 18th level in a recursion | between 17 and 32 | the 25th level, CP-1001 too | |
| initialization depth in `P 58` | 24 | 16, not measured | 24 | |
| operand stack | 8 levels | 8 | 8 | [D-056](../../TaktCompiler/docs/design-decisions.md#d-056-splitting-deep-expressions-into-the-y-frame) |
| frame stack | larger than on K and L | 24 × 100 B passes, 24 × 200 B ends with `E-93-80` | the same, CP-1001 too | |
| code and data | 1 MiB and 320 kB | not measured | not measured | |

`date`, `dt` and `double` take two levels of the operand stack. The cycle watchdog is 250 ms in the default project and can be set to 1,200 ms at most.

The CP-1001 differs from the CP-1000 by more memory. The generated code is the same for K and L.

## Real numbers: NaN and infinities

**Comparison with NaN in machine instructions.** In the mode `ieee` Takt evens out the differences ([D-062](../../TaktCompiler/docs/design-decisions.md#d-062-comparison-of-real-numbers-with-nan)); ST and the mode `platform` do not.

| Target | With NaN, ST gives `true` for |
| --- | --- |
| F2, simulator 2.6.083 | `GTF` already returns `false`; ST composes `<=` and `>=` from a strict comparison and equality |
| CP-1001 | `<>`, `>`, `>=` |
| K, L | `=`, `<=`, `>=` |

So the K and L simulators differ from a real CP-1001. Tests in them do not judge checks that depend on NaN and print them as `SIMDIFF`. [Probe in ST](../../TaktCompiler/tests/Integration/probes/StNaNComparisons.st)

**Arithmetic on a real CP-1001.** Takt does not even out these differences from IEEE 754:

| Operation | Result |
| --- | --- |
| `float` → `double` | ±∞ gives ±3.4·10³⁸, NaN gives −5.1·10³⁸, so an ordinary number |
| `double` → `float` | ±∞ gives ±1.0 |
| `-inf / 4.0` in `double` | +∞ |
| `-inf + 1.5 - 0.25` in `float` | +∞ |
| a nonzero number / +0 and / −0 | NaN and −∞; F2 gives NaN |

A program that converts NaN or infinity between `float` and `double` on a CP-1001 must test the value first with the properties `IsNaN` and `IsFinite`.

**`tan`.** Both the native instruction and ST return infinity for |x| ≥ π/2. Takt has its own reduction of the angle ([D-072](../../TaktCompiler/docs/design-decisions.md#d-072-mathematical-functions)).

## Integer division

| Expression at run time | F2 | CP-1001 |
| --- | --- | --- |
| `x / 0`, `x % 0` | −1, the program goes on | −1, the program goes on |
| `int.MinValue / -1` | **ends the simulator process** (`0xC0000095`) | `int.MinValue` |
| `int.MinValue % -1` | ends the simulator process | 0 |

The crash happens in pure ST too.

## Layout of structures in memory

Members lie in the order of declaration without alignment. Consecutive `bool` members share a byte from bit 0, the ninth starts another one. Every other member, array, string and nested structure starts on a new byte.

| Type | Size |
| --- | --- |
| `byte`, `sbyte` | 1 B |
| `short`, `ushort`, `word` | 2 B |
| `int`, `uint`, `dword`, `float`, `time`, `tod`, references | 4 B |
| `double`, `date`, `dt` | 8 B |
| `string[n]` | n + 1 B |
| `bool[n]` | ⌈n / 8⌉ B |

It holds on F2 and K (387 and 104 compared cells), and the gate verifies it again at every build of a project with an export. The rule is observed, not guaranteed. [Implementation](../../TaktCompiler/src/Takt.Backend.XPro/StructLayout.cs) · [probe](../../TaktCompiler/tests/Integration/probes/check_public_layout.py)

Mosaic also packs separate BOOL variables by bits, so a reference to them is a bit address ([D-003](../../TaktCompiler/docs/design-decisions.md#d-003-a-reference-to-bool-is-a-bit-address)).

## Assembler and linker

- It does not distinguish the case of letters in names. A label must not have the name of a POU.
- It does not know forward references between files. `__indx` works only backwards, inside a file too.
- `LINK` moves `this` from A0 to base X. After that only `LEAX byte %X0` returns the address of the instance. [Experiment X9](../../TaktCompiler/tests/Integration/probes/X9-link-call-storage/README.md)
- The Y frame was always zero after `LINK` (F2 and K); the documentation does not guarantee it and Takt clears the locals. [Experiment X8](../../TaktCompiler/tests/Integration/probes/X8-frame-contents/README.md)
- `WR` does not remove the value from the stack.
- `__InstanceInit__` of a program in ST is created only with an initial value, a pointer or a member with initialization. A call of a label that does not exist does not get through the build.
- The map lists elements of member BOOL arrays on a wrong byte. The code is correct; the map reader corrects the mistake in the tests and in the gate.
- `EXTB` right after `EXTW` does nothing on F2.
- MosaicL reads the text of an LREAL constant differently by a unit of the last place in about every sixth number. Takt therefore writes bytes.
- An instance named like its type in a different case can crash `MosaicL -ttr` (`0xC0000005`).

## String instructions

| Instruction | Trap | Where |
| --- | --- | --- |
| `SCNV` | in an open target after another text it overwrites its beginning | F2 |
| `SRGT`, `SDEL` | give a wrong text into a shorter target | F2, in ST too |
| `SINS`, `SREP` | with a result close to 255 B stop the simulator | F2, in ST too |
| `SDEL`, `SREP` | the length −1 stops the simulator, −2 and −32768 work | F2, in ST too |

[D-050](../../TaktCompiler/docs/design-decisions.md#d-050-strings-stringn) describes how Takt avoids them. Whether the PLC firmware has the bugs too is not verified. [Reproduction in ST](../../TaktCompiler/tests/Integration/probes/StStringInstructions.st)

## Cycle, time and restart

- The millisecond counter `%SL52` does not change during a cycle (F2, K). In interrupts and on a PLC this is not verified. It overflows after 49.7 days, which is derived from the type, not measured.
- Both a warm and a cold restart clear non-retentive memory (F2, CP-1001).
- The clock `%S6` to `%S12` is binary on the CP-1001. Whether daylight saving time shows in it is not verified.
- The function block `TON` from the standard library can have `ET` one step greater than `PT`.
- Mosaic 2026.1 stops responding at the start when the folder of the last opened project group no longer exists. Create the folder again, empty is enough. Seen once and confirmed by that; the cause inside Mosaic is not known.
- `SysLib_V54_20261015.mlb` alone does not compile in MosaicL ("Unknown declarator of variables"); it needs `StdLib_V23_20261021.mlb` before it. Reproduction: the program `DateTime` in `tests/verify` without StdLib.

### Retentive variables

All of it comes from the F2 simulator. K, a real PLC and a power failure are not verified.

| Situation | `retain` values |
| --- | --- |
| HALT and a warm restart, upload of the same program with a warm restart | kept |
| cold restart | zero |
| a new `retain` variable added | old ones kept, the new one zero |
| the simulator process ended in RUN | zero |
| the type of a variable changed | converted (`int` → `float`), truncated to the low 16 bits (`int` → `short`) or zero (a structure with an added member, a shorter `string`) |
| the next upload after a change of the declarations | **variables that did not change** were lost too |

The cause of the last row is not known and was not compared with pure ST. After a change of the retentive declarations you cannot rely on any of them being kept. [Procedure and variants](../../TaktCompiler/tests/Integration/retention/README.md) · [open point](open-points.md#retain)

## Files and Mosaic

- Mosaic compiles a `.st` file with LF only as an empty one. `CONFIG.ST` without a final CRLF makes MosaicL hang.
- It recognizes UTF-8 files only by the BOM, otherwise it reads Windows-1250.
- It reports errors as `FILE(column, line)`, the column is first.
- `.pub` is created only with `genpub=1`. Only MosaicL writes the listing `.lst`. For K and L the build number is in the compiled sources `Sysgen/*.mas` and in the `.prg` as four bytes, the highest first (measured with Mosaic 2026.1); an incremental compilation keeps the `.mas` files that Mosaic considers unchanged, even when Takt generated new code; TaktBridge makes Mosaic compile them again and `mosaic-verify` finds a kept one ([D-125](../../TaktCompiler/docs/design-decisions.md)).
- The name of `shortedsend` parts may have 8 characters at most. The CP-1001 rejects an extension longer than three characters.
- Mosaic creates a missing folder in the PLC during an upload. The PLC does not keep an empty folder.
- Every upload changes the identity of the program `S70..S73`, even if the program did not change. Older Home Assistant entities of version 1 are then blocked until they are loaded again.

## Web server of the PLC

- Measured on the CP-1001: about 120 kB/s, no compression and no `Content-Encoding`. One page may have 8,192 B.
- One POST is written as a whole between two cycles. The server silently skips a field that cannot be converted and writes the others.
- It also writes an address that is not on the page. A signed-in user can therefore write anywhere, and the template is not a security boundary.

## Simulators

- **F2:** `restart` sent in RUN ends with code 0 but does not initialize the variables. `halt` is needed first. A fresh process is needed before each upload.
- **K and L:** they run only with Mosaic open, have EPSNET on UDP 61682 and answer in about 105 ms. They have no `.TTR`. After Mosaic disconnects they stay in HALT. The K simulator loses datagrams of concurrent sockets.
- **K:** a cold or warm restart sent in RUN also ends with success and the counters of the program go on. After HALT it works, so TaktAutomation stops the program first.
- The message “Hidden window creation failed” means a full Windows atom table. Signing out or restarting the computer helps.
- The message “Too many '#module' definitions” (in Czech „Příliš mnoho definic '#module'“) appeared when the licence key was not available.
- Other load on the computer makes the F2 timing tests fail falsely. Run them alone.

[MosaicL and the simulators](../../TaktCompiler/docs/mosaicl-and-simulator.md) describes how to compile and run.

## Limits of the optimizations

- Optional passes are off by default. O15 and O16 add a call level, so they leave themselves out in deep programs.
- The cycle time of the same program on the CP-1001 varied between 12.3 and 13.5 ms. Upload two versions alternately and measure in a steady state after a cold restart.
- The savings given in the decisions D-103 to D-110 hold for one large program. Neither the size nor the cycle was measured on a CP-1000.
- No pass may change the order of variables, the evaluation or the hidden state. [Rules of the passes](../../TaktCompiler/docs/language-constructs/optimizations.md)
