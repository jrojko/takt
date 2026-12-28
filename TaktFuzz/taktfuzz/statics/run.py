"""`python -m taktfuzz static`: probes of the constructs decided during compilation, on L1 and by the generated code.

One batch has the probes of every family (`takt check`, many probes in one run) and one dressed program (dress/), whose
generated code must be that of the plain one. The groups are counted in the store table `l1` with the mode `static`:

| class | specification | takt |
|---|---|---|
| agree, agree_accept | the verdict | the same; an error also at the expected line, warnings of #warning at the same lines |
| takt_accepts, model_accepts, code_differs | | another verdict |
| line_differs, warnings_differ | | the same verdict at another place |
| code_equal, code_differs | the dressed program is the same | the generated code |
"""
import json
import random
import re
import shutil
import tempfile
import time
from collections import Counter
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

from .. import batch as B
from .. import dress as D
from ..coverage.core import Coverage
from ..daemon.run import FINDINGS, STORE, WORK, git_rev
from ..dress import code as C
from ..runners import mosaic as M
from ..store.db import Store
from . import calls, consts, lexical, names, preproc, types
from .probes import DEFINES, GOOD, Result, classify

FAMILIES = {"names": names, "preproc": preproc, "consts": consts, "types": types, "calls": calls, "lexical": lexical}
MODE = "static"
REPRESENTATIVES = 3
DIAG = re.compile(r"\bp(\d+)_(\d+)\.takt\((\d+),\d+\): (error|warning) (TK\d{4})")
MAIN = "program ZMain { void Takt() { } }\n"
REORDERING = {"order", "places", "rename"}              # kinds after which only the lines of a section are compared


def probes(seed, families=None):
    rng = random.Random(seed)
    target = rng.choice(("F2", "F2", "K", "L"))
    out = []
    for name, module in FAMILIES.items():
        r = random.Random(f"{seed}:{name}")
        if families is None or name in families:
            out += module.make(r, target)
    return out


def syntactic(p):
    return p.code is not None and p.code.startswith("TK00") and p.code not in ("TK0008", "TK0014")


def late(p):
    """An error of the graph of calls, which the compiler looks for in a program without other errors."""
    return p.code == "TK4009"


def compile_probes(takt, items, target, task):
    """{index: Result} of [(index, probe)] compiled together, or the text of a crash."""
    task.mkdir(parents=True, exist_ok=True)
    sources = []
    for i, p in items:
        for k, t in enumerate(p.tagged(f"q{i}")):
            f = task / f"p{i}_{k}.takt"
            f.write_text(t, encoding="utf-8-sig", newline="")
            sources.append(f.name)
    if not items[0][1].solo:
        (task / "main.takt").write_text(MAIN, encoding="utf-8-sig")
        sources.append("main.takt")
    proj = task / "p.taktproj"
    proj.write_text(json.dumps({"name": "p", "target": target, "sources": sources, "output": ".", "defines": list(DEFINES)}),
                    encoding="utf-8")
    try:
        rc, out = M.run([str(takt), "check", str(proj)], task, M.LIMITS["takt"])
    except M.PhaseTimeout:
        return "timeout"
    if "Unhandled exception" in out or rc != 0 and not DIAG.search(out):
        return out[-3000:]
    res = {i: Result() for i, _ in items}
    for i, k, line, kind, code in DIAG.findall(out):
        at = (int(k), int(line))
        if kind == "error":
            res[int(i)].codes.setdefault(at, set()).add(code)
        elif code == "TK0015":
            res[int(i)].warnings.add(at)
    return res


def check(takt, items, task):
    """[(probe, Result or the text of a crash)]: the ones with a syntax error apart, those with a program alone."""
    target = next((p.target for p in items if p.target != "F2"), "F2")
    numbered = list(enumerate(items))
    groups = [[x] for x in numbered if x[1].solo]
    rest = [x for x in numbered if not x[1].solo]
    groups += [g for g in ([x for x in rest if syntactic(x[1])], [x for x in rest if late(x[1])]) if g]
    left = [x for x in rest if not syntactic(x[1]) and not late(x[1])]
    out = {}
    n = 0

    def go(g):
        nonlocal n
        n += 1
        return compile_probes(takt, g, target, task / str(n))
    for g in groups:
        r = go(g)
        out.update({i: r for i, _ in g} if isinstance(r, str) else r)
    while left:
        r = go(left)
        if isinstance(r, str):
            if len(left) == 1:
                out[left[0][0]] = r
                break
            half = len(left) // 2                               # find the probe that crashed the compiler
            for part in (left[:half], left[half:]):
                q = go(part)
                if not isinstance(q, str):
                    out.update(q)
                else:
                    for x in part:
                        z = go([x])
                        out.update({x[0]: z} if isinstance(z, str) else z)
            break
        bad = {i for i, _ in left if any(c.startswith("TK00") for c in r[i].all())}
        for i, _ in left:
            if not bad or i in bad:                             # a syntax error hides the errors of the others
                out[i] = r[i]
        if not bad:
            break
        left = [x for x in left if x[0] not in bad]
    return [(p, out[i]) for i, p in numbered]


