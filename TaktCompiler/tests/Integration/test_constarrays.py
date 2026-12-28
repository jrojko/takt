"""Constant arrays in code memory (tests/verify/ConstArrays.takt, D-080): const T[N] name = [ ... ]; for ushort, short, int,
float, byte and uint, constant expressions as values, a constant index and a run-time index, a free function, and one table of a
type shared by two instances. argv: <host:port> <project dir>"""
import sys

from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
P = "__ROOT~"

crc = [0, 4129, 8258, 65535]
signed = [-2, 300, -32768]
big = [5, -6, 7, 100000]
fl = [1.25, -0.5]
wide = [4000000000, 7]
calc = [20, 15, -10]
steps = [100, 200, 300]

for idx in range(4):
    p.set("G_IDX", idx)
    settle()
    (crc_v, signed_v, sum_signed, big_v, fl_sum, raw_sum, wide_v, calc_v, func_v, meter_a, meter_b) = p.get_many(
        P + "CRCIDX", P + "SIGNEDIDX", P + "SUMSIGNED", P + "BIGIDX", P + "FLSUM", P + "RAWSUM", P + "WIDEIDX", P + "CALCIDX",
        P + "FUNCRESULT", P + "METERA", P + "METERB")
    p.check(f"idx={idx}: ushort[4] Crc[idx] = {crc[idx]}", crc_v == crc[idx], crc_v)
    p.check(f"idx={idx}: short[3] Signed[idx % 3] with sign extension = {signed[idx % 3]}", signed_v == signed[idx % 3], signed_v)
    p.check(f"idx={idx}: Signed with constant indexes: -32170", sum_signed == -32170, sum_signed)
    p.check(f"idx={idx}: int[4] Big[idx] = {big[idx]}", big_v == big[idx], big_v)
    p.check(f"idx={idx}: float[2]: {0.25 + fl[idx % 2]}", abs(fl_sum - (0.25 + fl[idx % 2])) < 1e-6, fl_sum)
    p.check(f"idx={idx}: byte[3] = [255, 1, 128]: sum 384", raw_sum == 384, raw_sum)
    p.check(f"idx={idx}: uint[2] = [4000000000, 7]: {wide[idx % 2]}", wide_v == wide[idx % 2], wide_v)
    p.check(f"idx={idx}: values are constant expressions: {calc[idx % 3]}", calc_v == calc[idx % 3], calc_v)
    p.check(f"idx={idx}: free function reads a global table: {big[idx] * 2}", func_v == big[idx] * 2, func_v)
    p.check(f"idx={idx}: table of a type, instance a: {steps[idx % 3]}", meter_a == steps[idx % 3], meter_a)
    p.check(f"idx={idx}: table of a type, instance b: {300 + steps[idx % 3]}", meter_b == 300 + steps[idx % 3], meter_b)

c1 = p.get(P + "CYCLES")
settle(0.3)
p.check("program keeps running", p.get(P + "CYCLES") > c1, c1)
p.set("G_IDX", 0)
p.finish()
