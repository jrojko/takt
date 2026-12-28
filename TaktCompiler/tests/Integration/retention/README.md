# Retention L12: remaining tests (N8)

The measured results are in the [overview of the platform](../../../../docs/developers/platform.md#retentive-variables), [L12](../../../docs/language-constructs/basics.md#l12) describes the rules and an [open point](../../../../docs/developers/open-points.md#retain) the remaining tests.

## 1. F2 simulator: automatically

[Run-Retention.ps1](Run-Retention.ps1) goes through the scenarios by itself, including HALT and an upload with a warm restart:

upload [Retain](../../verify/Retain.takt) (cold restart) → write values → HALT → upload a variant (warm restart) → record → HALT → upload `Retain` back (warm restart) → record.

| Scenario | Uploaded variant | How it differs from `Retain` |
|---|---|---|
| `Control` | `Retain` over itself | nothing; a check of the procedure |
| `Types` | [RetainTypes](RetainTypes.takt) | `int`→`float`, `bool`→`byte`, `float`→`int`, `time`→`uint`, `int[4]`→`float[4]`, a structure with swapped members |
| `Longer` | [RetainLonger](RetainLonger.takt) | `int` and `float`→`double`, `string[16]`→`string[32]`, a longer array, a structure with an extra member |
| `Shorter` | [RetainShorter](RetainShorter.takt) | `int`→`short`, `string[16]`→`string[8]`, a shorter array, a structure without one member |
| `Removed` | [RetainRemoved](RetainRemoved.takt) | three variables removed, three without `retain` |
| `Other` | [RetainOther](RetainOther.takt) | another project with another layout; two names are the same |

```powershell
.\tests\Integration\retention\Run-Retention.ps1
```

The default mode `Build` runs only `takt build`. The mode `-Mode Run` starts MosaicL and the simulator, so it needs permission:

```powershell
.\tests\Integration\retention\Run-Retention.ps1 -Mode Run
```

**What is judged and what is only recorded**

- `Control` has a known expectation: retentive values stay and ordinary globals are cleared, after the second upload too. If the first upload over itself fails, the script ends: the procedure would prove nothing.
- For the other scenarios the behaviour is not known in advance. [observe_retain.py](observe_retain.py) records for each global variable the value, bytes and a classification `written value` (the written value of the same type), `zero` or `other`. It only checks that the expected program runs and that ordinary globals are zero.
- Expectations are added to the test only after the behaviour is found out and it is decided whether it may be relied on.

**Safety and environment**

- The script uses only `127.0.0.1` and a simulator with its own data folder `integration-work\retention\<scenario>\simdata`. It first stops an ordinary test simulator on the same port.
- If `VSC2M` opens a dialog, the script does not answer it: after 90 s it ends the tool and reports the scenario as stopped.
- With every change of the environment `Control` must confirm the upload of a variant through `VSC2M upload-ttr --restart hot` (a warm restart is called `hot` in the tools; `VSC2M` rejects the value `warm`).
- The results are saved to `tests/Integration/results/retention_<time>_run/` (only locally).

## 2. Power failure: only by hand on a test PLC

Only the user does it, on a test PLC that controls no technology. **The scripts do not touch a real PLC.** A simulator cannot replace a power failure: ending its process in RUN cleared the values and says nothing about the behaviour of the hardware.

1. Build `tests\verify\Retain.taktproj`, upload the program from Mosaic with a cold restart and leave the PLC in RUN.
2. From Mosaic write values to the variables `G_keep…` and `G_plain…` by [test_retain.py](../test_retain.py) (`INT`, `TEXT`, one element of `ARRAY` and `BITS` and one member of `SAMPLES` are enough) and verify them by reading.
3. Disconnect the power **in RUN**, wait at least 10 s and turn it on again.
4. Read the same variables. Zero `G_plain…` confirm that a new initialization took place.
5. Write down: the PLC type, the version of its system, the setting of the restart after power-on, the time without power, the state of the backup battery and for each `G_keep…` the value written and read.
6. Repeat steps 2 to 5 at least three times, once with a longer time without power.

## 3. Retention on K

No procedure yet. After Mosaic disconnects, the K simulator stays in HALT and neither `run` nor `restart` over EPSNET helps. It first has to be found out whether a warm and cold restart of the simulator can be triggered in the Mosaic GUI; without that, retention on K can be verified only on a real PLC.
