"""python -m taktfuzz <command>   (from the TaktFuzz directory)

  run        start a new run:      --workers N --hours H --batches N --cases N --seed S --takt PATH
                                   [--optimizations none|all|O02,O12,...]
  resume     continue a run:       [--run ID] --workers N --hours H
  bench      measure throughput:   --levels 1,2,4,6,8 --takt PATH
  replay     replay a finding:     findings/<dir> [--takt PATH]
  minimize   shrink a finding:     findings/<dir> [--takt PATH] [--workers N]
  metamorphic  L0 transformations: --programs N [--seed S] [--workers N]
  l1         Invalid/Exploratory:  --mode invalid|exploratory --batches N [--seed S] [--takt PATH] [--f2]
  static     compile-time constructs: --batches N [--seed S] [--takt PATH]
  report     summary of a run:     [--run ID]
  constructs language constructs:  [--run ID] (what is covered, and how often the run observed it on L4)
  mutants    compiler mutants:     build [IDS] | measure [IDS] [--campaign C] | report [--campaign C]
  make-calibration                 --takt PATH (fixed compiler; result goes to corpus/calibration)
"""
import argparse
import sys
import time

from .daemon import tools
from .daemon.run import Daemon
from .store.db import Store
from .daemon.run import STORE


LOG = STORE.parent / "taktfuzz.log"


def log(msg):
    line = f"{time.strftime('%Y-%m-%d %H:%M:%S')} {msg}"
    try:
        LOG.parent.mkdir(parents=True, exist_ok=True)
        with open(LOG, "a", encoding="utf-8") as f:
            f.write(line + "\n")
    except OSError:
        pass
    try:
        print(line, flush=True)
    except (OSError, ValueError):        # the console may be gone (closed window, broken pipe)
        pass


def default_workers():
    bench = Store(STORE).meta("bench")
    if bench:
        return bench["chosen"]
    log("no bench result in the store, using 2 workers (run: python -m taktfuzz bench)")
    return 2


