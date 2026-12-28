# Date and time

[← Overview of language constructs and proposals](README.md)

## Current implementation

| ID | Construct | State | Implemented | Remaining |
|---|---|---|---|---|
| [T01](#t01) | IEC date and time types | Implemented |  | — |
| [T02](#t02) | Time literals – `800ms`, `2h30m` | Implemented |  | — |
| [T03](#t03) | Date literals – `@2026-12-24`, `@22:00` | Implemented |  | — |
| [T04](#t04) | Arithmetic of date and time types | Implemented |  | Run-time verification, mainly of the result of an overflow on the target. |
| [T05](#t05) | Built-in properties of date and time types | Implemented |  | Run-time verification. The day of the year and the week number are out of scope. |
| [T06](#t06) | Conversions of `time`, `tod`, `date` and `dt` | Implemented |  | — |

For `dt` the time parts are derived from `TimeOfDay`. For `tod` the milliseconds are split by integer division and a signed remainder. Values outside the usual range of a day do not wrap. For example `(@23:00 + 2h).Hour` is 25.

A shift of `date` starts from midnight of the given day. When it shifts `date` or `dt`, the compiler works with whole milliseconds and returns a calendar time of type `dt`. For example `@2026-11-24T23:59:59.999 + 1ms` is `@2026-11-25T00:00`.

```csharp
global time delay = 800ms;
global time timeout = 2h30min;
global time debounce = 1.5s;
global time offset = -5s;
global date holiday = @2026-12-24;
global tod evening = @22:00;
global dt start = @2026-12-24T18:00:00;
global dt deadline = @2026-12-24 + 18h30min;
global date startDay = (@2026-12-24T18:00:00).Date;
global double debounceSeconds = 1.5s.TotalSeconds;
```

The sources of the implementation and verification are in the [grammar of literals](../../Takt.g4), the [processing of literals](../../src/Takt.Syntax/Parsing/AstBuilder.cs), the [type rules](../../src/Takt.Compiler/Binding/TypeRules.cs), the [semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs) and the [integration scenario for date and time](../../tests/Integration/test_datetime.py).

## Proposals T

The examples in this part keep the original proposed syntax. The supported notation and scope are in the table and at the single items.

<a id="t01"></a>

### T01 – IEC date and time types

**Supported behaviour.** The types `time` (IEC TIME), `date` (DATE), `tod` (TIME_OF_DAY) and `dt` (DATE_AND_TIME). `time` and `tod` use signed 32-bit milliseconds, `date` and `dt` use seconds since 1 January 1970 in the LREAL representation. In a declaration you can write, for example, `tod opening = @07:00;`. Time types can be passed as scalar values and used as ports, members and array elements. The compiler keeps the compatible representation in IEC calls and in the adapter. The long IEC variants (`LTIME` and others) have no mapping in the language. [Types and IEC mapping](../../src/Takt.Compiler/Symbols/Symbols.cs), [generation of types](../../src/Takt.Backend.XPro/XProEmitter.cs), [tests of the mapping](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [integration example](../../tests/verify/DateTime.takt).

**Difficulty:** 2–3 · **Usefulness:** 5

**Reason:** a natural expression of time intervals, calendar plans and time of day, with type compatibility with IEC.

| Proposed name in Takt | IEC type | Meaning |
|---|---|---|
| `time` | `TIME` | Length of an interval |
| `date` | `DATE` | Calendar date |
| `timeofday` | `TOD` / `TIME_OF_DAY` | Time within a day |
| `datetime` | `DT` / `DATE_AND_TIME` | Date and time |

```csharp
time timeout = 5m;
timeofday opening = @07:00;
```

**Implementation:** mapping to the native types of the target IEC environment; define the allowed conversions and ranges. For `TIME` the usual Foxtrot representation as signed 32 bits in milliseconds is considered; verify the representation of the other types in the target backend too. Include the long IEC variants (`LTIME`, `LDATE`, `LTOD`, `LDT`) only after the support of the concrete PLC generation and Mosaic is verified. Timers use a monotonic source of time, calendar data the RTC.

<a id="t02"></a>

### T02 – Time literals – `800ms`, `2h30m`

**Supported behaviour.** Literals such as `800ms`, `2h30m`, `1d_2h` and `1.5s`. The units `d`, `h`, `min`/`m`, `s`, `ms` must be in descending order without repetition. Only the last unit may have a fraction, and it must come out in whole milliseconds. The notation `-5s` is a unary minus, including the lower limit `-2147483648ms`.

The lexer recognizes the token, the AST verifies the order, precision and range and stores whole milliseconds. The positive maximum is `2147483647ms`. [Grammar](../../Takt.g4), [conversion of the literal](../../src/Takt.Syntax/Parsing/AstBuilder.cs), [lexer tests](../../tests/Takt.Tests/Syntax/LexerTests.cs), [AST tests and limits](../../tests/Takt.Tests/Syntax/AstTests.cs).

**Difficulty:** 1–2 · **Usefulness:** 5

**Reason:** very frequent time constants without a needless prefix or manual conversion to milliseconds.

```csharp
time debounce = 50ms;
time timeout = 2h30m;
time delay = 1.5s;
time offset = -5s;
```

**Implementation:** the lexer recognizes composite units `d`, `h`, `m`, `s`, `ms` in descending order, optionally with underscores between the parts; a decimal part only at the last. Convert through exact integer/decimal arithmetic, check representability and range. Handle the negative sign as a unary operator with the minimum negative value treated. `us`/`ns` only with a corresponding type. No run-time overhead.

<a id="t03"></a>

### T03 – Date literals – `@2026-12-24`, `@22:00`

**Supported behaviour.** The literals start with the character `@`. The form `@2026-12-24` has the type `date`, `@22:00` the type `tod` and `@2026-12-24T18:00:00` the type `dt`. The date must be from `0001-01-01` to `9999-12-31` inclusive (the proleptic Gregorian calendar). The time part accepts values up to `23:59:59.999` and at most three decimal places in seconds.

The combined notation requires a capital `T` and the whole literal has a meaning without a time zone. The AST checks that the date exists in the calendar, the range of hours and the precision, and makes a constant in the representation of the type [T01](#t01). [Grammar](../../Takt.g4), [validation of the text](../../src/Takt.Syntax/Parsing/AstBuilder.cs), [lexer and AST tests](../../tests/Takt.Tests/Syntax/AstTests.cs), [integration scenario](../../tests/Integration/test_datetime.py).

**Difficulty:** 1–2 · **Usefulness:** 4

**Reason:** unambiguous and readable entry of daily schedules and calendar values.

```csharp
date holiday = @2026-12-24;
tod evening = @22:00;
dt start = @2026-12-24T18:00:00;
```

**Implementation:** the prefix `@` distinguishes the literal from an arithmetic expression; the form determines the resulting type. A check of calendar validity, range and precision; for time of day an optional second, for seconds an optional decimal part. Without time zones and implicit UTC conversions for now; the platform and the configuration of the project determine the meaning of the RTC/time zone.

<a id="t04"></a>

### T04 – Arithmetic of date and time types

**Implemented scope.** `time ± time`, multiplication and division of `time` by an integer, unary minus, `tod ± time`, `time + tod`, `tod − tod`, comparison, a shift of `date`/`dt` and the difference of `date`/`dt` pairs. Overflow of the operators behaves as for `int`; `saturatingAdd` and `saturatingSub` are available for `time`.

**Supported behaviour.** `time` supports the sum and difference of intervals and multiplication and division by an integer by the table above. `tod` can be shifted by an interval in both directions, the difference of two `tod` values returns `time`. The values do not wrap automatically over midnight. A shift of `date` or `dt` by an interval always returns `dt`, for example `@2026-12-24 + 18h30m`. Comparison allows the same time types and a mixed pair `date`/`dt`.

The operator `-` between two values of type `date` or `dt` returns a signed interval `time`. `date` in both positions means midnight. The compiler evaluates the operands once from left to right, rounds each to whole milliseconds and subtracts them in LREAL. It limits the result to the range `−2147483648…2147483647 ms` before the conversion to `time`. The same rule applies when constants are evaluated. [Operator rules](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [tests of constants](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [tests of xPRO instructions](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs).

**Difficulty:** 2–3 · **Usefulness:** 5

**Reason:** to use natural operators instead of explicit calls of specialized IEC functions.

```csharp
time elapsed = now - start;
datetime deadline = start + 30m;
timeofday closing = opening + 12h;
if (now >= deadline) Stop();
```

**Overflow.** The range of `time` and `tod` is 32 bits in milliseconds with a sign (`−2147483648…2147483647`). The operators `+`, `-`, `*`, `/` and unary `-` behave as for `int`: an overflow of a constant expression is the error TK2004, and at run time the compiler neither checks nor limits the result. Wrapping as for integers is expected, but for `time` it is not separately verified on the target. The [target](../../../docs/developers/platform.md#integer-division) determines the division of the smallest value by `-1`. An interval computed as `now - start` from a free-running counter comes out right over a wrap if the actual time does not exceed the range of `time`. The built-in `after`, `every` and `duration` measure time with their own unsigned arithmetic and these rules do not concern them. Wrapping does not mean wrapping of time over midnight.

**Saturation on request.** `saturatingAdd(x, y)` and `saturatingSub(x, y)` over `time` ([L55](basics.md#l55)) stop the result at the extreme value, for example when operating time is summed `total = saturatingAdd(total, step)`. They compute in `LREAL`, which adds about 20 instructions compared with the operator. There are no such functions for `tod`. The difference of `date`/`dt` pairs is always limited to the range of `time`, as described above. Calls of IEC functions such as `ADD_TIME` are governed by the library.

The run-time behaviour is verified by the sample [Block1](../../tests/verify/Block1.takt) with the script [test_block1.py](../../tests/Integration/test_block1.py), not yet run. [Overflow tests](../../tests/Takt.Tests/Semantics/TimeOverflowTests.cs).

<a id="t05"></a>

### T05 – Built-in properties of date and time types

**Implemented scope.** `Year`, `Month`, `Day` and `DayOfWeek` on `date` and `dt`. `Date` and `TimeOfDay` on `dt`. `Hour`, `Minute`, `Second`, `Millisecond` on `dt` and `tod`. `TotalMilliseconds`, `TotalSeconds`, `TotalMinutes`, `TotalHours`, `TotalDays` on `time`.

**Supported behaviour.** `now.TimeOfDay` and `now.Date` return the time of day and the midnight of the given day. `todayClock.Hour` returns the integer part for values outside an ordinary day too. For example `1.5s.TotalSeconds` is a `double` with the value 1.5. The names of the properties are case-sensitive, the receiver is evaluated once and the properties are read-only. The binder selects the properties by the type of the receiver and folds constants, and the lowering uses calendar conversions, integer division or division in LREAL. [Binding of properties](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs), [IR](../../src/Takt.Compiler/IR/FunctionLowering.cs), [tests of values, types and writes](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [tests of xPRO instructions](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs).

`Year`, `Month` and `Day` on `date` and `dt` return `int` by the Gregorian calendar; for `dt` it is the calendar day that contains the given moment, without time zones. The same algorithm computes the result at compile time and at run time. The day of the year and the week number are out of scope. [Tests of calendar parts](../../tests/Takt.Tests/Semantics/CalendarPartTests.cs).

`DayOfWeek` on `date` or `dt` returns an `int` from 1 (Monday) to 7 (Sunday). For `dt` the calendar day that contains the given moment is used. For example `@1970-01-01.DayOfWeek` is 4 and `(@1970-01-01 - 1ms).DayOfWeek` is 3. The computation works at compile time and at run time.

**Difficulty:** 2–3 · **Usefulness:** 4

**Reason:** easy access to single time parts and conversions without repeated helper functions.

```csharp
now.Year
now.Month
now.DayOfWeek
now.Date
now.TimeOfDay
elapsed.TotalSeconds
elapsed.TotalMilliseconds
```

**Open scope.** Further calendar parts, such as the day of the year and the week number, remain a proposal. Other read properties are described in [L56](basics.md#l56), [V15–V16](expressions-and-conversions.md#v15) and [X29–X30](strings.md#x29).

<a id="t06"></a>

### T06 – Conversions of `time`, `tod`, `date` and `dt`

When rewriting from ST, use the expression `d + (time)t` instead of `CONCAT_DATE_TOD(d, t)`, `d + t` instead of `ADD_DT_TIME(d, t)`
and `a - b` instead of `SUB_DT_DT(a, b)`. Unlike these operations, the calendar clock of the PLC is
a service of the platform: `GetDateTime()` requires SysLib. `Cycle.Now` reads the millisecond counter, not the date and time.

**Difficulty:** 2–3 · **Usefulness:** 5

`date` extends implicitly to `dt` at midnight. The explicit notation `(T)x` converts `time` and `tod` to integers and back in milliseconds, including `(time)todValue` and `(tod)interval`. Conversions between `date` or `dt` and an integer work in seconds since 1 January 1970. The conversion to an integer rounds the seconds, `(date)n` and `(date)stamp` drop the time of day. `(tod)stamp` returns the milliseconds since midnight. A conversion of `date` to `tod` and a direct conversion from a real number are not supported.

**Composition from numbers (D-081).** `date(2026, 12, 24)`, `tod(18, 30, 0)`, `tod(18, 30, 0, 500)` and `dt(2026, 12, 24, 18, 30, 0)` (also with milliseconds) compose a value from parts of type `int`. A constant call is the same as a literal and an invalid constant part is TK0010. At run time a part out of range or a nonexistent date gives zero (`@1970-01-01`, `@00:00`, `@1970-01-01T00:00`), neither an error nor a clamp; valid dates are `0001-01-01` to `9999-12-31`, the same as for literals. Dates before the epoch have a negative number of seconds; the range of IEC functions and of the display in Mosaic can differ. In a declaration of a member of an exported IEC block the initializer keeps the original range 1970-01-01 to 2106-02-06; a value outside it can be assigned in Takt code. [Binding](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Calendar.cs), [run-time functions](../../src/Takt.Compiler/Calendar/CalendarRuntime.takt), [tests](../../tests/Takt.Tests/CodeGen/CalendarPartsTests.cs), [integration example](../../tests/verify/CalendarParts.takt), [integration scenario](../../tests/Integration/test_calendarparts.py).

For example `int ms = (int)1.5s;` gives 1500 and `tod clock = tod(@2026-12-24T18:00);` the time of day 18:00. The type rules fold constants and verify representability, xPRO uses LREAL conversions, rounding and `SCNV` for `dt` → `tod`. [Conversion rules](../../src/Takt.Compiler/Binding/TypeRules.cs), [xPRO generation](../../src/Takt.Backend.XPro/XProEmitter.cs), [semantic tests](../../tests/Takt.Tests/Semantics/SemanticPositiveTests.cs), [integration example](../../tests/verify/DateTime.takt), [integration scenario](../../tests/Integration/test_datetime.py).
