"""date, tod and dt composed from numbers at run time (tests/verify/CalendarParts.takt, D-081): valid dates and times, the
limits 0001-01-01 and 9999-12-31, leap years, month lengths, invalid parts (zero value, never an error), calls as
arguments, and a round trip over the former 32-bit range in the PLC. argv: <host:port> <project dir>"""
import datetime
import sys
import time

from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
P = "__ROOT~"
EPOCH = datetime.date(1970, 1, 1)


def date_seconds(y, m, d):
    try:
        value = datetime.date(y, m, d)
    except (ValueError, OverflowError):
        return None
    return (value - EPOCH).days * 86400


def clock_ms(h, mi, s, ms):
    if 0 <= h <= 23 and 0 <= mi <= 59 and 0 <= s <= 59 and 0 <= ms <= 999:
        return ((h * 60 + mi) * 60 + s) * 1000 + ms
    return None


def run(y, m, d, h=12, mi=34, s=56, ms=789):
    for name, value in (("YEAR", y), ("MONTH", m), ("DAY", d), ("HOUR", h), ("MINUTE", mi), ("SECOND", s), ("MILLI", ms)):
        p.set("G_" + name, value)
    settle()
    names = ("DATESEC", "TODMS", "TOD3MS", "DTSEC", "MSDATE", "MSSTAMP", "MSCLOCK", "MSISLITERAL", "STORMVALID", "NESTEDSEC", "ORDERED",
             "CONSTOK")
    v = dict(zip(names, p.get_many(*[P + n for n in names])))
    day = date_seconds(y, m, d)
    full = clock_ms(h, mi, s, ms)
    short = clock_ms(h, mi, s, 0)
    expected = {
        "DATESEC": day or 0,
        "TODMS": full or 0,
        "TOD3MS": short or 0,
        "DTSEC": 0 if day is None or short is None else day + short // 1000,
        "MSDATE": 0 if day is None or full is None else day,
        "MSSTAMP": 0 if day is None or full is None else (day * 1000 + full) / 1000,
        "MSCLOCK": 0 if day is None or full is None else full,
        "MSISLITERAL": (y, m, d, h, mi, s, ms) == (2024, 2, 29, 12, 34, 56, 789),
        "STORMVALID": (day or 0) > date_seconds(1992, 2, 24),
    }
    first = date_seconds(y, 1, 1)
    month_one = date_seconds(2000, m, 1)
    # nested: year of date(y, 1, 1), month of date(2000, m, 1), day of date(y, m, d); an invalid inner date is 1970-01-01
    ny = y if first is not None else 1970
    nm = m if month_one is not None else 1
    nd = d if day is not None else 1
    expected["NESTEDSEC"] = date_seconds(ny, nm, nd) or 0
    expected["ORDERED"] = (day or 0) >= (date_seconds(y, m, 1) or 0)
    expected["CONSTOK"] = True
    wrong = {k: (v[k], e) for k, e in expected.items() if v[k] != e}
    p.check(f"{y}-{m}-{d} {h}:{mi}:{s}.{ms}: date {expected['DATESEC']}, tod {expected['TODMS']}, dt {expected['DTSEC']}",
            not wrong, wrong)


# dates: limits, leap days, month lengths
for date in [(1970, 1, 1), (1970, 1, 2), (1969, 12, 31), (2106, 2, 6), (2106, 2, 7), (2106, 3, 1), (2107, 1, 1),
             (1, 1, 1), (100, 2, 29), (400, 2, 29), (1899, 12, 31), (1900, 2, 29), (2400, 2, 29),
             (2000, 2, 29), (2024, 2, 29), (2023, 2, 28), (2023, 2, 29), (2100, 2, 28), (2100, 2, 29), (2100, 3, 1),
             (2096, 2, 29), (1992, 2, 24), (1992, 2, 25), (2026, 12, 31), (2024, 3, 1)]:
    run(*date)
for year in (2023, 2024):
    for month in range(1, 13):
        last = (datetime.date(year + month // 12, month % 12 + 1, 1) - datetime.timedelta(days=1)).day
        run(year, month, last)
        run(year, month, last + 1)
# invalid parts: the value 0xFFFF of the Davis station (2127-15-31), zero, negative and huge numbers
for date in [(10000, 1, 1), (2127, 15, 31), (2024, 0, 1), (2024, 13, 1), (2024, 1, 0), (2024, 1, -1), (2024, -1, 1), (0, 1, 1),
             (-2024, 1, 1), (2147483647, 1, 1), (-2147483648, 1, 1), (2024, 2147483647, 1), (2024, 1, -2147483648)]:
    run(*date)
# times: limits and one part out of range at a time
for clock in [(0, 0, 0, 0), (23, 59, 59, 999), (24, 0, 0, 0), (0, 60, 0, 0), (0, 0, 60, 0), (0, 0, 0, 1000), (-1, 0, 0, 0),
              (0, -1, 0, 0), (0, 0, -1, 0), (0, 0, 0, -1), (2147483647, 0, 0, 0), (12, 34, 56, 1)]:
    run(2024, 2, 29, *clock)
    run(1970, 1, 1, *clock)       # the zero date is valid: a valid time of it stays
    run(2023, 2, 29, *clock)      # an invalid date gives the zero dt whatever the time
run(1969, 12, 31, 23, 59, 59, 999)
run(1969, 12, 31, 0, 0, 0, 0)
run(2106, 2, 6, 23, 59, 59, 999)
run(9999, 12, 31, 23, 59, 59, 999)

# all dates in the former 32-bit range, computed in the PLC: date(at.Year, at.Month, at.Day) == at, and the day after a month end is invalid
p.set("G_SWEEP", True)
end = time.time() + 180
while time.time() < end and p.get(P + "SWEEPDAY") <= 49709:
    time.sleep(0.5)
days, errors = p.get_many(P + "SWEEPDAY", P + "SWEEPERRORS")
p.check("round trip over all 49710 days finished", days == 49710, days)
p.check("round trip over all 49710 days without a difference", errors == 0, errors)

c1 = p.get(P + "CYCLES")
settle(0.3)
p.check("program keeps running", p.get(P + "CYCLES") > c1, c1)
p.set("G_SWEEP", False)
p.finish()
