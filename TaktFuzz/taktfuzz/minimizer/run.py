"""Oracles of the minimization and `python -m taktfuzz minimize findings/<id>`.

The finding keeps its group (ch. 11.1) while it shrinks:
- mismatch, interaction, known_changed: a compared value of the same kind (I, F, D, S) still differs on F2. The
  candidates of a round run together, each as its own case of one batch (40 per batch, batches in parallel); a batch
  that fails as a whole is split in halves;
- takt_reject: `takt build` rejects with codes from the original set; takt_crash: `takt build` still crashes;
- mosaicl, not_run: the whole pipeline ends with the same outcome (one candidate per run).
The last step runs the minimal case alone. The result goes to findings/<id>/minimized/ and to the table `minimized`.
"""
import itertools
import json
import shutil
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

from .. import batch as B
from ..ast import scalars as A
from ..daemon.run import STORE, WORK, git_rev
from ..runners import mosaic as M
from ..store.db import Store
from . import core

PER_BATCH = 40
VALUE_KINDS = ("mismatch", "interaction", "known_changed")


def kind_at(batch, index):
    base = 0
    for k in B.KINDS:
        if index < base + batch.count[k]:
            return k
        base += batch.count[k]
    return "I"                      # skew


def codes_of(message):
    return set(message.split("\n", 1)[0].split()) if message else set()


class Oracle:
    def __init__(self, kind, takt, workdir, workers=4, codes=None, log=print):
        self.kind, self.takt, self.workdir, self.workers, self.log = kind, Path(takt), Path(workdir), workers, log
        self.codes = codes or set()
        self.optimizations = []             # the finding's run config (O13); set by minimize_finding
        self.dress = None                   # the dressing of the batch of the finding
        self.value_kinds = None             # kinds of the differing values, set by the first (reproducing) call
        self.counter = itertools.count()
        self.runs = 0

    def task(self):
        return self.workdir / str(next(self.counter))

    def __call__(self, cases):
        if self.kind.startswith("L1-"):
            with ThreadPoolExecutor(self.workers) as pool:
                return list(pool.map(self.l1, cases))
        if self.kind in VALUE_KINDS:
            chunks = [cases[i:i + PER_BATCH] for i in range(0, len(cases), PER_BATCH)]
            with ThreadPoolExecutor(self.workers) as pool:
                parts = list(pool.map(self.values, chunks))
            return [r for p in parts for r in p]
        with ThreadPoolExecutor(self.workers) as pool:
            return list(pool.map(self.single, cases))

    # values on F2: several candidates in one batch
    def values(self, cases):
        steps = len(cases[0].steps)
        batch = B.Batch(cases, steps, self.dress)
        task = self.task()
        self.runs += 1
        o = M.compile_and_run(self.takt, batch.program(), task, steps, batch.reads(), optimizations=self.optimizations)
        shutil.rmtree(task, ignore_errors=True)
        if o.kind != "ok":
            if len(cases) == 1:
                return [False]
            half = len(cases) // 2
            return self.values(cases[:half]) + self.values(cases[half:])
        hit = [set() for _ in cases]
        for i in B.differences(batch.given(o.values), o.values):
            hit[batch.locate(i)[0]].add(kind_at(batch, i))
        if self.value_kinds is None:
            self.value_kinds = set().union(*hit)
        return [bool(h & self.value_kinds) for h in hit]

    # L1 (Invalid, Exploratory): the same group of `takt check` with the same verdict of the model
    def l1(self, case):
        from .. import l1
        from ..generator.invalid import model_verdict
        self.runs += 1
        per, stray, crash = l1.check_all(self.takt, [case], "min")
        if crash:
            return self.kind == "L1-takt_crash"
        codes = per.get(0, [])
        return l1.group(self.mode, l1.classify(model_verdict(case), codes), model_verdict(case), codes) == self.group

    # one candidate: takt only, or the whole pipeline
    def single(self, case):
        batch = B.Batch([case], len(case.steps), self.dress)
        task = self.task()
        task.mkdir(parents=True, exist_ok=True)
        self.runs += 1
        try:
            if self.kind in ("takt_reject", "takt_crash"):
                src, defines = M.write_source(task, batch.program())
                o = M.takt_build(self.takt, src, task, "batch", optimizations=self.optimizations, defines=defines) or M.Outcome("ok")
            else:
                o = M.compile_and_run(self.takt, batch.program(), task, batch.steps, batch.reads(),
                                      optimizations=self.optimizations)
        except M.PhaseTimeout:
            o = M.Outcome("takt_crash", "timeout")
        finally:
            shutil.rmtree(task, ignore_errors=True)
        if o.kind != self.kind:
            return False
        if self.kind == "takt_reject":
            got = codes_of(o.message)
            return bool(got) and got <= self.codes
        return True


