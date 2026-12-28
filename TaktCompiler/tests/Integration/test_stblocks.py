"""Runtime test of tests/verify/StBlocks.takt: FUNCTION_BLOCK and FUNCTION declared in the project's ST sources
(StBlocks_user.st) called from Takt (D-070). argv: <host:port> <project dir>"""
import sys

from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))

p.set("G_RUN", False)
p.set("G_LIMITIN", 5)
p.set("G_ARGIN", 4)
settle(0.4)
p.check("function with positional arguments: Scale(4, 3) = 13", p.get("G_SCALEDPOS") == 13, p.get("G_SCALEDPOS"))
p.check("function with named arguments: Scale(k: 2, x: 4) = 9", p.get("G_SCALEDNAMED") == 9, p.get("G_SCALEDNAMED"))
# hit may already be latched by the first cycle (top is still 0 there), so only the total is checked while idle
p.check("block idle: total 0", p.get("G_TOTAL") == 0, p.get("G_TOTAL"))

p.set("G_RUN", True)
settle(0.5)
total, hit = p.get_many("G_TOTAL", "G_HIT")
p.check("Accum counts with its initial stepBy = 1 up to top 5 (nested Latch reports hit)", (total, bool(hit)) == (5, True), (total, hit))
second = p.get("__ROOT~SECOND")
p.check("array element more[1] with stepBy: 5, top: 100 reaches 100", second == 100, second)

p.set("G_LIMITIN", 9)
settle(0.5)
total, hit = p.get_many("G_TOTAL", "G_HIT")
p.check("a raised top lets the block count on to 9", (total, bool(hit)) == (9, True), (total, hit))
p.set("G_RUN", False)
p.set("G_ARGIN", -2)
settle(0.4)
p.check("function follows the argument: Scale(-2, 3) = -5", p.get("G_SCALEDPOS") == -5, p.get("G_SCALEDPOS"))
p.check("block holds its state while run_ is false", p.get("G_TOTAL") == 9, p.get("G_TOTAL"))
