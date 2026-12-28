"""Runtime test of tests/verify/DateTime.takt: date, tod and dt (D-047). argv: <host:port> <project dir>"""
import sys
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
R = "__ROOT~"
D_2026_11_24 = 1795478400.0          # @2026-11-24 in seconds since 1970 (X13)
DT1 = D_2026_11_24 + 11 * 3600 + 38 * 60 + 52.35
DT_IN = D_2026_11_24 + 15 * 3600 + 30 * 60 + 20.5


def eq(label, name, expected, tol=None):
    v = p.get(name if name.startswith("G_") else R + name)
    ok = v == expected if tol is None else abs(v - expected) <= tol
    p.check(f"{label}: {name} = {expected}", ok, v)


p.set("G_TODIN", 10 * 3600 * 1000)   # @10:00
p.set("G_TIN", 3600 * 1000)          # 1h
p.set("G_DIN", D_2026_11_24)
p.set("G_DTIN", DT_IN)
p.set("G_ISECS", 1795534220)
p.set("G_USECS", 4000000000)
p.set("G_IIDX", 1)
settle(0.4)

# literals and initial values (LDQ date/dt, LD tod)
eq("@06:32:15.08", "TOD1", 23535080)
eq("@2026-11-24", "D1", D_2026_11_24)
eq("@2026-11-24T11:38:52.35", "DT1", DT1, 1e-6)
eq("date array initializer @2026-12-31", "DATES[1]", 1798675200.0)
eq("tod array initializer @23:59:59.999", "TODS[2]", 86399999)
eq("dt global with initial value", "G_GSTAMP", DT1, 1e-6)

# comparisons
p.check("tod < : @10:00 < @12:00", p.get(R + "BEFORENOON"))
p.check("date == (EQDF)", p.get(R + "SAMEDAY"))
p.check("dt > (GTDF): 15:30 > 11:38", p.get(R + "LATERDT"))
p.check("date <= dt (date widened to its midnight)", p.get(R + "DATELEDT"))
p.check("dt != (EQDF NEG)", p.get(R + "NOTEQUAL"))
p.check("folded @2026-01-01 < @2026-01-02", p.get(R + "CONSTLT"))

# tod arithmetic
eq("tod + time", "PLUS", 11 * 3600 * 1000)
eq("tod - time", "MINUS", 9 * 3600 * 1000)
eq("tod - tod -> time", "DIFF", 36000000 - 23535080)
eq("folded @12:00 - @06:00", "CONSTDIFF", 6 * 3600 * 1000)

# conversions
eq("date(dt) keeps the day (15:30 must not round up)", "DAYOF", D_2026_11_24)
eq("tod(dt) = 15:30:20.5 (SCNV DT_TO_TOD)", "CLOCK", 55820500)
eq("date -> dt implicitly", "WIDENED", D_2026_11_24)
eq("uint(dt) rounds .5 up (RNDD)", "SECS", 1795534221)
eq("int(date)", "DATESECS", 1795478400)
eq("date(int seconds) drops the time of day", "FROMSECS", D_2026_11_24)
eq("dt(uint 4000000000)", "DTFROMSECS", 4000000000.0)
eq("int(tod)", "TODMS", 36000000)
eq("tod(time)", "TODFROMTIME", 3600000)
eq("time(tod)", "TIMEFROMTOD", 36000000)

# PLC clock (SysLib) and native calendar arithmetic
p.check("GetDateTime() plausible, date(now) <= now", p.get(R + "NOWPLAUSIBLE"), (p.get(R + "NOW"), p.get(R + "TODAY")))
eq("date + time of day", "COMBINED", D_2026_11_24 + 36000)
eq("dt - dt in ms", "SPAN", round((DT_IN - DT1) * 1000))
eq("dt + 1h", "LATER", DT1 + 3600, 1e-6)

# arrays, functions, components
eq("date parameters, local and return value: Later()", "LASTDATE", 1798675200.0)
eq("dt array element written with a dynamic index (WRIQ)", "DTS[1]", DT_IN)
eq("dt array element read with a dynamic index (LDIQ)", "COPYBACK", DT_IN)
eq("foreach over tod array: 2 later than 10:00", "COUNTLATE", 2)
eq("global dt copied", "STAMPCOPY", DT1, 1e-6)
p.check("tod in-port and tod/date parameters: window open at 10:00 >= 08:00", p.get(R + "WINDOWOPEN"))
eq("date member set in a method", "WINDOW~LASTOPENED", D_2026_11_24)

# second set of inputs
p.set("G_TODIN", 7 * 3600 * 1000)          # @07:00
p.set("G_DTIN", D_2026_11_24 + 0.4)        # 00:00:00.4 -> rounds down
settle(0.3)
p.check("window closed at 07:00", not p.get(R + "WINDOWOPEN"))
eq("uint(dt) rounds .4 down", "SECS", 1795478400)
eq("tod(dt) = 00:00:00.400", "CLOCK", 400)
p.check("dt > dt1 now false", not p.get(R + "LATERDT"))
eq("foreach: 2 later than 07:00", "COUNTLATE", 2)
p.finish()
