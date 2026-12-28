"""D-089 (block 2 of plan-spolecneho-exportu.md): export root of the strategy split (tests/verify/ExportSplit.takt).

The properties of exported instances live in the ST global TaktExport, one segment after another, each an 8-byte header (marker,
length, 01 02, length) directly before its data. The layout gate (layout_verify.py, run before this test) has compared
ExportSplit.layout.json with the .map; here the running program is read over EPSNET as Home Assistant reads it: the whole root
in one request, values decoded by the offsets of the manifest.
argv: <host:port> <project dir>"""
import json
import struct
import subprocess
import time
import sys
from pathlib import Path

from mosaic_sim import Plc, find_map, settle

endpoint, project = sys.argv[1], Path(sys.argv[2])
p = Plc(endpoint, find_map(str(project)))
export = json.loads((project / "ExportSplit.layout.json").read_text(encoding="utf-8"))["export"]
segments = {s["name"]: s for s in export["segments"]}
properties = {(r["instance"], r["property"]): r for r in export["properties"]}
base = p._sym("TAKTEXPORT~FAST~MARK")[1] - segments["fast"]["offset"]
FORMATS = {"BOOL": None, "USINT": "<B", "INT": "<h", "DINT": "<i", "UINT": "<H"}


def block():
    """The whole export root in ONE EPSNET read (one cycle, as the web server and HA read a segment)."""
    return p.c.read("R", base, export["size"])


def value(data, instance, property):
    r = properties[(instance, property)]
    at = segments[r["segment"]]["dataOffset"] + r["offset"]
    if r["type"] == "BOOL":
        return bool(data[at] & (1 << r["bit"]))
    return struct.unpack_from(FORMATS[r["type"]], data, at)[0]


def marks(data=None):
    data = data or block()
    return {n: struct.unpack_from("<H", data, s["offset"])[0] for n, s in segments.items()}


def headers_ok(data):
    for s in export["segments"]:
        o = s["offset"]
        length, tag, inner = struct.unpack_from("<HHH", data, o + 2)
        if (length, data[o + 4:o + 6], inner) != (s["dataLength"] + 4, b"\x01\x02", s["dataLength"] + 4):
            return False, (s["name"], length, data[o + 4:o + 6].hex(), inner)
    return True, ""


settle(0.3)
data = block()
ok, info = headers_ok(data)
p.check("every segment header: length = data + 4, tag 01 02, inner length = length (ST initial values, no cyclic code)", ok, info)
p.check("segments follow each other in project order: fast, slow, every",
        [s["name"] for s in export["segments"]] == ["fast", "slow", "every"]
        and all(a["dataOffset"] + a["dataLength"] == b["offset"] for a, b in zip(export["segments"], export["segments"][1:])))
private = p._sym("TAKTEXPORTPRIVATE~HOUSE~SERVIS~ISON")[1]
p.check("cells of the unexported instance lie outside the read range", not base <= private < base + export["size"],
        (base, export["size"], private))
p.check("initial value written through the pointer reaches the export cell: chodba.brightness = 100",
        value(data, "House.chodba", "brightness") == 100, value(data, "House.chodba", "brightness"))
storages = {(r["instance"], r["property"]): r["storage"] for r in export["properties"]}
p.check("storage of the properties: stored fields in place, getter, port and [Public] field copied",
        (storages[("House.chodba", "on")], storages[("House.zaluzie", "position")], storages[("House.zaluzie", "tilt")],
         storages[("House.pub", "on")]) == ("field", "getter", "port", "fieldcopy"), storages)

# a stored field is the export cell itself: the light logic and the export see the same byte
p.set("G_INA", True); settle()
data = block()
p.check("on: program sets chodba.On, the export cell shows it", value(data, "House.chodba", "on"), data.hex())
p.check("the light reads its field through the pointer (outA follows)", p.get("G_OUTA"))
p.set("G_INA", False); settle()
p.check("off again", not value(block(), "House.chodba", "on") and not p.get("G_OUTA"))
p.set("G_INLEVEL", 150); settle()
p.check("brightness through the setter (clamped to 100) in the slow segment", value(block(), "House.pokoje[1]", "brightness") == 100)
p.set("G_INLEVEL", 42); settle()
p.check("brightness 42", value(block(), "House.pokoje[1]", "brightness") == 42, value(block(), "House.pokoje[1]", "brightness"))

# a field writable by EPSNET in place: the program sees what the client wrote (no copy, one storage)
p.set("TAKTEXPORT~FAST~HOUSE~POKOJE[0]~ON", True); settle()
p.check("EPSNET write into the cell of pokoje[0].on is the field of the instance (read back unchanged)",
        value(block(), "House.pokoje[0]", "on"))
p.set("TAKTEXPORT~FAST~HOUSE~POKOJE[0]~ON", False)

# unexported instance and the [Public] field
p.set("G_INB", True); settle()
pulses = p.get("G_SERVISPULSES"); settle()
p.check("unexported instance works through its private cells", p.get("TAKTEXPORTPRIVATE~HOUSE~SERVIS~ISON")
        and p.get("G_SERVISPULSES") > pulses > 0, (pulses, p.get("G_SERVISPULSES")))
p.check("[Public] field keeps its mirror cell (House.pub.state) and the export has a copy",
        p.get("HOUSE~PUB~STATE") and value(block(), "House.pub", "on"))
