"""Runtime test of tests/verify/StInOut.takt: VAR_IN_OUT of an ST function block as a structure, passed by address (D-071). argv: <host:port> <project dir>"""
import sys

from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))


def run_once(value):
    p.set("G_GO", False)
    p.set("G_ADDIN", value)
    settle(0.3)
    p.set("G_GO", True)
    settle(0.4)


p.set("G_GO", False)
settle(0.4)
p.check("nothing runs before the first edge", p.get("G_SUMCNT") == 0 and p.get("G_ELEMCNT") == 0, (p.get("G_SUMCNT"), p.get("G_ELEMCNT")))

run_once(7)
total, cnt, last, ok = p.get_many("G_SUMTOTAL", "G_SUMCNT", "G_SUMLAST", "G_SUMOK")
p.check("Adder works in place on sumA: total 7, cnt 1, last 7, not ok", (total, cnt, last, bool(ok)) == (7, 1, 7, False), (total, cnt, last, ok))
et, ec, ft = p.get_many("G_ELEMTOTAL", "G_ELEMCNT", "G_FIRSTTOTAL")
p.check("second block works on the element list[1] only: total 100, cnt 1, list[0] untouched", (et, ec, ft) == (100, 1, 0), (et, ec, ft))
p.check("Tally reads two VAR_IN_OUT (sumA and list[1]): grand 7 + 100 = 107", p.get("G_GRANDTOTAL") == 107, p.get("G_GRANDTOTAL"))

run_once(9)
total, cnt, last, ok = p.get_many("G_SUMTOTAL", "G_SUMCNT", "G_SUMLAST", "G_SUMOK")
p.check("second call accumulates in the same structure: total 16, cnt 2, last 9, ok", (total, cnt, last, bool(ok)) == (16, 2, 9, True), (total, cnt, last, ok))
p.check("element list[1] accumulates: total 200, cnt 2", (p.get("G_ELEMTOTAL"), p.get("G_ELEMCNT")) == (200, 2), (p.get("G_ELEMTOTAL"), p.get("G_ELEMCNT")))
p.check("Tally follows: grand 16 + 200 = 216", p.get("G_GRANDTOTAL") == 216, p.get("G_GRANDTOTAL"))
