"""Block 7 (tests): life cycle of the export pilot on the physical test PLC CP-1001 named by TAKT_TEST_PLC (and nowhere else).

Companion of pilot_cp1001.py (build and Ctrl+F9 through the Mosaic GUI) and pilot_cp1001_check.py (checks after each upload).
The web side goes through the real web server of the PLC (login as the web user, default 'test' without password, X18);
Home Assistant through the code of the integration (TaktHA/custom_components/takt/export.py).

  save <dir>             keep the outputs of the running build (entities.json, www/, export catalog) as an "old" client
  restart                warm restart with a logged-in page and a running HA client (markers, values, mailboxes, session)
  soak <seconds>         concurrent real web POSTs and HA commands (every command confirmed once, ack +1 per own command)
  clock                  clock registers %S6..%S12 and %SW78 (start value of the markers, D-089): binary, not BCD
  same <dir>             after an upload of the same build: the saved clients go on
  stale <dir>            after an upload of another build: the saved page and HA catalog report the mismatch, send nothing
argv: <command> [args] [--json <result.json>] [--user NAME] [--password TEXT]"""
import base64
import os
import hashlib
import http.cookiejar
import json
import math
from pathlib import Path
import random
import re
import shutil
import struct
import subprocess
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
ADDR = HOST + ":61682"
BASE = "http://" + HOST
PLCEXE = r"C:\Program Files (x86)\Teco\Mosaic 2026.1\Application\plc.exe"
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
rest = []
while args:
    a = args.pop(0)
    if a == "--user":
        user = args.pop(0)
    elif a == "--password":
        password = args.pop(0)
    elif a == "--json":
        out = Path(args.pop(0))
    else:
        rest.append(a)
command = rest[0] if rest else ""
FIELD = re.compile(r"__R(\d+)_(\w+?)_([ufd])$")
FMT = {"BOOL": "<B", "USINT": "<B", "SINT": "<b", "INT": "<h", "UINT": "<H", "DINT": "<i", "UDINT": "<I", "REAL": "<f", "LREAL": "<d"}
results, fails = [], 0


def check(label, cond, info=""):
    global fails
    print(("PASS " if cond else "FAIL ") + label + ("  " + str(info)[:300] if info != "" else ""))
    results.append({"check": label, "pass": bool(cond), "info": str(info)[:500]})
    fails += 0 if cond else 1


def ident() -> str:
    r = subprocess.run([PLCEXE, "local", ADDR, "ident"], capture_output=True, text=True, timeout=40)
    m = re.search(r'id_string:\s*b"([^"]*)"', r.stdout + r.stderr)
    return m.group(1) if m else ""


def plc(*action):
    for _ in range(15):
        r = subprocess.run([PLCEXE, "local", ADDR, *action], capture_output=True, timeout=60)
        if r.returncode == 0:
            return True
        time.sleep(2)
    print("NOTE plc.exe", action, (r.stdout + r.stderr)[-300:])
    return False


def load(folder: Path):
    text = (folder / "entities.json").read_text(encoding="utf-8")
    b = (folder / "www" / "TKBIND.JS").read_text(encoding="utf-8")
    return ex.parse_export(text), json.loads(b[b.index("{"):b.rindex("}") + 1])


class Web:
    """A logged-in browser session on the web server of the PLC."""

    def __init__(self):
        self.cj = http.cookiejar.CookieJar()
        self.op = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(self.cj))
        self.lock = threading.Lock()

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
        return self.raw("/SYSWWW/LOGIN.XML", body, {"Content-Type": "application/x-www-form-urlencoded", "x-tecomat": "data"})[0]

    def page(self, name, body=None):
        headers = {"x-tecomat": "data"}
        if body is not None:
            headers["Content-Type"] = "application/x-www-form-urlencoded"
        status, _, data = self.raw("/" + name, body.encode("ascii") if body is not None else None, headers)
        text = data.decode("cp1250", "replace")
        inputs = dict(re.findall(r'<INPUT\s+NAME="([^"]*)"\s+VALUE="([^"]*)"', text))
        datas = {k: base64.b64decode(v) for k, v in re.findall(r'<DATA\s+NAME="([^"]*)"\s+VALUE="([^"]*)"', text)}
        return status, inputs, datas

    def logout(self):
        self.raw("/LOGOUT.HTM")


