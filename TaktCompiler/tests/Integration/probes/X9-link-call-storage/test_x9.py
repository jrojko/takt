"""Test the X9 package on an isolated simulator with a Mosaic map."""

from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
from mosaic_sim import Plc, find_map

if len(sys.argv) != 3 or sys.argv[1].split(":", 1)[0] != "127.0.0.1":
    raise SystemExit("Usage: test_x9.py 127.0.0.1:<simulator-port> <Mosaic-project-dir>")

plc = Plc(sys.argv[1], find_map(sys.argv[2]))
try:
    top = plc.get("link0Top")
    plc.check("LINK 0 exposes the stack value below this", top == 112233, top)
    expected, actual = plc.get_many("expectedThis", "actualThis")
    plc.check("LEAX byte %X0 recovers the address with LINK 0", actual == expected != 0, (expected, actual))
    expected, actual = plc.get_many("expectedPacket", "actualPacket")
    plc.check("LINK with a frame exposes the caller's Y argument block", actual == expected != 0, (expected, actual))
    direct, nested = plc.get_many("directResult", "nestedResult")
    plc.check("direct CAL and nested CAI return distinct instance values", (direct, nested) == (107, 60),
              (direct, nested))
    actual = plc.get_many("root.outer.value", "root.inner.value")
    plc.check("same method in nested frames preserves instance state", actual == (107, 60), actual)
    plc.check("X and Y of the outer method are restored after CAI", plc.get("restoredFrame"))
    actual = plc.get_many("directFlag", "nestedFlag")
    plc.check("argument packets preserve two separate BOOL reference addresses", actual == (True, True), actual)
    expected, actual = plc.get_many("expectedBridge", "bridge.found")
    plc.check("IEC entry with a compiler-created VAR_TEMP frame recovers its address",
              actual == expected != 0, (expected, actual))
    plc.finish()
finally:
    plc.c.close()
