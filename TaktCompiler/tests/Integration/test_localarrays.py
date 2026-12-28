"""Local arrays in the Y frame (tests/verify/LocalArrays.takt, D-036): constant and run-time index for int, short,
float, bool and byte elements, a bool right after a bool array, a local array of a free function, the start value
zero, and initializers (constants copied from a table, again in every loop iteration). argv: <host:port> <project dir>"""
import sys

from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
P = "__ROOT~"

for idx in range(4):
    p.set("G_IDX", idx)
    settle()
    s, ss, sf, bits, after, big, fn, zero = p.get_many(P + "SUM", P + "SUMSHORT", P + "SUMFLOAT", P + "BITS",
                                                      P + "AFTERBOOL", P + "BIGSUM", P + "FUNCRESULT", P + "ZEROSUM")
    p.check(f"idx={idx}: int[4] constant + run-time index (w[idx] += 22): {44 + 22 * idx}", s == 44 + 22 * idx, s)
    p.check(f"idx={idx}: short[3] with sign extension: {[-14, -13, -12, -14][idx]}", ss == [-14, -13, -12, -14][idx], ss)
    p.check(f"idx={idx}: float[2]: {[2.0, 3.5][idx % 2]}", abs(sf - [2.0, 3.5][idx % 2]) < 1e-6, sf)
    p.check(f"idx={idx}: bool[10] constant + run-time index: bits {9 + idx}", bits == 9 + idx, bits)
    p.check(f"idx={idx}: bool right after the bool array keeps its own bit", after is True, after)
    p.check(f"idx={idx}: byte[20] (zero table over two lines): sum 10", big == 10, big)
    p.check(f"idx={idx}: local array of a free function: Twice = {20 * idx}", fn == 20 * idx, fn)
    p.check(f"idx={idx}: local arrays start at zero although the frame holds the previous call's data", zero == 0, zero)
    init_sum, init_idx, short_sum, short_idx, float_init, bool_init, byte_sum, time_sum, reinit = p.get_many(
        P + "INITSUM", P + "INITIDX", P + "SHORTSUM", P + "SHORTIDX", P + "FLOATINIT", P + "BOOLINIT", P + "BYTESUM",
        P + "TIMESUM", P + "REINIT")
    p.check(f"idx={idx}: int[4] = [5, -6, 7, 100000]: weighted sum 400014, init[idx] = {[5, -6, 7, 100000][idx]}",
            (init_sum, init_idx) == (400014, [5, -6, 7, 100000][idx]), (init_sum, init_idx))
    p.check(f"idx={idx}: short[3] = [-2, 300, 7]: weighted sum 619, si[idx % 3] = {[-2, 300, 7][idx % 3]}",
            (short_sum, short_idx) == (619, [-2, 300, 7][idx % 3]), (short_sum, short_idx))
    p.check(f"idx={idx}: float[2] = [1.25, -0.5]", abs(float_init - (0.25 + [1.25, -0.5][idx % 2])) < 1e-6, float_init)
    p.check(f"idx={idx}: bool[10] initializer across the byte boundary: bits 1+3+9+10 = 23", bool_init == 23, bool_init)
    p.check(f"idx={idx}: byte[3] = [255, 1, 128]: sum 384", byte_sum == 384, byte_sum)
    p.check(f"idx={idx}: time[2] = [500ms, 2s]: sum 2500 ms", time_sum == 2500, time_sum)
    p.check(f"idx={idx}: initializer inside a loop runs in every iteration: 93", reinit == 93, reinit)

c1 = p.get(P + "CYCLES")
settle(0.3)
z = p.get(P + "ZEROSUM")
p.check("program keeps running, still zero after many cycles", p.get(P + "CYCLES") > c1 and z == 0, z)
p.set("G_IDX", 0)
p.finish()
