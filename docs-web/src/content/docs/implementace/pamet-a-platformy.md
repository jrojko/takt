---
title: Memory model and Foxtrot targets
slug: pamet-a-platformy
description: Data storage, references, frames and the measured limits for F2, K and L.
sidebar: { order: 30 }
diagnostics: [TK9002]
related: [architektura-prekladace, generovani-xpro, implementace-procesu, retezce-kodovani]
sources: [TaktCompiler/docs/design-decisions.md, docs/developers/platform.md, TaktCompiler/src/Takt.Compiler/Compilation.cs, TaktCompiler/src/Takt.Backend.XPro/StructLayout.cs, TaktCompiler/src/Takt.Backend.XPro/XProEmitter.Frame.cs, TaktCompiler/src/Takt.Backend.XPro/XProEmitter.Layout.cs, TaktCompiler/tests/Takt.Tests/Semantics/SizeofLayoutTests.cs, TaktCompiler/tests/Takt.Tests/CodeGen/ConstantOffsetTests.cs]
---

In a data structure, two neighboring logical values fit in one byte. A numeric member is not automatically aligned to an even address.

```takt verify=full
struct Stav
{
    bool ready;
    bool active;
    short limit;
}

static assert(sizeof(Stav) == 3);

program { void Takt() { } }
```

In this example, `ready` has bit 0 and `active` bit 1 in byte 0. `limit` starts in byte 1 and takes up two bytes. The example verifies the size by the rule of the compiler, not by a direct measurement from a PLC.

## Where data live

| Kind of data | Lifetime and representation |
| --- | --- |
| Globals, the program root, members of instances | Static PLC data. The native processes share one `__root`. Values and bindings that require initialization are prepared by P58; it is not a separate application instance. |
| Local variables and auxiliary values | The Y frame tied to the call. `XProEmitter.Frame` shares suitable cells between methods and by lifetime; the instruction `LINK` does not always allocate the full size of the shared structure. |
| Parameters and the result | The generated parameter blocks are static; the compiler watches synchronous recursion and captures live arguments before a nested call. A scalar result is passed in A0. |
| Reference | A link to existing storage, not a new instance. `bool` needs a bit address (`LDIB`/`WRIB`); the other scalars use a byte address and an instruction corresponding to the size. |
| Interface | The reference carries the address of the instance and the label numbers of the implemented methods. An indirect call uses `CAI`. |
| An array of references of inferred length in a component | A hidden member holds the storage; the array descriptor carries the address and the number of elements. It is not an array allocated dynamically on a heap. |
| A constant array of supported scalars | The content is in the output in code memory. Neither writing nor a reference to an element is allowed; it is not an ordinary array variable just with an attribute. |

Do not draw conclusions about a physical address from the name of a variable or from expectations from C#. `X` in the calling convention is the base of the instance; the same letter in the designation of the Mosaic I/O areas has another meaning.

### Layout of data types

- `bool` members declared one after another occupy bits from zero and, after eight, continue in the next byte. Arrays, nested structures and other members start on a new byte. A `bool` array has bit elements from the start of a byte and a size rounded up to whole bytes. After an array, the next member again starts on a new byte.
- `byte`/`sbyte`: 1 B, `short`/`ushort`: 2 B, `int`/`uint`/`float`/`time`/`tod`: 4 B, `date`/`dt`/`double`: 8 B. `date` and `dt` use the LREAL representation in seconds since 1970, `tod` milliseconds since midnight. An enumeration has the storage of its underlying type.
- `string[N]` has a capacity of N bytes of text and another byte for the terminator. A tracked `string[N tracked]` also adds a byte of flags. Its actual size cannot be derived from the number of characters. See [strings and encoding](/retezce-kodovani/).
- The rules of `sizeof`, the physical layout in Mosaic and the set of types safe for **constant offsets** are not the same thing. For example, a separate `bool` gives 1 in `sizeof`, but in a structure it usually takes up a single bit. `sizeof` rejects some unverified layouts; the test `SizeofLayoutTests.cs` also has examples in which it rejects an unknown combination.

### Two ways of computing the offset of a member

The default emission does not assume that it knows all the offsets before the build. For a member accessible through a reference, it uses the difference between the address of the member and the base of a sample instance. This offset is stored in P58 and added in later accesses. A bit member needs work in bits.

With a verified form of the structure, the project option `constantOffsets` allows a direct constant to be used instead of reading a cell. It is **turned off by default**. The rule in `StructLayout.cs` is empirical, not an ABI guaranteed by the manufacturer. `*.layout.json` gives the expected cells of the published mirrors and of the sample structures; after the Mosaic compilation, the values are compared with the map. If they do not match, an output with constant offsets must not be uploaded. For types without a verified rule, for example IEC structures or tracked strings, the optimization cannot be applied mechanically.

## Target profiles and two different limits

| Target | Meaning | Limit of calls from an ordinary process | Limit of the initialization chain |
| --- | --- | ---: | ---: |
| F2 | Foxtrot 2, series I | 17 | 24 |
| K | CP-1000 | 16 | 16 |
| L | CP-1001 | 24 | 24 |

The values are limits in `CompilationOptions`, not a promise that a frame of any size will fit at this depth. For K, 16 is a conservative verified value. For L, experiment X12 also gives the dependence on the size of the frame (a chain with frames of 100 B passed at 24 levels, with 200 B it did not). Do not automatically transfer these results to other versions of the PLC or Mosaic.

The **expression evaluation stack** has an independent limit of eight levels. The backend can rewrite a deep expression into auxiliary values in the frame. This reduces the immediate evaluation depth, but the frame can grow. If the expression does not fit in eight levels even after being rewritten, the build ends (error [TK9002](/diagnostika-taktu/#tk9002)).

In diagnosis, separate compilation from the run: F2 uses MosaicL and a separate simulator; K and L use compilation and the simulator in the Mosaic GUI. In integration measurements, distinguish the build, the run of the simulator and a physical PLC. The background for the layout and frames is in `docs/design-decisions.md` (D-003, D-004, D-042, D-043, D-056, D-061, D-075, D-083) and in the regressions `FrameSizeTests.cs`, `SizeofLayoutTests.cs` and `ConstantOffsetTests.cs`.
