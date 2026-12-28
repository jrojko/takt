"""Measuring the generator with compiler mutants (ch. 9): `python -m taktfuzz mutants build|measure|report`.

build    every mutant (and the unchanged compiler as the control) is applied to a copy of the compiler sources from
         `git archive HEAD TaktCompiler` in a temporary directory outside the repository, built into its own bin/ and
         checked once by the xUnit suite Takt.Tests (ch. 9.2, steps 1-3). The working tree is never touched.
measure  a campaign: fixed seeds and a fixed budget for every mutant, in phases
           static       the probes of the constructs decided during compilation and a dressed program per batch
                        (statics/run.py); killed when a verdict differs from that of the control;
           l1-invalid, l1-exploratory   `takt check` of the same Invalid / Exploratory batches as the control; killed
                                        when a case gets other TK codes (or takt crashes);
           l4                           the daemon with generated batches (and a share of metamorphic variants) on the
                                        pool of F2 simulators; killed by the first batch that the control passed and the
                                        mutant does not: rejected by takt (L2), by MosaicL (L3), not run or other values
                                        (L4), other values only in a metamorphic variant whose original passed (meta).
         A phase stops at its first kill; the time is counted from its first batch.
report   score, time to kill and the levels, separately for H and S and for the tuning and the validation part.
         Mutants of the validation part are reported only in aggregate (ch. 9.1); `--show-validation` lists them
         one by one and the report says that they were inspected.

L0 needs no compiler, so it cannot kill a compiler mutant; the report says so instead of a zero column.
"""
import hashlib
import io
import json
import os
import re
import statistics
import subprocess
import tarfile
import tempfile
import time
from concurrent.futures import FIRST_COMPLETED, ThreadPoolExecutor, as_completed, wait
from pathlib import Path

from .. import batch as B
from ..daemon.run import HOME, STORE, WORK, Daemon
from ..runners import mosaic as M
from ..store.db import Store
from .catalog import BY_ID, MUTANTS, PENDING

REPO = HOME.parent
ROOT = Path(os.environ.get("TAKTFUZZ_MUTANTS", Path(tempfile.gettempdir()) / "taktfuzz-mutants"))
REV = os.environ.get("TAKTFUZZ_REV", "HEAD")     # a fixed commit, when others commit to the compiler during a campaign
MANIFEST = HOME / "mutation" / "manifest.json"
CONTROL = "ORIGINAL"
PHASES = ("static", "l1-invalid", "l1-exploratory", "l4")


# --- the split into tuning and validation (ch. 9.1)

def rank(mutant_id):
    return hashlib.sha256(mutant_id.encode()).hexdigest()


def split(ids):
    """Within a set: the third of the ids with the smallest SHA-256 is the validation part."""
    ids = sorted(ids, key=rank)
    n = round(len(ids) / 3)
    return {i: ("validation" if k < n else "tuning") for k, i in enumerate(ids)}


def load_manifest():
    if MANIFEST.exists():
        return json.loads(MANIFEST.read_text(encoding="utf-8"))
    return {"mutants": {}}


