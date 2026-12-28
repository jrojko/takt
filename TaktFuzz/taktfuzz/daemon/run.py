"""Unattended daemon: generate batches, run them on a pool of F2 simulators, bisect failures, confirm differences,
write findings with replay bundles, recover after a restart (ch. 7.3, 11.3).

State lives in store/taktfuzz.db. Work directories: work/<run>/<batch>/. Findings: findings/<run>-<batch>-<kind>/.
Stop: Ctrl+C or the file TaktFuzz/STOP; running batches finish (bounded by the phase limits), then the daemon exits.
"""
import json
import os
import shutil
import signal
import subprocess
import threading
import time
from concurrent.futures import FIRST_COMPLETED, ThreadPoolExecutor, wait
from pathlib import Path

from .. import batch as B
from .. import dress as dressing
from .. import known as K
from ..coverage.core import Coverage
from ..runners import mosaic as M
from ..store.db import Store

HOME = Path(__file__).resolve().parents[2]                  # TaktFuzz/
STORE = HOME / "store" / "taktfuzz.db"
WORK = HOME / "work"
WORK.mkdir(exist_ok=True)                                    # ignored by Git, missing in a fresh checkout
FINDINGS = HOME / "findings"
CALIBRATION = HOME / "corpus" / "calibration"
STOP_FILE = HOME / "STOP"

PRIORITY = ["calib", "confirm", "bisect", "known", "gen"]   # order of the queue
INFRA_RETRIES = 2                                           # the same batch, before it is bisected
INFRA_PAUSE_AFTER = 3                                       # consecutive infrastructure failures of different batches
INFRA_GIVE_UP = 10                                          # failed calibrations in a row: the daemon stops


def git_rev():
    try:
        rev = subprocess.run(["git", "rev-parse", "--short", "HEAD"], cwd=HOME, capture_output=True, text=True).stdout.strip()
        dirty = subprocess.run(["git", "status", "--porcelain", "--", "taktfuzz"], cwd=HOME, capture_output=True,
                               text=True).stdout.strip()
        return rev + ("+dirty" if dirty else "")
    except OSError:
        return "?"


def mosaic_version():
    exe = M.MOSAIC / "MosaicL.exe"
    try:
        st = exe.stat()
        return f"{M.MOSAIC} MosaicL.exe {st.st_size} B {time.strftime('%Y-%m-%d', time.localtime(st.st_mtime))}"
    except OSError:
        return str(M.MOSAIC)


def processes():
    """Running simulators and compilers: all on this computer, and those started from TaktFuzz/work."""
    ps = ("Get-CimInstance Win32_Process -Filter \"Name='Tecomat.exe' or Name='MosaicL.exe' or Name='takt.exe'\" | "
          "ForEach-Object { $_.Name + '|' + $_.CommandLine }")
    out = subprocess.run(["powershell", "-NoProfile", "-Command", ps], capture_output=True, text=True, errors="replace",
                         creationflags=M.NO_WINDOW).stdout
    counts = {}
    for line in out.splitlines():
        name, _, cmd = line.partition("|")
        key = name.lower()
        counts[key] = counts.get(key, 0) + 1
        if str(WORK).lower() in cmd.lower():
            counts[key + " (taktfuzz)"] = counts.get(key + " (taktfuzz)", 0) + 1
    return counts


def dir_size(path):
    total = 0
    for root, _, files in os.walk(path):
        for f in files:
            try:
                total += os.path.getsize(os.path.join(root, f))
            except OSError:
                pass
    return total


# --- calibration: stored takt output with expected values; the compiler under test is not used

def calibration_sets():
    return sorted(p for p in CALIBRATION.glob("*") if (p / "calibration.json").exists())


def load_calibration(path):
    meta = json.loads((path / "calibration.json").read_text(encoding="utf-8"))
    meta["dir"] = str(path)
    return meta


