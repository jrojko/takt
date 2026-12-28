"""D-090 (block 3 of plan-spolecneho-exportu.md): command channel of the shared export (tests/verify/ExportCommands.takt).

Home Assistant and the web each have a mailbox { ack, result, rev, cmd, arg1, arg2, seq } in the ST global TaktCommand. A
client writes rev ... seq in ONE EPSNET request (fields without a new seq are emptied as a late duplicate) (as Home Assistant does; the web server writes all fields of one POST between
two cycles, X20); the PLC serves the mailbox when seq != ack at the start of the cycle: revision, id, client, arguments, then
the setter or method, result, ack = seq, cmd = rev = 0, arguments NaN. The state is read from the export root, not from result.
The layout gate (layout_verify.py) has compared ExportCommands.layout.json with the .map before this test.
argv: <host:port> <project dir>"""
import json
import math
import struct
import subprocess
import sys
import time
from pathlib import Path

from command_v2 import identity
from mosaic_sim import Plc, find_map, settle

endpoint, project = sys.argv[1], Path(sys.argv[2])
p = Plc(endpoint, find_map(str(project)))
layout = json.loads((project / "ExportCommands.layout.json").read_text(encoding="utf-8"))
export, commands = layout["export"], layout["commands"]
R = commands["results"]
OK, REVISION, UNKNOWN, ARGUMENT, RANGE, VALUE = (R[k] for k in ("ok", "revision", "unknown", "argument", "range", "value"))
N = commands["arguments"]
boxes = {b["client"]: b for b in commands["mailboxes"]}
ids = {(c["instance"], c["name"]): c["id"] for c in commands["table"]}
cbase = p._sym("TAKTCOMMAND~HA~ACK")[1] - boxes["ha"]["offset"]
segments = {s["name"]: s for s in export["segments"]}
properties = {(r["instance"], r["property"]): r for r in export["properties"]}
ebase = p._sym("TAKTEXPORT~FAST~MARK")[1] - segments["fast"]["offset"]
REV = p.get("TAKTREVISION")
NAN = float("nan")
FORMATS = {"USINT": "<B", "INT": "<h", "REAL": "<f"}
seqs = {"ha": 0, "web": 0}
grants = {}


def reserve(client):
    grants[client] = struct.pack("<III", *identity(p.c.read, p.c.write, cbase + boxes[client]["offset"], client == "web"))


def member(name):
    """Address of a private member of an instance (House.zaluzie.calls) from the map."""
    hits = [k for k in p.map if k.endswith(name.upper())]
    assert len(hits) == 1, (name, hits)
    return hits[0]


CALLS, LAST = member("ZALUZIE~CALLS"), member("ZALUZIE~LAST")


def state(instance, property):
    r = properties[(instance, property)]
    at = ebase + segments[r["segment"]]["dataOffset"] + r["offset"]
    if r["type"] == "BOOL":
        return bool(p.c.read("R", at, 1)[0] & (1 << r["bit"]))
    return struct.unpack(FORMATS[r["type"]], p.c.read("R", at, struct.calcsize(FORMATS[r["type"]])))[0]


def payload(cid, args, seq, rev):
    a = list(args) + [NAN] * (N - len(args))
    return struct.pack("<IH" + "d" * N + "H", rev, cid, *a, seq)


def write_box(client, cid, args=(), seq=None, rev=None):
    """rev, cmd, arguments and seq of one mailbox in one EPSNET request (seq last in memory)."""
    b = boxes[client]
    if seq is None:
        reserve(client)
        seqs[client] = (seqs[client] % 65535) + 1
        seq = seqs[client]
    p.c.write("R", cbase + b["offset"] + b["members"]["epoch"], grants[client] + payload(cid, args, seq, REV if rev is None else rev))
    return seq


def box(client):
    b = boxes[client]
    data = p.c.read("R", cbase + b["offset"], commands["mailboxSize"])
    m = b["members"]
    return {"ack": struct.unpack_from("<H", data, m["ack"])[0], "result": struct.unpack_from("<H", data, m["result"])[0],
            "rev": struct.unpack_from("<I", data, m["rev"])[0], "cmd": struct.unpack_from("<H", data, m["cmd"])[0],
            "args": [struct.unpack_from("<d", data, m[f"arg{i + 1}"])[0] for i in range(N)],
            "seq": struct.unpack_from("<H", data, m["seq"])[0]}


def wait_ack(client, seq, timeout=2.0):
    end = time.time() + timeout
    while time.time() < end:
        b = box(client)
        if b["ack"] == seq:
            return b
        time.sleep(0.02)
    return box(client)


def send(client, cid, *args, rev=None):
    seq = write_box(client, cid, args, rev=rev)
    b = wait_ack(client, seq)
    return b["result"] if b["ack"] == seq else None


settle(0.3)
for client in ("ha", "web"):
    b = box(client)
    p.check(f"{client}: mailbox starts empty (ack = seq = result = 0)", (b["ack"], b["seq"], b["result"]) == (0, 0, 0), b)
