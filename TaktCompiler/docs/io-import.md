# Import of I/O symbols from the IOConfigurator configuration (D-037)

## Goal

A Takt program should use the inputs and outputs of a Mosaic project under the names the user gave them in IOConfigurator
(aliases, for example `S003`, `zavritL`), without a `*.symbols.json` written by hand. The import must not write to the Mosaic project
or work with physical addresses.

## Source

**`IOConfigurator/config.xml`** – the document that IOConfigurator saves. `IOConfigurator/CONFIG.ST` is derived
from it (it says that the file is regenerated automatically) and can be older:
a build in Mosaic after a change of `config.xml` did not rewrite `CONFIG.ST`. The import therefore does not
read `CONFIG.ST`. It serves only as a check in the tests.

The types are not in `config.xml`. They are in the module descriptors and dictionaries that Mosaic copies to the same folder:

| File | Contents |
|---|---|
| `config.xml` | a tree of devices (CPU → interfaces → modules → buses → peripherals, channels), for each device `rack`, `position`, `enabled`, a descriptor (`Info/Descriptor`) and aliases `<ObjectAlias name="path template" public publicAPI>alias</ObjectAlias>` |
| `*.tdd` | a module descriptor: `Dictionary/DataTypes` (structures) and `Dictionary/Objects` – objects of the module with a name template and a type, for example `#x6000 r{RACK}_p{POSITION}_IN : TCIB_C_OR_0011M_800_IN`, `#x7000 …_OUT` |
| `*.tod` | common dictionaries of types and objects (`DT_BIN_CIB.tod`: `TCIB_DO11 { DO1 … DO11 : BOOL }`, `CIB_SC.tod`: `r{RACK}_p{POSITION}_CIB_STAT`) |

Encoding: `config.xml` has no XML declaration and is in Windows-1250. `.tdd`/`.tod` are UTF-8 (possibly with a BOM).

## Rules

1. **Template → name of the IEC variable:** `{RACK}` = `rack` of the device + `rackOffset` of the interface under which the device lies
   (a CIB peripheral `rack="8"` under an interface with `rackOffset="1"` → `r9`). `{POSITION}` = `position`. A channel without its own
   `rack`/`position` inherits them from the parent device. `{CHANNEL}` = `Name` of the channel. For a channel under Ethernet
   it is `<name of the Ethernet>_<name of the channel>` (`UNI_{CHANNEL}_IN` → `UNI_ETH1_UNI0_IN`).
   Example: `r{RACK}_p{POSITION}_OUT.DOs.DO11` → `r9_p0_OUT.DOs.DO11`.
2. **Type:** the first segment of the template is an object. It is looked up in the descriptor of the device, then in the `.tod` dictionaries. The type of the object
   is followed by the segments of the path through `DataTypes` (the descriptor and `.tod`) to the type of the alias. Mostly it is a scalar
   (`BOOL`, `REAL`…), it can also be a structure or an array (the whole image of a module `R0_COI1_OUT`, `TCIB_STAT_ARRAY`).
3. **Direction:** the object index `#x6000–#x6FFF` = input (Takt: read only), `#x7000–#x7FFF` = output (read and write).
   It matches the sections `VAR_GLOBAL_INPUT` / `VAR_GLOBAL_OUTPUT` in `CONFIG.ST`. Objects outside these ranges (they do not occur in aliases so far) are taken as variables
   (read and write).
4. **PLC symbol** = the alias. `CONFIG.ST` declares it as `alias AT path`, the ST compiler knows it and xPRO can
   refer to it. The path is stored for checks and for listing.
5. The flags `public` / `publicAPI` are passed to the catalog (HA metadata can refer to published I/O).
6. Aliases of devices with `enabled="false"` are not imported.

## Naming in Takt