def dressed(takt, seed, task, cases=8):
    """(class, kinds, plain text, dressed text, message, features) of one program and its dressing."""
    rng = random.Random(f"{seed}:dress")
    batch = B.generate(seed, cases=cases)
    plain = batch.plain()
    kinds = [k for k in D.KINDS if rng.random() < .5] or ["const"]
    if rng.random() < .5:                                       # exact comparison
        kinds = [k for k in kinds if k not in REORDERING] or ["const"]
    names_, cov = {}, Counter()
    text = D.dress(plain, seed, kinds, cov, names_)
    out = []
    for name, t in (("plain", plain), ("dressed", text)):
        d = task / name
        d.mkdir(parents=True, exist_ok=True)
        src, defines = M.write_source(d, t)
        try:
            o = M.takt_build(takt, src, d, "p", defines=defines)
        except M.PhaseTimeout:
            o = M.Outcome("takt_crash", "timeout")
        if o is not None:
            return f"{name}_{o.kind}", kinds, plain, text, o.message, cov
        out.append((d / "p.mos").read_text(encoding="cp1250", errors="replace"))
    diff = C.differences(*out, names_, bool(REORDERING & set(kinds)))
    if diff:
        return "code_not_equal", kinds, plain, text, "\n=====\n".join(a + "\n-----\n" + b for a, b in diff[:3]), cov
    return "code_equal", kinds, plain, text, "", cov


def verdicts(takt, seed, task):
    """What a mutant is compared with the control by: [text] of the probes, then of the dressed program."""
    out = []
    for p, r in check(takt, probes(seed), task / "probes"):
        what = f"crash {r[:100]}" if isinstance(r, str) else f"{sorted((k, sorted(v)) for k, v in r.codes.items())} {sorted(r.warnings)}"
        out.append(f"{p.item} {p.what}: {what}")
    cls, kinds, *_ = dressed(takt, seed, task / "dress")
    return out + [f"dress {','.join(kinds)}: {cls}"]


class StaticRun:
    def __init__(self, takt=None, seed=None, workers=3, log=print, store=None):
        self.workers, self.log = workers, log
        self.takt = Path(takt or M.DEFAULT_TAKT).resolve()
        self.seed = seed if seed is not None else random.randrange(1 << 31)
        self.store = store or Store(STORE)
        self.run_id = self.store.new_run(self.seed, {"mode": MODE, "workers": workers, "generator": B.GENERATOR_VERSION}, self.takt,
                                         M.sha256(self.takt), git_rev())
        self.saved = {}
        self.features = {}

    def one(self, index):
        seed = B.batch_seed(self.seed, index)
        task = Path(tempfile.mkdtemp(prefix=f"static-{self.run_id}-", dir=WORK))
        try:
            return seed, check(self.takt, probes(seed), task / "probes"), dressed(self.takt, seed, task / "dress")
        finally:
            shutil.rmtree(task, ignore_errors=True)

    def record(self, seed, results, dress):
        counts = {}
        for p, r in results:
            crash = isinstance(r, str)
            cls = "takt_crash" if crash else classify(p, r)
            codes = "crash" if crash else ",".join(r.all()) or "accept"
            grp = f"{MODE}|{cls}|{p.item}:{p.what}:{p.code or 'accept'}|{codes if cls not in GOOD else ''}"
            counts[cls] = counts.get(cls, 0) + 1
            self.store.add_l1(self.run_id, MODE, grp, 1)
            for f in p.features():
                if cls in GOOD:
                    self.features[f] = self.features.get(f, 0) + 1
            if cls not in GOOD:
                detail = r if crash else {"errors": sorted([list(k), sorted(v)] for k, v in r.codes.items()),
                                          "warnings": sorted(map(list, r.warnings))}
                self.save(grp, cls, p.tagged("q0"), {"seed": seed, "expected": p.code, "line": p.line, "rule": p.rule, "takt": detail,
                                                     "warnings": sorted(map(list, p.warn or ())), "target": p.target})
        cls, kinds, plain, text, message, cov = dress
        counts[cls] = counts.get(cls, 0) + 1
        self.store.add_l1(self.run_id, MODE, f"{MODE}|{cls}|dress|", 1)
        if cls == "code_equal":
            for f, n in cov.items():
                self.features[f] = self.features.get(f, 0) + n
        else:
            self.save(f"{MODE}|{cls}|dress|{message[:20] if cls != 'code_not_equal' else ''}", cls, [plain, text],
                      {"seed": seed, "kinds": kinds, "message": message})
        return counts

    def save(self, grp, cls, texts, extra):
        n = self.saved.get(grp, 0)
        if n >= REPRESENTATIVES:
            return
        self.saved[grp] = n + 1
        slug = re.sub(r"[^A-Za-z0-9-]+", "_", grp)[:80]
        d = FINDINGS / f"L1-{self.run_id}-{slug}-{n}"
        d.mkdir(parents=True, exist_ok=True)
        for k, t in enumerate(texts):
            (d / f"p0_{k}.takt").write_text(t, encoding="utf-8-sig", newline="")
        meta = {"kind": f"static-{cls}", "group": grp, "mode": MODE, "run": self.run_id, "takt": str(self.takt),
                "takt_sha256": M.sha256(self.takt), "taktfuzz": git_rev(), "generator": B.GENERATOR_VERSION,
                "time": time.strftime("%Y-%m-%d %H:%M:%S"), **extra}
        (d / "finding.json").write_text(json.dumps(meta, indent=1, ensure_ascii=False), encoding="utf-8")
        self.store.add_finding(self.run_id, None, f"static-{cls}", grp, d, texts[0][:300])

    def run(self, batches):
        t0 = time.monotonic()
        total = {}
        with ThreadPoolExecutor(self.workers) as pool:
            for res in pool.map(self.one, range(batches)):
                for k, v in self.record(*res).items():
                    total[k] = total.get(k, 0) + v
        self.store.add_coverage(self.run_id, self.coverage())
        self.store.tx("UPDATE runs SET state='finished', finished=?, next_index=? WHERE id=?", time.time(), batches, self.run_id)
        self.log(f"static run {self.run_id}: {batches} batches in {time.monotonic() - t0:.0f} s: "
                 + ", ".join(f"{k} {v}" for k, v in sorted(total.items())))
        return total

    def coverage(self):
        return Coverage.from_json({"observable": self.features})
