"""Block 6 (pilot) of plan-spolecneho-exportu.md: examples/CP1001Projects/ExportPilot (ExportPilotF2.taktproj) on the Foxtrot 2 simulator.

Home Assistant side: the code of the integration itself (TaktHA/custom_components/takt: export.py, epsnet.py) reads
entities.json version 2 by its read blocks (several frames in one UDP datagram), decodes properties, compares markers and values and
sends commands through the HA mailbox. Web side: what PILOT.JS does with TKBIND.JS, emulated over EPSNET (the simulator has no
web login, X19): the bytes of the DATA element of TKD<n>.XML (address and ML of the segment) decoded at the property offsets, and a
POST of the fields epoch through seq after a separate reservation (X20: the server writes the whole POST between two cycles). Version-1 entities (.pub
symbols, here from the map) keep working next to the export.
argv: <host:port> <project dir>"""
import copy
import json
import math
from pathlib import Path
import re
import struct
import sys
import time
import types

from command_v2 import identity
from mosaic_sim import Plc, find_map, settle

endpoint, work = sys.argv[1], Path(sys.argv[2])
repo = Path(__file__).resolve().parents[2]
_package = repo.parent / "TaktHA" / "custom_components" / "takt"
_namespace = types.ModuleType("takt")
_namespace.__path__ = [str(_package)]
sys.modules.setdefault("takt", _namespace)
from takt import export as ex  # noqa: E402
from takt.catalog import PubSymbol  # noqa: E402
from takt.epsnet import EpsnetClient  # noqa: E402

p = Plc(endpoint, find_map(str(work)))
host, port = endpoint.split(":")
client = EpsnetClient(host, port=int(port), timeout=1.0)
text = (work / "entities.json").read_text(encoding="utf-8")
catalog = ex.parse_export(text)
export = json.loads((work / "ExportPilotF2.export.json").read_text(encoding="utf-8"))
bind_text = (work / "www" / "TKBIND.JS").read_text(encoding="utf-8")
bind = json.loads(bind_text[bind_text.index("{"):bind_text.rindex("}") + 1])
REV = p.get("TAKTREVISION")
OK = catalog.results["ok"]

# --- 1. outputs of the build ------------------------------------------------------------------------------------------------------
p.check("entities.json v2, catalog and TKBIND.JS of the running revision",
        catalog.plc_revision == REV and export["revision"] == bind["revision"] == f"{REV:08x}" and export["resolved"])
web_ids = sorted(d["id"] for d in bind["devices"])
ha_ids = sorted(d.id for d in catalog.devices)
p.check("web devices: web only + both", web_ids == ["bedroom", "blind_bedroom", "blind_living", "garden", "hall", "kitchen", "living"], web_ids)
p.check("HA devices: HA only + both", ha_ids == ["bathroom", "blind_living", "blind_study", "garden", "kitchen", "living", "study"], ha_ids)
paths = {d["path"] for d in export["devices"]}
p.check("instances without export are not in the catalog", not paths & {"Pilot.basement", "Pilot.pantry", "Pilot.blindBasement"}, sorted(paths))
strategies = {t["type"]: (t["strategy"], t["strategySource"]) for t in export["types"]}
p.check("strategies: Light split (type), DimLight and Blind full (project)",
        strategies == {"Light": ("split", "type"), "DimLight": ("full", "project"), "Blind": ("full", "project")}, strategies)
segment_of = {d.id: {r.segment for r in d.properties.values()} for d in catalog.devices}
p.check("garden in the slow segment, the rest fast", segment_of["garden"] == {"slow"} and
        all(s == {"fast"} for k, s in segment_of.items() if k != "garden"), segment_of)
root = catalog.segments[0].address, catalog.segments[-1].address + catalog.segments[-1].size
basement = p._sym("TAKTEXPORTPRIVATE~PILOT~BASEMENT~ISON")[1]
p.check("not exported light (split) lies outside the read range", not root[0] <= basement < root[1], (basement, root))
p.check("the whole export is one read block", len(catalog.reads) == 1 and catalog.reads[0].length <= 246, catalog.reads)

# --- 2. Home Assistant: reads by the integration code ------------------------------------------------------------------------------
state = ex.ExportState(catalog)
settle(0.3)
first = state.update(ex.read_snapshot(client, catalog))
p.check("first read reports every HA device", first == set(ha_ids), first)
v = state.values
p.check("initial values: lights off, brightness 100, covers closed",
        v[("living", "on")] is False and v[("living", "brightness")] == 100 and v[("blind_living", "position")] == 0, v)
m0 = dict(state.marks)
time.sleep(1.2)
quiet = state.update(ex.read_snapshot(client, catalog))
d_fast = (state.marks["fast"] - m0["fast"]) & 0xFFFF
d_slow = (state.marks["slow"] - m0["slow"]) & 0xFFFF
p.check("markers advance by period (fast ~12 in 1.2 s, slow 1-2), nothing changed", 8 <= d_fast <= 16 and 1 <= d_slow <= 2 and quiet == set(),
        (d_fast, d_slow, quiet))

