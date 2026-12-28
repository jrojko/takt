"""Stage E: ST code calls the Takt type exported by takt build ([IecExport] -> generated ST adapter);
the Takt program uses the same type internally. argv: <host:port> <project dir>"""
import sys
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
p.set("GBTN", False); p.set("G_BUTTON2", False)
settle(0.3)
r0, c0 = p.get_many("GRELAY", "GCOUNT")
p.check("ST side idle: fb1.relay off, count 0", (r0, c0) == (False, 0), (r0, c0))
p.check("ST initializer from the Takt initial value: fb1.step = 1", p.get("__IEC_PRGUSER~FB1~STEP") == 1, p.get("__IEC_PRGUSER~FB1~STEP"))

p.set("GBTN", True); settle()
p.check("ST calls LightFB: press -> relay on (IEC slot -> reference -> Takt body -> IEC slot)", p.get("GRELAY"))
p.check("own method with parameter from the IEC entry: count = 1", p.get("GCOUNT") == 1, p.get("GCOUNT"))
p.set("GBTN", False); settle()
p.check("state kept between IEC calls", p.get("GRELAY") and p.get("GCOUNT") == 1)
p.set("GBTN", True); settle()
p.check("second press: relay off, count 2", (p.get("GRELAY"), p.get("GCOUNT")) == (False, 2), (p.get("GRELAY"), p.get("GCOUNT")))
p.check("second instance fb2 independent (driven by NOT gBtn)", p.get("__IEC_PRGUSER~FB2~COUNT") >= 1)

l0 = p.get("G_LAMP2")
p.check("Takt side untouched by the ST instances", not l0 and p.get("G_PRESSES2") == 0, (l0, p.get("G_PRESSES2")))
p.set("G_BUTTON2", True); settle()
p.check("Takt-internal instance of the exported type: press -> lamp on, presses 1", (p.get("G_LAMP2"), p.get("G_PRESSES2")) == (True, 1))
p.set("G_BUTTON2", False); settle()
p.set("G_BUTTON2", True); settle()
p.check("Takt-internal instance: second press -> lamp off, presses 2", (p.get("G_LAMP2"), p.get("G_PRESSES2")) == (False, 2))
p.check("Takt program keeps running", p.get("__ROOT~CYCLES") > 0)
p.set("GBTN", False); p.set("G_BUTTON2", False)
p.finish()
