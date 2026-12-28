"""X4: interface references (this + label numbers), CAI dispatch with 2 methods, reference arrays (slices),
one instance shared by two groups. argv: <host:port> <project dir>"""
import sys, os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
R = "__ROOT~"

def cmd(n):
    p.set("G_CMD", n)
    settle(0.3)

cmd(2)                                   # defined start: everything off
sets0 = p.get(R + "A~SETS")
p.check("all off: anyOn = false (CAI IsOn on Lamp, Fan, Lamp)", not p.get("G_ANYON"))
p.check("all off: lampsOn = false", not p.get("G_LAMPSON"))
p.check("program consumed the command (cmd reset to 0)", p.get("G_CMD") == 0, p.get("G_CMD"))

cmd(1)
p.check("all on via interface Set(true): a, b on, fan speed 3",
        (p.get(R + "A~STATE"), p.get(R + "B~STATE"), p.get(R + "F~SPEED")) == (True, True, 3),
        (p.get(R + "A~STATE"), p.get(R + "B~STATE"), p.get(R + "F~SPEED")))
p.check("anyOn = true, lampsOn = true", p.get("G_ANYON") and p.get("G_LAMPSON"))

cmd(3)
p.check("lamps group Set(false): lamps off, fan untouched",
        (p.get(R + "A~STATE"), p.get(R + "B~STATE"), p.get(R + "F~SPEED")) == (False, False, 3))
p.check("anyOn = true (fan, second method of the same reference), lampsOn = false", p.get("G_ANYON") and not p.get("G_LAMPSON"))
p.check("shared instance a received Set from both groups: sets +2", p.get(R + "A~SETS") == sets0 + 2, (sets0, p.get(R + "A~SETS")))

cmd(2)
p.check("all off again: anyOn = false, fan speed 0", not p.get("G_ANYON") and p.get(R + "F~SPEED") == 0)
p.check("slices: all.items.count = 3, lamps.items.count = 2", (p.get(R + "ALL~ITEMS~COUNT"), p.get(R + "LAMPS~ITEMS~COUNT")) == (3, 2))
p.finish()