# --- 3. Home Assistant commands -------------------------------------------------------------------------------------------------
r = ex.send_command(client, catalog, "kitchen", "on", (True,))
settle(0.15)
changed = state.update(ex.read_snapshot(client, catalog))
p.check("HA: kitchen on (split light), only kitchen changed", r == OK and state.values[("kitchen", "on")] is True and changed == {"kitchen"}, (r, changed))
r1 = ex.send_command(client, catalog, "living", "brightness", (40,))
r2 = ex.send_command(client, catalog, "living", "on", (True,))
settle(0.15)
changed = state.update(ex.read_snapshot(client, catalog))
p.check("HA: living brightness 40 + on (full dimmable)", (r1, r2) == (OK, OK) and
        (state.values[("living", "on")], state.values[("living", "brightness")]) == (True, 40) and changed == {"living"}, (r1, r2, changed))
r = ex.send_command(client, catalog, "garden", "brightness", (7,))
time.sleep(1.2)
changed = state.update(ex.read_snapshot(client, catalog))
p.check("HA: garden (slow segment) brightness 7", r == OK and state.values[("garden", "brightness")] == 7 and "garden" in changed, (r, changed))

r = ex.send_command(client, catalog, "blind_living", "set_position", (30, 70))
seen = []
end = time.time() + 6
while time.time() < end:
    state.update(ex.read_snapshot(client, catalog))
    seen.append((state.values[("blind_living", "position")], state.values[("blind_living", "tilt")]))
    if seen[-1] == (30, 70):
        break
    time.sleep(0.1)
p.check("HA: cover set_position(30, 70) moves step by step to 30 % / 70 %", r == OK and seen[-1] == (30, 70) and len(set(seen)) > 3, (r, seen[:3], seen[-1]))
r = ex.send_command(client, catalog, "blind_living", "open")
time.sleep(0.5)
state.update(ex.read_snapshot(client, catalog))
moving = state.values[("blind_living", "position")]
r2 = ex.send_command(client, catalog, "blind_living", "stop")
settle(0.3)
state.update(ex.read_snapshot(client, catalog))
stopped = state.values[("blind_living", "position")]
time.sleep(0.5)
state.update(ex.read_snapshot(client, catalog))
p.check("HA: open moves up, stop holds the position", (r, r2) == (OK, OK) and 30 < moving < 100 and
        stopped == state.values[("blind_living", "position")] < 100, (moving, stopped))
r = ex.send_command(client, catalog, "blind_study", "close")
p.check("HA: close of the HA-only cover is accepted", r == OK, r)

# the PLC validates too: bypass the client checks with a raw mailbox write
box = catalog.mailbox


def raw(command, args, rev=REV):
    ack = struct.unpack("<H", client.read_blocks([("R", box.members["ack"][0], 2)])[0])[0]
    seq = ack % 65535 + 1
    address, image = ex.mailbox_image(box, rev, command, tuple(args), seq, *identity(p.c.read, p.c.write, box.address, False))
    client.write_bytes("R", address, image)
    end = time.time() + 2
    while time.time() < end:
        a, res = struct.unpack("<HH", client.read_blocks([("R", box.members["ack"][0], 4)])[0])
        if a == seq:
            return res
        time.sleep(0.02)
    return None


bright = catalog.device("living").properties["brightness"].command
p.check("PLC refuses brightness 150 (range)", raw(bright, (150.0,)) == catalog.results["range"])
p.check("PLC refuses a command of another revision", raw(bright, (50.0,), rev=REV ^ 0x10) == catalog.results["revision"])
p.check("PLC refuses a missing argument of set_position (NaN)",
        raw(catalog.device("blind_living").commands["set_position"].command, (10.0,)) == catalog.results["argument"])
wrong = ex.parse_export(text.replace(f'"revision": "{REV:08x}"', f'"revision": "{REV ^ 1:08x}"', 1))
try:
    ex.send_command(client, wrong, "kitchen", "on", (False,))
    refused = False
except ex.RevisionMismatchError:
    refused = True
state.update(ex.read_snapshot(client, catalog))
p.check("HA client with entities.json of another build sends nothing", refused and state.values[("kitchen", "on")] is True)
try:
    ex.ExportState(wrong).update(ex.read_snapshot(client, wrong))
    blocked = False
except ex.RevisionMismatchError:
    blocked = True
p.check("HA client with entities.json of another build shows no state", blocked)

# --- 4. web: DATA of the segments and POST by TKBIND.JS ------------------------------------------------------------------------
FIELD = re.compile(r"__R(\d+)_(\w+?)_([ufd])$")
FMT = {"BOOL": "<B", "USINT": "<B", "SINT": "<b", "INT": "<h", "UINT": "<H", "DINT": "<i", "UDINT": "<I", "REAL": "<f", "LREAL": "<d"}