class Page:
    """PILOT.JS with the TKBIND.JS it loaded: the revision field missing or different blocks decoding and commands."""

    def __init__(self, bind, web):
        self.X, self.web = bind, web
        self.rev = int(bind["revision"], 16)
        self.F = bind["commands"]["mailboxes"][0]
        self.blocked = False
        self.marks, self.state = {}, {}

    def check_revision(self, inputs):
        raw = inputs.get(self.X["revisionField"])
        self.blocked = raw is None or (int(raw) & 0xFFFFFFFF) != self.rev
        if self.blocked:
            self.marks = {}

    def poll(self, template="TKDATA.XML"):
        status, inputs, datas = self.web.page(template)
        if status != 200:
            raise RuntimeError(f"{template}: HTTP {status}")
        self.check_revision(inputs)
        if self.blocked:
            return None
        changed = set()
        for s in self.X["segments"]:
            raw = datas.get(s["field"])
            if raw is None or len(raw) < s["headerSize"]:
                continue
            mark = struct.unpack_from("<H", raw)[0]
            if self.marks.get(s["name"]) == mark:
                continue
            self.marks[s["name"]] = mark
            for d in self.X["devices"]:
                for r in d["members"]:
                    if r["read"] and r["segment"] == s["name"]:
                        v = struct.unpack_from(FMT[r["type"]], raw, s["headerSize"] + r["offset"])[0]
                        v = bool(v >> r["bit"] & 1) if r["type"] == "BOOL" else v
                        if self.state.get((d["id"], r["name"])) != v:
                            self.state[(d["id"], r["name"])] = v
                            changed.add(d["id"])
        return changed

    def value(self, device, property):
        """The property straight from DATA (marker ignored)."""
        r = next(x for d in self.X["devices"] if d["id"] == device for x in d["members"] if x["name"] == property)
        s = next(x for x in self.X["segments"] if x["name"] == r["segment"])
        tpl = next(t["file"] for t in self.X["templates"] if t["segments"] == [s["name"]])
        _, _, datas = self.web.page(tpl)
        v = struct.unpack_from(FMT[r["type"]], datas[s["field"]], s["headerSize"] + r["offset"])[0]
        return bool(v >> r["bit"] & 1) if r["type"] == "BOOL" else v

    def command_id(self, device, property):
        return next(x for d in self.X["devices"] if d["id"] == device for x in d["members"] if x["name"] == property)["command"]

    def command(self, device, property, *values, timeout=3.0):
        tpl = self.X["commands"]["template"]
        _, inputs, _ = self.web.page(tpl)
        self.check_revision(inputs)
        if self.blocked:
            return "blocked", None
        seq = int(inputs[self.F["ack"]]) % 65535 + 1
        grant = reserve(self.F, lambda data: self.web.page(tpl, urllib.parse.urlencode(data) if data else None)[1])
        pairs = [*grant.items(), (self.F["rev"], self.rev), (self.F["cmd"], self.command_id(device, property))]
        pairs += [(self.F["args"][i], v) for i, v in enumerate(values)] + [(self.F["seq"], seq)]
        body = "&".join(f"{urllib.parse.quote(k)}={urllib.parse.quote(str(v))}" for k, v in pairs)
        _, inputs, _ = self.web.page(tpl, body)
        end = time.time() + timeout
        while not confirmed(self.F, inputs, grant, seq):
            if time.time() > end:
                return "timeout", seq
            time.sleep(0.03)
            _, inputs, _ = self.web.page(tpl)
        return int(inputs[self.F["result"]]), seq


def ack_result(box, client):
    return struct.unpack("<HH", client.read_blocks([("R", box.members["ack"][0], 4)])[0])


