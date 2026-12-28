"""takt build -> Mosaic project -> MosaicL -> fresh F2 simulator on 127.0.0.1 -> read the result area.

Every phase has a time limit. On a timeout the runner kills the process tree of the process it started itself
(by its PID) and reports the phase. Only simulators started here, on 127.0.0.1, are used.
"""
import hashlib
import json
import math
import os
import re
import shutil
import socket
import struct
import subprocess
import sys
import time
from dataclasses import dataclass, field
from pathlib import Path

from ..dress import files

ROOT = Path(__file__).resolve().parents[3]                    # repository
TAKT_ROOT = ROOT / "TaktCompiler"
MOSAIC = Path(os.environ.get("MOSAIC_DIR", r"C:\Program Files (x86)\Teco\Mosaic 2026.1\Application"))
DEFAULT_TAKT = TAKT_ROOT / "src" / "Takt.Cli" / "bin" / "Release" / "net10.0" / "takt.exe"

sys.path.insert(0, str(TAKT_ROOT / "tests" / "Integration"))
from mosaic_sim import Plc, find_map  # noqa: E402

# optional passes of the project JSON "optimizations" (TaktCompiler/docs/language-constructs/optimizations.md)
OPTIMIZATIONS = ("O02", "O05", "O06", "O07", "O08", "O09", "O11", "O12", "O15", "O16")
REPORT = "optimization.json"                                  # takt build --optimization-report (O13)

LIMITS = {"takt": 120, "mosaicl": 240, "sim_start": 20, "upload": 60, "run": 20, "read": 30}
NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)


class PhaseTimeout(Exception):
    pass


@dataclass
class Outcome:
    kind: str                       # ok, takt_reject, takt_crash, mosaicl, not_run, infra
    phase: str = ""
    message: str = ""
    values: list = None
    timings: dict = field(default_factory=dict)
    optimization: dict = None       # O13 report of the build: {"O02/propagated-reads": count, ...}; None: no report


def kill_tree(pid):
    subprocess.run(["taskkill", "/T", "/F", "/PID", str(pid)], capture_output=True, creationflags=NO_WINDOW)


def run(cmd, cwd, timeout, pids=None):
    """Run a process; on a timeout kill its tree and raise PhaseTimeout."""
    p = subprocess.Popen(cmd, cwd=cwd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, creationflags=NO_WINDOW)
    if pids is not None:
        pids.add(p.pid)
    try:
        out, _ = p.communicate(timeout=timeout)
    except subprocess.TimeoutExpired:
        kill_tree(p.pid)
        p.communicate()
        raise PhaseTimeout(cmd[0])
    finally:
        if pids is not None:
            pids.discard(p.pid)
    return p.returncode, out.decode("utf-8", errors="replace")


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def crlf(data: bytes) -> bytes:
    return data.replace(b"\r\n", b"\n").replace(b"\n", b"\r\n")


# --- phase 1: takt build

def parse_optimizations(text):
    """--optimizations: none (default), all, or a comma separated list such as O02,O12."""
    text = (text or "none").strip()
    if text.lower() == "none":
        return []
    if text.lower() == "all":
        return list(OPTIMIZATIONS)
    names = [t.strip().upper() for t in text.split(",") if t.strip()]
    bad = [n for n in names if n not in OPTIMIZATIONS]
    if bad:
        raise ValueError(f"unknown optimization {', '.join(bad)} (use none, all or {', '.join(OPTIMIZATIONS)})")
    return [o for o in OPTIMIZATIONS if o in names]


def write_source(task: Path, text):
    """The sources of a program in `task`; returns ([paths], defines). A dressed batch may have more files."""
    parts, defines = files(text)
    paths = []
    for name, part in parts:
        paths.append(task / f"{name}.takt")
        paths[-1].write_text(part, encoding="utf-8-sig", newline="")
    return paths, defines


