"""Block 7 (tests) of plan-spolecneho-exportu.md: life cycle of the export pilot on the Foxtrot 2 simulator.

Runs after the program of ExportPilotF2.taktproj is in the simulator (Run-Integration.ps1 -Test this file). Clients stay open
the whole time, as a page in a browser and a running Home Assistant would:
  1. warm restart with an open page and a running HA client (markers, revision, mailboxes, a command written during HALT);
  2. long concurrent use of the web and the HA mailbox (TAKT_SOAK_SECONDS, default 120): every command confirmed once,
     ack of each mailbox advancing by exactly one per own command, a repeated write of a confirmed seq never executed;
  3. upload of the same build again: clients go on without reload;
  4. upload of another build with the same layout (B1: only a time constant differs) and with another layout (B2: one more
     light in front of kitchen): an old page and an old HA catalog report the revision mismatch and send nothing; a raw POST of
     the old page is refused by the PLC (B1) or would land outside the new mailbox (B2, why a missing revision field must block).
Variants B1/B2 are built by this test (Run-Integration.ps1 compile only + MosaicL -ttr) under integration-work.
The web side is what PILOT.JS does (templates rendered from the www folder of the build the server holds, fields written as
the server writes a POST, X20), over EPSNET; the F2 simulator has no web login (X19).
argv: <host:port> <project dir>"""
import json
import math
import os
from pathlib import Path
import random
import re
import struct
import subprocess
import sys
import threading
import time
from command_v2 import confirmed, reserve
import types

from mosaic_sim import Plc, find_map, settle

sys.path.insert(0, str(Path(__file__).resolve().parents[3] / "testing" / "simulator"))
from epsnet_test import Epsnet  # noqa: E402

endpoint, work = sys.argv[1], Path(sys.argv[2])
repo = Path(__file__).resolve().parents[2]
_package = repo.parent / "TaktHA" / "custom_components" / "takt"
_namespace = types.ModuleType("takt")
_namespace.__path__ = [str(_package)]
sys.modules.setdefault("takt", _namespace)
from takt import export as ex  # noqa: E402
from takt.epsnet import EpsnetClient  # noqa: E402

PLCEXE = Path(r"C:\Program Files (x86)\Teco\Mosaic 2026.1\Application\plc.exe")
# TAKT_SOAK_SERIAL=1: one EPSNET datagram in flight at a time across all clients (commands still interleave). The simulator
# of series 1 (Mosaic PLC) drops datagrams of concurrent sockets (block 7: 2-3 clients lose 10-30 % of the requests); F2 and
# the CP-1001 do not.
if os.environ.get("TAKT_SOAK_SERIAL") == "1":
    _gate = threading.RLock()

    def _gated(method):
        def call(*a, **k):
            with _gate:
                return method(*a, **k)
        return call

    for _cls, _names in ((EpsnetClient, ("_write", "_read_values_once", "read_blocks")), (Epsnet, ("_xfer",))):
        for _n in _names:
            setattr(_cls, _n, _gated(getattr(_cls, _n)))
SCRIPTS = repo.parent / "testing" / "simulator"
SOAK = float(os.environ.get("TAKT_SOAK_SECONDS", "120"))
# restart, soak, upload (upload-ttr and the variants need the F2 simulator; the series-1 simulator runs restart,soak)
PARTS = set(os.environ.get("TAKT_LIFECYCLE_PARTS", "restart,soak,upload").split(","))
host, port = endpoint.split(":")
p = Plc(endpoint, find_map(str(work)))
FIELD = re.compile(r"__R(\d+)_(\w+?)_([ufd])$")
INPUT = re.compile(r"__([RS])(\d+)_(\w+?)_([ufd])$")   # templates also read system registers (program identity, PLC state; D-111)
FMT = {"BOOL": "<B", "USINT": "<B", "SINT": "<b", "INT": "<h", "UINT": "<H", "DINT": "<i", "UDINT": "<I", "REAL": "<f", "LREAL": "<d"}


def load_build(folder: Path, name: str):
    text = (folder / "entities.json").read_text(encoding="utf-8")
    b = (folder / "www" / "TKBIND.JS").read_text(encoding="utf-8")
    return {"dir": folder, "name": name, "text": text, "catalog": ex.parse_export(text),
            "bind": json.loads(b[b.index("{"):b.rindex("}") + 1]), "www": folder / "www"}