p.check("both mailboxes lie in one root, Home Assistant first", [b["client"] for b in commands["mailboxes"]] == ["ha", "web", "web2"])
p.check("revision of the build is not 0 (takt build numbers it)", REV != 0, REV)
seqs = {c: box(c)["ack"] for c in seqs}   # a client continues after the last acknowledged seq (skipping 0)

# --- accepted commands through the setter; the state comes from the export root ---------------------------------------------
calls = p.get("G_LIGHTCALLS")
r = send("ha", ids[("House.obyvak", "on")], 1)
p.check("HA: obyvak.on = 1 accepted", r == OK, r)
p.check("HA: the state in the export root follows (setter called once)", state("House.obyvak", "on") and p.get("G_LIGHTCALLS") == calls + 1,
        (state("House.obyvak", "on"), p.get("G_LIGHTCALLS") - calls))
b = box("ha")
p.check("after the command: cmd = rev = 0 and the arguments are NaN", b["cmd"] == 0 and b["rev"] == 0 and all(math.isnan(a) for a in b["args"]), b)
r = send("web", ids[("House.chodba", "brightness")], 70)
p.check("web: chodba.brightness = 70 accepted, export shows 70", r == OK and state("House.chodba", "brightness") == 70,
        (r, state("House.chodba", "brightness")))
r = send("web", ids[("House.chodba", "on")], 1)
p.check("web: chodba.on = 1 accepted", r == OK and state("House.chodba", "on"), r)

# --- the same seq again is not executed a second time -------------------------------------------------------------------------
calls = p.get("G_LIGHTCALLS")
seq = seqs["web"]
write_box("web", ids[("House.chodba", "brightness")], (20,), seq=seq)
settle(0.3)
b = box("web")
p.check("repeated seq: not executed again (brightness stays 70, no setter call, ack unchanged)",
        state("House.chodba", "brightness") == 70 and p.get("G_LIGHTCALLS") == calls and b["ack"] == seq,
        (state("House.chodba", "brightness"), p.get("G_LIGHTCALLS") - calls, b))
p.check("repeated seq: the mailbox is emptied anyway (cmd = rev = 0, arguments NaN), so a field a later POST skips cannot "
        "take the duplicate's value", b["cmd"] == 0 and b["rev"] == 0 and all(math.isnan(a) for a in b["args"]), b)

# --- rejected commands call nothing ----------------------------------------------------------------------------------------------
calls = p.get("G_LIGHTCALLS")
cases = [
    ("brightness above Max", "web", ids[("House.chodba", "brightness")], (95,), RANGE),
    ("brightness below Min", "web", ids[("House.chodba", "brightness")], (9,), RANGE),
    ("brightness not a whole number", "web", ids[("House.chodba", "brightness")], (50.5,), VALUE),
    ("bool 2", "web", ids[("House.chodba", "on")], (2,), RANGE),
    ("bool 0.5", "web", ids[("House.chodba", "on")], (0.5,), VALUE),
    ("bool -1", "ha", ids[("House.obyvak", "on")], (-1,), RANGE),
    ("argument not written (NaN)", "ha", ids[("House.obyvak", "brightness")], (), ARGUMENT),
    ("argument infinite", "ha", ids[("House.obyvak", "brightness")], (math.inf,), ARGUMENT),
    ("unknown id 999", "ha", 999, (1,), UNKNOWN),
    ("id 0", "web", 0, (1,), UNKNOWN),
    ("HA sends a web-only command (chodba)", "ha", ids[("House.chodba", "on")], (0,), UNKNOWN),
    ("web sends a HA-only command (pracovna)", "web", ids[("House.pracovna", "on")], (1,), UNKNOWN),
]
for label, client, cid, args, expected in cases:
    r = send(client, cid, *args)
    p.check(f"rejected: {label} -> result {expected}", r == expected, r)
p.check("no rejected command called a setter, the states are unchanged",
        p.get("G_LIGHTCALLS") == calls and state("House.chodba", "brightness") == 70 and state("House.chodba", "on")
        and state("House.obyvak", "on") and not state("House.pracovna", "on"),
        (p.get("G_LIGHTCALLS") - calls, state("House.chodba", "brightness")))
r = send("ha", ids[("House.pracovna", "on")], 1, rev=REV ^ 0x5A5A)
p.check("other revision -> result revision, nothing called", r == REVISION and not state("House.pracovna", "on")
        and p.get("G_LIGHTCALLS") == calls, r)
r = send("ha", ids[("House.pracovna", "on")], 1)
p.check("HA-only command from HA with the right revision accepted", r == OK and state("House.pracovna", "on"), r)

# --- cover: commands without parameters, the two-parameter set_position, a REAL control -------------------------------------
calls = p.get(CALLS)
r = send("ha", ids[("House.zaluzie", "set_position")], 40, 30.5)
p.check("HA: set_position(40, 30.5) accepted; position 40 and tilt 30.5 in the export", r == OK
        and state("House.zaluzie", "position") == 40 and state("House.zaluzie", "tilt") == 30.5 and p.get(LAST) == 4,
        (r, state("House.zaluzie", "position"), state("House.zaluzie", "tilt"), p.get(LAST)))