`IO.<alias>` – aliases are unique in a project and are IEC identifiers. Takt looks them up regardless of letter case
(D-019). The hierarchical names from the specification (`IO.Pracovna.TlacitkoHlavni`) require information that IOConfigurator
does not have. Groups (`"ioGroups"` in `*.taktproj`) can be added later without writing anything to Mosaic.
Symbols with a type that Takt does not support (structures, arrays) are not hidden. TK1012 is reported only when they are used (D-019).
The types of module and CIB images come from the descriptors `.tdd`/`.tod`, not from ST sources, so Takt does not know them as structures
even after IEC STRUCT was introduced (D-049); scalars such as `WORD`, `DWORD` or `SINT` can already be used (D-044, D-048).

## Interfaces

* `*.taktproj`: `"ioConfig": "../MyProject/IOConfigurator"` (a folder or `config.xml`). Manual `symbols` remain
  for IEC globals and for projects without IOConfigurator. A duplicate I/O name from both sources is an error.
* `Takt.Interop.Mosaic.IoConfiguratorReader.Read(path)` → a catalog of I/O (`IecVariable`) + diagnostics (a missing
  descriptor, an unknown object or member, a duplicate alias).
* CLI `takt io <project|folder>` lists the imported symbols (alias, type, direction, path, PUBLIC).

## Verification (results in the section Result)

* Unit tests on a synthetic configuration in the same format (`tests/Takt.Tests/TestData/ioconfig`): a CPU
  with a serial channel, Ethernet with a channel, a module on the internal bus, a CIB master with a peripheral (rackOffset), a disabled
  device, a structure and an array.
* An optional test against a real project (`TAKT_IOCONFIG_REAL=<IOConfigurator folder>`): each alias must have
  the same path as in `CONFIG.ST` and the direction by the section `VAR_GLOBAL_INPUT`/`OUTPUT`.
* At run time on F2: a Mosaic project whose `CONFIG.ST` declares the images and aliases in the same way as IOConfigurator for
  the synthetic configuration. The Takt program reads an input and writes an output directly and through ports (references).
* On K: the same test through the Mosaic GUI controlled by the tool MosaicAuto (`Run-Integration.ps1 -Target K`).

## Verification

* `Takt.Interop.Mosaic/IoConfiguratorReader.cs`, `*.taktproj` `"ioConfig"`, `takt io`.
* **A real CP-1000 project:** 460 symbols, 0 errors. Every alias has the same path as
  in `CONFIG.ST` and the same direction as the section of its image (the test `Real_project_matches_its_generated_config_st`
  with `TAKT_IOCONFIG_REAL`). Scalars: 249 BOOL, 49 REAL; the rest are whole images of modules, arrays of CIB states and channel zones.
* **ST compilation [E]:** an alias `X AT path` becomes the macro `#def X path~member` in xPRO. The images are `#input` (area X)
  and `#output` (area Y) and Mosaic lists them in `Sysgen/*.mapx` and `*.mapy`, not in `.map`.
* **At run time on F2:** `tests/verify/IoImport.takt` 9/9. The program reads inputs written
  over EPSNET to the area X directly (`LD Tlacitko`) and through a port reference (`LEA` + `LDIB`). It writes outputs directly
  (`WR Rele`) and through a reference (`WRIB` to the area Y). The types REAL, BYTE and INT (with sign extension).
  This verifies indirect access to the areas X/Y.
* **At run time on K:** the same `IoImport` 9/9 in the Mosaic PLC simulator through MosaicAuto,
  including reading an input and writing an output through a reference. The Mosaic GUI does not write the maps
  `*.mapx`/`*.mapy` for K; the test derives them from the symbol table in `.prg` with the tool `tests/Integration/prg_iomap.py`
  and compares them with the X/Y rows in `.pub` (the experiment X10 verified BOOL arrays and elementary variables on F2 and K, 24/24).
  On the real CP-1000 project (a build in the GUI) 83/83 X/Y rows match.
* Neither the import nor a run is verified on a physical PLC: the correctness of a concrete input and output requires a measurement on the target configuration.