A = load_build(work, "ExportPilotF2")
REV_A = A["catalog"].plc_revision
OK = A["catalog"].results["ok"]
RESULTS = A["catalog"].results


# --- helpers: PLC control ------------------------------------------------------------------------------------------------------
def plc(*action, timeout=60):
    """plc.exe local <endpoint> …; the programming channel stays held for a while after EPSNET traffic (test_exportsplit.py)."""
    for attempt in range(8):
        result = subprocess.run([str(PLCEXE), "local", endpoint, *action], capture_output=True, timeout=timeout)
        if result.returncode == 0:
            return True
        out = result.stderr + result.stdout
        if attempt == 7 or b"programming channel" not in out:
            print(f"NOTE plc.exe {' '.join(action)} failed: {out[-400:]!r}")
            return False
        settle(2)
    return False


def upload(folder: Path, restart="cold"):
    ttr = max(folder.glob("*.TTR"), key=lambda f: f.stat().st_mtime)
    ok = plc("upload-ttr", "--halt", "--restart", restart, str(ttr), timeout=180)
    settle(1.0)
    return ok


def build_variant(name: str, transform) -> Path:
    """Variant of the pilot source: Run-Integration.ps1 compile only (takt build, MosaicL, layout_verify, mosaic-verify), then
    MosaicL -ttr for the package. Returns the work folder (integration-work/<name>)."""
    src = repo.parent / "examples" / "CP1001Projects" / "ExportPilot"
    vdir = repo / "integration-work" / "variants"
    vdir.mkdir(parents=True, exist_ok=True)
    source = (src / "ExportPilot.takt").read_bytes().decode("utf-8-sig")
    changed = transform(source)
    if changed == source:
        raise RuntimeError(f"variant {name}: transform changed nothing")
    (vdir / f"{name}.takt").write_bytes(b"\xef\xbb\xbf" + changed.encode("utf-8"))
    proj = json.loads(re.sub(r"(?m)^\s*//.*$", "", (src / "ExportPilotF2.taktproj").read_text(encoding="utf-8-sig")))
    proj.update({"name": name, "sources": [f"{name}.takt"], "output": f"out-{name}"})
    (vdir / f"{name}.taktproj").write_text(json.dumps(proj, indent=2), encoding="utf-8")
    ps = ["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File"]
    r = subprocess.run(ps + [str(repo / "tests" / "Integration" / "Run-Integration.ps1"), "-Project", str(vdir / f"{name}.taktproj")],
                       capture_output=True, text=True, timeout=600)
    if f"INTEGRATION PASS {name}" not in r.stdout:
        raise RuntimeError(f"variant {name} did not build:\n{r.stdout[-3000:]}{r.stderr[-1000:]}")
    folder = repo / "integration-work" / name
    r = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command",
                        f"& '{SCRIPTS / 'Invoke-MosaicL.ps1'}' -ProjectDir '{folder}' -Opts '-sl','-ttr','-epub','-pub'"],
                       capture_output=True, text=True, timeout=600)
    if not list(folder.glob("*.TTR")):
        raise RuntimeError(f"variant {name}: no TTR\n{r.stdout[-2000:]}")
    return folder


# --- the web page (PILOT.JS) over EPSNET ---------------------------------------------------------------------------------------
class WebServer:
    """The web server of the PLC: templates of the www folder it holds, POST fields written in memory order (X20)."""

    def __init__(self, www: Path):
        self.www = www
        self.c = Epsnet(host, int(port))

    def get(self, file: str):
        text = (self.www / file).read_bytes().decode("cp1250")
        inputs, data = {}, {}
        for name, ml in re.findall(r'<DATA NAME="([^"]+)" VALUE="[^"]*" ML="(\d+)"', text):
            data[name] = self.c.read("R", int(FIELD.match(name).group(1)), int(ml))
        for name in re.findall(r'<INPUT NAME="([^"]+)" VALUE="[^"]*"', text):
            f = INPUT.match(name)
            fmt = FMT[f.group(3)]
            inputs[name] = struct.unpack(fmt, self.c.read(f.group(1), int(f.group(2)), struct.calcsize(fmt)))[0]
        return {"inputs": inputs, "data": data}

    def post(self, file: str, fields: dict):
        # Simulate one POST as a single contiguous transfer, including unused argument slots.
        parts = []
        for name, value in fields.items():
            f = FIELD.match(name)
            v = float(value) if f.group(3) == "f" else int(value)
            parts.append((int(f.group(1)), struct.pack(FMT[f.group(2)], v)))
        start = min(at for at, _ in parts)
        end = max(at + len(value) for at, value in parts)
        image = bytearray(end - start)
        for at, value in parts:
            image[at - start:at - start + len(value)] = value
        self.c.write("R", start, bytes(image))
        return self.get(file)


