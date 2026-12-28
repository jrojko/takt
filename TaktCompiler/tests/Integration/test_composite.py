"""Runtime test of tests/verify/Composite.takt: A06, A11, A13-A15, A17 - arrays and groups used as one component,
a static hierarchy of group adapters and subscriptions to the events of a group.
The test writes the whole state of the lamps first (K has no cold restart) and counts key presses from where it starts.
argv: <host:port> <project dir>"""
import math
import sys

from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
R = "__ROOT~"
KITCHEN = [f"{R}KITCHENLAMPS[{i}]" for i in range(2)]
HALL = [f"{R}HALLLAMPS[{i}]" for i in range(4)]
SINGLE = f"{R}SINGLE"
LAMPS = KITCHEN + HALL + [SINGLE]
NAN = float("nan")


def run(cmd=None):
    if cmd is not None:
        p.set("G_CMD", cmd)
    settle(0.3)


def lamp(name, on=False, level=50, watts=10.0):
    p.set(name + "~ON", on)
    p.set(name + "~LEVEL", level)
    p.set(name + "~WATTS", watts)


def on_states():
    return [p.get(name + "~ON") for name in LAMPS]


def same(actual, expected):
    if isinstance(expected, float) and math.isnan(expected):
        return math.isnan(actual)
    return actual == expected


def house(label, any_on, brightest, power):
    actual = (p.get("G_ANYON"), p.get("G_BRIGHTEST"), p.get("G_POWER"))
    expected = (any_on, brightest, power)
    p.check(f"{label}: (anyOn, brightest, power) = {expected}", all(map(same, actual, expected)), actual)


def coldest(label, expected):
    actual = p.get("G_COLDEST")
    p.check(f"{label}: coldest = {expected}", same(actual, expected), actual)


def all_off_state():
    for name in LAMPS:
        lamp(name)
    run(0)


K_OFF, H_OFF = [False, False], [False] * 4

all_off_state()
p.check("start: every lamp off", on_states() == K_OFF + H_OFF + [False], on_states())
house("start: all off", False, 0, 0.0)
coldest("start", 10.0)
p.check("the program leaves cmd at 0", p.get("G_CMD") == 0, p.get("G_CMD"))

# A06/A11: a reference to an array and an array of references used as one component
run(1)
p.check("cmd 1: all four hall lamps on, kitchen and single untouched",
        on_states() == K_OFF + [True] * 4 + [False], on_states())
p.check("cmd 1 was consumed", p.get("G_CMD") == 0, p.get("G_CMD"))
house("only hall lamp 0 belongs to the house", True, 50, 10.0)

# aggregates over the nested group: any, max, sum
lamp(KITCHEN[1], on=True, level=200, watts=2.5)
lamp(SINGLE, on=True, level=120, watts=4.25)
run()
house("kitchen lamp 1 and the single lamp join: max of levels, sum of power", True, 200, 16.75)

# A13: a command through the whole static hierarchy
run(2)
p.check("cmd 2: the house is off, hall lamps 1-3 are not part of it and stay on",
        on_states() == K_OFF + [False, True, True, True] + [False], on_states())
house("after cmd 2", False, 0, 0.0)

# A17: min over an array of members, with the IEEE special values at every position
all_off_state()
for position, name in (("first", HALL[0]), ("middle", HALL[2]), ("last", HALL[3])):
    p.set(name + "~WATTS", NAN)
    run()
    coldest(f"NaN at the {position} element", NAN)
    p.set(name + "~WATTS", 10.0)
    run()
    coldest(f"value restored at the {position} element", 10.0)
p.set(HALL[2] + "~WATTS", float("-inf"))
run()
coldest("-inf at a middle element", float("-inf"))
p.set(HALL[2] + "~WATTS", 3.5)
run()
coldest("smallest value at a middle element", 3.5)
p.set(HALL[2] + "~WATTS", 10.0)

# NaN in a sum: IEEE gives NaN, the behaviour of the target has not been observed before
lamp(HALL[0], on=True, level=50, watts=NAN)
run()
house("NaN power of a lit lamp reaches the sum", True, 50, NAN)
all_off_state()
house("values restored", False, 0, 0.0)
coldest("values restored", 10.0)

# A14/A15: subscriptions to a whole array of publishers and to an array of references
base = p.get("G_PRESSES")
for step, (cmd, key, position) in enumerate(((3, 2, 0), (4, 0, 1), (3, 2, 0), (4, 0, 1)), start=1):
    run(cmd)
    actual = (p.get("G_PRESSES") - base, p.get("G_LASTKEY"), p.get("G_LASTPOSITION"))
    expected = (step, key, position)
    p.check(f"cmd {cmd} (press {step}): (presses, lastKey, lastPosition) = {expected}", actual == expected, actual)
settle(0.3)
p.check("no further press without a command", p.get("G_PRESSES") - base == 4, p.get("G_PRESSES") - base)

p.finish()
