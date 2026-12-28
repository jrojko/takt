"""bench, replay, make-calibration and report."""
import json
import shutil
import statistics
import tempfile
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

from .. import batch as B
from .. import known as K
from ..coverage import constructs
from ..rules.scalars import Reject
from ..runners import mosaic as M
from ..store.db import Store
from .run import CALIBRATION, FINDINGS, HOME, STORE, WORK, git_rev, mosaic_version, processes

BENCH_SEED = 777000


# --- bench (ch. 7.1c): throughput for several worker counts, fixed seeds through the whole pipeline

def bench(takt, levels, per_worker=3, cases=40, steps=3, log=print):
    takt = Path(takt or M.DEFAULT_TAKT).resolve()
    store = Store(STORE)
    results = []
    root = WORK / "bench" / time.strftime("%Y%m%d-%H%M%S")
    for n in levels:
        count = max(4, per_worker * n)
        batches = [B.generate(BENCH_SEED + k, cases=cases, steps=steps) for k in range(count)]

        def one(k):
            b = batches[k]
            o = M.compile_and_run(takt, b.program(), root / f"n{n}" / str(k), b.steps, b.reads())
            return o

        t0 = time.monotonic()
        with ThreadPoolExecutor(n) as pool:
            outcomes = list(pool.map(one, range(count)))
        wall = time.monotonic() - t0
        ok = [o for o in outcomes if o.kind == "ok"]
        mism = sum(1 for o, b in zip(outcomes, batches) if o.kind == "ok" and B.differences(b.given(o.values), o.values))
        fails = [f"{o.kind}:{o.phase}" for o in outcomes if o.kind != "ok"]
        for o in outcomes:
            if o.kind != "ok":
                log(f"  workers {n}: {o.kind} {o.phase}: {o.message[:300]}")
        per_hour = len(ok) * 3600 / wall
        phases = {p: round(statistics.median(o.timings[p] for o in ok if p in o.timings), 2)
                  for p in ("takt", "mosaicl", "sim_start", "upload", "run", "read") if any(p in o.timings for o in ok)}
        r = {"workers": n, "batches": count, "ok": len(ok), "failed": fails, "mismatching": mism, "wall_s": round(wall, 1),
             "batches_per_hour": round(per_hour), "cases_per_hour": round(per_hour * cases), "phase_median_s": phases}
        results.append(r)
        log(json.dumps(r))
        shutil.rmtree(root / f"n{n}", ignore_errors=True)
    best = max(r["batches_per_hour"] for r in results)
    def infra_rate(r):          # a rejected or crashed compilation is a finding, not a failure of the infrastructure
        return sum(1 for f in r["failed"] if f.startswith(("infra", "not_run"))) / r["batches"]
    base_fail = min(infra_rate(r) for r in results)
    choice = min((r for r in results if r["batches_per_hour"] >= 0.95 * best
                  and infra_rate(r) <= base_fail + 0.05), key=lambda r: r["workers"])
    record = {"chosen": choice["workers"], "time": time.strftime("%Y-%m-%d %H:%M:%S"), "levels": results,
              "takt": str(takt), "mosaic": mosaic_version(), "cases": cases, "steps": steps,
              "processes_after": processes()}
    store.set_meta("bench", record)
    log(f"chosen workers: {choice['workers']} ({choice['batches_per_hour']} batches/h, best {best})")
    return record


# --- replay a finding only from its bundle (ch. 11.2)

def replay(finding_dir, takt=None, log=print):
    d = Path(finding_dir)
    meta = json.loads((d / "finding.json").read_text(encoding="utf-8"))
    expected = json.loads((d / "expected.json").read_text(encoding="utf-8"))
    text = (d / "batch.takt").read_bytes().decode("utf-8-sig")
    if text.count("\r\n") == text.count("\n"):                     # findings before f16.3 were written with CR LF
        text = text.replace("\r\n", "\n")
    takt = Path(takt or meta["takt"])
    if M.sha256(takt) != meta["takt_sha256"]:
        log(f"note: {takt} differs from the compiler of the finding ({meta['takt_sha256'][:12]})")
    task = Path(tempfile.mkdtemp(prefix="replay-", dir=WORK))
    layout = meta["layout"]
    reads = [tuple(r) for r in layout["reads"]] if "reads" in layout else layout["size"]
    optimizations = (meta.get("config") or {}).get("optimizations") or []
    o = M.compile_and_run(takt, text, task, layout["steps"], reads, optimizations=optimizations)
    log(f"outcome {o.kind} {o.phase} {o.message[:500]}" + (f" (optimizations {','.join(optimizations)})"
                                                            if optimizations else ""))
    if o.kind == "ok":
        if (d / "batch.json").exists():                             # the results of a cyclic case follow the observed clock
            batch = B.Batch.from_json(json.loads((d / "batch.json").read_text(encoding="utf-8")))
            if batch.program() == text:
                try:
                    expected = batch.given(o.values)
                except Reject as e:                                 # an exception of a finding: the stored values hold
                    log(f"the generator now leaves the case out: {e}")
        diffs = B.differences(expected, o.values)
        log(f"{len(diffs)} differences" + (": " + ", ".join(f"obs[{i}] expected {expected[i]} got {o.values[i]}" for i in diffs[:20]) if diffs else ""))
    log(f"work directory: {task}")
    return o


