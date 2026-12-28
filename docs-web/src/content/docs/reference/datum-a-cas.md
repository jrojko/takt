---
title: Date, time of day and time interval
slug: datum-a-cas
description: Literals, calendar constructions, ranges and time arithmetic.
sidebar: { order: 13 }
grammars: [Time, dateLiteral, todLiteral, dtLiteral]
diagnostics: [TK0007, TK0010, TK0011, TK2004, TK2109]
related: [skalarni-typy, typove-konverze]
implementation: [generovani-xpro]
sources: [TaktCompiler/Takt.g4, TaktCompiler/src/Takt.Syntax/Parsing/AstBuilder.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Calendar.cs, TaktCompiler/src/Takt.Compiler/Binding/TypeRules.cs, TaktCompiler/tests/Takt.Tests/Semantics/CalendarPartTests.cs]
---

Takt has four types for dates and times. `time` expresses the length of an interval, `tod` the time since midnight without a date, `date` a calendar day and `dt` a date together with a time of day. None of them contains a time zone; writing a literal does not read the PLC clock.

```takt verify=body
time debounce = 1.5s;
date serviceDay = @2026-12-24;
tod opening = @07:00;
dt deadline = serviceDay + 7h30min;
bool beforeOpening = @06:45 < opening;
int year = deadline.Year;
static assert(@0001-01-01 < @1970-01-01);
static assert(date(9999, 12, 31) > @2106-02-06);
```

| Type | IEC | Meaning | Representation |
| --- | --- | --- | --- |
| `time` | `TIME` | An interval, can be negative | 4 B, signed milliseconds |
| `tod` | `TIME_OF_DAY` | Time of day | 4 B, milliseconds since midnight |
| `date` | `DATE` | A calendar day, always its midnight | 8 B, seconds since 1970-01-01 in LREAL |
| `dt` | `DATE_AND_TIME` | A calendar date with a time | 8 B, seconds including a fraction since 1970-01-01 in LREAL |

The default value corresponds to zero in the given representation: `0ms`, `@00:00`, `@1970-01-01` or `@1970-01-01T00:00`.

## Notation of literals

### Interval: `time`

![A time interval composed of units.](/generated/syntax/Time.svg "Time interval · time")

The literal `2h30m` represents two hours and thirty minutes. The units `d`, `h`, `min` (or `m`), `s` and `ms` follow from the largest to the smallest and do not repeat. The components can be separated by an underscore, for example `1d_2h`. Only the last unit can have a fraction, which must correspond to a whole number of milliseconds; for example, `1.5s` is 1,500 ms. The minus sign is a separate unary operator. The range of values of type `time` is from `-2147483648ms` to `2147483647ms`.