if ident() != "CP1001L":
    raise SystemExit(f"{ADDR} does not answer as CP1001L")
client = EpsnetClient(HOST, timeout=1.0)

if command == "save":
    dst = Path(rest[1])
    if dst.exists():
        shutil.rmtree(dst)
    dst.mkdir(parents=True)
    for name in ("entities.json", "ExportPilot.export.json"):
        shutil.copy(PROJECT / "out" / name, dst / name)
    shutil.copytree(PROJECT / "out" / "www", dst / "www")
    catalog, _ = load(dst)
    plc_rev = struct.unpack("<I", client.read_blocks([("R", catalog.revision_point[1], 4)])[0])[0]
    check(f"saved the clients of revision {catalog.revision} (running in the PLC)", plc_rev == catalog.plc_revision, f"{plc_rev:08x}")
    sys.exit(1 if fails else 0)

catalog, bind = load(PROJECT / "out") if command not in ("same", "stale") else load(Path(rest[1]))
OK = catalog.results["ok"]
web = Web()
check(f"login as web user '{user}'", web.login() == 200)
page = Page(bind, web)
ha = ex.ExportState(catalog)

try:
    if command == "clock":
        s = client.read_blocks([("S", 0, 80)])[0]
        marks = {seg.name: struct.unpack("<H", client.read_blocks([("R", seg.mark_address, 2)])[0])[0] for seg in catalog.segments}
        now = time.localtime()
        regs = {"sec": s[6], "min": s[7], "hour": s[8], "day": s[10], "month": s[11], "year": s[12], "ms": struct.unpack_from("<H", s, 78)[0]}
        pc = {"sec": now.tm_sec, "min": now.tm_min, "hour": now.tm_hour, "day": now.tm_mday, "month": now.tm_mon, "year": now.tm_year % 100}
        print("NOTE clock of the PLC", regs, "PC", pc, "(the RTC of the test PLC need not be set)")
        # binary or BCD: follow the seconds register across a change of the tens digit (binary 9 -> 10, BCD 0x09 -> 0x10 = 16)
        seen, end = [s[6]], time.time() + 25
        while time.time() < end:
            v = client.read_blocks([("S", 6, 1)])[0][0]
            if v != seen[-1]:
                seen.append(v)
            if len(seen) > 2 and any(a % 10 == 9 for a in seen[1:-1]) and seen[-1] % 10 == 0 and seen[-2] % 10 == 9:
                break
            time.sleep(0.1)
        steps = {(b - a) % 60 for a, b in zip(seen, seen[1:])}
        check("%S6 (seconds) counts in binary: steps of one, also across a tens digit, never above 59",
              steps == {1} and max(seen) <= 59 and any(a % 10 == 9 for a in seen[:-1]), seen)
        check("%SW78 milliseconds below 1000", regs["ms"] < 1000, regs["ms"])
        clock_ms = ((((regs["year"] * 372 + regs["month"] * 31 + regs["day"]) * 24 + regs["hour"]) * 60 + regs["min"]) * 60 + regs["sec"]) * 1000 + regs["ms"]
        lag = {}
        for seg in catalog.segments:
            period = next(x["period"] for x in bind["segments"] if x["name"] == seg.name)
            d = ((clock_ms // max(period, 1)) - marks[seg.name]) & 0xFFFF
            lag[seg.name] = d - 0x10000 if d >= 0x8000 else d
        check("segment markers follow the PLC clock (D-089): lag within 3 periods", all(-3 <= v <= 3 for v in lag.values()), lag)

    elif command == "restart":
        ha.update(ex.read_snapshot(client, catalog))
        page.poll()
        r = [ex.send_command(client, catalog, "kitchen", "on", (True,)), ex.send_command(client, catalog, "living", "brightness", (40,)),
             page.command("hall", "on", 1)[0], page.command("bedroom", "brightness", 25)[0]]
        time.sleep(0.4)
        ha.update(ex.read_snapshot(client, catalog))
        page.poll()
        check("before the restart: HA and web commands accepted and shown", r == [OK] * 4 and ha.values[("kitchen", "on")] is True and
              page.state[("hall", "on")] is True, r)
        initial = {"on": False, "brightness": 100, "position": 0, "tilt": 0}
        not_initial = {d for (d, property), v in ha.values.items() if v != initial[property]}
        before = dict(ha.marks)
        identity = client.read_program_identity()
        check("HALT", plc("halt"))
        try:
            ha.update(ex.read_snapshot(client, catalog))
            halted = False
        except ex.EpsnetError as e:
            halted = "RUN" in str(e)
        try:
            ex.send_command(client, catalog, "living", "brightness", (77,), timeout=0.5)
            during = "accepted?"
        except ex.CommandError:
            during = "not confirmed"
        status, inputs, datas = web.page("TKDATA.XML")
        check("HALT: HA reports 'not in RUN', its command is not confirmed; the web server still answers",
              halted and during == "not confirmed" and status == 200, (halted, during, status))
        check("warm restart", plc("restart", "hot"))
        time.sleep(0.5)
        snap = ex.read_snapshot(client, catalog)
        changed = ha.update(snap)
        check("warm restart: same revision, every marker new, HA reports exactly the changed devices",
              snap.revision == catalog.plc_revision and all(snap.marks[n] != before[n] for n in before) and changed == not_initial,
              (before, snap.marks, changed, not_initial))
        check("warm restart: initial values; the command written during HALT was not executed",
              ha.values[("kitchen", "on")] is False and ha.values[("living", "brightness")] == 100, ha.values)
        shown = page.poll()
        check("warm restart: the web session survives (no new login) and the open page shows the initial values",
              shown is not None and page.state[("hall", "on")] is False and page.state[("bedroom", "brightness")] == 100, shown)
        _, inputs, _ = web.page("TKCMD.XML")
        check("warm restart: both mailboxes start again (ack = result = 0)",
              ack_result(catalog.mailbox, client) == (0, 0) and int(inputs[page.F["ack"]]) == 0, (ack_result(catalog.mailbox, client), inputs))
        def nan(text):
            try:
                return math.isnan(float(text))
            except ValueError:
                return "nan" in text.lower()
        ha_args = [struct.unpack("<d", client.read_blocks([("R", catalog.mailbox.members[f"arg{i + 1}"][0], 8)])[0])[0]
                   for i in range(catalog.mailbox.arguments)]
        check("warm restart: the arguments of both mailboxes are empty (NaN), as after a served command",
              all(nan(inputs[n]) for n in page.F["args"]) and all(math.isnan(v) for v in ha_args),
              ([inputs[n] for n in page.F["args"]], ha_args))
        check("warm restart: program identity S70..S73 unchanged", client.read_program_identity() == identity)
        r = [ex.send_command(client, catalog, "bathroom", "on", (True,)), page.command("hall", "on", 1)]
        check("after the restart: first commands of both clients use seq 1 and are accepted", r[0] == OK and r[1] == (OK, 1), r)
        for dev in ("bathroom",):
            ex.send_command(client, catalog, dev, "on", (False,))
        page.command("hall", "on", 0)

    elif command == "soak":
        seconds = float(rest[1]) if len(rest) > 1 else 300
        stop_at = time.time() + seconds
        stats = {k: {"sent": 0, "ok": 0, "bad": [], "jump": []} for k in ("ha", "web")}
        last = {}

        def ha_worker():
            c = EpsnetClient(HOST, timeout=1.0)
            s, rnd, i = stats["ha"], random.Random(1), 0
            prev = ack_result(catalog.mailbox, c)[0]
            while time.time() < stop_at:
                i += 1
                dev, property, a = [("study", "brightness", (rnd.randint(1, 100),)), ("bathroom", "on", (bool(i // 4 % 2),)),
                                ("living", "brightness", (rnd.randint(1, 100),)), ("kitchen", "on", (bool(rnd.getrandbits(1)),))][i % 4]
                ack0 = ack_result(catalog.mailbox, c)[0]
                if ack0 != prev:
                    s["jump"].append((prev, ack0))
                s["sent"] += 1
                try:
                    code = ex.send_command(c, catalog, dev, property, a)
                except ex.EpsnetError as e:
                    s["bad"].append((dev, property, a, str(e)))
                    prev = ack_result(catalog.mailbox, c)[0]
                    continue
                prev = ack0 % 65535 + 1
                if code != OK:
                    s["bad"].append((dev, property, a, code))
                    continue
                s["ok"] += 1
                last[(dev, property, "ha")] = a[0]
                if dev in ("study", "bathroom") and ex.read_snapshot(c, catalog).values[(dev, property)] != a[0]:
                    s["bad"].append((dev, property, a, "state"))

        def web_worker():
            w = Web()
            w.login()
            pg = Page(bind, w)
            s, rnd, i = stats["web"], random.Random(2), 0
            prev = int(w.page("TKCMD.XML")[1][pg.F["ack"]])
            while time.time() < stop_at:
                i += 1
                dev, property, a = [("bedroom", "brightness", (rnd.randint(1, 100),)), ("hall", "on", (i // 5 % 2,)),
                                ("living", "on", (rnd.getrandbits(1),)), ("kitchen", "on", (rnd.getrandbits(1),)),
                                ("blind_bedroom", "set_position", (rnd.randint(0, 100), rnd.randint(0, 100)))][i % 5]
                s["sent"] += 1
                try:
                    code, seq = pg.command(dev, property, *a)
                except Exception as e:  # noqa: BLE001
                    s["bad"].append((dev, property, a, repr(e)))
                    continue
                if seq is not None and seq != prev % 65535 + 1:
                    s["jump"].append((prev, seq))
                prev = seq if seq is not None else prev
                if code != OK:
                    s["bad"].append((dev, property, a, code))
                    continue
                s["ok"] += 1
                last[(dev, property, "web")] = a if property == "set_position" else bool(a[0])
                if dev in ("bedroom", "hall"):
                    v = pg.value(dev, property)
                    if v != (bool(a[0]) if property == "on" else a[0]):
                        s["bad"].append((dev, property, a, "state", v))
            w.logout()

        threads = [threading.Thread(target=ha_worker), threading.Thread(target=web_worker)]
        t0 = time.time()
        for t in threads:
            t.start()
        polls, errors = 0, []
        while any(t.is_alive() for t in threads):
            try:
                ha.update(ex.read_snapshot(client, catalog))
                if page.poll() is None:
                    errors.append("page blocked")
                polls += 1
            except Exception as e:  # noqa: BLE001
                errors.append(repr(e))
            time.sleep(0.5)
        for t in threads:
            t.join()
        elapsed = time.time() - t0
        print(f"NOTE soak {elapsed:.0f} s: HA {stats['ha']['ok']}/{stats['ha']['sent']}, web {stats['web']['ok']}/{stats['web']['sent']}, polls {polls}")
        for side in ("ha", "web"):
            s = stats[side]
            check(f"soak ({elapsed:.0f} s, real web server): every {side} command confirmed once with result ok, own state right after ack",
                  s["sent"] >= seconds / 4 and s["ok"] == s["sent"] and not s["bad"], (s["ok"], s["sent"], s["bad"][:3]))
            check(f"soak: the {side} mailbox advanced by exactly one per own command", not s["jump"], s["jump"][:5])
        check("soak: the polling page and HA client never failed", not errors, errors[:3])
        final = ex.read_snapshot(client, catalog).values
        check("soak: shared property kitchen.on ends at the last value of one client; living keeps HA brightness and web on",
              final[("kitchen", "on")] in (last.get(("kitchen", "on", "ha")), last.get(("kitchen", "on", "web"))) and
              final[("living", "brightness")] == last[("living", "brightness", "ha")] and
              final[("living", "on")] == last[("living", "on", "web")], (final, last))

    elif command == "same":
        snap = ex.read_snapshot(client, catalog)
        check("same build uploaded again: the saved HA catalog matches the PLC", snap.revision == catalog.plc_revision, f"{snap.revision:08x}")
        ha.update(snap)
        r = [ex.send_command(client, catalog, "kitchen", "on", (True,)), page.command("hall", "on", 1)[0]]
        check("same build uploaded again: the saved page shows state and both clients' commands are accepted",
              page.poll() is not None and r == [OK, OK], r)
        ex.send_command(client, catalog, "kitchen", "on", (False,))
        page.command("hall", "on", 0)

    elif command == "stale":
        current, current_bind = load(PROJECT / "out")
        snap = ex.read_snapshot(client, catalog)
        check(f"another build in the PLC ({snap.revision:08x}), saved clients belong to {catalog.revision}",
              snap.revision == current.plc_revision != catalog.plc_revision, f"{snap.revision:08x}")
        try:
            ha.update(snap)
            blocked = False
        except ex.RevisionMismatchError:
            blocked = True
        check("the saved HA catalog reports the revision mismatch and shows no state", blocked and not snap.values)
        mb = current.mailbox
        span = (mb.members["ack"][0], mb.members["seq"][0] + 2 - mb.members["ack"][0])
        before = client.read_blocks([("R",) + span])[0]
        try:
            ex.send_command(client, catalog, "kitchen", "on", (True,))
            refused = False
        except ex.RevisionMismatchError:
            refused = True
        check("the saved HA catalog sends nothing (HA mailbox of the PLC unchanged)", refused and client.read_blocks([("R",) + span])[0] == before)
        _, before_web, _ = web.page(current_bind["commands"]["template"])
        shown = page.poll()
        code, _ = page.command("hall", "on", 1)
        _, after_web, _ = web.page(current_bind["commands"]["template"])
        check("the saved page (old TKBIND.JS) against the server's new templates: mismatch, nothing decoded, nothing posted",
              shown is None and code == "blocked" and before_web == after_web, (shown, code))
        status, _, body = web.raw("/TKBIND.JS")
        check("the server now serves the TKBIND.JS of the new build (a reload of the page fixes it)",
              status == 200 and f'"revision": "{current.revision}"'.encode() in body, status)
        # a page without the revision check (or an old script) posting the old revision: refused by the PLC when the layout matches
        if bind["commands"]["mailboxes"][0] == current_bind["commands"]["mailboxes"][0]:
            F = bind["commands"]["mailboxes"][0]
            grant = reserve(F, lambda data: web.page("TKCMD.XML", urllib.parse.urlencode(data) if data else None)[1])
            seq = int(web.page("TKCMD.XML")[1][F["ack"]]) % 65535 + 1
            body = "&".join(f"{urllib.parse.quote(k)}={v}" for k, v in
                            (*grant.items(), (F["rev"], page.rev), (F["cmd"], page.command_id("hall", "on")), (F["args"][0], 1), (F["seq"], seq)))
            _, inputs, _ = web.page("TKCMD.XML", body)
            end = time.time() + 3
            while not confirmed(F, inputs, grant, seq) and time.time() < end:
                time.sleep(0.03)
                _, inputs, _ = web.page("TKCMD.XML")
            check("same layout: a raw POST with the old revision is refused by the PLC (result revision)",
                  int(inputs[F["result"]]) == current.results["revision"], inputs)
        new_page = Page(current_bind, web)
        check("the page and catalog of the new build work", new_page.poll() is not None and new_page.command("hall", "on", 0)[0] == OK and
              ex.send_command(client, current, "kitchen", "on", (False,)) == current.results["ok"])
    else:
        raise SystemExit(__doc__)
finally:
    web.logout()

print("RESULT:", "PASS" if fails == 0 else f"FAIL ({fails})")
if out:
    out.write_text(json.dumps({"command": command, "time": time.strftime("%Y-%m-%d %H:%M:%S"), "checks": results}, ensure_ascii=False, indent=2),
                   encoding="utf-8")
sys.exit(1 if fails else 0)