# --- calibration set: takt output of a fixed compiler with values verified on F2

def make_calibration(takt, name="f1-seed20261216", seed=20261216, cases=10, steps=3, log=print):
    takt = Path(takt).resolve()
    batch = B.generate(seed, cases=cases, steps=steps)
    expected = batch.expected()
    task = Path(tempfile.mkdtemp(prefix="calib-", dir=WORK))
    o = M.compile_and_run(takt, batch.program(), task, batch.steps, batch.reads())
    if o.kind != "ok" or B.differences(expected, o.values):
        log(f"calibration candidate failed: {o.kind} {o.phase} {o.message[:500]}")
        return None
    out = CALIBRATION / name
    out.mkdir(parents=True, exist_ok=True)
    sources = (task / "batch.files").read_text().split()
    for f in sources:
        shutil.copyfile(task / f, out / f)
    (out / "batch.takt").write_text(batch.program(), encoding="utf-8-sig")
    meta = {"name": name, "seed": seed, "cases": cases, "steps": steps, "sources": sources, "expected": expected,
            "takt": str(takt), "takt_sha256": M.sha256(takt), "generator": B.GENERATOR_VERSION,
            "taktfuzz": git_rev(), "verified": f"F2 simulator {time.strftime('%Y-%m-%d')}", "mosaic": mosaic_version()}
    (out / "calibration.json").write_text(json.dumps(meta, indent=1), encoding="utf-8")
    shutil.rmtree(task, ignore_errors=True)
    log(f"calibration set written to {out}")
    return out


# --- report

def optimization_report(s, rid, cfg, log=print):
    """O13: which rules of the enabled passes the generated programs used (programs with the rule, applications)."""
    enabled = cfg.get("optimizations") or []
    programs, rules = s.optimization_coverage(rid)
    log(f"optimization rules (O13), passes {','.join(enabled) or 'none'}: {programs} generated programs with a report")
    if not rules:
        return
    width = max(len(r) for r in rules)
    log(f"  {'pass/rule':{width}}  programs  applications")
    for rule, (n, total) in rules.items():
        log(f"  {rule:{width}}  {n:8}  {total:12}")
    unused = [r for r, (n, _) in rules.items() if n == 0]
    if unused:
        log("  never applied: " + ", ".join(unused))


def constructs_report(run_id=None, log=print, full=False, store=None):
    """The register of language constructs with the L4 counts of the run (default: the last one)."""
    s = store or Store(STORE)
    run = s.run(run_id) if run_id else s.last_run()
    counts = {r["feature"]: r["l4_observable"] for r in s.q(
        "SELECT feature, l4_observable FROM coverage WHERE run_id=?", run["id"])} if run else {}
    constructs.report(counts, log, full)


def fmt_h(seconds):
    return f"{seconds / 3600:.2f} h"


