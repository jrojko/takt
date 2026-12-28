"""Evaluation rules of dates and times, written from the specification. All values are whole milliseconds."""
from .scalars import TARGET_DEFINED, s32

REF = "docs-web/src/content/docs/reference"
CAS = "TaktCompiler/docs/language-constructs/date-and-time.md"

RULES = {
    "S-TIME-01": (f"{REF}/datum-a-cas.md", "time and tod are signed 32-bit milliseconds; + - * / and unary minus behave like those "
                                "of int, a run-time overflow wraps"),
    "S-TIME-02": (f"{CAS}#T04", "a shifted date or dt is a dt in whole milliseconds; it may reach another day"),
    "S-TIME-03": (f"{CAS}#T04", "the difference of two dates or dts is a time limited to the range of time"),
    "S-TIME-04": (f"{REF}/datum-a-cas.md", "values of one type compare by time; a date compares with a dt as its midnight"),
    "S-TPROP-01": (f"{REF}/datum-a-cas.md", "Year, Month, Day and DayOfWeek (1 Monday to 7) of the calendar day that contains the "
                                 "value, in the proleptic Gregorian calendar"),
    "S-TPROP-02": (f"{REF}/datum-a-cas.md", "Hour, Minute, Second and Millisecond by signed division and remainder, of a dt from "
                                 "its TimeOfDay; Date is the midnight and TimeOfDay the time since it"),
    "S-TPROP-03": (f"{REF}/datum-a-cas.md", "TotalMilliseconds is an int, the other totals are double quotients"),
    "S-TCONV-01": (f"{REF}/konverze.md", "time and tod convert to integers, back and to each other by milliseconds"),
    "S-TCONV-02": (f"{REF}/konverze.md", "date and dt convert to int and uint by seconds, rounded; a value outside the type or in "
                                 "the middle of two seconds is treated as defined by the target"),
    "S-TCONV-03": (f"{REF}/konverze.md", "an integer converts to date and dt by seconds; a date drops the time of day"),
    "S-MAKE-01": (f"{REF}/datum-a-cas.md", "date(), tod() and dt() compose a value from numbers, left to right; one part out of its "
                                "range or a day that does not exist gives zero"),
}

DAY = 86400000
UNITS = {"Hour": 3600000, "Minute": 60000, "Second": 1000, "Millisecond": 1}
TOTALS = {"TotalSeconds": 1000.0, "TotalMinutes": 60000.0, "TotalHours": 3600000.0, "TotalDays": 86400000.0}
LENGTHS = (31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31)


def leap(y):
    return y % 4 == 0 and (y % 100 != 0 or y % 400 == 0)


def month_days(y, m):
    return 29 if m == 2 and leap(y) else LENGTHS[m - 1]


def days_before(y):
    """Days from 0001-01-01 to the first of January of the year y."""
    n = y - 1
    return 365 * n + n // 4 - n // 100 + n // 400


EPOCH = days_before(1970)


def from_date(y, m, d):
    """Milliseconds of the midnight of a day, or None when it does not exist in the years 1..9999."""
    if not (1 <= y <= 9999 and 1 <= m <= 12 and 1 <= d <= month_days(y, m)):
        return None
    return (days_before(y) + sum(month_days(y, k) for k in range(1, m)) + d - 1 - EPOCH) * DAY


FIRST, LAST = from_date(1, 1, 1), from_date(9999, 12, 31) + DAY - 1


def to_date(ms):
    """(year, month, day) of the day that contains the instant."""
    n = ms // DAY + EPOCH
    y = n * 400 // 146097 + 1
    while days_before(y) > n:
        y -= 1
    while days_before(y + 1) <= n:
        y += 1
    n -= days_before(y)
    m = 1
    while n >= month_days(y, m):
        n -= month_days(y, m)
        m += 1
    return y, m, n + 1


def from_time(h, m, s, ms=0):
    if not (0 <= h <= 23 and 0 <= m <= 59 and 0 <= s <= 59 and 0 <= ms <= 999):
        return None
    return h * 3600000 + m * 60000 + s * 1000 + ms


def make(kind, args):
    """S-MAKE-01; None when a part is invalid."""
    if kind == "date":
        return from_date(*args)
    if kind == "tod":
        return from_time(*args)
    d, t = from_date(*args[:3]), from_time(*args[3:])
    return None if d is None or t is None else d + t


def midnight(ms):
    return ms // DAY * DAY


def in_calendar(ms):
    return FIRST <= ms <= LAST


def limit(ms):
    """S-TIME-03"""
    return min(max(ms, -2**31), 2**31 - 1)


def cut(a, b):
    """Signed division toward zero."""
    q = abs(a) // abs(b)
    return q if (a < 0) == (b < 0) else -q


def prop(name, v, kind):
    """The property of a value of the type kind (time, tod, date, dt)."""
    if name == "TotalMilliseconds":
        return v
    if name in TOTALS:
        return v / TOTALS[name]
    if name == "Date":
        return midnight(v)
    if name == "TimeOfDay":
        return v % DAY
    if name in UNITS:
        if kind == "dt":
            v %= DAY
        if name == "Hour":
            return cut(v, UNITS[name])
        above = {"Minute": 3600000, "Second": 60000, "Millisecond": 1000}[name]
        return cut(v - cut(v, above) * above, UNITS[name])
    if name == "DayOfWeek":
        return (v // DAY + 3) % 7 + 1                       # 1970-01-01 was a Thursday (T05)
    return to_date(v)[("Year", "Month", "Day").index(name)]


def seconds(ms, t):
    """S-TCONV-02"""
    q, rest = divmod(ms, 1000)
    q += rest > 500
    return TARGET_DEFINED if rest == 500 or not t.fits(q) else q


def exact(op, x, y, calendar):
    """The exact result of an operator with a time, tod, date or dt; the caller wraps it or checks its range."""
    if op == "-" and calendar == 2:                         # two dates or dts
        return limit(x - y)
    return {"+": lambda: x + y, "-": lambda: x - y, "*": lambda: x * y, "/": lambda: cut(x, y)}[op]()


def run(op, x, y, calendar):
    """The same at run time."""
    if op == "/" and (y == 0 or x == -2**31 and y == -1):
        return TARGET_DEFINED
    r = exact(op, x, y, calendar)
    return r if calendar else s32(r)