The compiler rejects an invalid composition or precision of an interval (error [TK0011](/diagnostika-taktu/#tk0011)) as well as an interval outside the range of the type `time` (error [TK0007](/diagnostika-taktu/#tk0007)).

### Calendar date: `date`

![An at sign, a year, a month and a day separated by hyphens.](/generated/syntax/dateLiteral.svg "Calendar date · date")

The literal `@1789-12-31` represents midnight at the beginning of the given day. Gregorian dates in the years 1 to 9999 are allowed. A date before 1970-01-01 has a negative number of seconds in the target representation. The year 0 does not exist.

### Time of day: `tod`

![An at sign and a time of day; the seconds and their fractional part are optional.](/generated/syntax/todLiteral.svg "Time of day · tod")

The literals `@06:30` and `@06:32:15.08` denote times of the same day, without a calendar date. The hour is in the range 0 to 23, the minute and the second in the range 0 to 59. The second has at most three decimal places.

### Date and time of day: `dt`

![An at sign, a date, a capital T and a time of day.](/generated/syntax/dtLiteral.svg "Date and time of day · dt")

The literal `@2026-12-24T18:00:00` combines a calendar date and a time of day. The capital `T` is a separator, not a designation of a time zone. The same ranges apply to the parts as for `date` and `tod`. The compiler rejects an invalid calendar value as well as an invalid time of day (error [TK0010](/diagnostika-taktu/#tk0010)).

## Arithmetic

| Operands | Result |
| --- | --- |
| `time + time`, `time - time`, `-time` | `time` |
| `time * integer`, `integer * time`, `time / integer` | `time` |
| `tod + time`, `time + tod`, `tod - time` | `tod`, without wrapping at midnight |
| `tod - tod` | `time` |
| `date` or `dt` shifted by `time` | `dt` with a precision of milliseconds |
| The difference of two values of type `date` or `dt`, even mixed | `time`, clamped to the extreme values of this type |

`date` is implicitly converted to `dt` at midnight; time values of the same type can be compared, as can the pair `date` / `dt`. Ordinary arithmetic of `time` and `tod` does not check overflow at run time; the compiler rejects overflow in the computation of a constant (error [TK2004](/diagnostika-taktu/#tk2004)). The functions `saturatingAdd` and `saturatingSub` limit the result to the extreme values of the type. An integer is converted to `int` here, so convert a run-time value of type `uint` explicitly: `t * (int)count`.

A `date` value is combined with a time of day by writing `day + (time)timeOfDay`.

The range of a time literal is not identical to the range of the result of an operation: `@25:00` is an error, but `(@23:00 + 2h).Hour` has the value 25.

## Composing from numbers: `date`, `tod`, `dt`

These functions build a date or a time of day from individual numeric components.

| Call | Result |
| --- | --- |
| `date(year, month, day)` | `date`: midnight at the beginning of the given day. |
| `tod(h, m, s[, ms])` | `tod`: a time of day without a date. |
| `dt(year, month, day, h, m, s[, ms])` | `dt`: a date with a time of day. |

```takt verify=body
date serviceDay = date(2026, 12, 24);
tod opening = tod(7, 30, 0);
dt recordedAt = dt(2026, 12, 24, 7, 30, 0, 250);
```

The time arguments `h`, `m`, `s` and `ms` mean the hour, minute, second and millisecond. The square brackets in the table indicate that `ms` can be left out; its default value is zero.

The functions accept only positional arguments of type `int` or values that can be implicitly converted to `int`. The compiler rejects a wrong number or kind of arguments (error [TK2109](/diagnostika-taktu/#tk2109)). This is not a cast: the notation `(date)n` converts a number of seconds to a date instead.

The compiler rejects invalid constant parts already at compile time (e.g. month 13, or the combination of day 31 and month 4 even in an otherwise run-time call). When an invalid combination turns up only at run time, the zero of the given type is returned, not a clamped part or a PLC exception.

A run-time construction counts toward the call depth: `date` and `tod` one level, `dt` two. For constants only, the value is composed at compile time.

## Reading parts of a date and time

A part of a date or a time interval is available as a property of the value: for example, the notation `deadline.Year` gives the property name `Year` after the dot without parentheses. The value can also be a literal written directly:

~~~takt verify=body
dt deadline = @2026-12-24T18:00;
int year = deadline.Year;            // 2026
double seconds = 1.5s.TotalSeconds;  // 1.5
~~~

| Type of the value before the dot | Read-only properties |
| --- | --- |
| `date`, `dt` | `Year`, `Month`, `Day`, `DayOfWeek` (1 = Monday, 7 = Sunday), results `int` |
| `dt` | `Date` (`date`), `TimeOfDay` (`tod`) |
| `tod`, `dt` | `Hour`, `Minute`, `Second`, `Millisecond` (`int`) |
| `time` | `TotalMilliseconds` (`int`); `TotalSeconds`, `TotalMinutes`, `TotalHours`, `TotalDays` (`double`, with a sign and a fraction) |

Both literals and composing from numbers accept the years 1 to 9999. Neither the PLC clock nor library functions guarantee the same range. The initial values of members of a type with `[IecExport]` must lie between 1970-01-01 and 2106-02-06, because they are processed by the ST compiler.

A date that does not exist is a compile-time error even when the notation has the right form:

```takt verify=body expect=TK0010
date invalid = @2100-02-29;
```

The run-time side of the compilation is described in [xPRO generation](/generovani-xpro/).