def load(finding_dir):
    d = Path(finding_dir)
    meta = json.loads((d / "finding.json").read_text(encoding="utf-8"))
    data = json.loads((d / "batch.json").read_text(encoding="utf-8"))
    expected = json.loads((d / "expected.json").read_text(encoding="utf-8")) if (d / "expected.json").exists() else None
    observed = json.loads((d / "observed.json").read_text(encoding="utf-8")) if (d / "observed.json").exists() else None
    return meta, data, expected, observed


def first_case(meta, data, expected, observed):
    """The case to minimize: the only one, or the first one with a difference."""
    batch = B.Batch.from_json(data)
    if len(batch.cases) == 1 or observed is None:
        return batch.cases[0]
    diffs = B.differences(expected, observed)
    return batch.cases[batch.locate(diffs[0])[0]] if diffs else batch.cases[0]


def minimize_finding(finding_dir, takt=None, workers=4, log=print, store=None):
    d = Path(finding_dir)
    meta, data, expected, observed = load(d)
    kind = meta["kind"].replace("-batch", "")          # mismatch-batch: the first differing case
    takt = Path(takt or meta["takt"])
    case = first_case(meta, data, expected, observed)
    work = WORK / "minimize" / f"{d.name}-{time.strftime('%Y%m%d-%H%M%S')}"
    oracle = Oracle(kind, takt, work, workers, codes_of(meta.get("message", "")), log)
    oracle.optimizations = (meta.get("config") or {}).get("optimizations") or []
    oracle.dress = data.get("dress")
    accept = None
    if kind.startswith("L1-"):
        from ..generator.invalid import model_verdict
        verdict = model_verdict(case)
        oracle.mode, oracle.group = meta["mode"], meta["group"]

        def accept(c):
            if model_verdict(c) != verdict:
                return None
            try:
                return B.Batch([c], len(c.steps)).program()
            except Exception:
                return None
    t0 = time.monotonic()
    log(f"minimizing {d.name} ({kind}) with {takt}: size {core.size(case):.0f}, {core.statements(case)} statements")
    if accept is None and not core.valid(case):
        log("the stored case is not valid for the current model (rules or interpreter changed): nothing to do")
        return None
    if not oracle([case])[0]:
        log("the finding does not reproduce with this compiler")
        return None
    small, stats = core.minimize(case, oracle, chunk=PER_BATCH * workers, log=log, accept=accept)
    confirmed = oracle([small])[0]
    stats.update({"kind": kind, "confirmed_alone": confirmed, "oracle_runs": oracle.runs,
                  "seconds": round(time.monotonic() - t0, 1), "takt": str(takt), "takt_sha256": M.sha256(takt),
                  "taktfuzz": git_rev(), "value_kinds": sorted(oracle.value_kinds or []),
                  "time": time.strftime("%Y-%m-%d %H:%M:%S")})
    out = d / "minimized"
    out.mkdir(exist_ok=True)
    batch = B.Batch([small], len(small.steps), oracle.dress)
    (out / "batch.takt").write_text(batch.program(), encoding="utf-8-sig", newline="")
    (out / "batch.json").write_text(json.dumps(batch.to_json()), encoding="utf-8")
    if accept is None:
        (out / "expected.json").write_text(json.dumps(batch.expected()), encoding="utf-8")
    (out / "minimize.json").write_text(json.dumps(stats, indent=1), encoding="utf-8")
    s = store or Store(STORE)
    s.add_minimized(str(d), kind, stats)
    shutil.rmtree(work, ignore_errors=True)
    log(f"minimized: size {stats['size_before']:.0f} -> {stats['size_after']:.0f}, statements "
        f"{stats['statements_before']} -> {stats['statements_after']}, {stats['rounds']} rounds, "
        f"{stats['oracle_runs']} runs, {stats['seconds']} s, confirmed alone: {confirmed}; {out}")
    log(batch.program())
    return small, stats


__all__ = ["minimize_finding", "Oracle", "A"]
