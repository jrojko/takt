# Byte behaviour of strings: F2

Verified in a local simulator CP-2000 (F2), Mosaic 2026.1, 4 December 2026.
The series K and a real PLC were not part of this measurement.

## Results

Bytes are written directly to the input variable over EPSNET and the outputs are read as
bytes too. The checks use ASCII, CP1250 and UTF-8. The table also keeps the original
measurement with the IEC notation before it was removed. The current scenario checks the Takt
methods, which use native xPRO string instructions.

| Operation | Result for UTF-8 `AČ😀Z` |
|---|---|
| Memory contents from the section `#data byte` | `41 C4 8C F0 9F 98 80 5A`, a zero after the text in memory |
| `LEN(src)`, `src.Length` | 8 bytes, not 4 characters |
| `FIND(src, "Z")`, `src.IndexOf("Z")` | 8 in IEC, 7 in Takt |
| Search for the four bytes of the emoji | 4 in IEC, 3 in Takt |
| `LEFT(src, 2)`, `src.Left(2)` | `41 C4`: an incomplete sequence for Č |
| `RIGHT(src, 2)`, `src.Right(2)` | `80 5A`: the last byte of the emoji and Z |
| `MID(src, 2, 2)`, `src.Substring(1, 2)` | `C4 8C`: the whole Č, because the cut happens to respect the boundaries |
| `INSERT(src, "Z", 2)` | `41 5A C4 8C F0 9F 98 80 5A`: before the second byte |
| `src.Insert(2, "Z")` | `41 C4 5A 8C F0 9F 98 80 5A`: before the third byte |
| `DELETE(src, 1, 3)`, `src.Remove(2, 1)` | `41 C4 F0 9F 98 80 5A`: the second byte of Č removed |
| `REPLACE(src, "Z", 1, 3)`, `src.Replace(2, 1, "Z")` | `41 C4 5A F0 9F 98 80 5A`: the second byte of Č replaced |
| Assignment of a run-time value to `string[2]` | `41 C4`: truncation by bytes, without a UTF-8 check |

On the tested data `STRING_TO_UPPER` and `STRING_TO_LOWER` from ConvertLib V28
change ASCII letters, not the tested letters with diacritics in CP1250 or UTF-8.
It is not a Unicode case conversion. The test does not go through the whole table
of bytes; it measures neither JSON validation nor its overhead.

## Reproduction

1. Compile `StringBytes.taktproj` for F2. The generated `StringBytes.mos`
   should have for the literal `utf8"AČ😀Z"` the sequence `65,196,140,240,159,152,128,90,0`
   in the section `#data byte`. In the original measurement this sequence was inserted into xPRO
   by hand; the current compiler writes it from the literal.
2. Build in MosaicL with the libraries from the project and run in a **local**
   F2 simulator by the [guide](../../../docs/mosaicl-and-simulator.md).
3. Run `python -I test_stringbytes.py 127.0.0.1:<port> <Mosaic project folder>`.
   The test writes the input bytes to the given simulator and prints the results in hex.

## Explicit conversions of ConvertLib V28

A separate test on a local F2 simulator (CP-2000), 4 December 2026.
`CP1250_TO_UTF8(maxLen: limit, cp1250: ref src, utf8: ref dst)` and
`CP1251_TO_UTF8(maxLen: limit, cp1251: ref src, utf8: ref dst)` work in Takt
as ordinary calls of an IEC library. Both parameters passed by `ref` are
`string[255]`. `maxLen` is the size of the target buffer **including the final zero**
(256 for a full `string[255]`). The resulting text is written to `dst`;
the return value has the type `uint` (IEC UDINT).

* With full capacity CP1250 `Příliš` gave 9 bytes and CP1251 `Привет` 12 bytes.
  The return values matched the real lengths.
* For `A€Z` and `maxLen = 5` both functions stored `A€` and returned 4.
  For `maxLen = 4` they stored only `A` and a zero, but **returned 2 instead of 1**.
  In these cases the output ended before the character that no longer fitted;
  the returned number is not safe to use as the length for sending.
* The undefined byte `81` in CP1250 and `98` in CP1251 was replaced with `EF BF BD`
  (U+FFFD). The functions reported no error; they returned 3.

Usable as an on-demand conversion at run time where truncation cannot happen. A safe
interface must decide separately how to recognize truncation and whether it accepts
a replacement character. Do not convert in place (the same source and target can overwrite
unread input when the text expands). The time overhead, the series K and the opposite direction
`UTF8_TO_CP125x` were not measured.
