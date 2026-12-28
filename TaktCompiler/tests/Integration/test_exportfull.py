"""D-091 (block 4 of plan-spolecneho-exportu.md): export strategy full (tests/verify/ExportFull.takt).

An exported instance of strategy full moves as one block (ARRAY OF BYTE in ST) into its segment of TaktExport; its owner keeps a
pointer to it, bound in P 58. The client reads the stored data of the instance as it is; properties without storage in the block
(computed getter, port, [Public] field) are materialized into cells after it. The layout gate (layout_verify.py, run before this
test) has compared ExportFull.layout.json with the .map, including the layout instance of every block type. Here the running
program is read over EPSNET as Home Assistant reads it (the whole root in one request), commands go through the mailboxes (D-090).
argv: <host:port> <project dir>"""
import json
import struct
import subprocess
import sys
import time
from pathlib import Path

from command_v2 import identity
from mosaic_sim import Plc, find_map, settle

endpoint, project = sys.argv[1], Path(sys.argv[2])
p = Plc(endpoint, find_map(str(project)))
layout = json.loads((project / "ExportFull.layout.json").read_text(encoding="utf-8"))
export, commands = layout["export"], layout["commands"]
segments = {s["name"]: s for s in export["segments"]}
properties = {(r["instance"], r["property"]): r for r in export["properties"]}
blocks = {i["instance"]: i for i in export["instances"]}
base = p._sym("TAKTEXPORT~FAST~MARK")[1] - segments["fast"]["offset"]
FORMATS = {"USINT": "<B", "INT": "<h", "DINT": "<i", "UINT": "<H"}
REV = p.get("TAKTREVISION")


def block():
    """The whole export root in ONE EPSNET read (one cycle)."""
    return p.c.read("R", base, export["size"])


def value(data, instance, property):
    r = properties[(instance, property)]
    at = segments[r["segment"]]["dataOffset"] + r["offset"]
    if r["type"] == "BOOL":
        return bool(data[at] & (1 << r["bit"]))
    return struct.unpack_from(FORMATS[r["type"]], data, at)[0]


def member_offset(type_layout, member):
    """Offset of a member of an instance type from the map of its layout instance (all instances share one layout)."""
    return p._sym(f"{type_layout}~{member}")[1] - min(v[1] for k, v in p.map.items() if k.startswith(type_layout.upper() + "~"))


def private(data, declaration, member, fmt, element=0):
    """A member that is no property (helper field) read inside the block, as a client of strategy full gets it."""
    b = blocks[declaration]
    at = segments[b["segment"]]["dataOffset"] + b["offset"] + element * b["elementSize"] + member_offset(b["layout"], member)
    return struct.unpack_from(fmt, data, at)[0]


def headers_ok(data):
    for s in export["segments"]:
        o = s["offset"]
        length, tag, inner = struct.unpack_from("<HHH", data, o + 2)
        if (length, data[o + 4:o + 6], inner) != (s["dataLength"] + 4, b"\x01\x02", s["dataLength"] + 4):
            return False, (s["name"], length, data[o + 4:o + 6].hex(), inner)
    return True, ""


def pointer(name):
    """Byte address in a pointer: the low 16 bits (the high word holds the register zone, 6 = R on F2)."""
    return struct.unpack("<I", p.c.read("R", p._sym(name)[1], 4))[0] & 0xFFFF


def pointers_ok():
    """Every owner points to the block of its declaration (byte address of the block)."""
    wrong = {}
    for name, owner in (("House.chodba", "__ROOT~CHODBA"), ("House.pokoje", "__ROOT~POKOJE"), ("House.zaluzie", "__ROOT~ZALUZIE"),
                        ("House.mistnosti[1].svetlo", "__ROOT~MISTNOSTI[1]~SVETLO")):
        b = blocks[name]
        expected = base + segments[b["segment"]]["dataOffset"] + b["offset"]
        if pointer(owner) != expected:
            wrong[name] = (pointer(owner), expected)
    return not wrong, wrong


settle(0.3)
data = block()
ok, info = headers_ok(data)
p.check("every segment header: length = data + 4, tag 01 02, inner length = length (ST initial values)", ok, info)
p.check("blocks of the full declarations lie inside the data of their segment",
        all(0 <= b["offset"] and b["offset"] + b["size"] <= segments[b["segment"]]["dataLength"] for b in blocks.values()),
        {n: (b["segment"], b["offset"], b["size"]) for n, b in blocks.items()})