def data_element(segment):
    """What the server puts into VALUE of <DATA NAME="__R<a>_UDINT_u" ML="<size>">: the bytes of the segment, header included."""
    a = int(FIELD.match(segment["field"]).group(1))
    return p.c.read("R", a, segment["size"])


def web_state():
    out = {}
    blocks = {s["name"]: data_element(s) for s in bind["segments"]}
    for s in bind["segments"]:
        b = blocks[s["name"]]
        if (b[4], b[5]) != (1, 2) or struct.unpack("<H", b[2:4])[0] != s["size"] - 4:
            raise AssertionError(f"segment {s['name']}: header {b[:8].hex()}")
    for d in bind["devices"]:
        for r in d["members"]:
            if not r["read"]:
                continue
            seg = next(s for s in bind["segments"] if s["name"] == r["segment"])
            b = blocks[r["segment"]]
            v = struct.unpack_from(FMT[r["type"]], b, seg["headerSize"] + r["offset"])[0]
            out[(d["id"], r["name"])] = bool(v >> r["bit"] & 1) if r["type"] == "BOOL" else v
    return out


def web_post(device, member_name, *args):
    """One POST of TKCMD.XML: fields in memory order (the server writes the whole POST between two cycles, X20)."""
    F = bind["commands"]["mailboxes"][0]
    d = next(x for x in bind["devices"] if x["id"] == device)
    cid = next(r for r in d["members"] if r["name"] == member_name)["command"]
    ack = struct.unpack("<H", p.c.read("R", int(FIELD.match(F["ack"]).group(1)), 2))[0]
    seq = ack % 65535 + 1
    grant = identity(p.c.read, p.c.write, int(FIELD.match(F["ack"]).group(1)), True)
    fields = {**dict(zip((F["epoch"], F["grant"], F["token"]), grant)), F["rev"]: REV, F["cmd"]: cid, F["seq"]: seq}
    fields.update({field: float(args[i]) if i < len(args) else math.nan for i, field in enumerate(F["args"])})
    # Emulate one POST with one contiguous write; separate packets let the PLC clear a partially written slot.
    image = bytearray()
    start = int(FIELD.match(F["epoch"]).group(1))
    for name, value in sorted(fields.items(), key=lambda kv: int(FIELD.match(kv[0]).group(1))):
        m = FIELD.match(name)
        assert int(m.group(1)) == start + len(image), "web write fields must be contiguous"
        image.extend(struct.pack(FMT[m.group(2)], value))
    p.c.write("R", start, bytes(image))
    end = time.time() + 2
    while time.time() < end:
        a, res = struct.unpack("<HH", p.c.read("R", int(FIELD.match(F["ack"]).group(1)), 4))
        if a == seq:
            return res
        time.sleep(0.02)
    return None


w = web_state()
p.check("web reads the HA changes from DATA (kitchen on, living 40)", w[("kitchen", "on")] is True and w[("living", "brightness")] == 40, w)
r = web_post("hall", "on", 1)
settle(0.15)
p.check("web: hall (web only) on by POST", r == OK and web_state()[("hall", "on")] is True, r)
r = web_post("bedroom", "brightness", 25)
settle(0.15)
p.check("web: bedroom brightness 25", r == OK and web_state()[("bedroom", "brightness")] == 25, r)
r = web_post("blind_bedroom", "set_position", 10, 90)
time.sleep(2.0)
w = web_state()
p.check("web: blind_bedroom set_position(10, 90)", r == OK and (w[("blind_bedroom", "position")], w[("blind_bedroom", "tilt")]) == (10, 90), w)
changed = state.update(ex.read_snapshot(client, catalog))
p.check("HA does not see web-only devices change (nothing of its own changed)", changed == set(), changed)
r = web_post("living", "on", 0)
settle(0.15)
changed = state.update(ex.read_snapshot(client, catalog))
p.check("web switches living off, HA sees exactly that change", r == OK and changed == {"living"} and state.values[("living", "on")] is False, changed)

# --- 5. version-1 entities next to the export ----------------------------------------------------------------------------------
cycles = PubSymbol("Pilot.cycles", "R", p._sym("PILOT~CYCLES")[1], "DINT")
_, rez_byte, rez_bit = p.map["PILOT~MODE"]
mode = PubSymbol("Pilot.mode", "R", rez_byte, "BOOL", rez_bit, "PUB_INOUT")
legacy = {e["id"]: e for e in catalog.legacy_entities}
c1 = client.read_values((cycles,))["Pilot.cycles"]
time.sleep(0.2)
c2 = client.read_values((cycles,))["Pilot.cycles"]
p.check("v1 sensor pilot_cycles counts cycles", legacy["pilot_cycles"]["symbol"] == "Pilot.cycles" and c2 > c1, (c1, c2))
client.write_bool(mode, True)
settle(0.15)
p.check("v1 switch pilot_mode (WRITEB) drives the not exported light basement",
        client.read_values((mode,))["Pilot.mode"] is True and p.get("TAKTEXPORTPRIVATE~PILOT~BASEMENT~ISON") is True)
client.write_bool(mode, False)
p.finish()
