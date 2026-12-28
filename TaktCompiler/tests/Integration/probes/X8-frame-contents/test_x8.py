"""X8: Y frame contents between calls. argv: <host:port> <project dir>"""
import sys
from mosaic_sim import Plc, find_map, settle
p = Plc(sys.argv[1], find_map(sys.argv[2]))
settle(0.3)
first, second, arr, other, cycles, mov = p.get_many("GFIRST", "GSECOND", "GARR", "GOTHER", "GCYCLES", "GMOV")
bits = p.get_many("GB0", "GB1", "GB8", "GB9", "GAFTER")
print(f"INFO cycles={cycles} first-call read x={first} second-call read x={second} arr[2]={arr} other y={other}")
p.check("program runs", cycles > 0)
p.check("frame starts at zero on F2: the second call does not see 123", second == 0 and other == 0 and arr == 0, (second, other, arr))
p.check("SRC/LEAY byte/MOV copies a byte table into a dint array of the frame", mov == 0x08070605, hex(mov))
p.check("SRC/LEAY byte/MOV into a bool array of the frame: bits from bytes $A5 $5A, next bool untouched", bits == (True, False, False, True, True), bits)
p.finish()
