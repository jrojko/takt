# TaktFuzz – long unattended test

Goal: measure the **throughput** and **stability** of the batch and parallel run over tens of hours:
- whether the number of batches per hour holds or falls;
- whether infrastructure failures appear (simulator, MosaicL, the HASP licence, O7);
- whether simulators do not stay hanging, the working folder does not grow and space does not run out;
- whether interruption and recovery after a restart work.

The test uses only F2 simulators at 127.0.0.1 that TaktFuzz starts itself. No PLC is used.

All commands are run in PowerShell from the folder `TaktFuzz`.

## 1. Preparation

1. The computer must not go to sleep during the test. Check of the power settings:

   ```powershell
   powercfg /query SCHEME_CURRENT SUB_SLEEP STANDBYIDLE
   ```

   The value for mains power (`AC`) must be 0. Otherwise set it in Windows Settings, or:

   ```powershell
   powercfg /change standby-timeout-ac 0
   ```

2. Copy the tested compiler to its own folder. A possible build of Takt during the test then does not change it:

   ```powershell
   New-Item -ItemType Directory -Force .\store\takt-under-test | Out-Null; Copy-Item -Recurse -Force ..\TaktCompiler\src\Takt.Cli\bin\Release\net10.0\* .\store\takt-under-test\
   ```

   If you want to test the current sources, run `..\TaktCompiler\build.bat` first.

3. Tests of TaktFuzz (without a simulator, up to 10 s):

   ```powershell
   python -m unittest discover -s tests
   ```

4. Measurement of the number of workers (chapter 7.1c of the design, about 8 minutes). It saves the chosen number, which `run` then uses by itself:

   ```powershell
   python -m taktfuzz bench --levels 1,2,4,6,8,10,12 --takt .\store\takt-under-test\takt.exe
   ```

   No other demanding work (other simulator batches, compilations) should run on the computer during the measurement or the test.
   Otherwise the result will say nothing about TaktFuzz itself.

## 2. Start

In a separate PowerShell window:

```powershell
python -m taktfuzz run --hours 24 --takt .\store\takt-under-test\takt.exe
```

The progress is also written to `store\taktfuzz.log`, so the window can be left unattended.

- `--hours 24` is a limit; the run can be ended earlier (section 4).
- The number of workers is taken from the measurement. `--workers N` gives a fixed number.
- A calibration runs at the beginning (a stored output of a fixed version of the compiler, the tested version is not used in it).
  It repeats after every 50 batches and after a repeated infrastructure failure.

## 3. Checks during the run

In another window, at any time during the run:

```powershell
python -m taktfuzz report
```

The report shows:
- the numbers of batches by result and the throughput (batches, cases, statements and compared values per hour);
- **batches by hours of the run**, where a fall is visible;
- medians of the phases;
- findings and infrastructure events;
- results of the calibrations;
- samples every 5 minutes: the number of TaktFuzz simulators, the size of the working folder and the free space.

## 4. Interruption and recovery

During the test verify each of the three ways at least once:

1. **The STOP file** (ordinary end). Batches in progress finish and the run ends:

   ```powershell
   New-Item -ItemType File .\STOP
   ```

2. **Ctrl+C** in the window of the run. It behaves the same as STOP.

3. **A hard kill** simulates a crash or a restart of the computer. First find the PID of the Python process that started the run:

   ```powershell
   Get-CimInstance Win32_Process -Filter "Name='python.exe'" | Where-Object CommandLine -like '*taktfuzz run*' | Select-Object ProcessId, CommandLine
   ```

   Then end it (fill in the PID):

   ```powershell
   Stop-Process -Id <PID> -Force
   ```

   Its simulators can stay running. Find them like this:

   ```powershell
   Get-CimInstance Win32_Process -Filter "Name='Tecomat.exe'" | Where-Object CommandLine -like '*TaktFuzz\work*' | Select-Object ProcessId, CreationDate
   ```

   End only those that this command printed (they belong to TaktFuzz), for example:

   ```powershell
   Get-CimInstance Win32_Process -Filter "Name='Tecomat.exe'" | Where-Object CommandLine -like '*TaktFuzz\work*' | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
   ```

To continue the last run:

```powershell
python -m taktfuzz resume --hours 12
```

Batches in progress return to the queue. The output contains the message `run N resumed, K unfinished batches back in the queue`.

## 5. After the end

1. Save the final report:

   ```powershell
   python -m taktfuzz report > .\store\long-test-report.txt
   ```

2. Check that no TaktFuzz simulator is left. The command from section 4.3 must print nothing.
3. Evaluate `store\long-test-report.txt`, `store\taktfuzz.log` and the database `store\taktfuzz.db`.

## What is evaluated

| Question | Where |
|---|---|
| Throughput and its steadiness | batches by hours of the run, medians of the phases, comparison with `bench` |
| Stability of the infrastructure | infrastructure events, calibrations, repeated batches, messages `HASP?` |
| Leaks | the number of TaktFuzz simulators in the samples, the size of `work\`, free space |
| Recovery | the run continued after STOP, Ctrl+C and a hard kill without a loss and without doubled batches |
| Findings | `findings\`: each has a replay package (`python -m taktfuzz replay findings\<folder>`) |

Git ignores the data of a run (`store\`, `work\`, `findings\`).