def report(run_id=None, log=print):
    s = Store(STORE)
    run = s.run(run_id) if run_id else s.last_run()
    if not run:
        log("no run in the store")
        return
    rid = run["id"]
    cfg = json.loads(run["config"])
    end = run["finished"] or time.time()
    span = end - run["started"]
    log(f"run {rid}: {run['state']}, started {time.strftime('%Y-%m-%d %H:%M', time.localtime(run['started']))}, "
        f"{fmt_h(span)}, seed {run['seed']}, workers {cfg['workers']}, cases/batch {cfg['cases']}")
    log(f"takt {run['takt']} ({run['takt_sha'][:12]}), TaktFuzz {run['taktfuzz_rev']}")
    rows = s.q("SELECT kind, state, outcome, COUNT(*) n, SUM(cases) c, SUM(stmts) st, SUM(compared) cmp "
               "FROM batches WHERE run_id=? GROUP BY kind, state, outcome ORDER BY kind, state, outcome", rid)
    log("batches by kind / state / outcome:")
    for r in rows:
        log(f"  {r['kind']:8} {r['state']:8} {r['outcome'] or '-':12} {r['n']:6}  cases {r['c'] or 0:7}  statements {r['st'] or 0:8}  compared {r['cmp'] or 0}")
    gen_ok = s.one("SELECT COUNT(*) n, SUM(cases) c, SUM(stmts) st, SUM(compared) cmp, MIN(started) a, MAX(finished) b "
                   "FROM batches WHERE run_id=? AND kind='gen' AND state='done'", rid)
    if gen_ok["n"]:
        active = (gen_ok["b"] - run["started"]) or 1
        log(f"throughput (generated batches through L4): {gen_ok['n'] * 3600 / active:.0f} batches/h, "
            f"{gen_ok['c'] * 3600 / active:.0f} cases/h, {gen_ok['st'] * 3600 / active:.0f} statements/h, "
            f"{gen_ok['cmp'] * 3600 / active:.0f} compared values/h")
    timings = [json.loads(r["timings"]) for r in s.q("SELECT timings FROM batches WHERE run_id=? AND kind='gen' AND outcome='ok'", rid)]
    if timings:
        log("phase medians [s]: " + ", ".join(f"{p} {statistics.median(t[p] for t in timings if p in t):.2f}"
                                             for p in ("takt", "mosaicl", "sim_start", "upload", "run", "read")
                                             if any(p in t for t in timings)))
        totals = [sum(t.values()) for t in timings]
        log(f"batch duration [s]: median {statistics.median(totals):.1f}, max {max(totals):.1f}")
    hours = s.q("SELECT CAST((finished - ?) / 3600 AS INTEGER) h, COUNT(*) n, SUM(outcome != 'ok') bad FROM batches "
                "WHERE run_id=? AND kind='gen' AND finished IS NOT NULL GROUP BY h ORDER BY h", run["started"], rid)
    if hours:
        log("generated batches per hour of the run: " + ", ".join(f"{r['h']}:{r['n']}" + (f"({r['bad']} not ok)" if r['bad'] else "") for r in hours))
    f = s.q("SELECT kind, grp, COUNT(*) n, MIN(dir) d FROM findings WHERE run_id=? GROUP BY kind, grp", rid)
    log(f"findings: {sum(r['n'] for r in f)}")
    for r in f:
        log(f"  {r['n']:4} {r['kind']:12} {r['grp']}  e.g. {Path(r['d']).name}")
    from .. import l1
    l1.report(s, rid, log)
    known = s.q("SELECT issue, outcome, COUNT(*) n, MIN(batch_id) b FROM known WHERE run_id=? GROUP BY issue, outcome", rid)
    if known:
        log("known platform problems (not findings):")
        for r in known:
            first = r["issue"].split(",")[0]
            log(f"  {r['n']:4} {r['issue']} {r['outcome']}  e.g. batch {r['b']}; "
                f"{K.ISSUES[first]['report'] if first in K.ISSUES else ''}")
    infra = s.q("SELECT time, kind, message FROM infra WHERE run_id=? ORDER BY time", rid)
    log(f"infrastructure events: {len(infra)}")
    for r in infra[-10:]:
        log(f"  {time.strftime('%m-%d %H:%M', time.localtime(r['time']))} {r['kind']}: {r['message'][:160]}")
    optimization_report(s, rid, cfg, log)
    calib = s.q("SELECT outcome, COUNT(*) n FROM batches WHERE run_id=? AND kind='calib' GROUP BY outcome", rid)
    log("calibrations: " + (", ".join(f"{r['outcome']} {r['n']}" for r in calib) or "none"))
    cov = s.one("SELECT COUNT(*) n, SUM(dynamic > 0) d, SUM(observable > 0) o, SUM(l4_observable > 0) l4 "
                "FROM coverage WHERE run_id=?", rid)
    log(f"features: {cov['n']}, executed {cov['d']}, observable {cov['o']}, observable on L4 {cov['l4']}")
    never = s.q("SELECT feature FROM coverage WHERE run_id=? AND dynamic > 0 AND l4_observable = 0 ORDER BY feature", rid)
    if never:
        log("executed but never observed on L4: " + ", ".join(r["feature"] for r in never[:30]))
    from ..coverage.patterns import PATTERNS
    risks = {r["feature"][5:]: r["l4_observable"] for r in s.q(
        "SELECT feature, l4_observable FROM coverage WHERE run_id=? AND feature LIKE 'Risk:%'", rid)}
    log("risk patterns observed on L4: " + ", ".join(f"{p} {risks.get(p, 0)}" for p in PATTERNS))
    constructs_report(rid, log, store=s)
    samples = s.q("SELECT time, data FROM samples WHERE run_id=? ORDER BY time", rid)
    if samples:
        first, last = json.loads(samples[0]["data"]), json.loads(samples[-1]["data"])
        key = "tecomat.exe (taktfuzz)"
        peak = max(json.loads(r["data"])["processes"].get(key, 0) for r in samples)
        log(f"samples: {len(samples)}; simulators of TaktFuzz now {last['processes'].get(key, 0)}, peak {peak}, "
            f"all Tecomat.exe now {last['processes'].get('tecomat.exe', 0)}; "
            f"work dir {last['work_bytes'] / 1e6:.1f} MB; free disk {first['free_bytes'] / 1e9:.1f} -> {last['free_bytes'] / 1e9:.1f} GB")
    bench = s.meta("bench")
    if bench:
        log(f"bench {bench['time']}: chosen {bench['chosen']} workers; " +
            ", ".join(f"{l['workers']}: {l['batches_per_hour']}/h" for l in bench["levels"]))
    log(f"store {STORE} ({STORE.stat().st_size / 1e6:.1f} MB), findings in {FINDINGS}, home {HOME}")
