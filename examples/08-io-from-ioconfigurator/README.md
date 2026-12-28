# 08 – Inputs and outputs from the IOConfigurator

The program uses I/O under the aliases that the user gave them in the IOConfigurator of Mosaic: `IO.Button`, `IO.Lamp`,
`IO.Relay`, `IO.Temperature` … The project gives `"ioConfig"` and Takt reads the symbols from `config.xml` and from the module descriptors.
It writes nothing to the Mosaic project.

| File | Contents |
|---|---|
| `IoImport.takt` | the program |
| `IoImport.taktproj` | the project with `"ioConfig": "IOConfigurator"` |
| `IOConfigurator\` | a small synthetic configuration (CPU, Ethernet, a module, CIB) in the format of the IOConfigurator |
| `IoImport_config.st` | a stand-in for `CONFIG.ST` to run in a simulator without I/O modules – leave it out in a real project |

## List of the imported symbols

```powershell
takt io IoImport.taktproj
```

```text
IO.Button                   BOOL                     in  r0_p1_IN.DI.DI1 PUBLIC  (IB-TEST)
IO.Ch1Count                 INT                      in  r0_p0_UNI_CH1_IN.Count  (UNI_T.tdd)
IO.Relay                    BOOL                     out r0_p1_OUT.DOs.DO3 PUBLIC PUBLIC_API  (IB-TEST)
…
io: 10 symbol(s), 0 error(s) from …\IOConfigurator\config.xml
```

`in` = an input (read-only), `out` = an output (read and write). Symbols of a type that Takt does not know (`T_STAT_ARRAY`, whole
module images) are listed too; the compiler reports the error TK1012 only when they are used.

## Build

```powershell
takt build IoImport.taktproj
```

In a real project, set `"ioConfig"` to the `IOConfigurator` folder of the Mosaic project (for example
`"../MyProject/IOConfigurator"`) and leave out `"iecSources"`.

**Verified:** a program that differs only in the names of the aliases (`TaktCompiler/tests/verify/IoImport.takt`) on F2 9/9 (inputs and outputs
directly and through port references). Also 9/9 on K (the Mosaic simulator). Import against a real CP-1000 project: 460 aliases identical to `CONFIG.ST`.
This example passed the test `test_ioimport.py` on the F2 simulator.
