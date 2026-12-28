"""D-092 (block 5 of plan-spolecneho-exportu.md): export catalog and outputs, on tests/verify/ExportFull.takt.

Before this test takt mosaic-verify has run against the .map of this compile (Run-Integration.ps1): it wrote the addresses into
ExportFull.export.json, the web templates and bindings into www/ and entities.json version 2. This test uses only those files
(never layout.json): the catalog against the map, Home Assistant reads by the read blocks of entities.json, commands by catalog
ids (Home Assistant mailbox from entities.json, web mailbox from the field names of TKBIND.JS), the refusal of a catalog of
another revision (client and PLC), and the gate that blocks the upload (mosaic-verify fails on a deliberate error).
argv: <host:port> <project dir>"""
import hashlib
import json
import math
import os
import re
import shutil
import struct
import subprocess
import sys
import tempfile
import time
from pathlib import Path

from command_v2 import identity
from mosaic_sim import Plc, find_map, settle

endpoint, work = sys.argv[1], Path(sys.argv[2])
repo = Path(__file__).resolve().parents[2]
takt = repo / "src" / "Takt.Cli" / "bin" / "Debug" / "net10.0" / "takt.exe"
project = repo / "tests" / "verify" / "ExportFull.taktproj"
p = Plc(endpoint, find_map(str(work)))
catalog_text = (work / "ExportFull.export.json").read_text(encoding="utf-8")
catalog = json.loads(catalog_text)
entities = json.loads((work / "entities.json").read_text(encoding="utf-8"))
bind_text = (work / "www" / "TKBIND.JS").read_text(encoding="utf-8")
bind = json.loads(bind_text[bind_text.index("{"):bind_text.rindex("}") + 1])
REV = p.get("TAKTREVISION")
FORMATS = {"BOOL": "<B", "USINT": "<B", "SINT": "<b", "INT": "<h", "UINT": "<H", "DINT": "<i", "UDINT": "<I", "REAL": "<f", "LREAL": "<d"}


def key(*parts):
    """Map name of a cell: dots and array elements as the map writes them (upper case, '~')."""
    return "~".join(parts).replace(".", "~").upper()


# --- 1. the catalog against the map ---------------------------------------------------------------------------------------------
p.check("catalog is resolved and of this revision", catalog["resolved"] and catalog["revision"] == f"{REV:08x}",
        (catalog["resolved"], catalog["revision"], f"{REV:08x}"))
p.check("catalog schema takt-export 1", (catalog["schema"], catalog["schemaVersion"]) == ("takt-export", 1))
p.check("TaktRevision address", catalog["plc"]["revision"]["address"] == p._sym("TAKTREVISION")[1])
root = min(v[1] for k, v in p.map.items() if k.startswith("TAKTEXPORT~"))
p.check("TaktExport address = first byte of the root in the map", catalog["plc"]["export"]["address"] == root, (catalog["plc"]["export"], root))
wrong = {}
for s in catalog["segments"]:
    mark = p._sym(key("TaktExport", s["name"], "MARK"))[1]
    if (s["address"], s["dataAddress"]) != (mark, mark + s["headerSize"]):
        wrong[s["name"]] = (s["address"], s["dataAddress"], mark)
p.check("segment addresses = MARK in the map, data after the header", not wrong, wrong)
wrong, checked = {}, 0
for b in catalog["layout"]["blocks"]:
    name = key("TaktExport", b["segment"], b["declaration"], "SELF[0]")
    checked += 1
    if p._sym(name)[1] != b["address"]:
        wrong[b["declaration"]] = (b["address"], p._sym(name)[1])
