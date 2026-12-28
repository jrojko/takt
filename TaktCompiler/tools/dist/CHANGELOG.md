# Changes

D numbers refer to [decisions](docs/design-decisions.md).

## 0.4.0 in preparation

The first public version.

### Language

* **Components** with state, ports, methods, properties, interfaces and references that are bound statically.
* **Events and groups:** `event`, `emit` and `on`, group operations over arrays of components and a group as one interface (D-059, D-060).
* **Trees of instances:** a method may call itself in other instances if the bound references form no cycle (D-120).
* **Time and reactivity:** `Cycle` and `elapsed` (D-082), `after`, `every`, `duration`, `pulse`, `blink`, `delay`, `hold`, `then`
  and other reactive expressions, program processes `[Cycle]`, `[Task]` and restart handlers (D-086).
* **Strings and JSON:** interpolation, multiline texts, string methods, tracking of truncation, JSON templates, reading
  and serialization of JSON (D-112).
* **Expressions and declarations:** ranges of bits, `in` with a range and a set, chained comparisons, `switch` as an expression, `static if`,
  `nameof`, `sizeof`, `countof` (D-114), constant arrays in code memory (D-080).
* **Mathematics and date:** functions from `sin` to `rad` (D-072), `date`, `tod` and `dt` (D-081).

### Web and Home Assistant

* **A common export** with `[Expose]` and entity contracts (D-088 to D-092). Values are read by segments, commands go through a mailbox
  or by a direct write (D-105 to D-107).
* **A check after compilation:** `takt mosaic-verify` compares the memory layout with the Mosaic map and the revision with the compiled program
  and only then gives out the files for the web and Home Assistant (D-075, D-092, D-125).
* **The web for the PLC** is packed during the compilation in Mosaic (D-111), in English or Czech (D-115). **The catalog for Home Assistant**
  is uploaded to the PLC (D-095).

### Platforms and Mosaic

* **Targets:** `F2` for Foxtrot 2, `K` for CP-1000 and `L` for CP-1001 (D-083). F2 and K are verified in simulators, L in the simulator and partly
  on a real PLC. Arithmetic with infinities and NaN on a CP-1001 does not match IEEE 754.
* **Compilation directly from Mosaic** through TaktAutomation and TaktBridge, only from an allowed folder (D-084, D-085, D-093).
* **Mixed projects:** blocks and functions from the ST sources of the project (D-070 to D-076), Takt types for ST, symbols from IOConfigurator (D-037).
* **Optional optimizations** in the project file and the overview `--optimization-report`.

### Package

* The offline handbook in English (`handbook`) and Czech (`prirucka`), examples, and documentation for developers in `docs`.
* Takt is under the Apache License 2.0 with an exception for generated programs and examples (D-123).