def write_project(source, out: Path, name, optimizations, defines=()):
    """A project file for `optimizations`, more sources and defines; everything else stays as in a plain build."""
    proj = out / f"{name}.taktproj"
    sources = [os.path.relpath(s, out).replace(os.sep, "/") for s in (source if isinstance(source, list) else [source])]
    proj.write_text(json.dumps({"name": name, "target": "F2", "sources": sources, "output": ".",
                                "optimizations": list(optimizations or ()), "defines": list(defines)}, indent=1), encoding="utf-8")
    return proj


def read_report(out: Path):
    """Counts of the O13 report written by the last build in `out`: {"pass/rule": count}, or None."""
    try:
        doc = json.loads((out / REPORT).read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None
    return {f"{r['pass']}/{r['rule']}": r["count"] for r in doc.get("rules", [])}


def takt_build(takt, source, out: Path, name, pids=None, optimizations=None, defines=()):
    """`source`: a path or a list of them. With `optimizations` (a non-empty list), defines or more sources the program is
    built through a project file."""
    if isinstance(source, list) and len(source) == 1:
        source = source[0]
    entry = write_project(source, out, name, optimizations, defines) if optimizations or defines or isinstance(source, list) else source
    (out / REPORT).unlink(missing_ok=True)
    rc, text = run([str(takt), "build", str(entry), "--name", name, "-o", str(out), "--optimization-report",
                    str(out / REPORT)], out, LIMITS["takt"], pids)
    (out / "build.txt").write_text(text, encoding="utf-8")
    if rc == 0:
        return None
    codes = re.findall(r"\bTK\d{4}\b", text)
    if codes and "Unhandled exception" not in text:
        return Outcome("takt_reject", "takt", " ".join(sorted(set(codes))) + "\n" + text[-1500:])
    return Outcome("takt_crash", "takt", f"exit {rc}\n" + text[-3000:])


# --- phase 2: Mosaic project (the same content as testing/simulator/New-TestProject.ps1 for F2)

CONFIG_ST = """VAR_GLOBAL CONSTANT
   CPU_TYPE : USINT := 73;
   CPU_CODE : UINT := 2000;
   CPU_SYSTEM_ID : USINT := 18;
   CPU_CPM_ID : USINT := 11;
   CPU_PROG_MEM_SIZE : UDINT := 1048572;
   CPU_RETAIN_SIZE : UDINT := 49152;
   CPU_NOTE_R_SIZE : UDINT := 327680;
   CPU_MAX_CYCLE_TIME : UINT := 1200;
END_VAR
"""

PLC_FILE = """[project]
Version="xPRO","4.3.00"
[/project]

[ioconfig]
iocfg=0
[/ioconfig]

[compiler]
options=2101
remzs=1
dirs=""
[/compiler]

[projectfiles]
initiallibtestpassed=1
[/projectfiles]

[compileropts]
autosavebincode=0
extrainittables=0
abszonesize=0
genbin=0
libdir=1
[/compileropts]

[TypeOfPLC]
Range=18,"FOXTROT2"
NS950="CPM-2B"
RemAllUnits=0
[/TypeOfPLC]
"""


def write_text(path: Path, text: str):
    path.write_bytes(crlf((text.rstrip("\n") + "\n").encode("cp1250")))


def make_project(out: Path, name, sources):
    for d in ("LocalLib", "Sysgen", "SendRoot", "IOConfigurator"):
        (out / d).mkdir(parents=True, exist_ok=True)
    write_text(out / "IOConfigurator" / "CONFIG.ST", CONFIG_ST)
    mak = [f"#program {name} , V1.0", "#useoption CPM = 11             ; Typ CPM: I (Foxtrot 2, CP-2000)",
           "#useoption RemZone = 0", "#useoption AlarmTime = 150", "#useoption MaxCycleTime = 250",
           "#useoption PLCstart = 1", "", "#endlibs", "", "#usefile \"IOConfigurator\\CONFIG.ST\", 'auto'"]
    mak += [f'#usefile "{s}"' for s in sources]
    write_text(out / f"{name}.mak", "\n".join(mak))
    write_text(out / f"{name}.plc", PLC_FILE)
    for s in sources:
        p = out / s
        p.write_bytes(crlf(p.read_bytes()))


def mosaicl(out: Path, name, pids=None):
    rc, text = run([str(MOSAIC / "MosaicL.exe"), "-sl", "-ttr", f"{name}.mak"], out, LIMITS["mosaicl"], pids)
    (out / "mosaicl.out.txt").write_text(text, encoding="utf-8")
    if rc == 0 and list(out.glob("*.TTR")):
        return None
    return mosaicl_failure(rc, text)


def mosaicl_failure(rc, text):
    """The outcome of a failed MosaicL: infra when the cause is the computer, not the program."""
    errors = "\n".join(l for l in text.splitlines() if "rror" in l or "chyb" in l.lower())[:2000] or text[-1500:]
    if "#module" in text:                       # HASP key unavailable (Mosaic reports too many '#module')
        return Outcome("infra", "mosaicl", "HASP? " + errors)
    if "Hidden window creation failed" in text:  # the Windows session ran out of window resources
        return Outcome("infra", "mosaicl", "MosaicL could not create its window: " + errors)
    return Outcome("mosaicl", "mosaicl", f"exit {rc}\n{errors}")


# --- phase 3: simulator

def free_port():
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


def vsc(endpoint, directory, *args, timeout=30):
    r = subprocess.run([str(MOSAIC / "VSC2M.exe"), endpoint, *args], cwd=directory, capture_output=True,
                       timeout=timeout, creationflags=NO_WINDOW)
    return (r.stdout + r.stderr).decode("utf-8", errors="replace")


def read_array(plc, name, fmt, count):
    """A whole result array in blocks of 200 bytes: struct format 'i', 'f', 'd', 's<N>' for string[N], or 't' for dt:
    LREAL seconds, returned in milliseconds (a number that is not whole stays a float, so it differs from any)."""
    sym = next((x for x in (name, name + "[0]", name + "[0][0]") if x.upper().replace(".", "~") in plc.map), name)
    _, byte, _ = plc._sym(sym)
    zone = plc._zone(sym)
    size = int(fmt[1:]) + 1 if fmt.startswith("s") else struct.calcsize("<" + fmt.replace("t", "d"))
    total = size * count
    data = b"".join(plc.c.read(zone, byte + k, min(200, total - k)) for k in range(0, total, 200))
    if fmt.startswith("s"):
        return [data[k * size:(k + 1) * size].split(b"\0", 1)[0].decode("latin-1") for k in range(count)]
    if fmt == "t":
        return [milliseconds(x) for x in struct.unpack_from(f"<{count}d", data)]
    return list(struct.unpack_from(f"<{count}{fmt}", data))


def milliseconds(seconds):
    ms = seconds * 1000
    return round(ms) if math.isfinite(ms) and abs(ms - round(ms)) < 0.1 else ms


def read_ints(plc, name, count):
    return read_array(plc, name, "i", count)


def simulate(out: Path, steps, count, timings, pids=None):
    """count: number of ints in `obs` (calibration sets), or [(symbol, format, count)] of the result arrays."""
    port = free_port()
    endpoint = f"127.0.0.1:{port}"
    sim = out / "sim"
    sim.mkdir(exist_ok=True)
    enc = str(sim).replace(os.sep, "|").replace(":", "?")
    t = time.monotonic()
    p = subprocess.Popen([str(MOSAIC / "Tecomat.exe"), f"/D-{sim}", f"/E-P{port}:A0:CI:I2000_CP-2000.tfi:D{enc}:1Mosaic$0|"],
                         cwd=MOSAIC, creationflags=NO_WINDOW)
    if pids is not None:
        pids.add(p.pid)
    try:
        deadline = time.monotonic() + LIMITS["sim_start"]
        while "PLC mode is" not in vsc(endpoint, sim, "getsw", timeout=10):
            if p.poll() is not None or time.monotonic() > deadline:
                return Outcome("infra", "sim_start", f"simulator on port {port} did not answer")
            time.sleep(0.3)
        timings["sim_start"] = time.monotonic() - t
        t = time.monotonic()
        ttr = sorted(out.glob("*.TTR"), key=lambda x: x.stat().st_mtime)[-1]
        shutil.copyfile(ttr, sim / "case.ttr")
        up = vsc(endpoint, sim, "upload-ttr", "--restart", "cold", "case.ttr", timeout=LIMITS["upload"])
        status = vsc(endpoint, sim, "getsw")
        timings["upload"] = time.monotonic() - t
        if "RUN" not in status:
            err = vsc(endpoint, sim, "geterr", "last")
            return Outcome("not_run", "upload", f"{status.strip()} | {err.strip()} | {up.strip()[-500:]}")
        t = time.monotonic()
        plc = Plc(endpoint, find_map(out))
        try:
            deadline = time.monotonic() + LIMITS["run"]
            while plc.get("__root.step") < steps:
                if time.monotonic() > deadline:
                    st = vsc(endpoint, sim, "getsw").strip().replace("\n", " | ")
                    err = vsc(endpoint, sim, "geterr", "last").strip().replace("\n", " | ")
                    return Outcome("not_run", "run", f"step stays at {plc.get('__root.step')} of {steps}; "
                                                     f"getsw: {st}; geterr: {err}")
                time.sleep(0.05)
            timings["run"] = time.monotonic() - t
            t = time.monotonic()
            if isinstance(count, int):
                values = read_ints(plc, "__root.obs", count)
            else:
                values = []
                for name, fmt, n in count:
                    values += read_array(plc, name, fmt, n)
            timings["read"] = time.monotonic() - t
        finally:
            plc.c.close()
        err = vsc(endpoint, sim, "geterr", "last")
        return Outcome("ok", "", err.strip()[:300], values)
    except (subprocess.TimeoutExpired, OSError, ConnectionError, TimeoutError) as e:
        return Outcome("infra", "sim", f"{type(e).__name__}: {e}")
    finally:
        if p.poll() is None:
            kill_tree(p.pid)
            try:
                p.wait(timeout=10)
            except subprocess.TimeoutExpired:
                pass
        if pids is not None:
            pids.discard(p.pid)


def compile_and_run(takt, text, task: Path, steps, count, name="BATCH", pids=None, sources=None, optimizations=None):
    """Full pipeline in a task directory. With `sources` (prebuilt takt output) takt is not called.
    The O13 report of a successful build goes to Outcome.optimization."""
    o = _compile_and_run(takt, text, task, steps, count, name, pids, sources, optimizations)
    if sources is None and o.kind not in ("takt_reject", "takt_crash"):
        o.optimization = read_report(task)
    return o


def _compile_and_run(takt, text, task, steps, count, name, pids, sources, optimizations):
    timings = {}
    task.mkdir(parents=True, exist_ok=True)
    phase = "takt"
    try:
        t = time.monotonic()
        if sources is None:
            src, defines = write_source(task, text)
            o = takt_build(takt, src, task, name.lower(), pids, optimizations, defines)
            timings["takt"] = time.monotonic() - t
            if o:
                o.timings = timings
                return o
            sources = (task / f"{name.lower()}.files").read_text().split()
        phase = "mosaicl"
        t = time.monotonic()
        make_project(task, name, sources)
        timings["project"] = time.monotonic() - t
        t = time.monotonic()
        o = mosaicl(task, name, pids)
        timings["mosaicl"] = time.monotonic() - t
        if o:
            o.timings = timings
            return o
        o = simulate(task, steps, count, timings, pids)
        o.timings = timings
        return o
    except PhaseTimeout:
        return Outcome("takt_crash" if phase == "takt" else "mosaicl", "timeout", f"{phase} timed out",
                       timings=timings)