p.check(f"block addresses of full instances = SELF[0] in the map ({checked} blocks)", checked > 0 and not wrong, wrong)
wrong, checked = {}, 0
for r in catalog["layout"]["properties"]:
    name = key("TaktExport", r["segment"], r["device"], r["property"])
    if name in p.map:   # cells of split instances and materialized copies have a name; properties inside a block do not
        checked += 1
        _, byte, bit = p.map[name]
        if (byte, bit) != (r["address"], r["bit"]):
            wrong[(r["device"], r["property"])] = ((r["address"], r["bit"]), (byte, bit))
p.check(f"named property cells (split, copies) at their catalog address ({checked} cells)", checked >= 2 and not wrong, wrong)
inside = all(catalog["plc"]["export"]["address"] <= r["address"] < catalog["plc"]["export"]["address"] + catalog["plc"]["export"]["size"]
             for r in catalog["layout"]["properties"])
p.check("every property address lies inside the export root", inside)
wrong = {}
for m in catalog["commands"]["mailboxes"]:
    for member in m["members"]:
        at = p._sym(key("TaktCommand", m["client"], member["name"]))[1]
        if at != member["address"]:
            wrong[(m["client"], member["name"])] = (member["address"], at)
p.check("mailbox members at their map address", not wrong, wrong)

# --- 2. Home Assistant: read blocks of entities.json version 2 ------------------------------------------------------------------
p.check("entities.json version 2 of this revision", (entities["schema_version"], entities["revision"]) == (2, f"{REV:08x}"))
reads = entities["reads"]
p.check("every read block fits one EPSNET frame", all(r["length"] <= entities["max_read"] <= 246 for r in reads), reads)
p.check("read blocks cover all segments", sorted({s for r in reads for s in r["segments"]}) == sorted(s["name"] for s in catalog["segments"]))


def ha_read():
    """What a Home Assistant client reads: only the read blocks, then each property decoded at its address."""
    memory = {}
    for r in reads:
        data = p.c.read("R", r["address"], r["length"])
        for i, b in enumerate(data):
            memory[r["address"] + i] = b
    states = {}
    for d in entities["devices"]:
        for name, property in d["properties"].items():
            if property.get("address") is None:
                continue
            fmt = FORMATS[property["type"]]
            raw = bytes(memory[property["address"] + i] for i in range(struct.calcsize(fmt)))
            v = struct.unpack(fmt, raw)[0]
            states[(d["id"], name)] = bool(v & (1 << property["bit"])) if property["type"] == "BOOL" else v
    return states


settle(0.3)
states = ha_read()
p.check("HA devices pracovna and zaluzie decoded from the read blocks", ("pracovna", "brightness") in states and ("zaluzie", "position") in states,
        sorted(states))
p.check("initial brightness of pracovna = 100 (as layout reads give it)", states[("pracovna", "brightness")] == 100, states)
p.set("G_INPOS", 456); p.set("G_TILTSRC", 7); settle()
states = ha_read()
p.check("zaluzie position (getter, materialized) and tilt (port) read by the catalog", (states[("zaluzie", "position")], states[("zaluzie", "tilt")]) == (45, 7),
        states)

# --- 3. commands by catalog ids -------------------------------------------------------------------------------------------------
results = catalog["commands"]["results"]
mailbox = entities["mailbox"]
N = entities["mailbox"]["arguments"] if "arguments" in entities["mailbox"] else catalog["commands"]["arguments"]
devices = {d["id"]: d for d in entities["devices"]}


def ha_box():
    m = mailbox["members"]
    return {n: struct.unpack(FORMATS[m[n]["type"]], p.c.read("R", m[n]["address"], struct.calcsize(FORMATS[m[n]["type"]])))[0]
            for n in ("ack", "result")}