def main(argv=None):
    p = argparse.ArgumentParser(prog="taktfuzz")
    sub = p.add_subparsers(dest="cmd", required=True)
    r = sub.add_parser("run")
    r.add_argument("--workers", type=int)
    r.add_argument("--hours", type=float)
    r.add_argument("--batches", type=int)
    r.add_argument("--cases", type=int, default=40)
    r.add_argument("--steps", type=int, default=3)
    r.add_argument("--seed", type=int)
    r.add_argument("--takt")
    r.add_argument("--calib-every", type=int, default=50)
    r.add_argument("--keep-work", action="store_true")
    r.add_argument("--metamorphic", type=float, default=0.0, help="share of cases replaced by transformed variants")
    r.add_argument("--pool", type=float, default=1, help="targeting: candidates per case of a batch (1: none)")
    r.add_argument("--dress", type=float, default=0.5, help="share of batches written with compile-time constructs (dress/)")
    r.add_argument("--optimizations", default="none",
                   help="optional passes of the project JSON: none, all or a list such as O02,O12 (O13 report)")
    s = sub.add_parser("resume")
    s.add_argument("--run", type=int)
    s.add_argument("--workers", type=int)
    s.add_argument("--hours", type=float)
    s.add_argument("--batches", type=int)
    b = sub.add_parser("bench")
    b.add_argument("--levels", default="1,2,4,6,8")
    b.add_argument("--per-worker", type=int, default=3)
    b.add_argument("--takt")
    b.add_argument("--cases", type=int, default=40)
    x = sub.add_parser("replay")
    x.add_argument("finding")
    x.add_argument("--takt")
    z = sub.add_parser("minimize")
    z.add_argument("finding")
    z.add_argument("--takt")
    z.add_argument("--workers", type=int, default=4)
    t = sub.add_parser("metamorphic")
    t.add_argument("--programs", type=int, default=1000)
    t.add_argument("--seed", type=int)
    t.add_argument("--workers", type=int, default=3)
    v = sub.add_parser("l1")
    v.add_argument("--mode", choices=("invalid", "exploratory"), required=True)
    v.add_argument("--batches", type=int, default=20)
    v.add_argument("--cases", type=int, default=40)
    v.add_argument("--seed", type=int)
    v.add_argument("--takt")
    v.add_argument("--workers", type=int, default=4)
    v.add_argument("--f2", action="store_true", help="run the cases both accept on F2 (Exploratory)")
    s = sub.add_parser("static")
    s.add_argument("--batches", type=int, default=20)
    s.add_argument("--seed", type=int)
    s.add_argument("--takt")
    s.add_argument("--workers", type=int, default=3)
    m = sub.add_parser("report")
    m.add_argument("--run", type=int)
    k = sub.add_parser("constructs")
    k.add_argument("--run", type=int)
    u = sub.add_parser("mutants")
    u.add_argument("action", choices=("build", "measure", "report"))
    u.add_argument("ids", nargs="*")
    u.add_argument("--campaign", type=int)
    u.add_argument("--seed", type=int, default=20261217)
    u.add_argument("--l4-batches", type=int, default=100)
    u.add_argument("--l1-batches", type=int, default=15)
    u.add_argument("--static-batches", type=int, default=0, help="probes of the constructs decided during compilation")
    u.add_argument("--dress", type=float, default=0.0, help="share of L4 batches written with compile-time constructs")
    u.add_argument("--cases", type=int, default=40)
    u.add_argument("--workers", type=int)
    u.add_argument("--metamorphic", type=float, default=0.25)
    u.add_argument("--pool", type=float, default=1, help="targeting: candidates per case (1: none)")
    u.add_argument("--no-tests", action="store_true")
    u.add_argument("--show-validation", action="store_true", help="list validation mutants one by one (ch. 9.1)")
    c = sub.add_parser("make-calibration")
    c.add_argument("--takt", required=True)
    a = p.parse_args(argv)

    if a.cmd == "run":
        from .runners.mosaic import parse_optimizations
        try:
            optimizations = parse_optimizations(a.optimizations)
        except ValueError as e:
            p.error(str(e))
        d = Daemon(a.workers or default_workers(), takt=a.takt, seed=a.seed, cases=a.cases, steps=a.steps,
                   hours=a.hours, max_batches=a.batches, calib_every=a.calib_every, keep_work=a.keep_work, log=log,
                   metamorphic=a.metamorphic, pool=a.pool, optimizations=optimizations, dress=a.dress)
        d.run()
        tools.report(d.run_id, log=print)
    elif a.cmd == "resume":
        run_id = a.run or Store(STORE).last_run()["id"]
        d = Daemon(a.workers or default_workers(), run_id=run_id, hours=a.hours, max_batches=a.batches, log=log)
        d.run()
        tools.report(run_id, log=print)
    elif a.cmd == "bench":
        tools.bench(a.takt, [int(v) for v in a.levels.split(",")], a.per_worker, a.cases, log=log)
    elif a.cmd == "replay":
        o = tools.replay(a.finding, a.takt, log=log)
        return 0 if o.kind == "ok" else 1
    elif a.cmd == "minimize":
        from .minimizer.run import minimize_finding
        return 0 if minimize_finding(a.finding, a.takt, a.workers, log=log) else 1
    elif a.cmd == "metamorphic":
        from .transformations import l0
        new = l0.run(a.programs, a.seed, a.workers, log=log)
        return 1 if any(v["differences"] for v in new.values()) else 0
    elif a.cmd == "l1":
        from . import l1
        r = l1.L1Run(a.mode, a.takt, a.seed, a.workers, a.cases, log=log)
        r.run(a.batches)
        l1.report(r.store, r.run_id, log=print)
        if a.f2 and r.accepted:
            d = l1.queue_for_f2(r, log=log)
            log(f"{len(r.accepted)} accepted cases go to F2 as run {d.run_id}")
            d.run()
            tools.report(d.run_id, log=print)
    elif a.cmd == "static":
        from . import l1
        from .statics.run import StaticRun
        from .statics.probes import GOOD
        r = StaticRun(a.takt, a.seed, a.workers, log=log)
        total = r.run(a.batches)
        l1.report(r.store, r.run_id, log=print)
        return 0 if set(total) <= set(GOOD) | {"code_equal"} else 1
    elif a.cmd == "report":
        tools.report(a.run, log=print)
    elif a.cmd == "constructs":
        tools.constructs_report(a.run, log=print, full=True)
    elif a.cmd == "mutants":
        from .mutation import run as MR
        return MR.main(a, log=log)
    elif a.cmd == "make-calibration":
        return 0 if tools.make_calibration(a.takt, log=log) else 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
