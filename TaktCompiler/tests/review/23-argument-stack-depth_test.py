"""Review case 23 (TKT-16, D-056): Set(<10 reads of value = 1>) must write 10. Without the split
of the argument (D-056) it wrote 11. Project: Case23.taktproj. argv: <host:port> <project dir>"""
import os
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "tests", "Integration"))
from mosaic_sim import Plc, find_map, settle  # noqa: E402

p = Plc(sys.argv[1], find_map(sys.argv[2]))
settle(0.3)
name = next(k for k in sorted(p.map) if k.endswith("~OBSERVED"))   # PUBLIC mirror cell (D-034)
v = p.get(name)
p.check("case 23: Set(value + (value + ... 10 reads)) writes 10 (" + name + ")", v == 10, v)
p.finish()