def ha_send(device, command, *args, rev=None, catalog_revision=None):
    """A Home Assistant client: refuses itself when its catalog is of another revision than the PLC (D-090)."""
    if (catalog_revision or entities["revision"]) != f"{p.get('TAKTREVISION'):08x}":
        return "refused"
    d = devices[device]
    cid = (d["commands"].get(command) or d["properties"][command])["command"]   # a [Command] method or the setter of a [Control] property
    seq = (ha_box()["ack"] % 65535) + 1
    a = list(args) + [math.nan] * (N - len(args))
    m = mailbox["members"]
    grant = identity(p.c.read, p.c.write, m["ack"]["address"], False)
    p.c.write("R", m["epoch"]["address"], struct.pack("<IIIIH" + "d" * N + "H", *grant, REV if rev is None else rev, cid, *a, seq))
    end = time.time() + 2
    while time.time() < end:
        b = ha_box()
        if b["ack"] == seq:
            return b["result"]
        time.sleep(0.02)
    return None


r = ha_send("pracovna", "brightness", 55)
p.check("HA: pracovna.brightness = 55 by the catalog id, the read blocks show 55", r == results["ok"] and ha_read()[("pracovna", "brightness")] == 55, r)
parameters = devices["zaluzie"]["commands"]["set_position"]["parameters"]
r = ha_send("zaluzie", "set_position", *([300] + [0] * (len(parameters) - 1)))
p.check(f"HA: zaluzie.set_position by the catalog ({len(parameters)} parameter(s) of the catalog)", r == results["ok"] and parameters[0]["name"] == "position",
        (r, parameters))
r = ha_send("zaluzie", "set_position", *([5000] + [0] * (len(parameters) - 1)))
p.check(f"HA: set_position above Max of the catalog ({parameters[0]['max']}) is rejected with 'range'", r == results["range"], r)

field = re.compile(r"__R(\d+)_(\w+?)_([ufd])$")


def web_post(fields):
    """Emulate the atomic writes of one POST (X20) with one contiguous EPSNET write."""
    image = bytearray()
    start = min(int(field.match(name).group(1)) for name in fields)
    for name, value in sorted(fields.items(), key=lambda kv: int(field.match(kv[0]).group(1))):
        m = field.match(name)
        assert int(m.group(1)) == start + len(image), "web write fields must be contiguous"
        image.extend(struct.pack(FORMATS[m.group(2)], value))
    p.c.write("R", start, bytes(image))


def web_read(name):
    m = field.match(name)
    fmt = FORMATS[m.group(2)]
    return struct.unpack(fmt, p.c.read("R", int(m.group(1)), struct.calcsize(fmt)))[0]


F = bind["commands"]["mailboxes"][0]
p.check("TKBIND.JS of this revision, revision field = TaktRevision",
        bind["revision"] == f"{REV:08x}" and int(field.match(bind["revisionField"]).group(1)) == p._sym("TAKTREVISION")[1], bind["revisionField"])
web_device = next(d for d in bind["devices"] if d["path"] == "House.chodba")
cid = next(r for r in web_device["members"] if r["name"] == "brightness")["command"]
seq = (web_read(F["ack"]) % 65535) + 1
grant = identity(p.c.read, p.c.write, int(field.match(F["ack"]).group(1)), True)
web_post({**dict(zip((F["epoch"], F["grant"], F["token"]), grant)), F["rev"]: REV, F["cmd"]: cid, F["args"][0]: 44.0, **{a: math.nan for a in F["args"][1:]}, F["seq"]: seq})
end = time.time() + 2
while time.time() < end and web_read(F["ack"]) != seq:
    time.sleep(0.02)
p.check("web: chodba.brightness = 44 through the fields of TKBIND.JS", (web_read(F["ack"]), web_read(F["result"])) == (seq, results["ok"]),
        (web_read(F["ack"]), web_read(F["result"])))
property = next(r for r in catalog["layout"]["properties"] if (r["device"], r["property"]) == ("House.chodba", "brightness"))
p.check("the export root shows 44 at the catalog address", p.c.read("R", property["address"], 1)[0] == 44)
xml = (work / "www" / f"TKD1.XML").read_bytes().decode("cp1250")
fast = next(s for s in catalog["segments"] if s["name"] == "fast")
p.check("TKD1.XML reads the fast segment as one DATA element", f'NAME="__R{fast["address"]}_UDINT_u" VALUE="0" ML="{fast["size"]}"' in xml, xml)

