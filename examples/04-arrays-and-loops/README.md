# 04 – Arrays, loops and functions

Four lighting zones with timers. The example collects the data constructs of the language in one place:

| Construct | In the code |
|---|---|
| an array of instances and an array of IEC FBs | `Zone[4] zones;`, `TON[4] timers;` |
| an array of values with an initializer | `int[4] limits = [10, 20, 30, 40];` |
| a member of an element with a dynamic index | `zones[z].on = !zones[z].on;` |
| an FB call on an array element | `timers[t](IN: motion, PT: 1s + 500ms * t);` |
| `foreach` over instances (the element is an alias, not a copy) | `foreach (Zone zn in zones)` |
| `for`, `while`, `break`, `continue` | the method `Takt()` |
| a local array with an initializer | `int[3] weights = [1, 2, 3];` |
| a free function, `ref` parameters | `Clamp(...)`, `Swap(ref first, ref second)` |
| the types `short`, `byte`, `float`, the implicit conversion `short → float` | `Zone.level`, `Zone.presses`, `avgLevel` |

An index outside the array is caught at run time by a bounds check (`RCHK`) generated for every dynamic index; a constant
index out of range is the compile error TK2018.

## Build

```powershell
takt build Arrays.taktproj
```

It needs StdLib (Mosaic 2026.1, see example 02).

**Verified:** both `takt` and MosaicL (F2) compile the example. It has no run-time test of its own; the individual constructs are verified
by the programs `TaktCompiler/tests/verify/Types` (F2 + K), `LocalArrays` (F2 + K including initializers) and `InstanceArrays` (F2 + K).
