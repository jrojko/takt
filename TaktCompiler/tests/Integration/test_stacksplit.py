"""Splitting of expressions deeper than the 8-level operand stack (tests/verify/StackSplit.takt, D-056).
Review case 23 (TKT-16) is Set(<10 reads>): it must pass 10, not 11. argv: <host:port> <project dir>"""
import sys

from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
R = "__ROOT~"


def check_values(v):
    observed, deep30, twice, small, sumf, from_index, condition = p.get_many(
        R + "OBSERVED", R + "DEEP30", R + "TWICE", R + "SMALL", R + "SUMF", R + "FROMINDEX", R + "CONDITION")
    p.check(f"value={v}: review case 23 - Set(<10 reads>) passes {10 * v}", observed == 10 * v, observed)
    p.check(f"value={v}: 30 reads = {30 * v}", deep30 == 30 * v, deep30)
    p.check(f"value={v}: argument of a function Twice(<9 reads>) = {18 * v}", twice == 18 * v, twice)
    p.check(f"value={v}: run-time index of the target and of a load (values[0] = 7)", from_index == 7, from_index)
    p.check(f"value={v}: condition of an if", bool(condition), condition)
    return small, sumf


settle(0.3)
small, sumf = check_values(1)
p.check("narrow parts keep the 32-bit intermediate: byte(10 * 200 - 1990) = 10", small == 10, small)
p.check("REAL parts: 9 * 0.5 = 4.5", abs(sumf - 4.5) < 1e-6, sumf)
p.check("input of an IEC function block: timer.Q after PT", bool(p.get(R + "TIMERQ")), p.get(R + "TIMERQ"))
p.check("operand of a string function: MID(text, 2, 9 - 6) = 'cd'", p.get_str(R + "PART", 20) == "cd", p.get_str(R + "PART", 20))
p.check("string conversion: string(<9 reads>) = '9'", p.get_str(R + "NUMTEXT", 20) == "9", p.get_str(R + "NUMTEXT", 20))

p.set(R + "VALUE", 2)
settle()
check_values(2)
p.set(R + "VALUE", 1)
settle()
c1 = p.get(R + "CYCLES")
settle(0.3)
p.check("program keeps running", p.get(R + "CYCLES") > c1)
p.finish()