# --- 4. a catalog of another revision ---------------------------------------------------------------------------------------------
before = ha_read()[("pracovna", "brightness")]
r = ha_send("pracovna", "brightness", 20, catalog_revision=f"{(REV + 1) & 0xFFFFFFFF:08x}")
p.check("client with a catalog of another revision refuses itself, nothing written", r == "refused" and ha_read()[("pracovna", "brightness")] == before, r)
r = ha_send("pracovna", "brightness", 20, rev=(REV + 1) & 0xFFFFFFFF)
p.check("PLC rejects a command of another revision with result 'revision'", r == results["revision"] and ha_read()[("pracovna", "brightness")] == before,
        (r, results["revision"]))

# --- 5. the gate that blocks the upload: mosaic-verify on a deliberate error --------------------------------------------------
mapfile = Path(find_map(str(work)))


def verify(layout_text=None, catalog_obj=None):
    with tempfile.TemporaryDirectory(prefix="takt-gate-") as d:
        d = Path(d)
        layout = layout_text.encode("utf-8") if layout_text is not None else (work / "ExportFull.layout.json").read_bytes()
        (d / "ExportFull.layout.json").write_bytes(layout)   # bytes: the catalog names the hash of the file as takt wrote it
        cat = dict(catalog_obj or catalog)
        (d / "ExportFull.export.json").write_text(json.dumps(cat, ensure_ascii=False, indent=2), encoding="utf-8", newline="")
        (d / "Sysgen").mkdir()
        shutil.copy(mapfile, d / "Sysgen" / mapfile.name)
        if mapfile.with_suffix(".lst").exists():
            shutil.copy(mapfile.with_suffix(".lst"), d / "Sysgen" / mapfile.with_suffix(".lst").name)
        later = time.time() + 60
        os.utime(d / "Sysgen" / mapfile.name, (later, later))
        result = subprocess.run([str(takt), "mosaic-verify", str(project), "-o", str(d), "--map", str(d / "Sysgen" / mapfile.name)],
                                capture_output=True, text=True, timeout=60)
        out = result.stdout + result.stderr
        return result.returncode, out, json.loads((d / "ExportFull.export.json").read_text(encoding="utf-8"))["resolved"], (d / "www").exists() and any((d / "www").iterdir())


code, out, resolved, web = verify()
p.check("gate: the unchanged build passes", code == 0 and resolved and web, out[-600:])
layout = json.loads((work / "ExportFull.layout.json").read_bytes().decode("utf-8"))
for r in layout["export"]["properties"]:
    if (r["instance"], r["property"]) == ("House.pub", "on"):
        r["offset"] += 1
moved = json.dumps(layout, indent=2)
code, out, resolved, web = verify(moved, dict(catalog, layoutHash=hashlib.sha256(moved.encode("utf-8")).hexdigest(), resolved=False))
p.check("gate: a layout that does not match the map fails with TK5021, no addresses, no web files",
        code == 1 and "TK5021" in out and "House.pub" in out and not resolved and not web, out[-600:])
code, out, resolved, web = verify(catalog_obj=dict(catalog, revision=f"{(REV + 1) & 0xFFFFFFFF:08x}", resolved=False))
listing = mapfile.with_suffix(".lst").exists()
p.check("gate: a catalog of another revision fails (listing of the compile)" if listing else "gate: no listing, revision left to clients",
        (code == 1 and "TK5021" in out and not resolved) if listing else code == 0, (listing, out[-600:]))
code, out, resolved, web = verify(catalog_obj=dict(catalog, layoutHash="0" * 64))
p.check("gate: a catalog of another takt build (layout hash) fails", code == 1 and "TK5021" in out and not resolved, out[-600:])
p.finish()