ok, info = pointers_ok()
p.check("P 58 binds the owners: their pointers hold the addresses of the blocks", ok, info)
servis = p._sym("__ROOT~SERVIS~ISON")[1]
p.check("the unexported instance stays in the program instance, outside the read range", not base <= servis < base + export["size"],
        (base, export["size"], servis))
p.check("initial values written through the pointers reach the blocks (brightness = 100)",
        all(value(data, i, "brightness") == 100 for i in ("House.chodba", "House.pracovna", "House.pokoje[0]",
                                                           "House.mistnosti[0].svetlo", "House.mistnosti[1].svetlo")))
storages = {(r["instance"], r["property"]): (r["strategy"], r["storage"]) for r in export["properties"]}
p.check("storage: stored fields in the block, [Public] field, getter and port materialized, split kept",
        (storages[("House.chodba", "on")], storages[("House.pub", "on")], storages[("House.zaluzie", "position")],
         storages[("House.zaluzie", "tilt")], storages[("House.split", "on")])
        == (("full", "field"), ("full", "fieldcopy"), ("full", "getter"), ("full", "port"), ("split", "field")), storages)

# the program drives the moved instances through their pointers; the block shows it in place
p.set("G_INA", True); settle()
data = block()
p.check("chodba.On set by the program: the block shows it", value(data, "House.chodba", "on"), data.hex())
p.check("the program reads it back through the pointer (outA)", p.get("G_OUTA"))
settle(0.3)
data, pulses = block(), p.get("G_CHODBAPULSES")
inside = private(data, "House.chodba", "PULSES", "<i")
p.check("a helper field (pulses) is part of the block and counts; the owner reads it through the pointer",
        inside > 0 and abs(pulses - inside) < 200, (inside, pulses))
data, pulses = block(), p.get("G_POKOJPULSES")
inside = private(data, "House.pokoje", "PULSES", "<i", element=0)
p.check("the owner writes and reads a member of an element of the moved array (pokoje[0].pulses)",
        inside > 0 and abs(pulses - inside) < 200 and private(data, "House.pokoje", "PULSES", "<i", element=1) == 0, (inside, pulses))
p.set("G_INA", False); settle()
p.check("off again", not value(block(), "House.chodba", "on") and not p.get("G_OUTA"))
p.set("G_INLEVEL", 150); settle()
p.check("pokoje[1].brightness through the setter (clamped to 100), element 1 of the array block", value(block(), "House.pokoje[1]", "brightness") == 100)
p.set("G_INLEVEL", 42); settle()
data = block()
p.check("brightness 42 in element 1, element 0 unchanged", (value(data, "House.pokoje[1]", "brightness"), value(data, "House.pokoje[0]", "brightness")) == (42, 100))

p.set("G_INB", True); settle()
pulses = p.get("G_SERVISPULSES"); settle()
data = block()
p.check("the unexported instance works in place", p.get("__ROOT~SERVIS~ISON") and p.get("G_SERVISPULSES") > pulses > 0)
p.check("[Public] field keeps its mirror cell, the export has a copy after the block", p.get("HOUSE~PUB~STATE") and value(data, "House.pub", "on"))
p.check("split instance in the same segment", value(data, "House.split", "on"))
p.check("nested exported instance: mistnosti[1].svetlo on, mistnosti[0].svetlo off",
        value(data, "House.mistnosti[1].svetlo", "on") and not value(data, "House.mistnosti[0].svetlo", "on"))
p.check("the owner of a nested block keeps its own data (Room.visits counts)", p.get("__ROOT~MISTNOSTI[1]~VISITS") > 0)
p.set("G_INB", False); settle()
data = block()
p.check("copies follow", not value(data, "House.pub", "on") and not value(data, "House.split", "on"))

p.set("G_INPOS", 123); p.set("G_TILTSRC", -5); settle()
data = block()
p.check("computed getter position = pos / 10, materialized", value(data, "House.zaluzie", "position") == 12, value(data, "House.zaluzie", "position"))
p.check("port tilt materialized", value(data, "House.zaluzie", "tilt") == -5)
p.check("the stored field pos is in the block (slow segment)", private(data, "House.zaluzie", "POS", "<h") == 123)