p.set("G_INB", False); settle()
p.check("copy follows the [Public] field", not p.get("HOUSE~PUB~STATE") and not value(block(), "House.pub", "on"))

# computed getter and port: materialized at the end of the cycle
p.set("G_INPOS", 123); p.set("G_TILTSRC", -5); settle()
data = block()
p.check("computed getter position = pos / 10 (segment 'every')", value(data, "House.zaluzie", "position") == 12,
        value(data, "House.zaluzie", "position"))
p.check("port tilt copied (segment 'slow')", value(data, "House.zaluzie", "tilt") == -5, value(data, "House.zaluzie", "tilt"))

pub = list(project.glob("*.pub"))
if pub:
    text = pub[0].read_text(encoding="cp1250")
    p.check(".pub keeps House.pub.state and has no export cells (no directive)", "House.pub.state" in text and "TaktExport" not in text)
else:
    print("NOTE no .pub in the project; .pub check skipped")

# change markers: 16-bit counters, once per period
m0 = marks(); settle(2.0); m1 = marks()
delta = {n: (m1[n] - m0[n]) & 0xFFFF for n in m0}
p.check("fast marker (100 ms) advances about 20 times in 2 s", 14 <= delta["fast"] <= 26, delta)
p.check("slow marker (1000 ms) advances about 2 times in 2 s", 1 <= delta["slow"] <= 3, delta)
p.check("marker with period 0 advances every cycle", delta["every"] > delta["fast"], delta)

# restarts: P 58 rebinds the cells, the ST initial values restore the header, the marker restarts from the PLC clock and
# never repeats a marker issued shortly before the restart (a cached response with an old marker must not be served for new data)
plc = Path(r"C:\Program Files (x86)\Teco\Mosaic 2026.1\Application\plc.exe")


def restart(*action):
    # the programming channel stays held for a while after the last EPSNET request (as in test_nativeprocesses.py)
    for attempt in range(6):
        settle(2)
        result = subprocess.run([plc, "local", endpoint, *action], capture_output=True, timeout=15)
        if result.returncode == 0:
            return True
        if attempt == 5 or b"programming channel" not in result.stderr + result.stdout:
            print(f"NOTE {' '.join(action)} failed: {(result.stderr + result.stdout)!r}")
            return False
    return False


def rtc_marks():
    """The start value P 58 computes now: whole periods (1 ms for period 0) of the PLC clock since its fixed origin, mod 65 536.
    Same formula as the generated code: ((((year*372 + month*31 + day)*24 + hour)*60 + min)*60 + sec)*1000 + ms."""
    s = p.c.read("S", 0, 80)
    ms = ((((s[12] * 372 + s[11] * 31 + s[10]) * 24 + s[8]) * 60 + s[7]) * 60 + s[6]) * 1000 + struct.unpack_from("<H", s, 78)[0]
    return {n: (ms // max(seg["period"], 1)) & 0xFFFF for n, seg in segments.items()}


def ahead(new, old):
    """Signed forward distance new - old on the 16-bit circle."""
    d = (new - old) & 0xFFFF
    return d - 0x10000 if d >= 0x8000 else d


settle(3.0)
running, clock = marks(), rtc_marks()
lag = {n: ahead(clock[n], running[n]) for n in running}
p.check("while running the timed markers stay locked to the PLC clock (no slip of the period timer)",
        all(-2 <= lag[n] <= 2 for n in ("fast", "slow")) and 0 <= lag["every"] <= 100, {"clock": clock, "markers": running})

for kind in ("hot", "cold"):
    # the window of recently issued markers: from a sample before the halt to the last value written before the halt
    first = marks()
    halted = time.monotonic()                         # before the halt: an upper bound of the time the markers stood still
    if not restart("halt"):
        p.check(f"{kind} restart could be performed", False)
        continue
    last = marks()                                    # halted: the markers no longer move, this is the last issued value
    if not restart("restart", kind):
        p.check(f"{kind} restart could be performed", False)
        continue
    settle(0.5)
    data = block()
    clock = rtc_marks()
    elapsed = time.monotonic() - halted
    after = marks(data)
    ok, info = headers_ok(data)
    p.check(f"{kind} restart: headers intact", ok, info)
    p.check(f"{kind} restart: initial values again (chodba.brightness = 100)", value(data, "House.chodba", "brightness") == 100)
    window = {n: (first[n], last[n]) for n in first}
    # not in the window of recently issued markers: strictly after the last one, and no further than the time that passed
    # (a reader holding a response with an old marker always sees the new one as different)
    fresh = {n: 1 <= ahead(after[n], last[n]) <= elapsed * 1000 / max(segments[n]["period"], 1) + 2 for n in after}
    p.check(f"{kind} restart: every marker lies after the window of markers issued before the restart", all(fresh.values()),
            {"window": window, "after": after, "elapsed s": round(elapsed, 1)})
    # and it comes from the clock: the marker now is the clock value of the restart plus the periods counted since, so it is
    # at most the clock value now and lags it by no more than the 0.5 s since the restart (period 0 counts cycles, not ms)
    lag = {n: ahead(clock[n], after[n]) for n in after}
    near = {n: -2 <= lag[n] <= 1500 / max(segments[n]["period"], 1) + 2 for n in after}
    p.check(f"{kind} restart: the markers start from the PLC clock (%S6..%S12, %SW78)", all(near.values()), {"clock": clock, "lag": lag})
p.finish()