for label, args, expected in (("position 150", (150, 0), RANGE), ("tilt 91", (50, 91), RANGE), ("position 40.5", (40.5, 0), VALUE),
                              ("tilt not written", (50,), ARGUMENT)):
    r = send("web", ids[("House.zaluzie", "set_position")], *args)
    p.check(f"set_position rejected: {label} -> {expected}; neither parameter applied", r == expected
            and state("House.zaluzie", "position") == 40 and state("House.zaluzie", "tilt") == 30.5, r)
r = send("web", ids[("House.zaluzie", "tilt")], -45.25)
p.check("web: tilt (REAL control) = -45.25", r == OK and state("House.zaluzie", "tilt") == -45.25, (r, state("House.zaluzie", "tilt")))
for property, last, position in (("open", 1, 100), ("stop", 3, 100), ("close", 2, 0)):
    r = send("web", ids[("House.zaluzie", property)])
    p.check(f"web: {property}() accepted", r == OK and p.get(LAST) == last and state("House.zaluzie", "position") == position,
            (r, p.get(LAST), state("House.zaluzie", "position")))
p.check("every accepted cover command called its method once, rejected ones never", p.get(CALLS) == calls + 5, p.get(CALLS) - calls)

# --- a mailbox without a new seq is not served, only emptied; the mailbox must be written in one go ---------------------------
b = boxes["web"]
p.c.write("R", cbase + b["offset"] + b["members"]["rev"], payload(ids[("House.obyvak", "brightness")], (33,), 0, REV)[:-2])
settle(0.3)
w = box("web")
p.check("fields written without a new seq: nothing happens, the mailbox is emptied (cmd = rev = 0, arguments NaN)",
        state("House.obyvak", "brightness") != 33 and w["cmd"] == 0 and w["rev"] == 0 and all(math.isnan(a) for a in w["args"]), w)
seqs["web"] += 1
p.c.write("R", cbase + b["offset"] + b["members"]["seq"], struct.pack("<H", seqs["web"]))
settle(.3)
w = box("web")
p.check("seq alone has no grant and cannot change the receipt",
        w["ack"] != seqs["web"] and w["ack"] == w["seq"] and state("House.obyvak", "brightness") != 33, w)

# --- both mailboxes in the same cycle: HA first, then the web; the later one wins --------------------------------------------
calls = p.get("G_LIGHTCALLS")
ha, web = boxes["ha"], boxes["web"]
seqs["ha"] += 1
seqs["web"] += 1
reserve("ha")
reserve("web")
data = bytearray(p.c.read("R", cbase, commands["size"]))   # ack and result are written back unchanged (only the PLC changes them)
cid = ids[("House.obyvak", "brightness")]
data[ha["offset"] + ha["members"]["epoch"]:ha["offset"] + commands["mailboxSize"]] = grants["ha"] + payload(cid, (30,), seqs["ha"], REV)
data[web["offset"] + web["members"]["epoch"]:web["offset"] + commands["mailboxSize"]] = grants["web"] + payload(cid, (60,), seqs["web"], REV)
p.c.write("R", cbase, bytes(data))   # one request: both mailboxes reach the PLC between the same two cycles
w = wait_ack("web", seqs["web"])
h = box("ha")
p.check("concurrent: both accepted in the same cycle", h["ack"] == seqs["ha"] and h["result"] == OK and w["result"] == OK, (h, w))
p.check("concurrent: both setters ran (HA first), the web value wins", state("House.obyvak", "brightness") == 60
        and p.get("G_LIGHTCALLS") == calls + 2, (state("House.obyvak", "brightness"), p.get("G_LIGHTCALLS") - calls))

# --- restart: the mailboxes start empty again, the next command works ----------------------------------------------------------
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
    reserve("ha")
    delayed = grants["ha"] + payload(ids[("House.pracovna", "brightness")], (19,), 1, REV)
    previous = grants["ha"][:4]
    if not (restart("halt") and restart("restart", kind)):
        p.check(f"{kind} restart could be performed", False)
        continue
    settle(0.5)
    b = box("ha")
    p.check(f"{kind} restart: mailbox empty, nothing executed", (b["ack"], b["seq"], b["result"]) == (0, 0, 0), b)
    p.check(f"{kind} restart: changed boot", previous != p.c.read("R", cbase + 4, 4))
    p.c.write("R", cbase + boxes["ha"]["members"]["epoch"], delayed)
    settle(.2)
    b = box("ha")
    p.check(f"{kind} restart: delayed request from the previous run discarded", (b["ack"], b["seq"], b["result"]) == (0, 0, 0), b)
    seqs["ha"] = 0
    r = send("ha", ids[("House.pracovna", "brightness")], 77)
    p.check(f"{kind} restart: a new command with seq 1 works", r == OK and state("House.pracovna", "brightness") == 77, r)
p.finish()
