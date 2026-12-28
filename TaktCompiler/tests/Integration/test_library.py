"""Library project (tests/verify/Library, D-057): no Takt program; the ST program prgUser, run by the task
configuration of the Mosaic project, calls the exported Takt types. argv: <host:port> <project dir>"""
import sys

from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))

t1 = p.get("GTICKS")
settle(0.3)
t2 = p.get("GTICKS")
p.check("the task configuration runs the ST program (gTicks grows)", t2 > t1, (t1, t2))
p.check("P 58 of the library: Lib.libVersion = 7", p.get("G_LIB_LIBVERSION") == 7, p.get("G_LIB_LIBVERSION"))
pub = next(k for k in sorted(p.map) if k.endswith("~PUBLISHED"))
p.check(f"P 58 of the library: published global Lib.published = 3 ({pub})", p.get(pub) == 3, p.get(pub))
p.check("ST initial values of the adapter instance: count 0 before any pulse", p.get("GCOUNT") == 0, p.get("GCOUNT"))


def pulse():
    p.set("GPULSE", True)
    settle()
    p.set("GPULSE", False)
    settle()


pulse()
p.check("EdgeCounter: a rising edge adds step = 2 (initial value of the adapter)", p.get("GCOUNT") == 2, p.get("GCOUNT"))
p.set("GPULSE", True)
settle()
p.check("EdgeCounter: the next rising edge adds 2 again", p.get("GCOUNT") == 4, p.get("GCOUNT"))
settle(0.4)
p.check("EdgeCounter: holding the input does not count again", p.get("GCOUNT") == 4, p.get("GCOUNT"))
p.set("GPULSE", False)
settle()
for _ in range(4):
    pulse()
count, limit = p.get_many("GCOUNT", "GLIMIT")
p.check("EdgeCounter: Lib.Clamp keeps count at the limit 10 and limitReached is set", (count, bool(limit)) == (10, True), (count, limit))
pulse()
p.check("EdgeCounter: further edges stay at 10", p.get("GCOUNT") == 10, p.get("GCOUNT"))

c1 = p.get("GBLINKCYCLES")
settle(0.3)
p.check("Blinker: disabled - cycles do not change", p.get("GBLINKCYCLES") == c1, (c1, p.get("GBLINKCYCLES")))
p.set("GENABLE", True)
settle(0.3)
b1, q1, ticks1 = p.get_many("GBLINKCYCLES", "GBLINK", "GTICKS")
settle(0.3)
b2, q2, ticks2 = p.get_many("GBLINKCYCLES", "GBLINK", "GTICKS")
p.check("Blinker: enabled - one step per cycle of the ST task", b2 - b1 == ticks2 - ticks1 and b2 > b1, (b2 - b1, ticks2 - ticks1))
p.check("Blinker: q follows the parity of cycles", bool(q2) == (b2 % 2 == 1), (b2, q2))
p.set("GENABLE", False)
p.finish()
