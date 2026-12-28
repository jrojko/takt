"""Runtime test of tests/verify/Lifecycle.takt: R08, R09, R10, R11 (cold start after the upload).
argv: <host:port> <project dir>"""
import sys
import time
from mosaic_sim import Plc, find_map

p = Plc(sys.argv[1], find_map(sys.argv[2]))


def eq(label, name, expected):
    actual = p.get("G_" + name)
    p.check(f"{label}: {name} = {expected}", actual == expected, actual)


time.sleep(1.0)
# R11: once, after the initial values and the bindings, before the first cycle
eq("startup", "STARTUPS", 1)
eq("global initial value", "SAWINITIAL", 7)
eq("field initial value", "SAWFIELD", 3)
eq("initial value of a nested instance", "SAWNESTED", 21)
eq("bound reference", "SAWREFERENCE", 22)
eq("before the first cycle", "STARTUPBEFORE", True)
# R10: false in the startup handler, in the program, in a free function and in an instance
eq("in startup", "STARTUPFIRST", False)
eq("in startup, free function", "STARTUPFREE", False)
eq("in startup, instance", "STARTUPMETHOD", False)
# R09
eq("order of startup and of the first cycle", "ORDER", 1234)
eq("phases in order", "VIOLATIONS", 0)
# R10: true during the whole first cycle only
eq("cycle start", "FIRSTINSTART", 1)
eq("Takt()", "FIRSTINTAKT", 1)
eq("cycle end", "FIRSTINEND", 1)
eq("two evaluations in one cycle", "FIRSTCALLS", 2)
eq("free function", "FIRSTFREE", 1)
eq("both instances", "FIRSTINSTANCES", 2)
eq("never later", "FIRSTLATER", 0)


def snapshot(label):
    starts, takts, ends = p.get_many("G_SNAPSTARTS", "G_SNAPTAKTS", "G_SNAPENDS")
    p.check(f"{label}: one start, one Takt() and one end per cycle", starts == takts == ends and ends > 10,
            (starts, takts, ends))
    return ends


before = snapshot("running")
time.sleep(0.5)
p.check("cycles go on", snapshot("running later") > before)
eq("no early return yet", "RETURNS", 0)
starts, completed = p.get_many("G_TAKTS", "G_COMPLETED")
p.check("every Takt() completes", starts == completed, (starts, completed))

# R09: the end phase also after an early return from Takt()
p.set("G_LEAVE", True)
time.sleep(0.5)
completed = p.get("G_COMPLETED")
before = snapshot("early return")
time.sleep(0.5)
p.check("cycle end runs after an early return", snapshot("early return later") > before)
eq("the rest of Takt() is skipped", "COMPLETED", completed)
p.check("Takt() returns early", p.get("G_RETURNS") > 10, p.get("G_RETURNS"))
eq("phases in order after early returns", "VIOLATIONS", 0)
p.set("G_LEAVE", False)
time.sleep(0.5)
p.check("Takt() completes again", p.get("G_COMPLETED") > completed)

eq("startup still once", "STARTUPS", 1)
eq("first cycle only once", "FIRSTINTAKT", 1)
eq("never later", "FIRSTLATER", 0)
eq("order is kept", "ORDER", 1234)
p.finish()