def update_manifest():
    """Add the mutants of the catalog that the manifest does not have yet; existing parts never change here (a change
    is a visible edit of manifest.json, with a note)."""
    man = load_manifest()
    have = man["mutants"]
    for s in ("H", "S"):
        new = [m.id for m in MUTANTS if m.set == s and m.id not in have]
        if not new:
            continue
        parts = split(new)
        for i in new:
            have[i] = {"set": s, "part": parts[i], "sha256": rank(i)[:16], "added": time.strftime("%Y-%m-%d")}
    man["rule"] = ("per set, a third of the newly added mutants with the smallest SHA-256 of the id is validation; "
                   "validation mutants are not inspected while the generator is tuned (DESIGN.md ch. 9.1)")
    MANIFEST.parent.mkdir(parents=True, exist_ok=True)
    MANIFEST.write_text(json.dumps(man, indent=1, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")
    return man


# --- building mutants outside the working tree (ch. 9.2)

def source_tree():
    """Tree hash of TaktCompiler in HEAD, the sources every mutant starts from; another hash with pending fixes."""
    tree = subprocess.run(["git", "rev-parse", f"{REV}:TaktCompiler"], cwd=REPO, capture_output=True, text=True,
                          check=True).stdout.strip()
    return hashlib.sha1((tree + repr(PENDING)).encode()).hexdigest() if PENDING else tree


def apply_edits(root: Path, edits):
    for rel, old, new in edits:
        path = root / rel
        raw = path.read_bytes()
        bom = raw.startswith(b"\xef\xbb\xbf")
        text = raw.decode("utf-8-sig")
        eol = "\r\n" if "\r\n" in text else "\n"
        o, n = old.replace("\n", eol), new.replace("\n", eol)
        if text.count(o) != 1:
            raise ValueError(f"{rel}: the text to replace occurs {text.count(o)} times: {old[:80]!r}")
        out = text.replace(o, n).encode()
        path.write_bytes((b"\xef\xbb\xbf" if bom else b"") + out)


def dotnet(args, cwd, timeout):
    env = dict(os.environ, DOTNET_CLI_UI_LANGUAGE="en", VSLANG="1033", DOTNET_NOLOGO="1")
    p = subprocess.run(["dotnet", *args], cwd=cwd, capture_output=True, text=True, errors="replace", env=env,
                       timeout=timeout, creationflags=M.NO_WINDOW)
    return p.returncode, p.stdout + p.stderr


def shown(mutant_id, man=None):
    """The name in logs: a validation mutant appears only as a hash, so that its result is not seen one by one."""
    man = man or load_manifest()["mutants"]
    if man.get(mutant_id, {}).get("part") == "validation":
        return f"validation-{man[mutant_id]['sha256'][:6]}"
    return mutant_id


def masked(log, mutant_id):
    """log() of a daemon for the mutant: a validation mutant shows neither its id nor what killed it."""
    name = shown(mutant_id)
    if name == mutant_id:
        return log
    return lambda m: log("killed (validation)" if m.startswith("killed") else m.replace(mutant_id, name))


def build(mutant_id, tree, log=print, tests=True):
    """{"takt", "build", "xunit": {"failed", "passed"} or None}; cached in ROOT/<tree>/<id>/result.json."""
    d = ROOT / tree[:12] / mutant_id
    res_file = d / "result.json"
    if res_file.exists():
        res = json.loads(res_file.read_text(encoding="utf-8"))
        if Path(res["takt"]).exists() and (res.get("xunit") is not None or not tests):
            return res
    src = d / "src"
    if src.exists():
        subprocess.run(["cmd", "/c", "rmdir", "/s", "/q", str(src)], capture_output=True)
    src.mkdir(parents=True, exist_ok=True)
    tar = subprocess.run(["git", "archive", "--format=tar", REV, "TaktCompiler"], cwd=REPO, capture_output=True,
                         check=True).stdout
    with tarfile.open(fileobj=io.BytesIO(tar)) as t:
        t.extractall(src, filter="data")
    root = src / "TaktCompiler"
    apply_edits(root, PENDING)
    if mutant_id != CONTROL:
        apply_edits(root, BY_ID[mutant_id].edits)
    t0 = time.monotonic()
    rc, out = dotnet(["build", "src/Takt.Cli/Takt.Cli.csproj", "-c", "Release", "-o", str(d / "bin"), "-v", "q"],
                     root, 900)
    res = {"id": mutant_id, "tree": tree, "takt": str(d / "bin" / "takt.exe"), "build_s": round(time.monotonic() - t0, 1),
           "build": "ok" if rc == 0 else "failed", "xunit": None}
    if rc != 0:
        res["message"] = out[-3000:]
        log(f"{shown(mutant_id)}: build failed")
    elif tests:
        t0 = time.monotonic()
        rc, out = dotnet(["test", "tests/Takt.Tests/Takt.Tests.csproj", "-c", "Release"], root, 1800)
        m = re.findall(r"Failed:\s*(\d+), Passed:\s*(\d+)", out)
        res["xunit"] = ({"failed": int(m[-1][0]), "passed": int(m[-1][1])} if m
                        else {"failed": -1, "passed": 0, "message": out[-2000:]})
        res["xunit_s"] = round(time.monotonic() - t0, 1)
        failing = re.findall(r"^\s*Failed (\S+) \[", out, re.M)
        res["xunit_failing"] = failing[:20]
    res["sha256"] = M.sha256(Path(res["takt"])) if res["build"] == "ok" else None
    res_file.write_text(json.dumps(res, indent=1), encoding="utf-8")
    log(f"{shown(mutant_id)}: build {res['build']} ({res['build_s']} s), xUnit {res['xunit']}")
    return res


def build_all(ids, log=print, tests=True):
    tree = source_tree()
    out = {}
    for i in [CONTROL] + list(ids):
        out[i] = build(i, tree, log, tests=tests and i != CONTROL)
    return tree, out


# --- phase L1: Invalid and Exploratory batches, `takt check` against the control

def l1_batches(mode, seed, count, cases):
    from ..generator.explore import make_exploratory
    from ..generator.invalid import make_invalid
    make = make_invalid if mode == "invalid" else make_exploratory
    return [make(B.batch_seed(seed, i), cases) for i in range(count)]


def l1_verdicts(takt, batches, workers, stop_at=None):
    """Per batch: ({case: codes}, stray codes, crash). With stop_at(index, verdict) -> detail: stops at the first
    batch it accepts and returns (verdicts so far, (index, detail, seconds))."""
    from ..l1 import check_all
    t0 = time.monotonic()
    results = {}
    with ThreadPoolExecutor(workers) as pool:
        futures = {pool.submit(check_all, Path(takt), [c for c, _ in items], "mut"): i for i, items in enumerate(batches)}
        pending = set(futures)
        while pending:
            done, pending = wait(pending, return_when=FIRST_COMPLETED)
            for f in done:
                i = futures[f]
                per, stray, crash = f.result()
                v = ({str(k): v for k, v in per.items()}, sorted(set(stray)), crash[:300] if crash else None)
                results[i] = v
                if stop_at:
                    detail = stop_at(i, v)
                    if detail:
                        for p in pending:
                            p.cancel()
                        return results, (i, detail, time.monotonic() - t0)
    return results, None


def l1_difference(control, verdict):
    c_per, c_stray, c_crash = control
    per, stray, crash = verdict
    if crash and not c_crash:
        return f"takt crashed: {crash[:200]}"
    for k in sorted(set(c_per) | set(per), key=int):
        if c_per.get(k, []) != per.get(k, []):
            return f"case {k}: control {c_per.get(k) or 'accept'}, mutant {per.get(k) or 'accept'}"
    if c_stray != stray:
        return f"codes outside the cases: control {c_stray}, mutant {stray}"
    return None


# --- phase static: probes and dressed programs against the control

def static_verdicts(takt, seed, count, workers, control=None):
    """({index: verdicts}, kill); with the control stops at the first batch with another verdict."""
    from ..statics.run import verdicts
    t0 = time.monotonic()
    out = {}

    def one(i):
        with tempfile.TemporaryDirectory(prefix="static-mut-", dir=WORK, ignore_cleanup_errors=True) as d:
            return verdicts(Path(takt), B.batch_seed(seed, i), Path(d))
    with ThreadPoolExecutor(workers) as pool:
        futures = {pool.submit(one, i): i for i in range(count)}
        for f in as_completed(futures):
            i = futures[f]
            out[str(i)] = f.result()
            if control is not None and out[str(i)] != control[str(i)]:
                for x in futures:
                    x.cancel()
                a, b = next((a, b) for a, b in zip(control[str(i)], out[str(i)]) if a != b)
                return out, (i, f"control {a[:300]}, mutant {b[:300]}", time.monotonic() - t0)
    return out, None


# --- phase L4: the daemon, stopped by the first batch the control passed and the mutant did not

def classify(o, expected, data):
    """(outcome, level, detail) of a generated batch: ok, mismatch (L4, or meta when only metamorphic variants differ
    whose originals pass), or the failure (takt: L2, MosaicL: L3, not run: L4)."""
    if o.kind != "ok":
        level = {"takt_reject": "L2", "takt_crash": "L2", "mosaicl": "L3", "not_run": "L4"}.get(o.kind, "L4")
        return o.kind, level, (o.message or "")[:300]
    diffs = B.differences(expected, o.values)
    if not diffs:
        return "ok", None, ""
    batch = B.Batch.from_json(data)
    cases = sorted({batch.locate(i)[0] for i in diffs})
    variants = {v: orig for v, orig, _, _ in data.get("metamorphic", [])}
    l4 = [c for c in cases if c not in variants or variants[c] in cases]
    detail = f"cases {cases}" + (f", variants {[c for c in cases if c in variants]}" if variants else "")
    i = diffs[0]
    detail += f"; obs[{i}] {batch.locate(i)}: expected {expected[i]} got {o.values[i]}"
    return "mismatch", ("L4" if l4 else "meta"), detail


class MutantDaemon(Daemon):
    def __init__(self, *a, control=None, **kw):
        super().__init__(*a, **kw)
        self.control = control          # idx -> outcome of the control (None: this is the control)
        self.kill = None
        self.first_start = None

    def execute(self, row, worker):
        if row["kind"] == "gen" and self.first_start is None:
            self.first_start = time.time()
        return super().execute(row, worker)

    def handle(self, row, o):
        if row["kind"] != "gen" or o.kind == "infra" or (o.kind == "not_run" and row["attempts"] < 2):
            return super().handle(row, o)
        expected = self.expectation(row, o)
        outcome, level, detail = classify(o, expected, json.loads(row["data"]))
        compared = sum(1 for e in expected if e is not None)
        self.store.finish(row["id"], "done" if outcome in ("ok", "mismatch") else "failed", outcome, o.phase,
                          detail, o.timings, compared)
        if outcome == "ok":
            self.store.tx("UPDATE batches SET data=NULL, expected=NULL WHERE id=?", row["id"])
        self.done_gen += 1
        self.since_calib += 1
        self.cleanup(WORK / str(self.run_id) / str(row["id"]))
        if self.control is None or outcome == "ok" or self.kill:
            return
        if self.control.get(row["idx"]) != "ok":
            self.log(f"batch idx {row['idx']}: {outcome}, but the control did not pass it either: not counted")
            return
        seconds = time.time() - (self.first_start or time.time())
        self.kill = {"level": level, "seconds": round(seconds, 1), "batches": self.done_gen, "idx": row["idx"],
                     "outcome": outcome, "detail": detail}
        self.log(f"killed at {level} after {seconds:.0f} s ({self.done_gen} batches): {outcome} {detail[:200]}")
        self.stop.set()


def l4_control(store, run_id):
    return {r["idx"]: r["outcome"] for r in store.q("SELECT idx, outcome FROM batches WHERE run_id=? AND kind='gen' "
                                                   "AND state IN ('done','failed')", run_id)}


# --- campaign

def new_campaign(store, config):
    return store.tx("INSERT INTO mutation_campaigns(started, config) VALUES (?, ?)", time.time(), json.dumps(config))


def record(store, campaign, mutant, phase, killed, level=None, seconds=None, batches=None, detail="", run_id=None):
    store.tx("INSERT OR REPLACE INTO mutation(campaign, mutant, phase, killed, level, seconds, batches, detail, run_id,"
             " time) VALUES (?,?,?,?,?,?,?,?,?,?)", campaign, mutant, phase, int(killed), level, seconds, batches,
             detail[:2000], run_id, time.time())


def done_phases(store, campaign, mutant):
    return {r["phase"] for r in store.q("SELECT phase FROM mutation WHERE campaign=? AND mutant=?", campaign, mutant)}


def measure(ids=None, campaign=None, seed=20261217, l4_batches=100, l1_batches_n=15, cases=40, workers=None,
            l1_workers=6, metamorphic=0.25, pool=1, log=print, static_batches=0, dress=0.0):
    store = Store(STORE)
    man = update_manifest()
    ids = list(ids or [m.id for m in MUTANTS])
    tree, builds = build_all(ids, log)
    if campaign is None:
        config = {"seed": seed, "l4_batches": l4_batches, "l1_batches": l1_batches_n, "cases": cases, "steps": 3,
                  "metamorphic": metamorphic, "pool": pool, "generator": B.GENERATOR_VERSION, "tree": tree,
                  "control_takt": builds[CONTROL]["takt"], "control_sha256": builds[CONTROL]["sha256"],
                  "workers": workers, "static_batches": static_batches, "dress": dress}
        campaign = new_campaign(store, config)
        log(f"campaign {campaign}: {json.dumps(config)}")
    config = json.loads(store.one("SELECT config FROM mutation_campaigns WHERE id=?", campaign)["config"])
    if config["tree"] != tree:
        raise SystemExit(f"campaign {campaign} measured compiler tree {config['tree'][:12]}, HEAD has {tree[:12]}")
    seed, cases, workers = config["seed"], config["cases"], workers or config["workers"]
    for i, b in builds.items():
        if i != CONTROL and "xunit" not in done_phases(store, campaign, i):
            x = b.get("xunit")
            killed = b["build"] == "ok" and x is not None and x["failed"] != 0
            record(store, campaign, i, "xunit", killed, "xunit", b.get("xunit_s"), None,
                   json.dumps({"build": b["build"], **(x or {}), "failing": b.get("xunit_failing", [])}))

    control_takt = builds[CONTROL]["takt"]
    n = config.get("static_batches", 0)
    todo = [i for i in ids if n and "static" not in done_phases(store, campaign, i) and builds[i]["build"] == "ok"]
    if todo:
        key = f"mutation_control_{campaign}_static"
        control = store.meta(key)
        if control is None:
            control, _ = static_verdicts(control_takt, seed, n, 3)
            store.set_meta(key, control)
            log(f"static: control checked {n} batches")
        for i in todo:
            _, kill = static_verdicts(builds[i]["takt"], seed, n, 3, control)
            if kill:
                record(store, campaign, i, "static", True, "static", round(kill[2], 1), kill[0] + 1, f"batch {kill[0]}: {kill[1]}")
            else:
                record(store, campaign, i, "static", False, batches=n)
            masked(log, i)(f"{i} static: survived" if not kill else f"killed static after {kill[2]:.0f} s, batch {kill[0]}: {kill[1]}"
                           if shown(i) != i else f"{i} static: killed after {kill[2]:.0f} s, batch {kill[0]}: {kill[1]}")
    for mode in ("invalid", "exploratory"):
        phase = f"l1-{mode}"
        todo = [i for i in ids if config["l1_batches"] and phase not in done_phases(store, campaign, i)
                and builds[i]["build"] == "ok"]
        if not todo:
            continue
        batches = l1_batches(mode, seed, config["l1_batches"], cases)
        key = f"mutation_control_{campaign}_{phase}"
        control = store.meta(key)
        if control is None:
            control, _ = l1_verdicts(control_takt, batches, l1_workers)
            control = {str(k): v for k, v in control.items()}
            store.set_meta(key, control)
            log(f"{phase}: control checked {len(batches)} batches")
        for i in todo:
            def stop_at(index, v, control=control):
                return l1_difference(control[str(index)], v)
            _, kill = l1_verdicts(builds[i]["takt"], batches, l1_workers, stop_at)
            if kill:
                index, detail, seconds = kill
                record(store, campaign, i, phase, True, phase, round(seconds, 1), index + 1, f"batch {index}: {detail}")
            else:
                record(store, campaign, i, phase, False, batches=len(batches))
            log(f"{shown(i)} {phase}: " + (f"killed after {kill[2]:.0f} s, batch {kill[0]}: {kill[1]}" if kill else "survived"))

    if not config["l4_batches"]:                        # a campaign of constructs decided during compilation
        return campaign
    workers = workers or store.meta("bench", {}).get("chosen", 4)
    key = f"mutation_control_{campaign}_l4"
    control_run = store.meta(key)
    if control_run is None:
        log(f"l4: control, {config['l4_batches']} batches")
        d = MutantDaemon(workers, takt=control_takt, seed=seed, cases=cases, steps=3, max_batches=config["l4_batches"],
                         metamorphic=config["metamorphic"], log=log, store=store, pool=config.get("pool", 1), dress=config.get("dress", 0.0))
        tag(store, d.run_id, CONTROL, campaign)
        d.run()
        control_run = d.run_id
        if finished(store, control_run) < config["l4_batches"]:
            log(f"l4 control: only {finished(store, control_run)} batches ran; campaign interrupted")
            return campaign
        store.set_meta(key, control_run)
    control = l4_control(store, control_run)
    bad = sorted(k for k, v in control.items() if v != "ok")
    log(f"l4 control (run {control_run}): {len(control)} batches, not passed: {bad}")
    for i in ids:
        if "l4" in done_phases(store, campaign, i) or builds[i]["build"] != "ok":
            continue
        if Path(HOME / "STOP").exists():
            log("STOP file: campaign interrupted, resume with --campaign")
            return campaign
        d = MutantDaemon(workers, takt=builds[i]["takt"], seed=seed, cases=cases, steps=3,
                         max_batches=config["l4_batches"], metamorphic=config["metamorphic"], log=masked(log, i),
                         store=store, control=control, pool=config.get("pool", 1), dress=config.get("dress", 0.0))
        tag(store, d.run_id, i, campaign)
        d.run()
        if Path(HOME / "STOP").exists() and not d.kill:
            log("STOP file: campaign interrupted, resume with --campaign")
            return campaign
        k = d.kill
        if k:
            record(store, campaign, i, "l4", True, k["level"], k["seconds"], k["batches"],
                   f"idx {k['idx']} {k['outcome']}: {k['detail']}", d.run_id)
        else:
            n = finished(store, d.run_id)
            if n < config["l4_batches"]:                # the daemon gave up (infrastructure): not a survivor
                log(f"{shown(i)} l4: only {n} of {config['l4_batches']} batches ran; campaign interrupted, resume with "
                    f"--campaign {campaign}")
                return campaign
            record(store, campaign, i, "l4", False, batches=n, run_id=d.run_id)
        log(f"{shown(i)} l4: " + (f"killed at {k['level']} after {k['seconds']} s" if k else "survived"))
    return campaign


def finished(store, run_id):
    return store.one("SELECT COUNT(*) n FROM batches WHERE run_id=? AND kind='gen' AND state IN ('done','failed')",
                     run_id)["n"]


def tag(store, run_id, mutant, campaign):
    cfg = json.loads(store.run(run_id)["config"])
    cfg.update({"mutant": mutant, "campaign": campaign})
    store.tx("UPDATE runs SET config=? WHERE id=?", json.dumps(cfg), run_id)


# --- report (ch. 9.3)

def report(campaign=None, show_validation=False, log=print):
    store = Store(STORE)
    c = (store.one("SELECT * FROM mutation_campaigns WHERE id=?", campaign) if campaign
         else store.one("SELECT * FROM mutation_campaigns ORDER BY id DESC LIMIT 1"))
    if not c:
        log("no mutation campaign in the store")
        return
    cid, config = c["id"], json.loads(c["config"])
    man = load_manifest()["mutants"]
    rows = {}
    for r in store.q("SELECT * FROM mutation WHERE campaign=?", cid):
        rows.setdefault(r["mutant"], {})[r["phase"]] = r
    log(f"mutation campaign {cid}, {time.strftime('%Y-%m-%d %H:%M', time.localtime(c['started']))}: seed {config['seed']}, "
        f"L4 budget {config['l4_batches']} batches x {config['cases']} cases (metamorphic share {config['metamorphic']}), "
        f"static {config.get('static_batches', 0)} batches, L1 {config['l1_batches']} Invalid + {config['l1_batches']} Exploratory batches, generator {config['generator']}, "
        f"compiler tree {config['tree'][:12]}")
    log("L0 does not use the compiler and cannot kill a compiler mutant. Time to kill: seconds from the first batch of "
        "the phase; 'fuzzer' is the fastest of its phases.")

    def summary(ids):
        meas = [i for i in ids if {"l4", "static"} & set(rows.get(i, {})) and not man[i].get("equivalent")]
        out = {"mutants": len(ids), "measured": len(meas),
               "equivalent": sum(1 for i in ids if man[i].get("equivalent"))}
        fuzz_times = []
        for p in PHASES:
            k = [rows[i][p] for i in meas if p in rows[i] and rows[i][p]["killed"]]
            out[p] = (len(k), statistics.median(r["seconds"] for r in k) if k else None)
        levels = {}
        both = only_fuzz = only_x = neither = 0
        for i in meas:
            killed = [rows[i][p] for p in PHASES if p in rows[i] and rows[i][p]["killed"]]
            for r in killed:
                levels[r["level"]] = levels.get(r["level"], 0) + 1
            if killed:
                fuzz_times.append(min(r["seconds"] for r in killed))
            x = bool(rows[i].get("xunit") and rows[i]["xunit"]["killed"])
            both += bool(killed) and x
            only_fuzz += bool(killed) and not x
            only_x += (not killed) and x
            neither += (not killed) and not x
        out["fuzzer"] = (len(fuzz_times), statistics.median(fuzz_times) if fuzz_times else None)
        out["levels"] = levels
        out["xunit"] = {"both": both, "only_fuzzer": only_fuzz, "only_xunit": only_x, "neither": neither}
        return out

    def fmt(n, t, total):
        score = f"{n}/{total}" + (f" = {100 * n / total:.0f} %" if total else "")
        return score + (f", median {t:.0f} s" if t is not None else "")

    for s in ("H", "S"):
        for part in ("tuning", "validation"):
            ids = sorted(i for i, m in man.items() if m["set"] == s and m["part"] == part and i in BY_ID)
            if not ids:
                continue
            r = summary(ids)
            total = r["measured"]
            log(f"set {s}, {part}: {r['mutants']} mutants, {total} measured, {r['equivalent']} equivalent")
            log(f"  score (fuzzer): {fmt(*r['fuzzer'], total)}")
            for p in PHASES:
                log(f"    {p:15} {fmt(*r[p], total)}")
            log(f"  kills by level: " + (", ".join(f"{k} {v}" for k, v in sorted(r['levels'].items())) or "none"))
            log(f"  against xUnit: both {r['xunit']['both']}, only the fuzzer {r['xunit']['only_fuzzer']}, "
                f"only xUnit {r['xunit']['only_xunit']}, neither {r['xunit']['neither']}")
            if part == "validation" and not show_validation:
                continue
            if part == "validation":
                log("  INSPECTED: the validation mutants below were looked at; move them to tuning (ch. 9.1)")
            for i in ids:
                ph = rows.get(i, {})
                cells = []
                for p in ("xunit",) + PHASES:
                    r_ = ph.get(p)
                    if r_ is None:
                        cells.append(f"{p} -")
                    elif r_["killed"]:
                        cells.append(f"{p} KILLED" + (f" {r_['level']} {r_['seconds']:.0f} s" if p != "xunit" else ""))
                    else:
                        cells.append(f"{p} survived")
                eq = f"  EQUIVALENT: {man[i]['equivalent']}" if man[i].get("equivalent") else ""
                log(f"    {i:20} " + "; ".join(cells) + eq)
                for p in PHASES:
                    if ph.get(p) is not None and ph[p]["killed"]:
                        log(f"      {p}: {ph[p]['detail'][:160]}")
    return cid


def main(a, log=print):
    if a.action == "build":
        update_manifest()
        tree, res = build_all(a.ids or [m.id for m in MUTANTS], log, tests=not a.no_tests)
        bad = [i for i, r in res.items() if r["build"] != "ok"]
        log(f"compiler tree {tree[:12]}: {len(res)} builds in {ROOT / tree[:12]}" + (f", failed: {bad}" if bad else ""))
        return 1 if bad else 0
    if a.action == "measure":
        measure(a.ids, a.campaign, a.seed, a.l4_batches, a.l1_batches, a.cases, a.workers, metamorphic=a.metamorphic,
                pool=a.pool, log=log, static_batches=a.static_batches, dress=a.dress)
        report(None if a.campaign is None else a.campaign, log=print)
        return 0
    report(a.campaign, a.show_validation, log=print)
    return 0
