"""Block 6: checks of the export pilot on the physical test PLC CP-1001 named by TAKT_TEST_PLC (after pilot_cp1001.py); nowhere else.

Web (the real web server of the PLC): the files of //WWW (PILOT.HTM, PILOT.JS, TKBIND.JS of the running revision), login as the
web user (default 'test' without password, left on the PLC by X18), DATA of TKD<n>.XML and TKDATA.XML against an EPSNET read of
the same range, a POST of TKCMD.XML (epoch through seq after a separate reservation), receipt and result, and a POST of another revision
(refused with 'revision'). Home Assistant: entities.json v2 read and commands by the code of the integration
(TaktHA/custom_components/takt/export.py), concurrent with web POSTs. Logs out at the end.
argv: [result.json] [--user NAME] [--password TEXT]"""
import base64
import os
import hashlib
import http.cookiejar
import json
from pathlib import Path
import re
import struct
import sys
import threading
import time
from command_v2 import confirmed, reserve
import types
import urllib.error
import urllib.parse
import urllib.request

# The physical test PLC is never a default: name it explicitly.
HOST = os.environ.get("TAKT_TEST_PLC", "").partition(":")[0]
if not HOST:
    raise SystemExit("Set TAKT_TEST_PLC to the address of a dedicated test PLC (never a PLC in operation).")
BASE = "http://" + HOST
REPO = Path(__file__).resolve().parents[2]
PROJECT = REPO.parent / "examples" / "CP1001Projects" / "ExportPilot"
_package = REPO.parent / "TaktHA" / "custom_components" / "takt"
_namespace = types.ModuleType("takt")
_namespace.__path__ = [str(_package)]
sys.modules.setdefault("takt", _namespace)
from takt import export as ex  # noqa: E402
from takt.epsnet import EpsnetClient  # noqa: E402

args = sys.argv[1:]
user, password, out = "test", "", None
while args:
    a = args.pop(0)
    if a == "--user":
        user = args.pop(0)
    elif a == "--password":
        password = args.pop(0)
    else:
        out = Path(a)

client = EpsnetClient(HOST, timeout=1.0)
catalog = ex.parse_export((PROJECT / "out" / "entities.json").read_text(encoding="utf-8"))
bind_text = (PROJECT / "out" / "www" / "TKBIND.JS").read_text(encoding="utf-8")
bind = json.loads(bind_text[bind_text.index("{"):bind_text.rindex("}") + 1])
FIELD = re.compile(r"__R(\d+)_(\w+?)_([ufd])$")
FMT = {"BOOL": "<B", "USINT": "<B", "INT": "<h", "UINT": "<H", "DINT": "<i", "UDINT": "<I", "REAL": "<f", "LREAL": "<d"}
results, fails = [], 0


def check(label, cond, info=""):
    global fails
    print(("PASS " if cond else "FAIL ") + label + ("  " + str(info)[:300] if info != "" else ""))
    results.append({"check": label, "pass": bool(cond), "info": str(info)[:500]})
    fails += 0 if cond else 1


class Web:
    def __init__(self):
        self.cj = http.cookiejar.CookieJar()
        self.op = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(self.cj))

    def raw(self, path, data=None, headers=None):
        req = urllib.request.Request(BASE + path, data=data, headers=headers or {})
        try:
            r = self.op.open(req, timeout=5)
            return r.status, dict(r.headers), r.read()
        except urllib.error.HTTPError as e:
            return e.code, dict(e.headers), e.read()

    def login(self):
        self.raw("/SYSWWW/LOGIN.HTM")
        cookie = next(c.value for c in self.cj if c.name == "SoftPLC")
        secret = hashlib.sha1((cookie + password).encode()).hexdigest() if password else hashlib.sha1(cookie.encode()).hexdigest()
        body = urllib.parse.urlencode({"USER": user, "PASS": secret}).encode()
        return self.raw("/SYSWWW/LOGIN.XML", body, {"Content-Type": "application/x-www-form-urlencoded", "x-tecomat": "data"})

    def page(self, name, body=None):
        headers = {"x-tecomat": "data"}
        if body is not None:
            headers["Content-Type"] = "application/x-www-form-urlencoded"
        status, _, data = self.raw("/" + name, body.encode("ascii") if body is not None else None, headers)
        text = data.decode("cp1250", "replace")
        inputs = dict(re.findall(r'<INPUT\s+NAME="([^"]*)"\s+VALUE="([^"]*)"', text))
        datas = dict(re.findall(r'<DATA\s+NAME="([^"]*)"\s+VALUE="([^"]*)"', text))
        return status, inputs, datas, text

    def logout(self):
        self.raw("/LOGOUT.HTM")


