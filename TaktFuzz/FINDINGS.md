# Errors found in the compiler

Comments in the compiler, its tests and TaktFuzz refer to errors by these numbers. All of them are fixed and guarded by tests. The descriptions say what the compiler did wrong **before the fix**.

A new error found by TaktFuzz gets the next free number N. Numbers are never used again.

## Found by TaktFuzz

| Number | Example | What happened |
| --- | --- | --- |
| N-001 | `short r = (sbyte)((short)(a));` | The narrowing to `sbyte` was lost, −18799 stayed instead of −111. |
| N-002 | `$"{(3 * v)}"`, `v` is `ushort` | The text of an intermediate result was cut to the number of digits of the narrow type. |
| N-003 | `u = $"{n:D2}"; s = (b ? "lo" : u);` | A valid program ended with TK9001. |
| N-004 | `a[i] = a[j];` for strings, `i == j` | The string became empty. |
| N-005 | a string method on an array element deep in an expression | The depth of the stack was counted too low, so the expression was not split and gave a wrong value. |
| N-006 | `(b - 2) \| a[(k--)]`, `b` is `byte` | The left operand was not taken in the width of its type when the right one had a side effect. |
| N-007 | `t = a[k & 1] + a[(k++) & 1];` for strings | The earlier operand was read only after the side effect of the later one. |
| N-008 | `m[i, ++i]` | The earlier index was read only after the side effect of the later one. |
| N-009 | `s in [t + "a"]` | `check` passed, `build` ended with TK9001. |
| N-010 | `s = a[s.Length & 3];` | The target was emptied before the index was computed from it. |
| N-011 | `clamp(x, r, 9.5)` with a constant `x` and the optimization O02 | `build` ended with TK9001. |
| N-012 | `ref IV grp = &ls;` over an array of instances with the optimization O06 | `build` ended with TK9001. |
| N-013 | `t = b ? json $$"""[{{s}}]""" : "x";` | A false warning TK2075 about the length of the text. |
| N-014 | `s += b ? json $$"""{{n}}""" : "abcdef";` | An ordinary text that did not fit was dropped as a whole instead of being truncated. |
| N-015 | `t = (string)n;`, `t` is `string[5 tracked]` | The number was truncated, but `t.Truncated` stayed `false`. |
| N-016 | a comparison of strings with a deeply nested index | `build` ended with TK9002 although the expression can be split. |
| N-017 | a JSON template of exactly 256 characters in `string[255 tracked]` | An unterminated JSON text was stored instead of an empty one. |
| N-018 | a JSON template with 33 nested brackets | `check` accepted it, the limit is 32. |
| N-019 | `static assert("a" == "a");` | A comparison of constant strings was not a constant expression. |
| N-020 | `global int[countof(g)] h; global int[4] g;` | TK2084, although the opposite order passed. |
| N-021 | `const int K = implements(T, I) ? 8 : 59;` used in an array bound | `K` got the wrong value in the whole program, without any message. |
| N-022 | `on a.E(string[K] p)` with a constant `K` of the program | TK1002, although a parameter of a method allows it. |
| N-023 | `t = !(bool)s;`, `s` is a string | The result was the opposite of the right one. |

## Found by a review

These errors were found by an earlier review of the compiler with a simpler generator of programs. Some of them are the historical mutants of TaktFuzz ([design](DESIGN.md#9-measurement-of-effectiveness-by-mutations-of-the-compiler), names `H-…`).

| Number | What happened |
| --- | --- |
| R3-01 | An intermediate result of `byte` and `ushort` was unsigned, so `1 - 2` gave 4294967295 instead of −1. |
| R3-02 | A method active twice at once in different instances overwrote its parameters. |
| R3-03 | A narrowing to `sbyte` right after one to `short` had no effect. |
| R3-04 | `?:` and `switch` cut a narrow intermediate result to its declared type. |
| R3-05 | The text of an intermediate result of `sbyte` or `short` was made in the width of its type. |
| R3-06 | A stored copy of a string could share a temporary variable with code that was already generated. |
| R3-07 | `min` and `max` over a group cut an intermediate result to the narrow type before comparing. |
| R3-08 | The formats `F0` to `F9` rounded some values just under a half up, for example `0.045` with `F2`. |
| R3-09 | MosaicL read some decimal constants of the type `double` one unit in the last place off. |