class WebPage:
    """PILOT.JS with the TKBIND.JS loaded when the page was opened. Revision rule: the page is blocked when the revision
    field of a response differs from the page revision or is missing (a template of another layout has no field of this name)."""

    def __init__(self, bind: dict, server: WebServer):
        self.X, self.server = bind, server
        self.rev = int(bind["revision"], 16)
        self.blocked = False
        self.marks = {s["name"]: None for s in bind["segments"]}
        self.state = {}
        self.F = bind["commands"]["mailboxes"][0]

    def check_revision(self, page):
        raw = page["inputs"].get(self.X["revisionField"])
        self.blocked = raw is None or (raw & 0xFFFFFFFF) != self.rev
        if self.blocked:
            self.marks = {k: None for k in self.marks}

    def poll(self, file="TKDATA.XML"):
        """One read; returns the ids of devices whose shown values changed (None when blocked)."""
        page = self.server.get(file)
        self.check_revision(page)
        if self.blocked:
            return None
        changed = set()
        for s in self.X["segments"]:
            raw = page["data"].get(s["field"])
            if raw is None or len(raw) < s["headerSize"]:
                continue
            mark = struct.unpack_from("<H", raw, 0)[0]
            if mark == self.marks[s["name"]]:
                continue
            self.marks[s["name"]] = mark
            for d in self.X["devices"]:
                for r in d["members"]:
                    if not r["read"] or r["segment"] != s["name"]:
                        continue
                    v = struct.unpack_from(FMT[r["type"]], raw, s["headerSize"] + r["offset"])[0]
                    v = bool(v >> r["bit"] & 1) if r["type"] == "BOOL" else v
                    if self.state.get((d["id"], r["name"])) != v:
                        self.state[(d["id"], r["name"])] = v
                        changed.add(d["id"])
        return changed

    def command_id(self, device, property):
        d = next(x for x in self.X["devices"] if x["id"] == device)
        return next(r for r in d["members"] if r["name"] == property)["command"]

    def command(self, device, property, *args, timeout=3.0):
        """Returns (result code or 'blocked' or 'timeout', seq)."""
        tpl = self.X["commands"]["template"]
        page = self.server.get(tpl)
        self.check_revision(page)
        if self.blocked:
            return "blocked", None
        seq = page["inputs"][self.F["ack"]] % 65535 + 1
        grant = reserve(self.F, lambda data: (self.server.post(tpl, data) if data else self.server.get(tpl))["inputs"])
        fields = {**grant, self.F["rev"]: self.rev, self.F["cmd"]: self.command_id(device, property), self.F["seq"]: seq}
        fields.update({key: float(args[i]) if i < len(args) else math.nan for i, key in enumerate(self.F["args"])})
        answer = self.server.post(tpl, fields)
        end = time.time() + timeout
        while not confirmed(self.F, answer["inputs"], grant, seq):
            if time.time() > end:
                return "timeout", seq
            time.sleep(0.03)
            answer = self.server.get(tpl)
        return answer["inputs"][self.F["result"]], seq


def mailbox_bytes(box, client):
    start = box.members["ack"][0]
    end = box.members["seq"][0] + 2
    return client.read_blocks([("R", start, end - start)])[0]


def ack_result(box, client):
    return struct.unpack("<HH", client.read_blocks([("R", box.members["ack"][0], 4)])[0])


def raw_values(client, catalog):
    return ex.read_snapshot(client, catalog).values