SIZES = {"BOOL": 1, "SINT": 1, "USINT": 1, "BYTE": 1, "INT": 2, "UINT": 2, "WORD": 2, "DINT": 4, "UDINT": 4,
         "DWORD": 4, "REAL": 4, "TIME": 4, "LREAL": 8}


def property_bytes(data, segment, property):
    at = segment["headerSize"] + property["offset"]
    if property["type"] == "BOOL":
        return (data[at] >> property["bit"]) & 1
    return data[at:at + SIZES[property["type"]]]


def form(pairs):
    return "&".join(f"{urllib.parse.quote(k)}={urllib.parse.quote(str(v))}" for k, v in pairs)


REV = struct.unpack("<I", client.read_blocks([("R", catalog.revision_point[1], 4)])[0])[0]
check("PLC runs the revision of out/entities.json and TKBIND.JS", REV == catalog.plc_revision and bind["revision"] == f"{REV:08x}",
      (f"{REV:08x}", catalog.revision, bind["revision"]))

web = Web()
status, headers, body = web.raw("/PILOT.HTM")
# with a web user configured (X18) the server protects every file of //WWW, the page included
check("before login //WWW files are refused (login required)", status != 200 or b"PILOT.JS" not in body, (status, body[:80]))
status, _, _, text = web.page("TKD1.XML")
check("before login a data page gives no values", "VALUE=\"\"" in text or "LOGIN" in text.upper() or status != 200 or "<DATA" not in text,
      (status, text[:200]))
status, _, body = web.login()
check(f"login as web user '{user}'", status == 200, (status, body[:200]))
status, headers, body = web.raw("/PILOT.HTM")
check("PILOT.HTM is served from //WWW (after login)", status == 200 and b"PILOT.JS" in body, (status, headers.get("Content-Type"), body[:80]))
status, headers, body = web.raw("/TKBIND.JS")
check("TKBIND.JS of the running revision is served", status == 200 and f'"revision": "{REV:08x}"'.encode() in body,
      (status, headers.get("Content-Type"), body[:90]))
served = json.loads(body.decode("ascii")[body.decode("ascii").index("{"):body.decode("ascii").rindex("}") + 1]) if status == 200 else {}
# TKBIND.JS escapes non-ASCII names (the dash of "Blind – living room"), so the bytes do not depend on the charset of the server
check("TKBIND.JS is ASCII with the non-ASCII names intact (Blind – living room)", body.isascii()
      and "Blind – living room" in [d["name"] for d in served.get("devices", [])], headers.get("Content-Type"))