# --- commands (D-090) for full instances ------------------------------------------------------------------------------------
R = commands["results"]
N = commands["arguments"]
boxes = {b["client"]: b for b in commands["mailboxes"]}
ids = {(c["instance"], c["name"]): c["id"] for c in commands["table"]}
cbase = p._sym("TAKTCOMMAND~HA~ACK")[1] - boxes["ha"]["offset"]
seqs = {}


def box(client):
    b = boxes[client]
    d = p.c.read("R", cbase + b["offset"], commands["mailboxSize"])
    return {"ack": struct.unpack_from("<H", d, b["members"]["ack"])[0], "result": struct.unpack_from("<H", d, b["members"]["result"])[0]}


def send(client, cid, *args):
    seqs[client] = (box(client)["ack"] % 65535) + 1
    a = list(args) + [float("nan")] * (N - len(args))
    b = boxes[client]
    base = cbase + b["offset"]
    grant = identity(p.c.read, p.c.write, base, client == "web")
    p.c.write("R", base + b["members"]["epoch"], struct.pack("<IIIIH" + "d" * N + "H", *grant, REV, cid, *a, seqs[client]))
    end = time.time() + 2
    while time.time() < end:
        r = box(client)
        if r["ack"] == seqs[client]:
            return r["result"]
        time.sleep(0.02)
    return None


p.check("full instances have commands", all(k in ids for k in (("House.chodba", "brightness"), ("House.pracovna", "on"), ("House.zaluzie", "open"))))
p.check("web: chodba.brightness = 33 through the setter", send("web", ids[("House.chodba", "brightness")], 33) == R["ok"]
        and value(block(), "House.chodba", "brightness") == 33)
p.check("web: brightness 150 is out of range (Max = 100)", send("web", ids[("House.chodba", "brightness")], 150) == R["range"]
        and value(block(), "House.chodba", "brightness") == 33)
p.check("ha: pracovna.on = 1", send("ha", ids[("House.pracovna", "on")], 1) == R["ok"] and value(block(), "House.pracovna", "on"))
before = private(block(), "House.zaluzie", "CALLS", "<i")
p.check("ha: zaluzie.open calls the method of the moved instance", send("ha", ids[("House.zaluzie", "open")]) == R["ok"]
        and private(block(), "House.zaluzie", "CALLS", "<i") == before + 1)
p.check("ha: set_position out of range is rejected", send("ha", ids[("House.zaluzie", "set_position")], 2000) == R["range"])

# --- markers and restarts -----------------------------------------------------------------------------------------------------
def marks(data=None):
    data = data or block()
    return {n: struct.unpack_from("<H", data, s["offset"])[0] for n, s in segments.items()}


m0 = marks(); settle(2.0); m1 = marks()
delta = {n: (m1[n] - m0[n]) & 0xFFFF for n in m0}
p.check("fast marker (100 ms) advances about 20 times in 2 s, slow about 2", 14 <= delta["fast"] <= 26 and 1 <= delta["slow"] <= 3, delta)

plc = Path(r"C:\Program Files (x86)\Teco\Mosaic 2026.1\Application\plc.exe")


def restart(*action):
    for attempt in range(6):
        settle(2)
        result = subprocess.run([plc, "local", endpoint, *action], capture_output=True, timeout=15)
        if result.returncode == 0:
            return True
        if attempt == 5 or b"programming channel" not in result.stderr + result.stdout:
            print(f"NOTE {' '.join(action)} failed: {(result.stderr + result.stdout)!r}")
            return False
    return False


for kind in ("hot", "cold"):
    last = marks()
    if not (restart("halt") and restart("restart", kind)):
        p.check(f"{kind} restart could be performed", False)
        continue
    settle(0.5)
    data = block()
    ok, info = headers_ok(data)
    p.check(f"{kind} restart: headers intact", ok, info)
    ok, info = pointers_ok()
    p.check(f"{kind} restart: pointers bound again", ok, info)
    p.check(f"{kind} restart: initial values again (brightness = 100)", value(data, "House.chodba", "brightness") == 100)
    after = marks(data)
    p.check(f"{kind} restart: markers changed", all(after[n] != last[n] for n in after), {"before": last, "after": after})
    p.set("G_INA", True); settle()
    p.check(f"{kind} restart: the program drives the block", value(block(), "House.chodba", "on") and p.get("G_OUTA"))
    p.set("G_INA", False)
p.finish()
