"""Runtime test of tests/verify/LifecycleAttributes.takt: R09 and R11 with [Startup], 'on cycleStart', [CycleEnd].
argv: <host:port> <project dir>"""
import sys
import time
from mosaic_sim import Plc, find_map

p = Plc(sys.argv[1], find_map(sys.argv[2]))


def eq(label, name, expected):
    actual = p.get("G_" + name)
    p.check(f"{label}: {name} = {expected}", actual == expected, actual)


time.sleep(1.0)
eq("startup", "STARTUPS", 1)
eq("in startup", "STARTUPFIRST", False)
eq("order of startup and of the first cycle", "ORDER", 1234)
eq("firstCycle() in the three phases of the first cycle only", "FIRSTSUM", 111)
eq("phases in order", "VIOLATIONS", 0)
starts, takts, ends = p.get_many("G_SNAPSTARTS", "G_SNAPTAKTS", "G_SNAPENDS")
p.check("one start, one Takt() and one end per cycle", starts == takts == ends and ends > 10, (starts, takts, ends))
time.sleep(0.5)
later = p.get("G_SNAPENDS")
p.check("cycles go on", later > ends, (ends, later))
eq("startup still once", "STARTUPS", 1)
eq("phases in order", "VIOLATIONS", 0)
eq("firstCycle() sum is kept", "FIRSTSUM", 111)
p.finish()
