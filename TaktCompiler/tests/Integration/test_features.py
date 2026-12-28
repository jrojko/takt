"""Runtime test of tests/verify/Features.takt (all code paths of the stage C xPRO backend).
argv: <host:port> <project dir>
"""
import sys
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
R = "__ROOT~"

p.set("G_RUN", False)
p.set("G_INPUT", 3)
settle(0.3)

p.check("P58 initial value: answer = 42", p.get("G_ANSWER") == 42, p.get("G_ANSWER"))
p.check("P58 initial value: big = 4000000000 (uint)", p.get("G_BIG") == 4000000000, p.get("G_BIG"))
c0 = p.get(R + "CYCLES"); settle(0.2); c1 = p.get(R + "CYCLES")
p.check("program runs", c1 > c0, (c0, c1))
p.check("calc.Takt called every cycle", p.get(R + "CALC~CALLS") >= c1 - 1, p.get(R + "CALC~CALLS"))

p.check("in/out refs + own methods: result = 3*3 + (1+3) + 3 = 16", p.get(R + "OUT1") == 16, p.get(R + "OUT1"))
p.check("free function: Clamp(3) = 3", p.get(R + "CLAMPED") == 3, p.get(R + "CLAMPED"))
p.check("signed division -17/5 = -3", p.get(R + "Q") == -3, p.get(R + "Q"))
p.check("signed remainder -17%5 = -2", p.get(R + "R") == -2, p.get(R + "R"))
p.check("negation: -input = -3", p.get(R + "NEG") == -3, p.get(R + "NEG"))
p.check("uint addition beyond 2^31: 4000000001", p.get(R + "UBIG") == 4000000001, p.get(R + "UBIG"))
p.check("unsigned division 4000000000/3 = 1333333333", p.get(R + "UDIV") == 1333333333, p.get(R + "UDIV"))
p.check("time constant 2*750ms+1s = 2500", p.get(R + "T") == 2500, p.get(R + "T"))
p.check("bool expr (3>=3 && 3!=4) || !false = true", p.get(R + "FLAGS"), p.get(R + "FLAGS"))
# x, y start as (5, 7) after a cold start; on the K simulator (no restart between runs) they may be swapped already.
xy0 = p.get_many(R + "X", R + "Y")
settle(0.1)
p.check("run = false: x, y unchanged and a permutation of (5, 7)", p.get_many(R + "X", R + "Y") == xy0 and set(xy0) == {5, 7}, xy0)
swapped = (xy0[1], xy0[0])
p.check("TON idle: Q false", not p.get(R + "TIMERQ"))

p.set("G_INPUT", 10)
settle()
p.check("loops/break/continue: result = 100 + 25 + 3 = 128", p.get(R + "OUT1") == 128, p.get(R + "OUT1"))
p.check("Clamp(10) = 10", p.get(R + "CLAMPED") == 10, p.get(R + "CLAMPED"))
p.set("G_INPUT", 50)
settle()
p.check("Clamp(50) = 10 (upper bound)", p.get(R + "CLAMPED") == 10, p.get(R + "CLAMPED"))
p.set("G_INPUT", -50)
settle()
p.check("Clamp(-50) = -10 (lower bound)", p.get(R + "CLAMPED") == -10, p.get(R + "CLAMPED"))
p.check("negation of negative: 50", p.get(R + "NEG") == 50, p.get(R + "NEG"))

p.set("G_INPUT", 4)
p.set("G_RUN", True)
# The check must not depend on EPSNET latency (~100 ms per request with the simulator built into the Mosaic GUI):
# read ET and Q of the TON instance in ONE request and compare them with each other.
et1, q1 = p.get_many(R + "TIMER~ET", R + "TIMER~Q")
p.check("TON running: Q = (ET >= PT 300 ms) in the same cycle", q1 == (et1 >= 300), (et1, q1))
settle(0.4)
p.check("bool expr (4>=3 && 4!=4) || !true = false", not p.get(R + "FLAGS"), p.get(R + "FLAGS"))
p.check("TON (IEC FB from StdLib) elapsed: Q true", p.get(R + "TIMERQ"))
p.check("ref parameters: Swap on rising edge exchanges x and y", p.get_many(R + "X", R + "Y") == swapped, (xy0, p.get_many(R + "X", R + "Y")))
settle(0.1)
p.check("held: no further swap", p.get_many(R + "X", R + "Y") == swapped, p.get_many(R + "X", R + "Y"))
p.set("G_RUN", False)
settle(0.2)
p.check("TON reset: Q false", not p.get(R + "TIMERQ"))
p.set("G_RUN", True)
settle(0.1)
p.check("second edge swaps back", p.get_many(R + "X", R + "Y") == xy0, p.get_many(R + "X", R + "Y"))
p.set("G_RUN", False)
p.finish()
