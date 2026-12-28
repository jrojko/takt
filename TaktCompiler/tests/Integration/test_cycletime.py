"""Runtime test of tests/verify/CycleTime.takt: the time base of the PLC cycle (D-082).
The PLC checks every cycle itself; the test reads the counters, starts a measurement and writes start values of
elapsed(), among them values from before a wrap of the 32-bit counter.
argv: <host:port> <project dir>"""
import sys
import time
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
WRAP = 1 << 32
TOP = (1 << 31) - 1


def get(name):
    return p.get("G_" + name)


def eq(label, name, expected):
    actual = get(name)
    p.check(f"{label}: {name} = {expected}", actual == expected, actual)


def within(label, name, low, high):
    actual = get(name)
    p.check(f"{label}: {name} in {low}..{high}", low <= actual <= high, actual)


def counters(label):
    for name in ("COUNTERRORS", "FIRSTERRORS", "NOWCHANGES", "DELTAERRORS", "ELAPSEDERRORS"):
        eq(label, name, 0)


p.set("G_RUN", False)
time.sleep(1.0)

# first cycle and [Startup]; the K simulator is not restarted between runs, so these values may be older than the test
eq("[Startup]", "STARTUPCOUNT", 0)
eq("[Startup]", "STARTUPDELTA", 0)
within("elapsed since [Startup] in the first cycle", "SINCESTARTUP", 0, 1000)
eq("first cycle", "FIRSTDELTA", 0)
eq("first cycle", "FIRSTCOUNT", 1)
eq("Cycle.First once", "FIRSTHITS", 1)

cycles, seen = p.get_many("G_CYCLES", "G_COUNTSEEN")
p.check("Cycle.Count follows the cycles", cycles == seen and cycles > 10, (cycles, seen))
counters("short cycles")

# a long cycle: Cycle.Now stays the same, Cycle.Delta is the period
p.set("G_LOAD", 300000)
time.sleep(3.0)
within("long cycles", "MAXDELTA", 20, 249)
before = get("CYCLES")
time.sleep(1.0)
p.check("the cycle still runs", get("CYCLES") > before, (before, get("CYCLES")))
counters("long cycles")
p.set("G_LOAD", 2000)
time.sleep(0.5)

# elapsed() against duration(), and a time limit
p.set("G_RUN", True)
time.sleep(1.5)
within("1.5 s after the start", "ELAPSED", 1300, 2200)
within("the first cycle which reached 500 ms", "REACHEDAT", 500, 600)
within("and the following ones", "REACHED", 5, 100000)
p.set("G_RUN", False)
time.sleep(0.3)
counters("measurement")

# fixed distances
eq("no distance", "ZERO", 0)
eq("one second", "SECOND", 1000)
eq("the largest time", "LARGEST", TOP)
eq("a start after now (2^32 - 1 ms)", "BEYOND", TOP)
eq("2^31 ms", "HALF", TOP)
eq("nested", "NESTED", 3 + 4)


# start values written by the host: elapsed = (now - start) mod 2^32, limited to 2^31 - 1
def from_host(label, start):
    p.set("G_HOSTSTART", start - WRAP if start > TOP else start)
    time.sleep(0.4)
    now, actual = p.get_many("G_HOSTNOW", "G_FROMHOST")
    difference = (now - start) % WRAP
    expected = min(difference, TOP)
    p.check(f"{label}: elapsed = {expected}", actual == expected, (now, start, actual))


now = get("NOWSEEN") % WRAP
from_host("a start 5000 ms ago", (now - 5000) % WRAP)
from_host("a start before the wrap of the counter", WRAP - 256)
from_host("a start at the top of the counter", WRAP - 1)
from_host("a start 2^31 + 100000 ms ago", (now - (1 << 31) - 100000) % WRAP)
from_host("a start 2^31 - 100000 ms ago", (now - (1 << 31) + 100000) % WRAP)

counters("end")
p.set("G_LOAD", 20000)
p.finish()
