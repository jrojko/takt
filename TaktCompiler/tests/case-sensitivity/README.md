# Test scenarios: case sensitivity (Takt 0.2)

The scenarios describe the expected behaviour of the compiler, **they are not automatic tests that were run**.

| Example | Phase | Expected result |
|---|---|---|
| `valid-identifiers.takt` | parse + semantic | OK: `state` and `State` are different members, `Takt()` matches the name of the entry point exactly. |
| `invalid-keyword.takt` | parse | Error: `Type` is not equal to the keyword `type`. |
| `invalid-entrypoint.takt` | semantic | Error: the root `program` has no method `Takt()` (only `takt()`). |
| `invalid-iec-export.takt` | semantic/export | Error: the external IEC names `Motor` and `motor` collide. |
| `invalid-public-export.takt` | semantic/export | Error: the final PUBLIC names of two members collide regardless of letter case. |

## Test with imported IEC symbols (requires a fixture)

On the IEC/Mosaic side make the symbol `EXISTINGALARMSTATE : BOOL` and put it in the imported symbol catalog. In Takt declare `extern bool ExistingAlarmState;`. An error-free binding to the same symbol is expected. When two indistinguishable IEC exports are visible, a diagnostic of ambiguity is expected.

## Test of independence from the locale

Run the syntax and semantic tests in three locales (`cs-CZ`, `en-US`, `tr-TR`) and compare identical results, especially for ASCII names containing `i/I`. `CurrentCulture` must not change the resolution of names.

Note: the validity of the single examples is defined by the language specification; the ANTLR parser was not yet generated or run for these files.
