"""Instance arrays (tests/verify/InstanceArrays.takt, D-040): members of an element with a run-time index and arrays of
IEC FB instances. Every command (cmd + 1) toggles lamps[idx].state and counts lamps[idx].presses; constant-index reads
check the right element was changed. argv: <host:port> <project dir>"""
import sys
import time

from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
P = "__ROOT~"
p.set("G_RUN", False)
settle(0.3)


def command(i):
    p.set("G_IDX", i)
    settle(0.15)
    p.set("G_CMD", p.get("G_CMD") + 1)
    settle(0.25)
    return p.get_many(P + "STATEREAD", P + "PRESSESREAD", P + "STATEMASK", P + "PRESSES0", P + "PRESSES3")


mask0 = p.get(P + "STATEMASK")
p.check("start: all lamps off", mask0 == 0, mask0)
state, presses, mask, p0, p3 = command(2)
p.check("cmd on lamps[2]: bool member written and read with the run-time index", state is True and presses == 1, (state, presses))
p.check("only element 2 changed (constant-index reads)", mask == 4 and p0 == 0 and p3 == 0, (mask, p0, p3))
state, presses, mask, p0, p3 = command(0)
p.check("cmd on lamps[0]: element 0 on, element 2 still on", state is True and mask == 5 and p0 == 1, (state, mask, p0))
state, presses, mask, p0, p3 = command(3)
p.check("cmd on lamps[3] (last element)", state is True and mask == 13 and p3 == 1, (state, mask, p3))
state, presses, mask, p0, p3 = command(2)
p.check("second cmd on lamps[2]: toggled off, presses 2", (state, presses, mask) == (False, 2, 9), (state, presses, mask))

# Poll instead of fixed pauses: one EPSNET request takes ~2 ms on F2 but ~110 ms on K (Mosaic PLC), so fixed sleeps
# sample at different moments per target. Each count lasts ~200 ms, long enough to be seen on both.
t0 = time.perf_counter()
p.set("G_RUN", True)
samples = []   # (ms since G_RUN, QCOUNT, QFOREACH)
while time.perf_counter() - t0 < 2.0:
    q, f = p.get_many(P + "QCOUNT", P + "QFOREACH")
    samples.append((round((time.perf_counter() - t0) * 1000), q, f))
    if q == 3:
        break
seen = [q for _, q, _ in samples]
order = [q for i, q in enumerate(seen) if q != 0 and (i == 0 or q != seen[i - 1])]
first3 = next((t for t, q, _ in samples if q == 3), None)
changes = [s for i, s in enumerate(samples) if i == 0 or s[1] != samples[i - 1][1]]
p.check("TON[3] with PT 200/400/600 ms called with a run-time index: Q one after another", order == [1, 2, 3], changes)
p.check("third timer (PT 600 ms) not before ~600 ms", first3 is not None and first3 >= 550, first3)
p.check("timers[t].Q read through foreach gives the same counts", all(q == f for _, q, f in samples),
        [s for s in samples if s[1] != s[2]])
et1 = p.get(P + "ET1")
# ET of the element with PT 400 ms: StdLib TON stops ET a few cycles past PT (measured 401-416 ms on F2, review 2), so the
# check only has to tell this element from its neighbours (PT 200 ms and 600 ms), not judge the timer's precision.
p.check("timers[1].ET reached its PT 400 ms (not the 200 ms or 600 ms neighbour)", 400 <= et1 < 500, et1)
p.set("G_RUN", False)
settle(0.3)
p.check("IN off: all timers reset", p.get_many(P + "QCOUNT", P + "QFOREACH") == (0, 0))

c1 = p.get(P + "CYCLES")
settle(0.2)
p.check("program keeps running", p.get(P + "CYCLES") > c1)
p.finish()
