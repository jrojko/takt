# X9 – `LINK`, the instance address and call parameters

**Built into the compiler as [D-042](../../../../docs/design-decisions.md#d-042-this-from-base-x).** The cell `C_` and the derivation of the address in the adapter are gone. The generated Types, Features, Export, ShortCircuit and LocalArrays passed on F2. On K (CP-1000, the built-in Mosaic simulator, `Prepare-K.ps1 -Set I`) the probe X9 passed 8/8, Types 21/21 and Export 11/11. The parameter packet `B_` in Y remains open. The description below is the state before the change.

**Result for Foxtrot 2.** `LINK` takes `this` from A0 to base X and uncovers the previous value in A0. `LEAX byte %X0` after the prologue returns the byte address of the instance. The same operand passed with `LINK 0`, with a nonzero frame, after a return from a nested `CAI` and in a function block compiled from ST. For internal calls of own methods `this` can therefore be derived directly from X on F2 and the static cell `C_<method>` left out. [Reproduction](abi.mos) · [ST block](bridge.st) · [Test](test_x9.py)

## Original solution and comparison

D-028 stored the value of A0 to Y only after `LINK`. At that moment A0 no longer holds `this`. By D-031 the current compiler stores it in advance to a static cell and loads it from there again when an own method is called. From an `[IecExport]` entry the emitted adapter has to get the address in another way, because ST makes the frame before the inserted xPRO. The adapter now derives it from the first member and for `BOOL` divides the bit address by eight. The ban on recursion protects the cell `C_` within the call graph known to the compiler. The tests made do not verify reentry from external IEC code or interrupts. [D-031](../../../../docs/design-decisions.md#d-031-this-for-calls-of-own-methods) · [Method prologue](../../../../src/Takt.Backend.XPro/XProEmitter.cs#L706) · [Loading of the address](../../../../src/Takt.Backend.XPro/XProEmitter.cs#L1221) · [Adapter](../../../../src/Takt.Backend.XPro/XProEmitter.cs#L521)

Separate probes in Mosaic 2026.1 on F2 put the value 112233 and then the address of the object 393232 on the stack before `CAL`. After `LINK 4` they measured the value 112233 in A0 and read the value 12345 correctly through `LDX payload`. The probes differed in the instructions between the snapshot of A0 and the reading of the member. The first member of the object was a `BOOL` at byte offset zero.

| Instruction | Measured result on F2 | Consequence |
|---|---:|---|
| `LEAX byte %X0` or `LEAX %X0` | 393232 | The address of the instance. The explicit size `byte` documents the unit. |
| `LEAX first` | 3145856 | The bit address of the first member, that is 8 × 393232. |
| `LEAX byte first` | 393232 | Usable with a known member at offset zero. |
| `LEA byte %X0` | 0 | The assembler makes another instruction. The probe did not get the address of the instance. |
| `LEAX 0` or `LEAX byte 0` | assembler error | For offset zero use the operand `%X0`. |
| `POP -1` after `LINK` | 393232 | In this probe the rotation of the operand stack uncovered the old value. It depends on the position of the value and on the instructions of the prologue. |
| `PSHL; POP -1; LINK 4; POPL` | 0 | In this sequence the system stack did not return the address. Reading the member through X still worked. |

In the last variant `PSHL` first stores and at the same time removes A0. `POP -1` returns the address to A0 before `LINK` is entered. After `LINK` the probe also did `WR afterLink` and then `POPL`. The measurement disproves the concrete sequence. The exact internal effect of `LINK` on the system stack cannot be determined from it. The current paired use of `PSHL/POPL` inside an index check has a different life cycle. [Index check in the emitter](../../../../src/Takt.Backend.XPro/XProEmitter.cs#L1321)

## Reproducible measurement X9

All eight checks passed on F2 with Mosaic 2026.1.

- With `LINK 0`, 112233 appears in A0. `LEAX byte %X0` returns the expected address 393216.
- A nonzero `LINK` uncovers in A0 the address of the argument block in the caller's Y frame. Both the expected and the loaded address is 135176.
- A direct `CAL` and a nested `CAI` run the same body over two different instances. They return 107 and 60, the same values stay in the two instances and both passed references to `BOOL` point to the right targets. After the return from `CAI` both X and the local value in Y of the outer call are right. Both activations also use the obtained address to call an own method through `CAL`.
- The ST block has a `BOOL` in the first place and its own `VAR_TEMP`. After the `LINK` made by the ST compiler it gets the address 393234, which matches the address passed in xPRO.

This is a hand-written prototype of the ABI. The test of nesting the same body does not require a change of the ban on recursion in Takt. On CP-1000 (K) all eight checks passed in the built-in simulator of the graphical Mosaic (addresses 65600, 18440 and 65618).

Running it from the root of Takt requires PowerShell 7, Python and Mosaic 2026.1. A fresh output folder and a separate F2 process with a local port are made. The test reads the symbols from the map and ends with an error if any check fails.

```powershell
[Text.Encoding]::RegisterProvider([Text.CodePagesEncodingProvider]::Instance)
$sources = @('bridge.st', 'abi.mos')
$out = Join-Path $PWD ("tests/review/out/x9-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $out | Out-Null
Copy-Item -LiteralPath ($sources | ForEach-Object { "tests/Integration/probes/X9-link-call-storage/$_" }) -Destination $out
& ../scripts/New-TestProject.ps1 -Dir $out -Sources $sources -Target F2 -Name X9 -Libs @()
& ../scripts/Invoke-MosaicL.ps1 -ProjectDir $out -Opts @('-sl', '-ttr') -TimeoutSec 45
if ($LASTEXITCODE -ne 0) { throw 'The compilation of X9 failed.' }
python tests/Integration/probes/X9-link-call-storage/run_f2.py $out
```

On a running built-in K simulator the same checks can be made with the command `python tests/Integration/probes/X9-link-call-storage/test_x9.py 127.0.0.1:61682 <project-folder>`. The project must have the series K and the switch **Mosaic PLC** selected.

## Other static storage

| Storage | Decision |
|---|---|
| `C_<method>` | **Done (D-042).** `LEAX byte %X0` at the place of use replaced the loading of the address; the store before `LINK` and the derivation in the adapter are gone. The generated adapter passed on F2 and K (Export), a unit test covers an exported type without data. |
| `B_` of internal methods, functions and interfaces | Consider an argument block in the caller's Y frame. In X9 the receiver is in A0 and the address of the block in A1 before `CAL`. A `CAI` entry first uncovers the receiver with `POP 1`. After `LINK` the receiver determines X and A0 holds the address of the argument block. When arguments are evaluated before they are written, as the current lowering does, the caller can share one outgoing area among consecutive calls. For ordinary internal functions a simpler variant is worth verifying, where the Y address of the block directly replaces the static block as base X. |
| Parameter instance of an IEC function and instance data of an IEC FB | The parameter instance of a function has the layout and ABI of Mosaic. A possible move of the function's parameter block requires a separate measurement of ST/libraries. An IEC FB instance keeps state between cycles and calls, the same as a Takt instance. |
| Root, globals and `retain`, permanent ports and references, instances of ST programs, PUBLIC/PUBLIC_API and publishing metadata | Their identity, address or value is to outlive a call. They belong to static memory, or to the retentive zone. |
| `#table` for initialization of local arrays | It is a constant template. The working copy of the array is already in Y and is initialized for the concrete activation. |

Moving `B_` is a wider change of the ABI. Today's `NXT/PRV` switches the operand stack and keeps the auxiliary index registers, while writes of parameters still go to the absolute addresses `B_`. The local copy of interface parameters in the current lowering solves the overwriting of an outer value during a nested call (TKT-15). A shared block however still exists between the write of arguments and the making of the local copy. When moving to Y, the frame size on both series, the conventions for `in/ref/out`, bit addresses, aliasing, returns and passages through ST have to be verified. For outgoing blocks it makes sense to measure the maximum use of Y, because today's frame structure gathers the local slots of methods of the same POU. [Declaration of blocks](../../../../src/Takt.Backend.XPro/XProEmitter.cs#L236) · [Emission of a call](../../../../src/Takt.Backend.XPro/XProEmitter.cs#L999) · [Copies of inputs](../../../../src/Takt.Compiler/IR/FunctionLowering.cs#L42) · [POU frame](../../../../src/Takt.Backend.XPro/XProEmitter.cs#L566)

The first change can be made separately. When `IrThisPlace` is used, the generator derives the address from X, removes the store before `LINK` and the derivation of the address from a member in the adapter, and keeps its binding of IEC ports. The parameter packet in Y can follow as a separate decision after the capacity and overhead are measured. This experiment changes only the background material of the review.