try:
    # --- DATA against EPSNET -------------------------------------------------------------------------------------------
    for s in bind["segments"]:
        template = next(t["file"] for t in bind["templates"] if t["segments"] == [s["name"]])
        a = int(FIELD.match(s["field"]).group(1))
        for _attempt in range(5):   # the program may change values between the web read and the EPSNET read
            status, inputs, datas, text = web.page(template)
            raw = client.read_blocks([("R", a, s["size"])])[0]
            got = base64.b64decode(datas.get(s["field"], ""))
            # compare the exported properties: the full strategy also copies private members (the TIME fields of the blinds
            # change every cycle), so the whole body differs between two reads
            same_body = len(got) == len(raw) == s["size"] and all(
                property_bytes(got, s, r) == property_bytes(raw, s, r)
                for d in bind["devices"] for r in d["members"] if r["segment"] == s["name"])
            if same_body:
                break
            print("  differing bytes:", [(i, got[i], raw[i]) for i in range(8, min(len(got), len(raw))) if got[i] != raw[i]][:12])
        check(f"{template}: DATA = {s['size']} B of segment {s['name']}, header 01 02, data as read by EPSNET", status == 200 and len(got) == s["size"]
              and got[4:6] == b"\x01\x02" and same_body, (status, len(got), got[:12].hex(), raw[:12].hex()))
        check(f"{template}: revision field = TaktRevision", int(inputs.get(bind["revisionField"], -1)) == REV, inputs)
    combined = next((t["file"] for t in bind["templates"] if len(t["segments"]) > 1), None)
    if combined:
        status, inputs, datas, _ = web.page(combined)
        check(f"{combined}: both segments in one page", status == 200 and all(s["field"] in datas for s in bind["segments"]), list(datas))

    # marker: two reads a period apart give a new marker (the server reloads the block, X18/X19)
    fast = bind["segments"][0]
    tk1 = next(t["file"] for t in bind["templates"] if t["segments"] == [fast["name"]])
    marks = []
    for _ in range(4):
        _, _, datas, _ = web.page(tk1)
        marks.append(struct.unpack("<H", base64.b64decode(datas[fast["field"]])[:2])[0])
        time.sleep(0.3)
    check("web marker of the fast segment changes between reads 300 ms apart", len(set(marks)) == len(marks), marks)

    # --- web commands --------------------------------------------------------------------------------------------------
    F = bind["commands"]["mailboxes"][0]

    def web_command(device, property, *values, rev=None):
        d = next(x for x in bind["devices"] if x["id"] == device)
        cid = next(r for r in d["members"] if r["name"] == property)["command"]
        _, inputs, _, _ = web.page("TKCMD.XML")
        seq = int(inputs[F["ack"]]) % 65535 + 1
        grant = reserve(F, lambda data: web.page("TKCMD.XML", form(data.items()) if data else None)[1])
        pairs = [*grant.items(), (F["rev"], REV if rev is None else rev), (F["cmd"], cid)] + [(F["args"][i], v) for i, v in enumerate(values)] + [(F["seq"], seq)]
        status, inputs, _, _ = web.page("TKCMD.XML", form(pairs))
        end = time.time() + 3
        while time.time() < end:
            if confirmed(F, inputs, grant, seq):
                return status, int(inputs[F["result"]])
            time.sleep(0.03)
            _, inputs, _, _ = web.page("TKCMD.XML")
        return status, None

    def web_value(device, property):
        d = next(x for x in bind["devices"] if x["id"] == device)
        r = next(x for x in d["members"] if x["name"] == property)
        s = next(x for x in bind["segments"] if x["name"] == r["segment"])
        template = next(t["file"] for t in bind["templates"] if t["segments"] == [s["name"]])
        _, _, datas, _ = web.page(template)
        b = base64.b64decode(datas[s["field"]])
        v = struct.unpack_from(FMT[r["type"]], b, s["headerSize"] + r["offset"])[0]
        return bool(v >> r["bit"] & 1) if r["type"] == "BOOL" else v

    ok = bind["commands"]["results"]["ok"]
    status, res = web_command("hall", "on", 1)
    time.sleep(0.3)
    check("web POST: hall on (split light, web only), DATA shows it", (status, res) == (200, ok) and web_value("hall", "on") is True, (status, res))
    status, res = web_command("bedroom", "brightness", 35)
    time.sleep(0.3)
    check("web POST: bedroom brightness 35 (full)", res == ok and web_value("bedroom", "brightness") == 35, res)
    status, res = web_command("blind_bedroom", "set_position", 20, 80)
    time.sleep(2.5)
    check("web POST: blind_bedroom set_position(20, 80), two arguments in one POST",
          res == ok and (web_value("blind_bedroom", "position"), web_value("blind_bedroom", "tilt")) == (20, 80), res)
    status, res = web_command("garden", "brightness", 60)
    time.sleep(1.3)
    check("web POST: garden (slow segment) brightness 60", res == ok and web_value("garden", "brightness") == 60, res)
    status, res = web_command("bedroom", "brightness", 50, rev=REV ^ 0x100)
    check("web POST of another revision is refused by the PLC (result revision)", res == bind["commands"]["results"]["revision"], res)
    status, res = web_command("bedroom", "brightness", 500)
    check("web POST out of range is refused (result range)", res == bind["commands"]["results"]["range"], res)

    # late duplicate (D-090): a POST repeating the acknowledged seq is not run and the PLC empties the mailbox, so a later POST
    # without an argument field gets result argument, not the duplicate's value
    status, res = web_command("bedroom", "brightness", 40)
    time.sleep(0.3)
    _, inputs, _, _ = web.page("TKCMD.XML")
    acked = int(inputs[F["ack"]])
    d = next(x for x in bind["devices"] if x["id"] == "bedroom")
    cid = next(r for r in d["members"] if r["name"] == "brightness")["command"]
    web.page("TKCMD.XML", form([(F["rev"], REV), (F["cmd"], cid), (F["args"][0], 77), (F["seq"], acked)]))
    time.sleep(0.5)
    _, inputs, _, _ = web.page("TKCMD.XML")
    check("web POST of the acknowledged seq again: not run (brightness stays 40), mailbox emptied (cmd = rev = 0)",
          res == ok and web_value("bedroom", "brightness") == 40 and int(inputs[F["ack"]]) == acked
          and int(inputs[F["cmd"]]) == 0 and int(inputs[F["rev"]]) == 0, (res, web_value("bedroom", "brightness"), inputs))
    status, res = web_command("bedroom", "brightness")
    time.sleep(0.3)
    check("then a POST without the argument field: result argument, the duplicate's 77 is not taken",
          res == bind["commands"]["results"]["argument"] and web_value("bedroom", "brightness") == 40, (res, web_value("bedroom", "brightness")))

    # --- Home Assistant by the integration code ------------------------------------------------------------------------
    state = ex.ExportState(catalog)
    first = state.update(ex.read_snapshot(client, catalog))
    check("HA: first read (one datagram: RUN, revision, 1 block) reports all HA devices", first == {d.id for d in catalog.devices}, first)
    # start from a known state: an earlier run may have left kitchen on and study at 12 (no restart in between)
    for device, property, value in (("kitchen", "on", False), ("study", "brightness", 100)):
        if state.values[(device, property)] != value:
            ex.send_command(client, catalog, device, property, (value,))
    time.sleep(0.3)
    state.update(ex.read_snapshot(client, catalog))
    r = ex.send_command(client, catalog, "kitchen", "on", (True,))
    time.sleep(0.3)
    changed = state.update(ex.read_snapshot(client, catalog))
    check("HA: kitchen on, only kitchen changed; web sees it", r == 1 and changed == {"kitchen"} and web_value("kitchen", "on") is True, (r, changed))
    r = ex.send_command(client, catalog, "study", "brightness", (12,))
    time.sleep(0.3)
    changed = state.update(ex.read_snapshot(client, catalog))
    check("HA: study brightness 12", r == 1 and state.values[("study", "brightness")] == 12 and changed == {"study"}, (r, changed))
    r = ex.send_command(client, catalog, "blind_living", "set_position", (55, 25))
    end = time.time() + 6
    while time.time() < end:
        state.update(ex.read_snapshot(client, catalog))
        if (state.values[("blind_living", "position")], state.values[("blind_living", "tilt")]) == (55, 25):
            break
        time.sleep(0.1)
    check("HA: blind_living set_position(55, 25) reached; web DATA shows the same",
          r == 1 and (state.values[("blind_living", "position")], state.values[("blind_living", "tilt")]) == (55, 25)
          and web_value("blind_living", "position") == 55, r)
    wrong = ex.parse_export((PROJECT / "out" / "entities.json").read_text(encoding="utf-8").replace(f'"revision": "{REV:08x}"', f'"revision": "{REV ^ 1:08x}"', 1))
    try:
        ex.send_command(client, wrong, "kitchen", "on", (False,))
        refused = False
    except ex.RevisionMismatchError:
        refused = True
    check("HA: entities.json of another build sends nothing", refused and ex.read_snapshot(client, catalog).values[("kitchen", "on")] is True)

    # --- concurrency: HA commands while the web posts --------------------------------------------------------------------
    errors, web_results = [], []

    def web_loop():
        try:
            for i in range(10):
                web_results.append(web_command("hall", "on", i % 2)[1])
        except Exception as e:   # noqa: BLE001 - reported below
            errors.append(repr(e))

    t = threading.Thread(target=web_loop)
    t.start()
    ha_results = [ex.send_command(client, catalog, "bathroom", "on", (i % 2 == 0,)) for i in range(10)]
    t.join()
    check("10 HA commands and 10 web POSTs at the same time: all accepted, no error",
          not errors and ha_results == [1] * 10 and web_results == [1] * 10, (errors, ha_results, web_results))
finally:
    web.logout()

print("RESULT:", "PASS" if fails == 0 else f"FAIL ({fails})")
if out:
    out.write_text(json.dumps({"revision": f"{REV:08x}", "time": time.strftime("%Y-%m-%d %H:%M:%S"), "checks": results}, ensure_ascii=False, indent=2),
                   encoding="utf-8")
sys.exit(1 if fails else 0)
