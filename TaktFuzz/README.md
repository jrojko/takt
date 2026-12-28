# TaktFuzz

TaktFuzz looks for errors in the Takt compiler. It generates random programs, works out what each one should do and compares that with what the compiled program really did in the Foxtrot 2 simulator.

It is a tool for developers of the compiler. You do not need it to write programs in Takt, it is not in any released package and its commands can change at any time.

## Why it exists

A compiler that rejects a correct program is a nuisance. A compiler that accepts a program and quietly generates wrong code for it is a danger, because the program then controls real equipment. Ordinary tests check only the cases that somebody thought of. TaktFuzz tries combinations that nobody would write by hand, for example a conversion of a `byte` inside an interpolated string inside a condition.

So far it has found 23 errors in the compiler, including several where a program gave a wrong value without any message. All are fixed; [the list](FINDINGS.md) describes them.

## How it works

1. **The generator** creates a random program that is valid by the rules of the language.
2. **The reference interpreter** runs it and records the expected values. It is a second implementation of the language, written in Python from the specification. It shares no code with the compiler, so the same mistake is unlikely to be in both.
3. **The compiler** `takt` translates the program and Mosaic compiles the result to machine code.
4. **The simulator** of Foxtrot 2 runs it and TaktFuzz reads the values back.
5. **A difference** is stored as a finding with everything needed to replay it, and can be reduced to a small program.

A difference does not yet mean an error of the compiler. The interpreter can be wrong, the specification can be unclear, or the cause can be in Mosaic or the simulator. A person decides by the [triage procedure](DESIGN.md#112-triage-by-layers).

Other checks need no simulator: programs that the compiler has to reject, constructs decided during compilation, and transformations that must not change the result of a program. To find out how good TaktFuzz itself is, errors are put into a copy of the compiler on purpose and it is measured how many of them it finds.

## What you need

- Python 3; the standard library is enough,
- the compiler built in Release: `dotnet build TaktCompiler\Takt.slnx -c Release` in the root of the repository; the option `--takt` chooses another `takt.exe`,
- for the runs in the simulator also Mosaic 2026.1 with its licence. The variable `MOSAIC_DIR` gives its `Application` folder if it is not in the default place.

TaktFuzz starts its own simulators on `127.0.0.1` and does not connect to a real PLC.

## Try it

Run the commands in the folder `TaktFuzz`. These need no Mosaic:

```powershell
python -m unittest discover -s tests
```

```powershell
python -m taktfuzz static --batches 2
```

```powershell
python -m taktfuzz l1 --mode invalid --batches 2
```

A short run in the simulator and its summary:

```powershell
python -m taktfuzz run --batches 5 --workers 2
```

```powershell
python -m taktfuzz report
```

| Command | What it does |
| --- | --- |
| `run`, `resume` | starts a run in the simulator, continues an interrupted one |
| `l1` | compares which programs the compiler and the rules of TaktFuzz accept |
| `static` | checks constructs decided during compilation |
| `metamorphic` | checks the interpreter with transformations that must not change the result |
| `replay`, `minimize` | replays a finding, reduces it to a small program |
| `report`, `constructs` | a summary of a run, the covered language constructs |
| `bench` | measures how many simulators the computer can run at once |
| `mutants` | measures how many errors put into the compiler are found |

`python -m taktfuzz <command> --help` lists the options. To stop a run, press Ctrl+C or create a file named `STOP` in this folder; the batches in progress finish first.

The results stay on your computer in the folders `store`, `work` and `findings`, which Git ignores.

## Limits

- Programs run only in the Foxtrot 2 simulator, not on the CP-1000 and CP-1001 series.
- Timers, `retain`, exports and integrations are not generated; the [open points](../docs/developers/open-points.md) keep the list.
- A run without a finding does not prove that the compiler is correct.

## More

- [Technical design](DESIGN.md): the architecture, the reasons for decisions and the measured results,
- [Errors found in the compiler](FINDINGS.md): what the numbers N-… and R3-… in the code mean,
- [Long unattended test](LONG-TEST.md): a run that takes hours and how to evaluate it.

If you find an error in the compiler, report it as described in [contributing](../CONTRIBUTING.md). Attach the folder of the finding; it also contains paths from your computer, so look through it first.
