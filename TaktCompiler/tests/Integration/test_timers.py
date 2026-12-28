"""Runtime test of tests/verify/Timers.takt: R04, R05, R06.
The host only switches the conditions; the moments of the events are recorded by the PLC with its own clock. Bounds
of values read by the host allow for the delays of the communication.
argv: <host:port> <project dir>"""
import sys
import time
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
LATE = 100      # ms: an event is seen at most this late after its moment


def get(name):
    return p.get("G_" + name)


def eq(label, name, expected):
    actual = get(name)
    p.check(f"{label}: {name} = {expected}", actual == expected, actual)


def within(label, name, low, high, actual=None):
    actual = get(name) if actual is None else actual
    p.check(f"{label}: {name} in {low}..{high}", low <= actual <= high, actual)


def switch(name, value, seconds=0.0):
    p.set("G_" + name, value)
    time.sleep(seconds)


for name in ("HOLD", "PRESS", "LATEGATE", "LATECOND", "GAPGATE", "GAPCOND", "EVERYGATE", "LEFT", "RIGHT"):
    p.set("G_" + name, False)
time.sleep(2.0)

# R06: a period from the first cycle
within("cycle (precondition of the tolerances)", "MAXSTEP", 0, LATE - 1)
cycle = get("MAXSTEP")
clock, ticks = p.get_many("G_SNAPCLOCK", "G_SNAPTICKS")
within(f"every(200ms) at {clock} ms", "SNAPTICKS", clock // 200 - 1, clock // 200, ticks)
within("the first impulse after a whole period", "FIRSTTICKAT", 200, 200 + LATE)
within("every impulse keeps the phase", "MAXPHASE", 0, LATE - 1)

# R04
eq("false condition", "HELD", 0)
eq("false condition", "HELDSTARTS", 0)
switch("HOLD", True, 1.5)
first = get("HELD")
within("1.5 s after the edge", "HELD", 1300, 2100, first)
eq("the first true sample", "FIRSTHELD", 0)
time.sleep(1.0)
second = get("HELD")
within("1 s later (difference)", "HELD", 800, 1500, second - first)
switch("HOLD", False, 0.4)
eq("false again", "HELD", 0)
switch("HOLD", True, 0.5)
within("a new measurement", "HELD", 300, 1000)
eq("a new measurement", "HELDSTARTS", 2)
eq("the first true sample again", "FIRSTHELD", 0)
switch("HOLD", False, 0.3)
eq("false samples give zero", "NOTZERO", 0)
eq("never backwards while true", "BACKWARDS", 0)

# R05
switch("PRESS", True, 0.55)
eq("before the interval", "AFTERHITS", 0)
eq("the shorter interval has passed", "EXPRESSIONHITS", 1)
within("after(300ms) as an expression", "EXPRESSIONAT", 300, 300 + LATE)
time.sleep(0.8)
eq("after the interval", "AFTERHITS", 1)
within("on after(800ms)", "AFTERAT", 800, 800 + LATE)
time.sleep(1.5)
eq("one impulse while it stays true", "AFTERHITS", 1)
eq("one impulse while it stays true", "EXPRESSIONHITS", 1)
switch("PRESS", False, 0.3)
switch("PRESS", True, 1.3)
eq("rearmed by an observed false", "AFTERHITS", 2)
eq("rearmed by an observed false", "EXPRESSIONHITS", 2)
switch("PRESS", False, 0.3)
switch("PRESS", True, 0.5)
switch("PRESS", False, 0.3)
switch("PRESS", True, 0.5)
switch("PRESS", False, 0.3)
eq("interrupted before 800 ms", "AFTERHITS", 2)
eq("two intervals over 300 ms", "EXPRESSIONHITS", 4)

# R05 in a skipped place
switch("LATECOND", True)
switch("LATEGATE", True, 0.6)
eq("gate open", "LATEHITS", 1)
switch("LATEGATE", False, 0.2)
switch("LATECOND", False, 0.3)
switch("LATECOND", True, 0.3)
switch("LATEGATE", True, 0.6)
eq("a false which was not observed does not rearm", "LATEHITS", 1)
switch("LATECOND", False, 0.3)
switch("LATECOND", True, 0.6)
eq("an observed false rearms", "LATEHITS", 2)
eq("no impulse in the first evaluation so far", "LATERESUMEHITS", 0)
switch("LATECOND", False, 0.3)
switch("LATECOND", True, 0.1)
switch("LATEGATE", False, 0.6)
eq("skipped before the interval", "LATEHITS", 2)
switch("LATEGATE", True, 0.3)
eq("the time passed while skipped", "LATEHITS", 3)
eq("the impulse came with the first evaluation", "LATERESUMEHITS", 1)
switch("LATEGATE", False)
switch("LATECOND", False)

# R04 in a skipped place
switch("GAPCOND", True)
switch("GAPGATE", True, 0.4)
switch("GAPGATE", False, 1.2)
switch("GAPGATE", True, 0.3)
within("duration includes the skipped time", "GAPHELD", 1700, 2500)
switch("GAPGATE", False)
switch("GAPCOND", False)

# R06 in a skipped place
eq("never reached", "GATETICKS", 0)
switch("EVERYGATE", True, 0.5)
within("0.5 s of open gate", "GATETICKS", 2, 3)
within("measured from the first reach", "GATEFIRSTAT", 200, 200 + LATE)
for pause, resumes in ((1.07, 1), (1.33, 2)):
    switch("EVERYGATE", False, 0.2)
    closed = get("GATETICKS")
    time.sleep(pause)
    eq("closed gate", "GATETICKS", closed)
    # Bracket the reopening with PLC timestamps. The first cycle may follow the write reply.
    before_open = get("SNAPCLOCK")
    switch("EVERYGATE", True)
    after_open = get("SNAPCLOCK")
    time.sleep(1.0)
    eq("resumed", "RESUMES", resumes)
    eq("one impulse in the first evaluation, not one per missed period", "RESUMETICKS", resumes)
    eq("no second impulse in the next cycle of the same period", "NEXTTICKS", 0)
    gate_now, gate_ticks, gate_step = p.get_many("G_SNAPCLOCK", "G_GATETICKS", "G_MAXSTEP")
    # Count the resume impulse separately. After it, floor/ceil allows either phase of the 200 ms period.
    shortest = max(0, gate_now - after_open - gate_step)
    longest = gate_now - before_open + gate_step
    period = 200
    within("impulses over the observed open interval", "GATETICKS",
           closed + 1 + shortest // period, closed + 1 + (longest + period - 1) // period, gate_ticks)
within("the original phase is kept after the pauses", "GATEPHASE", 0, cycle + 10)
switch("EVERYGATE", False)

# instances
switch("LEFT", True, 0.8)
switch("RIGHT", True, 0.9)
started, left, right = p.get_many("G_SNAPCLOCK", "G_LEFTTIME", "G_RIGHTTIME")
within("two durations (difference)", "LEFTTIME", 600, 1100, left - right)
eq("each instance one impulse", "LEFTLATE", 1)
eq("each instance one impulse", "RIGHTLATE", 1)
within("first instance", "LEFTLATEAT", 500, 500 + LATE)
within("second instance", "RIGHTLATEAT", 500, 500 + LATE)
switch("LEFT", False, 1.2)
now, left_reset, right_after, instance_step = p.get_many("G_SNAPCLOCK", "G_LEFTTIME", "G_RIGHTTIME", "G_MAXSTEP")
p.check("first instance reset: LEFTTIME = 0", left_reset == 0, left_reset)
expected_right = right + (now - started)
# The two clocks are evaluated at different points in the scan.
p.check(f"second instance goes on: RIGHTTIME = {expected_right} +/- {instance_step}",
        now > started and abs(right_after - expected_right) <= instance_step, right_after)
clock, leftTicks = p.get_many("G_SNAPCLOCK", "G_LEFTTICKS")
within(f"every(300ms) of the first instance at {clock} ms", "LEFTTICKS", clock // 300 - 1, clock // 300, leftTicks)
rightTime, rightTicks = p.get_many("G_RIGHTTIME", "G_RIGHTTICKS")
within(f"every(300ms) of the second instance, reached for {rightTime} ms", "RIGHTTICKS",
       rightTime // 300 - 1, rightTime // 300, rightTicks)
switch("RIGHT", False)

within("cycle during the whole test", "MAXSTEP", 0, LATE - 1)
p.finish()