class Daemon:
    def __init__(self, workers, takt=None, run_id=None, seed=None, cases=40, steps=3, hours=None, max_batches=None,
                 calib_every=50, keep_work=False, kinds=("gen",), log=print, store=None, metamorphic=0.0, pool=1,
                 optimizations=(), dress=0.0):
        self.store = store or Store(STORE)
        self.log = log
        self.workers = workers
        self.hours, self.max_batches = hours, max_batches
        self.calib_every = calib_every
        self.keep_work = keep_work
        self.stop = threading.Event()
        self.pids = set()
        self.kinds = kinds
        if run_id is None:
            takt = Path(takt or M.DEFAULT_TAKT).resolve()
            config = {"cases": cases, "steps": steps, "workers": workers, "generator": B.GENERATOR_VERSION,
                      "mosaic": mosaic_version(), "calib_every": calib_every, "metamorphic": metamorphic,
                      "pool": pool, "optimizations": list(optimizations), "dress": dress}
            seed = seed if seed is not None else int.from_bytes(os.urandom(4), "little")
            run_id = self.store.new_run(seed, config, takt, M.sha256(takt), git_rev())
            self.log(f"run {run_id}: seed {seed}, takt {takt}, {workers} workers, optimizations "
                     f"{','.join(optimizations) or 'none'}")
        else:
            back = self.store.requeue_running(run_id)
            self.log(f"run {run_id} resumed, {back} unfinished batches back in the queue")
        self.run_id = run_id
        r = self.store.run(run_id)
        self.config = json.loads(r["config"])
        self.takt = Path(r["takt"])
        if M.sha256(self.takt) != r["takt_sha"]:
            self.log(f"WARNING: {self.takt} changed since the run started (SHA-256 differs)")
        from ..transformations import core as T
        self.transforms = T.ready_for_l4(self.store) if self.config.get("metamorphic") else []
        if self.config.get("metamorphic"):
            self.log("metamorphic variants on L4: " + (", ".join(t.key for t in self.transforms) or
                                                      "none ready (python -m taktfuzz metamorphic)"))
        self.targeting = None
        if (self.config.get("pool") or 1) > 1:              # ch. 8.3; the state survives a restart in meta
            from ..coverage.targets import Targeting
            saved = self.store.meta(f"targeting_{run_id}")
            self.targeting = Targeting.from_json(saved) if saved else Targeting(self.config["pool"])
            self.log(f"targeting: pool {self.targeting.pool} x cases, {len(self.targeting.seen)} features seen")
        self.infra_streak = 0
        self.infra_batches = set()
        self.paused = False
        self.calib_failures = 0
        self.since_calib = 0
        self.done_gen = 0

    # --- queue

    def generate(self):
        idx = self.store.take_index(self.run_id)
        seed = B.batch_seed(self.store.run(self.run_id)["seed"], idx)
        batch = B.generate(seed, cases=self.config["cases"], steps=self.config["steps"], targeting=self.targeting)
        if self.targeting is not None:
            self.store.set_meta(f"targeting_{self.run_id}", self.targeting.to_json())
        plain, known = K.split(batch)
        first = None
        for i, ids in known:                    # a known platform problem: alone, so it cannot stop the others
            sub = batch.sub([i])
            first = first or self.store.enqueue(self.run_id, "known", sub.to_json() | {"known": ids, "case": i},
                                                sub.expected(), 1, sub.statements(), seed=seed, idx=idx)
        if not plain:
            return first
        batch = batch.sub(plain) if known else batch
        batch, variants = self.metamorphic(batch, seed)
        cov = Coverage()
        self.dress(batch, seed)
        expected = batch.expected(cov)
        cov.merge(B.structural(batch))
        self.store.add_coverage(self.run_id, cov)
        data = batch.to_json() | ({"metamorphic": variants} if variants else {})
        return self.store.enqueue(self.run_id, "gen", data, expected, len(batch.cases), batch.statements(),
                                  seed=seed, idx=idx)

    def metamorphic(self, batch, seed):
        """Replace the last cases of the batch by transformed variants of the first ones (ch. 5.1, only
        transformations ready for L4). The interpreter expects the same snapshots from a variant as from its original,
        so a variant that differs on F2 while its original passes points at the compiler. [[variant, original, key,
        applications]] for the batch data."""
        share = self.config.get("metamorphic") or 0
        if not share or not self.transforms:
            return batch, []
        import random
        rng = random.Random(seed ^ 0x5EED)
        cases = list(batch.cases)
        out = []
        for j in range(int(len(cases) * share / 2)):
            orig, slot = j, len(cases) - 1 - j
            t = rng.choice(self.transforms)
            v, k = t.transform(cases[orig], rng, times=rng.randint(1, 3))
            if k and not K.issues_of(v):
                cases[slot] = v
                out.append([slot, orig, t.key, k])
        return (B.Batch(cases, batch.steps) if out else batch), out

    def dress(self, batch, seed):
        """A share of the batches is written with the constructs that disappear during compilation (dress/): the same
        expected values. The features of the dressing are observed when the batch passes."""
        import random
        rng = random.Random(seed ^ 0xD2E55)
        if rng.random() < (self.config.get("dress") or 0):
            batch.dress = [seed, list(dressing.KINDS)]

    def enqueue_calibration(self):
        sets = calibration_sets()
        if not sets:
            self.log("no calibration set in corpus/calibration (python -m taktfuzz make-calibration)")
            return None
        meta = load_calibration(sets[0])
        return self.store.enqueue(self.run_id, "calib", {"calibration": meta["dir"]}, meta["expected"], meta["cases"], 0)

    def enqueue_part(self, parent, batch, indices, kind):
        sub = batch.sub(indices)
        return self.store.enqueue(self.run_id, kind, sub.to_json() | {"origin": [parent["id"], list(indices)]},
                                  sub.expected(), len(sub.cases), sub.statements(), parent=parent["id"])

    def next_batch(self):
        if self.paused:
            return self.store.next_queued(self.run_id, ["calib"])
        r = self.store.next_queued(self.run_id, [k for k in PRIORITY if k != "gen"])
        if r:
            return r
        if self.since_calib >= self.calib_every:
            self.since_calib = 0
            if self.enqueue_calibration():
                return self.store.next_queued(self.run_id, ["calib"])
        if self.max_batches is not None and self.done_gen + self.running_gen() >= self.max_batches:
            return None
        r = self.store.next_queued(self.run_id, list(self.kinds))
        if r:
            return r
        if "gen" in self.kinds:
            return self.store.batch(self.generate())
        return None

    def running_gen(self):
        return sum(1 for f, b in self.inflight.items() if b["kind"] == "gen")

    # --- one batch in a worker thread

    def execute(self, row, worker):
        task = WORK / str(self.run_id) / str(row["id"])
        if task.exists():
            shutil.rmtree(task, ignore_errors=True)
        data = json.loads(row["data"])
        if row["kind"] == "calib":
            src = Path(data["calibration"])
            meta = load_calibration(src)
            task.mkdir(parents=True, exist_ok=True)
            for f in meta["sources"]:
                shutil.copyfile(src / f, task / f)
            return M.compile_and_run(None, None, task, meta["steps"], len(meta["expected"]), pids=self.pids,
                                     sources=meta["sources"])
        batch = B.Batch.from_json(data)
        return M.compile_and_run(self.takt, batch.program(), task, batch.steps, batch.reads(), pids=self.pids,
                                 optimizations=self.config.get("optimizations"))

    # --- results in the main thread

    @staticmethod
    def expectation(row, o):
        """The expected values of a finished run; those of a cyclic batch follow from its observed clock."""
        data = json.loads(row["data"])
        if o.kind == "ok" and "cases" in data:
            batch = B.Batch.from_json(data)
            if batch.cyclic:
                return batch.given(o.values)
        return json.loads(row["expected"])

    def handle(self, row, o):
        kind = row["kind"]
        expected = self.expectation(row, o)
        task = WORK / str(self.run_id) / str(row["id"])
        t = o.timings
        if kind == "gen" and o.optimization is not None:     # O13: which rules the generated program used
            self.store.set_optimization(row["id"], o.optimization)
        if kind == "known" and self.handle_known(row, o, expected, task):
            return
        if o.kind == "ok":
            diffs = B.differences(expected, o.values)
            compared = sum(1 for e in expected if e is not None)
            self.store.finish(row["id"], "done", "mismatch" if diffs else "ok", "", o.message, t, compared, len(diffs))
            self.infra_streak = 0
            self.infra_batches.clear()
            if kind == "calib":
                if diffs:
                    return self.infra_failure(row, f"calibration differs in {len(diffs)} values")
                self.calib_failures = 0
                if self.paused:
                    self.log("calibration passed, pool resumed")
                self.paused = False
                self.cleanup(task)
                return
            batch = B.Batch.from_json(json.loads(row["data"]))
            if not diffs:
                for _, _, key, _ in json.loads(row["data"]).get("metamorphic", []):
                    l4 = self.store.meta("transform_l4", {})
                    l4[key] = l4.get(key, 0) + 1
                    self.store.set_meta("transform_l4", l4)
                cov = Coverage()
                batch.given(o.values, cov)
                if batch.dress:
                    dressing.dress(batch.plain(), *batch.dress, cov=cov.observable)
                self.store.add_coverage(self.run_id, Coverage.from_json({"observable": dict(cov.observable)}), l4=True)
                if kind == "gen":
                    self.done_gen += 1
                    self.since_calib += 1
                if kind == "confirm":
                    self.finding(row, "interaction", o, expected, "difference only together with other cases")
                elif kind == "gen":
                    # a passed batch keeps its seed and generator version; full data only for findings (ch. 11.2)
                    self.store.tx("UPDATE batches SET data=NULL, expected=NULL WHERE id=?", row["id"])
                self.cleanup(task)
                return
            if kind == "confirm" or len(batch.cases) == 1:
                lines = [f"obs[{i}] {batch.locate(i)}: expected {expected[i]} got {o.values[i]}" for i in diffs]
                self.finding(row, "mismatch", o, expected, "\n".join(lines[:50]))
            else:
                cases = sorted({batch.locate(i)[0] for i in diffs})
                for c in cases:
                    self.enqueue_part(row, batch, [c], "confirm")
                meta = [m for m in json.loads(row["data"]).get("metamorphic", []) if m[0] in cases or m[1] in cases]
                note = "".join(f"; case {v} is {key} of case {o_} (x{k})" for v, o_, key, k in meta)
                self.save_bundle(row, "mismatch-batch", o, expected, f"cases {cases} differ; confirming one by one{note}")
            if kind == "gen":
                self.done_gen += 1
                self.since_calib += 1
            return
        if o.kind == "infra":
            return self.infra_failure(row, f"{o.phase}: {o.message}", o)
        # takt_reject, takt_crash, mosaicl, not_run: the program or the compiler
        self.infra_streak = 0
        if o.kind == "not_run" and row["attempts"] < 2:
            self.log(f"batch {row['id']} not_run ({o.phase}), retrying once: {o.message[-200:]}")
            self.store.requeue(row["id"], o.kind, o.message)
            return
        self.store.finish(row["id"], "failed", o.kind, o.phase, o.message, t)
        if kind == "calib":
            return self.infra_failure(row, f"calibration failed: {o.kind} {o.message}")
        if kind == "gen":
            self.done_gen += 1
            self.since_calib += 1
        self.split_or_report(row, o, expected)

    def handle_known(self, row, o, expected, task):
        """A case with a known platform problem (known.py). True when handled here."""
        issues = json.loads(row["data"])["known"]
        if o.kind == "ok":
            diffs = B.differences(expected, o.values)
            if diffs and any("mismatch" in K.ISSUES[i]["expected_outcomes"] for i in issues):
                self.store.finish(row["id"], "done", "known", "", o.message, o.timings)
                self.store.add_known(self.run_id, row["id"], ",".join(issues), "mismatch", "")
                self.cleanup(task)
                return True
            if diffs:
                return False                    # an ordinary difference: confirmed and reported as usual
            compared = sum(1 for e in expected if e is not None)
            self.store.finish(row["id"], "done", "ok", "", o.message, o.timings, compared, 0)
            self.store.add_known(self.run_id, row["id"], ",".join(issues), "ok", "")
            self.finding(row, "known_changed", o, expected,
                         f"known platform problem {', '.join(issues)} did not appear: the target ran the case")
            self.cleanup(task)
            return True
        expected_kinds = {k for i in issues for k in K.ISSUES[i]["expected_outcomes"]} | {"infra"}
        if o.kind not in expected_kinds:
            return False                        # the compiler or MosaicL failed: an ordinary failure
        self.store.finish(row["id"], "done", "known", o.phase, o.message, o.timings)
        self.store.add_known(self.run_id, row["id"], ",".join(issues), o.kind, o.phase)
        self.log(f"batch {row['id']}: known platform problem {', '.join(issues)} ({o.kind}, {o.phase})")
        self.cleanup(task)
        return True

    def split_or_report(self, row, o, expected):
        batch = B.Batch.from_json(json.loads(row["data"]))
        if len(batch.cases) > 1:
            half = len(batch.cases) // 2
            self.enqueue_part(row, batch, range(half), "bisect")
            self.enqueue_part(row, batch, range(half, len(batch.cases)), "bisect")
            self.log(f"batch {row['id']} {o.kind} ({o.phase}): bisecting {len(batch.cases)} cases")
        else:
            self.finding(row, o.kind, o, expected, o.message)

    def infra_failure(self, row, message, o=None):
        self.store.add_infra(self.run_id, row["kind"], f"batch {row['id']}: {message}")
        self.log(f"infrastructure: batch {row['id']} ({row['kind']}): {message[:200]}")
        if row["kind"] == "calib":
            self.store.finish(row["id"], "failed", "infra", o.phase if o else "", message, o.timings if o else {})
            self.calib_failures += 1
            self.paused = True
            if self.calib_failures >= INFRA_GIVE_UP:
                self.log("calibration keeps failing: stopping")
                self.stop.set()
            else:
                time.sleep(min(300, 30 * self.calib_failures))
                self.enqueue_calibration()
            return
        self.infra_streak += 1
        self.infra_batches.add(row["id"])
        if row["attempts"] <= INFRA_RETRIES:
            self.store.requeue(row["id"], "infra", message)
        else:
            self.store.finish(row["id"], "failed", "infra", o.phase if o else "", message, o.timings if o else {})
            self.split_or_report(row, o, json.loads(row["expected"]))
        if len(self.infra_batches) >= INFRA_PAUSE_AFTER and not self.paused:
            self.log("repeated infrastructure failures of different batches: pool paused, calibrating")
            self.paused = True
            self.enqueue_calibration()

    # --- findings and replay bundles (ch. 11.2)

    def save_bundle(self, row, kind, o, expected, message):
        d = FINDINGS / f"{self.run_id}-{row['id']}-{kind}"
        d.mkdir(parents=True, exist_ok=True)
        data = json.loads(row["data"])
        task = WORK / str(self.run_id) / str(row["id"])
        if "cases" in data:
            batch = B.Batch.from_json(data)
            if batch.dress:
                (d / "plain.takt").write_text(batch.plain(), encoding="utf-8-sig", newline="")
            (d / "batch.takt").write_text(batch.program(), encoding="utf-8-sig", newline="")      # a dress may have CR LF
            (d / "batch.json").write_text(json.dumps(data), encoding="utf-8")
            layout = {"steps": batch.steps, "size": batch.size, "reads": batch.reads(), "offsets": batch.offsets,
                      "columns": [[B.path_text(p, "") for p, _ in cols] for cols in batch.columns]}
        else:
            layout = {}
        (d / "expected.json").write_text(json.dumps(expected), encoding="utf-8")
        if o.values is not None:
            (d / "observed.json").write_text(json.dumps(o.values), encoding="utf-8")
        for name in ("build.txt", "mosaicl.out.txt"):
            if (task / name).exists():
                shutil.copyfile(task / name, d / name)
        run = self.store.run(self.run_id)
        meta = {"kind": kind, "run": self.run_id, "batch": row["id"], "batch_kind": row["kind"],
                "parent": row["parent_id"], "seed": row["seed"], "index": row["idx"], "origin": data.get("origin"),
                "outcome": o.kind, "phase": o.phase, "message": message, "timings": o.timings, "layout": layout,
                "not_compared": [i for i, e in enumerate(expected) if e is None],
                "takt": run["takt"], "takt_sha256": run["takt_sha"], "takt_now_sha256": M.sha256(Path(run["takt"])),
                "taktfuzz": run["taktfuzz_rev"], "taktfuzz_now": git_rev(), "generator": B.GENERATOR_VERSION,
                "mosaic": mosaic_version(), "target": "F2 CP-2000 simulator", "config": json.loads(run["config"]),
                "time": time.strftime("%Y-%m-%d %H:%M:%S")}
        (d / "finding.json").write_text(json.dumps(meta, indent=1, ensure_ascii=False), encoding="utf-8")
        return d

    def finding(self, row, kind, o, expected, message):
        d = self.save_bundle(row, kind, o, expected, message)
        grp = f"{kind}:{o.phase}:{(message.split()[0] if message else '')[:40]}"
        self.store.add_finding(self.run_id, row["id"], kind, grp, d, message)
        self.log(f"FINDING {kind} in batch {row['id']}: {d.name}")

    def cleanup(self, task):
        if not self.keep_work:
            shutil.rmtree(task, ignore_errors=True)

    # --- main loop

    def sample(self):
        data = {"processes": processes(), "work_bytes": dir_size(WORK / str(self.run_id)),
                "free_bytes": shutil.disk_usage(HOME).free, "inflight": len(self.inflight), "paused": self.paused}
        self.store.add_sample(self.run_id, data)

    def should_stop(self, t0):
        if STOP_FILE.exists():
            self.log("STOP file found: finishing running batches")
            return True
        if self.hours is not None and time.monotonic() - t0 > self.hours * 3600:
            self.log("time limit reached: finishing running batches")
            return True
        return self.stop.is_set()

    def run(self):
        self.inflight = {}
        if STOP_FILE.exists():
            self.log("removing an old STOP file")
            STOP_FILE.unlink()
        old = signal.signal(signal.SIGINT, lambda *_: (self.log("Ctrl+C: finishing running batches"), self.stop.set()))
        t0 = time.monotonic()
        last_sample = 0
        if "gen" in self.kinds and calibration_sets():
            self.enqueue_calibration()
            self.paused = True                                  # nothing else until the first calibration passes
        free = list(range(self.workers))
        try:
            with ThreadPoolExecutor(self.workers) as pool:
                stopping = False
                while True:
                    if not stopping and self.should_stop(t0):
                        stopping = True
                    while not stopping and free:
                        row = self.next_batch()
                        if row is None:
                            break
                        w = free.pop()
                        self.store.start(row["id"], w)
                        row = self.store.batch(row["id"])
                        self.inflight[pool.submit(self.execute, row, w)] = row
                    if not self.inflight:
                        if stopping or self.next_batch_none():
                            break
                        time.sleep(1)
                        continue
                    done, _ = wait(list(self.inflight), timeout=5, return_when=FIRST_COMPLETED)
                    for f in done:
                        row = self.inflight.pop(f)
                        free.append(row["worker"])
                        try:
                            o = f.result()
                        except Exception as e:                    # a bug in TaktFuzz itself: record, keep going
                            o = M.Outcome("infra", "taktfuzz", f"{type(e).__name__}: {e}")
                        self.handle(row, o)
                    if time.monotonic() - last_sample > 300:
                        last_sample = time.monotonic()
                        self.sample()
        finally:
            signal.signal(signal.SIGINT, old)
            for pid in list(self.pids):
                M.kill_tree(pid)
            self.sample()
            state = "stopped" if (STOP_FILE.exists() or self.stop.is_set()) else "finished"
            self.store.tx("UPDATE runs SET state=?, finished=? WHERE id=?", state, time.time(), self.run_id)
            self.log(f"run {self.run_id} {state}")

    def next_batch_none(self):
        return self.store.next_queued(self.run_id, PRIORITY) is None and (
            self.max_batches is not None and self.done_gen >= self.max_batches or "gen" not in self.kinds)