ha_client = EpsnetClient(host, port=int(port), timeout=1.0)
ha = ex.ExportState(A["catalog"])
page = WebPage(A["bind"], WebServer(A["www"]))
cat = A["catalog"]
identity = ha_client.read_program_identity()

# --- 1. warm restart with an open page and a running HA client ---------------------------------------------------------------
if "restart" in PARTS:
    ha.update(ex.read_snapshot(ha_client, cat))
    page.poll()
    r = [ex.send_command(ha_client, cat, "kitchen", "on", (True,)), ex.send_command(ha_client, cat, "living", "brightness", (40,)),
         page.command("hall", "on", 1)[0], page.command("bedroom", "brightness", 25)[0]]
    settle(0.3)
    ha.update(ex.read_snapshot(ha_client, cat))
    page.poll()
    p.check("before the restart: HA and web commands accepted, both clients show them", r == [OK] * 4 and
            ha.values[("kitchen", "on")] is True and ha.values[("living", "brightness")] == 40 and
            page.state[("hall", "on")] is True and page.state[("bedroom", "brightness")] == 25, r)
    INITIAL = {"on": False, "brightness": 100, "position": 0, "tilt": 0}
    not_initial = {d for (d, property), v in ha.values.items() if v != INITIAL[property]}
    marks_before = dict(ha.marks)
    web_marks_before = dict(page.marks)
    web_box = {k: int(FIELD.match(v).group(1)) for k, v in page.F.items() if k in ("ack", "result", "seq")}
    acks_before = (ack_result(cat.mailbox, ha_client)[0], page.server.get("TKCMD.XML")["inputs"][page.F["ack"]])

    halted = plc("halt")
    settle(0.3)
    try:
        ha.update(ex.read_snapshot(ha_client, cat))
        halt_seen = False
    except ex.RevisionMismatchError:
        halt_seen = False
    except ex.EpsnetError as e:
        halt_seen = "RUN" in str(e)
    try:
        ex.send_command(ha_client, cat, "living", "brightness", (77,), timeout=0.5)
        halt_cmd = "accepted?"
    except ex.CommandError:
        halt_cmd = "not confirmed"
    p.check("HALT: the HA client reports 'not in RUN' and a command is not confirmed (reported, not repeated)",
            halted and halt_seen and halt_cmd == "not confirmed", (halted, halt_seen, halt_cmd))
    pending = ack_result(cat.mailbox, ha_client)[0]   # the command written during HALT waits in the mailbox (seq = ack + 1)
    restarted = plc("restart", "hot")
    settle(0.5)
    snap = ex.read_snapshot(ha_client, cat)
    p.check("warm restart: same revision, the HA client goes on without reload", restarted and snap.revision == REV_A and snap.running,
            (restarted, f"{snap.revision:08x}"))
    changed = ha.update(snap)
    fresh = {n for n in snap.marks if snap.marks[n] != marks_before[n]}
    p.check("warm restart: every segment marker is new for the HA client", fresh == set(snap.marks), (marks_before, snap.marks))
    p.check("warm restart: HA sees the initial values again and reports exactly the changed devices",
            ha.values[("kitchen", "on")] is False and ha.values[("living", "brightness")] == 100 and changed == not_initial,
            (changed, not_initial))
    web_changed = page.poll()
    p.check("warm restart: the open page decodes again (new markers) and shows the initial values",
            web_changed is not None and {"hall", "bedroom", "kitchen", "living"} <= web_changed and
            page.state[("hall", "on")] is False and page.state[("bedroom", "brightness")] == 100,
            (web_changed, web_marks_before, page.marks))
    acks_after = (ack_result(cat.mailbox, ha_client), page.server.get("TKCMD.XML")["inputs"][page.F["ack"]])
    p.check("warm restart: both mailboxes start again (ack = result = 0); the command written during HALT is not executed later",
            acks_after == ((0, 0), 0) and ha.values[("living", "brightness")] == 100, (acks_before, pending, acks_after))
    web_args = [page.server.get("TKCMD.XML")["inputs"][n] for n in page.F["args"]]
    ha_args = [struct.unpack("<d", ha_client.read_blocks([("R", cat.mailbox.members[f"arg{i + 1}"][0], 8)])[0])[0]
               for i in range(cat.mailbox.arguments)]
    p.check("warm restart: the arguments of both mailboxes are empty (NaN), as after a served command",
            all(math.isnan(v) for v in web_args + ha_args), (web_args, ha_args))
    p.check("warm restart: program identity S70..S73 (version-1 entities) unchanged, no HA reload needed",
            ha_client.read_program_identity() == identity)
    r = [ex.send_command(ha_client, cat, "bathroom", "on", (True,)), page.command("hall", "on", 1)]
    settle(0.2)
    p.check("after the warm restart: first commands of both clients use seq 1 and are accepted",
            r[0] == OK and r[1] == (OK, 1) and raw_values(ha_client, cat)[("bathroom", "on")] is True, r)

