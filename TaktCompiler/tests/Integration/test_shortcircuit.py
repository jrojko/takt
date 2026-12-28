"""Short-circuit evaluation of && / || (tests/verify/ShortCircuit.takt, D-035): the right side runs only when the left
side does not decide the result. Counts calls per cycle; range check and division must not be reached.
argv: <host:port> <project dir>"""
import sys

from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
P = "__ROOT~"


def state(a, b):
    p.set("G_A", a)
    p.set("G_B", b)
    settle()
    return p.get_many(P + "CALLS", P + "CALLSG", P + "RAND", P + "ROR", P + "RNESTED", P + "RIF", P + "LOOPS")


for a in (False, True):
    for b in (False, True):
        calls, calls_g, r_and, r_or, r_nested, r_if, loops = state(a, b)
        # Count(): rAnd (if a) + rOr (if not a) + rNested (if a) + if (if a) + while 3x (not on the 4th test)
        expected = (1 if a else 0) + (0 if a else 1) + (1 if a else 0) + (1 if a else 0) + 3
        p.check(f"a={a} b={b}: Count() runs only where the left side does not decide ({expected}x per cycle)",
                calls == expected, calls)
        p.check(f"a={a} b={b}: nested || inside && - G() only when a and not Count(b)",
                calls_g == (1 if a and not b else 0), calls_g)
        p.check(f"a={a} b={b}: results of &&, ||, nested, if, while",
                (r_and, r_or, r_nested, r_if, loops) == (a and b, a or b, a, a, 3), (r_and, r_or, r_nested, r_if, loops))

for i, expected in ((0, False), (3, True), (4, False), (-1, False)):
    p.set("G_I", i)
    settle()
    p.check(f"i={i}: i >= 0 && i < 4 && v[i] > 2 = {expected} (no range check outside 0..3)", p.get(P + "RIDX") == expected,
            p.get(P + "RIDX"))

for d, expected in ((0, False), (5, True), (20, False)):
    p.set("G_DIVISOR", d)
    settle()
    p.check(f"divisor={d}: divisor != 0 && 100 / divisor > 10 = {expected}", p.get(P + "RDIV") == expected, p.get(P + "RDIV"))

c1 = p.get(P + "CYCLES")
settle(0.3)
p.check("program keeps running (no fault from the range check or division by zero)", p.get(P + "CYCLES") > c1)
p.set("G_A", False); p.set("G_B", False); p.set("G_I", 0); p.set("G_DIVISOR", 0)
p.finish()
