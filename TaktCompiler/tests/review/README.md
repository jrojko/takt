# Regression cases of compiler errors

Small programs, each for one error that a review of the compiler found. All the errors are fixed; the unit tests `CompilerReviewTests` guard them. Comments in the compiler and the tests refer to the errors by the numbers TKT.

| Number | Case | What was wrong before the fix |
| --- | --- | --- |
| TKT-01 | 01 | The left operand was read after a call on the right had changed it. |
| TKT-02 | 02 | Named arguments were evaluated in the order of the parameters, not of the source. |
| TKT-03 | 03 | The initializer of an instance was overwritten by the values from the type. |
| TKT-04 | 04 | In an array passed by reference without a fixed length, a constant index read another place than a run-time index. |
| TKT-05 | 06 | The initial values of a type were lost in an instance declared in ST. |
| TKT-06 | 07 | Constant expressions of `float` were computed in another precision than at run time and very small constants became zero. |
| TKT-07 | 11, 25 | Members that differ only in letter case collided in the generated code. |
| TKT-08 | 10 | An omitted or duplicate input of an IEC block was not reported. |
| TKT-09 | 09 | A member reached through a reference to a component was not supported (TK9001). |
| TKT-10 | 15 | Two items of a web page got the same command code. Now it is TK5012. |
| TKT-11 | 14 | The depth of the initialization chain was not checked. |
| TKT-12 | 16 | A missing ST source ended the compiler with an exception. |
| TKT-13 | 17 | A method of the user could collide with a generated name. |
| TKT-14 | 18 | The compiler called an initialization that ST does not generate for every program. |
| TKT-15 | 19, 20 | A nested call through an interface overwrote the parameters of the outer one. |
| TKT-16 | 23 | An expression too deep for the stack in an argument gave a wrong value. |

The other cases verify the order of evaluation (05, 08, 21, 22), a component without members (12), narrow integers (13) and an exported block without members (24).

## Running

From the root of Takt with .NET 10 and restored NuGet dependencies:

```powershell
dotnet build Takt.slnx --no-restore -m:1 -nr:false -p:UseSharedCompilation=false
dotnet test tests/Takt.Tests/Takt.Tests.csproj --no-build --no-restore -m:1 -nr:false --filter 'FullyQualifiedName!~Mosaic_simulator_integration'
```

Unit tests can be limited by the filter `FullyQualifiedName~CompilerReviewTests`.

The offline compilation of the reproductions to xPRO and F2 packages uses PowerShell 7, an installation of Mosaic 2026.1 and scripts from `testing/simulator`:

```powershell
./tests/review/Run-OfflineMosaic.ps1
```

In `tests/review/out` subfolders of the cases are made with `check.txt`, `dump-ir.txt`, `build.txt`, the generated sources and possibly `mosaicl.out.txt`. A nonzero return code of some programs is part of the reproduction.

An isolated run of selected successfully built packages can be started with Python:

```powershell
python tests/review/Run-IsolatedF2.py
python tests/review/Run-IsolatedF2.py shared_interface_params iec_export_mixed
```

For each case the script makes a new process of the installed F2 simulator and its own temporary folder. It communicates with VSC2M and the measuring client only through `127.0.0.1` on an assigned local port. At the end it ends its simulator process. The names of the measured variables are read from the Mosaic map. Cases 14 and 15 are only compiled and their output is examined.

## Verification of the fixes

After a successful offline compilation the following command runs six regressions and ends with an error if any measured value differs from the expectation.

```powershell
python tests/review/Run-IsolatedF2.py --verify-stabilization
```

| Finding | After the fix on F2 |
|---|---|
| TKT-15 | The nested call returns the parameter of the outer method, 11. In addition case 20 keeps the `ref/out` addresses with both `CAL` and `CAI`, with the results 12 and 100, and 22 and 110, respectively. |
| TKT-03 | An explicitly initialized instance gives 4289, the same as ST. |
| TKT-04 | A constant and a dynamic index read from the same storage, the sum is 33. A separate measurement with the indexes −1 and 2 caught the range error `E-92-00-00042C` on a two-element array. |
| TKT-05 | Both the Takt and the ST instance give 45. |
| TKT-06 | Both the constant and the run-time comparison give `true`, the value of `tiny` is about 1×10⁻²⁰. |
| TKT-10 | The command `build` for case 15 ends with TK5012 before commands are emitted. |

## Order of evaluation

After the offline compilation six runs are verified, including the reference ST. Language rules

```powershell
python tests/review/Run-IsolatedF2.py --verify-evaluation-order
```

| Case | Expected result |
|---|---|
| 01 Takt and ST | The expression uses the state before the call. Both programs return 4. |
| 02 | `second` gets the result of the first call and `first` of the second. The result is 21. |
| 08 | The write puts 73 in element 0. Element 1 stays zero. |
| 21 | A by-value argument keeps the original state 3, so the pair gives 31. Both the direct and the virtual call change the instance selected originally, and the trace 1212 proves the order of receivers and arguments. `ref` and a bit write use the original index. `foreach` adds both elements of the array selected originally and the condition skips a division by zero. A temporary slot keeps the value of the intermediate result `255 + 1` as 256. |
| 22 | Named inputs of an IEC function give 11 ms. The function block gets its inputs in the element 0 selected originally, `R` is computed from the state of `CU` before the new inputs are written and the preset `PV` is 9. |

## Additional cases

After the compilation by the script `Run-OfflineMosaic.ps1`:

```powershell
python tests/review/Run-IsolatedF2.py argument_stack_depth iec_empty_export init_depth
```

| Case | Expected result |
|---|---|
| 23 · `argument_stack_depth` | The expression is split (D-056) into a helper variable in Y, isolated F2 gives 10 twice; on F2 and K also through `Run-Integration.ps1 -Project Case23.taktproj -Test 23-argument-stack-depth_test.py [-Target K]`. |
| 24 · `iec_empty_export` | An exported block without members of its own calls its own method from ST. `G_observed` is 73. |
| 14 · `init_depth` | After a cold start F2 is in RUN and the leaf of the P58 chain is initialized to 1. |
| 25 · `interface_block_collision` | Compilation only. Takt passes, MosaicL rejects members that differ in letter case and blocks of the same name for two different methods. |