# --- 2. long concurrent use of the web and HA ----------------------------------------------------------------------------------
if "soak" in PARTS:
    stats = {"ha": {"sent": 0, "ok": 0, "bad": [], "ackjump": [], "replay": 0, "replay_bad": []},
             "web": {"sent": 0, "ok": 0, "bad": [], "ackjump": [], "replay": 0, "replay_bad": []}}
    last = {}           # (device, property) -> (client, value) last confirmed per client
    last_lock = threading.Lock()
    stop_at = time.time() + SOAK


    def ha_worker():
        c = EpsnetClient(host, port=int(port), timeout=1.0)
        s = stats["ha"]
        rnd = random.Random(1)
        box = cat.mailbox
        prev = ack_result(box, c)[0]
        i = 0
        while time.time() < stop_at:
            i += 1
            choice = i % 4
            if choice == 0:
                dev, property, args = "study", "brightness", (rnd.randint(1, 100),)
            elif choice == 1:
                dev, property, args = "bathroom", "on", (bool(i // 4 % 2),)
            elif choice == 2:
                dev, property, args = "living", "brightness", (rnd.randint(1, 100),)     # shared device, own property
            else:
                dev, property, args = "kitchen", "on", (bool(rnd.getrandbits(1)),)      # shared device and property (last wins)
            ack0 = ack_result(box, c)[0]
            if ack0 != prev:
                s["ackjump"].append((prev, ack0))
            s["sent"] += 1
            try:
                code = ex.send_command(c, cat, dev, property, args)
            except ex.EpsnetError as e:
                s["bad"].append((dev, property, args, str(e)))
                prev = ack_result(box, c)[0]
                continue
            prev = ack0 % 65535 + 1
            if code != OK:
                s["bad"].append((dev, property, args, code))
                continue
            s["ok"] += 1
            with last_lock:
                last[(dev, property, "ha")] = args[0]
            if dev in ("study", "bathroom"):              # HA only: the value must be there right after ack
                v = raw_values(c, cat)[(dev, property)]
                if v != args[0]:
                    s["bad"].append((dev, property, args, "state", v))
            if i % 25 == 0:                                   # a late duplicate of the confirmed write: same seq, other value
                cmd = cat.device("study").properties["brightness"].command
                header = c.read_blocks([("R", box.address, 28)])[0]
                _, _, boot, _, _, _, grant, token = struct.unpack("<HHIIIIII", header)
                address, image = ex.mailbox_image(box, REV_A, cmd, (1.0,), prev, boot, grant, token)
                before = raw_values(c, cat)[("study", "brightness")]
                c.write_bytes("R", address, image)
                time.sleep(0.15)
                after = raw_values(c, cat)[("study", "brightness")]
                s["replay"] += 1
                if ack_result(box, c) != (prev, OK) or after != before:
                    s["replay_bad"].append((before, after, ack_result(box, c)))


    def web_worker():
        w = WebPage(A["bind"], WebServer(A["www"]))
        s = stats["web"]
        rnd = random.Random(2)
        ack_field = w.F["ack"]
        prev = w.server.get("TKCMD.XML")["inputs"][ack_field]
        i = 0
        while time.time() < stop_at:
            i += 1
            choice = i % 5
            if choice == 0:
                dev, property, args = "bedroom", "brightness", (rnd.randint(1, 100),)
            elif choice == 1:
                dev, property, args = "hall", "on", (i // 5 % 2,)
            elif choice == 2:
                dev, property, args = "living", "on", (rnd.getrandbits(1),)            # shared device, own property
            elif choice == 3:
                dev, property, args = "kitchen", "on", (rnd.getrandbits(1),)           # shared property with HA
            else:
                dev, property, args = "blind_bedroom", "set_position", (rnd.randint(0, 100), rnd.randint(0, 100))
            s["sent"] += 1
            try:
                code, seq = w.command(dev, property, *args)
            except Exception as e:  # noqa: BLE001 - a lost datagram of the simulator, reported below
                s["bad"].append((dev, property, args, repr(e)))
                continue
            if seq is not None and seq != prev % 65535 + 1:
                s["ackjump"].append((prev, seq))
            if seq is not None:
                prev = seq
            if code != OK:
                s["bad"].append((dev, property, args, code))
                continue
            s["ok"] += 1
            with last_lock:
                last[(dev, property, "web")] = args if property == "set_position" else bool(args[0])
            if dev in ("bedroom", "hall"):
                # the marker may not have advanced yet: read the property from the DATA bytes directly
                seg = next(x for x in w.X["segments"] if x["name"] == "fast")
                data = w.server.get("TKD1.XML")["data"][seg["field"]]
                r = next(r for d in w.X["devices"] if d["id"] == dev for r in d["members"] if r["name"] == property)
                v = struct.unpack_from(FMT[r["type"]], data, seg["headerSize"] + r["offset"])[0]
                v = bool(v & 1 << r["bit"]) if r["type"] == "BOOL" else v
                if v != (bool(args[0]) if property == "on" else args[0]):
                    s["bad"].append((dev, property, args, "state", v))
            if i % 25 == 0:                                   # browser retry of the same POST after it was confirmed
                fields = {w.F["rev"]: w.rev, w.F["cmd"]: w.command_id("bedroom", "brightness"), w.F["seq"]: prev, w.F["args"][0]: 1.0}
                before = w.server.get("TKD1.XML")["data"]
                w.server.post("TKCMD.XML", fields)
                time.sleep(0.15)
                after = w.server.get("TKD1.XML")["data"]
                s["replay"] += 1
                res = w.server.get("TKCMD.XML")["inputs"]
                seg = w.X["segments"][0]["field"]
                r = next(r for d in w.X["devices"] if d["id"] == "bedroom" for r in d["members"] if r["name"] == "brightness")
                b0 = before[seg][8 + r["offset"]]
                b1 = after[seg][8 + r["offset"]]
                if res[ack_field] != prev or b0 != b1:
                    s["replay_bad"].append((b0, b1, res[ack_field], prev))


    threads = [threading.Thread(target=ha_worker), threading.Thread(target=web_worker)]
    t0 = time.time()
    for t in threads:
        t.start()
    # meanwhile the page and HA keep polling as they would
    polls = {"ha": 0, "web": 0, "errors": []}
    while any(t.is_alive() for t in threads):
        try:
            ha.update(ex.read_snapshot(ha_client, cat))
            polls["ha"] += 1
            if page.poll() is None:
                polls["errors"].append("page blocked")
            polls["web"] += 1
        except Exception as e:  # noqa: BLE001
            polls["errors"].append(repr(e))
        time.sleep(0.25)
    for t in threads:
        t.join()
    elapsed = time.time() - t0
    print(f"NOTE soak {elapsed:.0f} s: HA {stats['ha']['ok']}/{stats['ha']['sent']} commands, web {stats['web']['ok']}/{stats['web']['sent']}, "
          f"polls HA {polls['ha']} web {polls['web']}")
    for side in ("ha", "web"):
        s = stats[side]
        p.check(f"soak ({elapsed:.0f} s): every {side} command confirmed once with result ok, own state right after ack",
                s["sent"] >= min(20, SOAK) and s["ok"] == s["sent"] and not s["bad"], (s["ok"], s["sent"], s["bad"][:3]))
        p.check(f"soak: the {side} mailbox advanced by exactly one per own command (no lost or extra execution)",
                not s["ackjump"], s["ackjump"][:5])
        p.check(f"soak: a repeated write of a confirmed {side} seq is never executed ({s['replay']} tries)",
                s["replay"] > 0 and not s["replay_bad"], s["replay_bad"][:3])
    p.check("soak: the polling page and HA client never failed or got blocked", not polls["errors"], polls["errors"][:3])
    pos = last.get(("blind_bedroom", "set_position", "web"))
    w_final = WebPage(A["bind"], WebServer(A["www"]))
    end = time.time() + 8      # the last blind command finishes moving (1 % per 50 ms)
    while time.time() < end:
        w_final.poll()
        if pos and (w_final.state[("blind_bedroom", "position")], w_final.state[("blind_bedroom", "tilt")]) == pos:
            break
        time.sleep(0.2)
    final = raw_values(ha_client, cat)
    kitchen = final[("kitchen", "on")]
    p.check("soak: shared property kitchen.on ends at the last value of one of the two clients",
            kitchen in (last.get(("kitchen", "on", "ha")), last.get(("kitchen", "on", "web"))), (kitchen, last))
    p.check("soak: shared device living keeps both properties (HA brightness, web on)",
            final[("living", "brightness")] == last.get(("living", "brightness", "ha")) and final[("living", "on")] == last.get(("living", "on", "web")),
            (final[("living", "brightness")], final[("living", "on")]))
    p.check("soak: the last web set_position of blind_bedroom is reached",
            pos is not None and (w_final.state[("blind_bedroom", "position")], w_final.state[("blind_bedroom", "tilt")]) == pos,
            (pos, w_final.state.get(("blind_bedroom", "position")), w_final.state.get(("blind_bedroom", "tilt"))))

# --- 3. upload of the same build again ----------------------------------------------------------------------------------------
if "upload" in PARTS:
    same = upload(work)
    snap = ex.read_snapshot(ha_client, cat)
    changed = ha.update(snap)
    web_changed = page.poll()
    p.check("same build uploaded again: revision unchanged, HA and the open page go on (state back to initial values)",
            same and snap.revision == REV_A and web_changed is not None and ha.values[("bathroom", "on")] is False, (same, changed, web_changed))
    p.check("same build uploaded again: program identity S70..S73 unchanged (version-1 entities need no reload)",
            ha_client.read_program_identity() == identity, (identity, ha_client.read_program_identity()))
    r = [ex.send_command(ha_client, cat, "bathroom", "on", (True,)), page.command("hall", "on", 1)[0]]
    p.check("same build uploaded again: commands of both clients accepted", r == [OK, OK], r)

    # --- 4. another build: same layout (B1) and another layout (B2) ----------------------------------------------------------------
    B1 = load_build(build_variant("ExportPilotF2B1", lambda s: s.replace("elapsed(stepAt) >= 50ms", "elapsed(stepAt) >= 40ms")), "B1")
    B2 = load_build(build_variant("ExportPilotF2B2", lambda s: s.replace(
        '    [Web(Name = "Kitchen", Id = "kitchen")',
        '    [Web(Name = "Předsíň", Id = "predsin"), HaLight(Name = "Předsíň", Id = "predsin")] Light predsin;\r\n'
        '    [Web(Name = "Kitchen", Id = "kitchen")')), "B2")
    c1, c2 = B1["catalog"], B2["catalog"]
    p.check("variant B1: other revision, same layout and command ids as A",
            c1.plc_revision != REV_A and B1["bind"]["revisionField"] == A["bind"]["revisionField"] and
            [(d.id, sorted((n, r.address, r.command) for n, r in d.properties.items())) for d in c1.devices] ==
            [(d.id, sorted((n, r.address, r.command) for n, r in d.properties.items())) for d in cat.devices],
            f"{c1.plc_revision:08x}")
    p.check("variant B2: other revision and another layout (revision field, mailbox and properties moved)",
            c2.plc_revision not in (REV_A, c1.plc_revision) and B2["bind"]["revisionField"] != A["bind"]["revisionField"] and
            c2.mailbox.members["seq"][0] != cat.mailbox.members["seq"][0], (B2["bind"]["revisionField"], A["bind"]["revisionField"]))

    for variant in (B1, B2):
        tag = variant["name"]
        uploaded = upload(variant["dir"])
        server = WebServer(variant["www"])                 # the server now holds the www files of the new build
        old_page = page                                      # opened before the upload, TKBIND.JS of A in memory
        old_page.server = server
        snap = ex.read_snapshot(ha_client, cat)
        try:
            ha.update(snap)
            ha_blocked = False
        except ex.RevisionMismatchError:
            ha_blocked = True
        p.check(f"{tag} uploaded: the old HA catalog reports the revision mismatch and shows no state",
                uploaded and ha_blocked and not snap.values, (uploaded, f"{snap.revision:08x}"))
        box_new = variant["catalog"].mailbox
        before = mailbox_bytes(box_new, ha_client)
        try:
            ex.send_command(ha_client, cat, "kitchen", "on", (True,))
            refused = False
        except ex.RevisionMismatchError:
            refused = True
        p.check(f"{tag}: the old HA catalog sends nothing (new HA mailbox unchanged)", refused and mailbox_bytes(box_new, ha_client) == before)
        tpl = server.get("TKDATA.XML")
        has_field = A["bind"]["revisionField"] in tpl["inputs"]
        # the mailbox only: a system register of the template (S4) changes by itself in every cycle
        web_fields = lambda: {k: v for k, v in server.get(variant["bind"]["commands"]["template"])["inputs"].items() if k.startswith("__R")}
        web_before = web_fields()
        shown = old_page.poll()
        code, _ = old_page.command("hall", "on", 0)
        web_after = web_fields()
        p.check(f"{tag}: the old page reports the mismatch, decodes nothing and posts nothing "
                f"({'revision field present, other value' if has_field else 'revision field of the page missing in the new template'})",
                shown is None and code == "blocked" and old_page.blocked and repr(web_after) == repr(web_before), (has_field, shown, code))
        new_page = WebPage(variant["bind"], server)
        new_ha = ex.ExportState(variant["catalog"])
        ok_new = (new_page.poll() is not None, new_page.command("hall", "on", 1)[0],
                  new_ha.update(ex.read_snapshot(ha_client, variant["catalog"])) is not None,
                  ex.send_command(ha_client, variant["catalog"], "kitchen", "on", (True,)))
        p.check(f"{tag}: the page and HA catalog of the new build work", ok_new == (True, OK, True, variant["catalog"].results["ok"]), ok_new)

        if tag == "B1":
            # an old page without the revision check (or an old HA client) would write into the same mailbox: the PLC refuses it
            F = A["bind"]["commands"]["mailboxes"][0]
            ack = server.get("TKCMD.XML")["inputs"][F["ack"]]
            grant = reserve(F, lambda data: (server.post("TKCMD.XML", data) if data else server.get("TKCMD.XML"))["inputs"])
            answer = server.post("TKCMD.XML", {**grant, F["rev"]: REV_A, F["cmd"]: old_page.command_id("hall", "on"), F["seq"]: ack % 65535 + 1,
                                                F["args"][0]: 0.0})
            end = time.time() + 2
            while not confirmed(F, answer["inputs"], grant, ack % 65535 + 1) and time.time() < end:
                time.sleep(0.03)
                answer = server.get("TKCMD.XML")
            check_page = WebPage(B1["bind"], server)
            check_page.poll()
            p.check("B1: a raw POST with the revision of A is refused by the PLC (result 'revision'), hall stays on",
                    answer["inputs"][F["result"]] == RESULTS["revision"] and check_page.state[("hall", "on")] is True, answer["inputs"])
        else:
            # why a missing revision field must block: the field names of A point outside the mailbox of B2
            F = A["bind"]["commands"]["mailboxes"][0]
            a_fields = {int(FIELD.match(F[k]).group(1)) for k in ("rev", "cmd", "seq")}
            b2 = {a for a, _ in c2.mailbox.members.values()}
            web2 = {int(FIELD.match(B2["bind"]["commands"]["mailboxes"][0][k]).group(1)) for k in ("rev", "cmd", "seq")}
            p.check("B2: the POST fields of the old page (A addresses) are not the web mailbox of B2 (a POST would write foreign memory)",
                    a_fields != web2, (sorted(a_fields), sorted(web2), sorted(b2)))

    # restore the program of the pilot for whatever runs next
    p.check("pilot A uploaded again at the end", upload(work) and ex.read_snapshot(ha_client, cat).revision == REV_A)
p.finish()
