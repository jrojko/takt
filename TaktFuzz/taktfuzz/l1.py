"""`python -m taktfuzz l1 --mode invalid|exploratory`: the modes Invalid and Exploratory on L1 (`takt check`).

A batch of cases is printed as one program (ch. 7.2) and checked once; `takt check` reports every error as
`file(line,col): error TKnnnn`, and the line tells the case. Every case is compared with the verdict of the model:

| class | model | takt |
|---|---|---|
| agree | rejects with code C | rejects the case with C (other codes may come along) |
| agree_accept | accepts | accepts |
| takt_accepts | rejects with C | accepts: the compiler misses a check, or the rule is too strict |
| model_accepts | accepts | rejects: the rule is incomplete, or the compiler too strict |
| code_differs | rejects with C | rejects with other codes only |
| uncovered_accept, uncovered_reject | MODEL or GAP-* | accepts / rejects: a construct the model does not cover; a rejection the
  specification does not explain is a candidate gap |

Groups (mode, class, model rule and code, takt codes) are counted in the store table `l1`; up to REPRESENTATIVES
bundles per group go to findings/L1-*. In Exploratory, cases both accept and the interpreter can run continue as
Valid: they are queued as batches of kind `explore` and run on F2 by the daemon (`--f2`).
"""
import json
import random
import re
import shutil
import tempfile
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

from . import batch as B
from .ast import scalars as A
from .daemon.run import FINDINGS, STORE, WORK, git_rev
from .runners import mosaic as M
from .store.db import Store

REPRESENTATIVES = 3
DIAG = re.compile(r"\((\d+),\d+\): error (TK\d{4})")       # warnings do not reject
NOTEWORTHY = ("takt_accepts", "model_accepts", "code_differs", "uncovered_reject", "takt_crash")


def case_lines(text):
    """line number (1-based) -> case index, for the lines of the steps of every case and of its generated world."""
    out = {}
    cur = None
    in_program = False
    tags = {}
    for m in re.finditer(r"^    (?:ref )?\w+?(_k[a-z0-9]{5}x*)\b.* c(\d+)_", text, re.M):
        tags.setdefault(m.group(1), int(m.group(2)))
    for k, line in enumerate(text.splitlines(), 1):
        s = line.strip()
        if not in_program and s not in ("{", "}") and line[:1].strip():     # a declaration outside the program
            tag = re.search(r"_k[a-z0-9]{5}x*\b", s)
            if tag:
                cur = tags.get(tag.group())
                if cur is not None:
                    out[k] = cur
                continue
        m = re.match(r"type Case(\d+)\b", s) or re.match(r"void C(\d+)(?:S\d+|Up|Begin|Body|End)\(\)", s)
        if m:
            cur = int(m.group(1))
        elif s.startswith(("program ", "type ", "struct ", "interface ")):
            cur = None
            in_program = s.startswith("program ")
        elif in_program and line.startswith("    ") and not line.startswith("     ") and s and s not in "{}":
            own = re.search(r"\bc(\d+)_", s) if tags else None    # a member of a generated world, or another one
            tag = re.search(r"_k[a-z0-9]{5}x*\b", s)
            cur = int(own.group(1)) if own else tags.get(tag.group()) if tag else None
        if cur is not None:
            out[k] = cur
    return out


def check(takt, text, task):
    """(codes per case index, codes outside the cases, crash text or None)."""
    task.mkdir(parents=True, exist_ok=True)
    src = task / "batch.takt"
    src.write_text(text, encoding="utf-8-sig")
    try:
        rc, out = M.run([str(takt), "check", str(src)], task, M.LIMITS["takt"])
    except M.PhaseTimeout:
        return {}, [], "timeout"
    if "Unhandled exception" in out or (rc != 0 and not DIAG.search(out)):
        return {}, [], out[-3000:]
    where = case_lines(text)
    per, stray = {}, []
    for line, code in DIAG.findall(out):
        i = where.get(int(line))
        (per.setdefault(i, []) if i is not None else stray).append(code)
    for i in per:
        per[i] = sorted(set(per[i]))
    return per, stray, None


def check_all(takt, cases, tag=""):
    """check() of a batch; a syntax error (TK0xxx) stops the parser for the whole file, so the cases with one keep
    their codes and the others are checked again without them."""
    left = list(range(len(cases)))
    per, stray = {}, []
    for _ in range(len(cases)):
        sub = [cases[i] for i in left]
        task = Path(tempfile.mkdtemp(prefix=f"l1-{tag}-", dir=WORK))
        p, s, crash = check(takt, B.Batch(sub, len(sub[0].steps)).program(), task)
        shutil.rmtree(task, ignore_errors=True)
        if crash:
            return per, stray, crash
        syntax = {i for i, codes in p.items() if any(c.startswith("TK0") for c in codes)}
        if not syntax and any(c.startswith("TK0") for c in s):
            return per, stray + s, None
        for i, codes in p.items():
            if not syntax or i in syntax:
                per[left[i]] = codes
        if not syntax:
            return per, stray + s, None
        left = [k for j, k in enumerate(left) if j not in syntax]
        if not left:
            break
    return per, stray, None


def classify(verdict, codes):
    """verdict: None (model accepts) or (code, rule)."""
    if any(c.startswith("TK0") for c in codes) and not (verdict and verdict[0] in codes):
        return "syntax"                         # the printer made text the parser rejects: a TaktFuzz artifact
    if verdict is None:
        return "agree_accept" if not codes else "model_accepts"
    code, rule = verdict
    if code == "MODEL" or rule.startswith(("GAP-", "MODEL")):
        return "uncovered_reject" if codes else "uncovered_accept"
    if not codes:
        return "takt_accepts"
    return "agree" if code in codes else "code_differs"


def group(mode, cls, verdict, codes):
    v = "accept" if verdict is None else f"{verdict[0]}:{verdict[1]}"
    return f"{mode}|{cls}|{v}|{','.join(codes) or 'accept'}"


def statement_text(case, nid):
    """Printed statement containing the node nid (for the bundle)."""
    from .minimizer.core import blocks
    from .printer import scalars as P
    for b in blocks(case.code()):
        for s in b:
            if any(n.nid == nid for n in A.walk(s)):
                try:
                    return "\n".join(P.Printer([f.name for f in case.fields]).block((s,), ""))
                except Exception:
                    return ""
    return ""


class L1Run:
    def __init__(self, mode, takt=None, seed=None, workers=4, cases=40, log=print, store=None):
        self.mode, self.workers, self.cases, self.log = mode, workers, cases, log
        self.takt = Path(takt or M.DEFAULT_TAKT).resolve()
        self.seed = seed if seed is not None else random.randrange(1 << 31)
        self.store = store or Store(STORE)
        config = {"mode": mode, "cases": cases, "workers": workers, "generator": B.GENERATOR_VERSION}
        self.run_id = self.store.new_run(self.seed, config, self.takt, M.sha256(self.takt), git_rev())
        self.accepted = []                  # Exploratory: cases both accept and the interpreter runs
        self.saved = {}

    def make(self, index):
        seed = B.batch_seed(self.seed, index)
        if self.mode == "invalid":
            from .generator.invalid import make_invalid
            return seed, make_invalid(seed, self.cases)
        from .generator.explore import make_exploratory
        return seed, make_exploratory(seed, self.cases)

    def one(self, index):
        seed, items = self.make(index)
        if not items:
            return seed, items, {}, [], "no cases"
        per, stray, crash = check_all(self.takt, [c for c, _ in items], self.run_id)
        return seed, items, per, stray, crash

    def record(self, seed, items, per, stray, crash):
        counts = {}
        if crash:
            self.save("takt_crash", "takt_crash", items, None, {"crash": crash, "seed": seed})
            self.store.add_l1(self.run_id, self.mode, f"{self.mode}|takt_crash", len(items))
            return {"takt_crash": len(items)}
        for i, (case, info) in enumerate(items):
            verdict = info["verdict"]
            codes = per.get(i, [])
            cls = classify(verdict, codes)
            counts[cls] = counts.get(cls, 0) + 1
            g = group(self.mode, cls, verdict, codes)
            self.store.add_l1(self.run_id, self.mode, g, 1)
            if cls in NOTEWORTHY:
                self.save(g, cls, [(case, info)], codes, {"seed": seed, "case": i})
            if self.mode == "exploratory" and cls == "agree_accept" and info.get("runs"):
                self.accepted.append(case)
        if stray:
            self.store.add_l1(self.run_id, self.mode, f"{self.mode}|stray|{','.join(sorted(set(stray)))}", 1)
        return counts

    def save(self, grp, cls, items, codes, extra):
        n = self.saved.get(grp, 0)
        if n >= REPRESENTATIVES:
            return
        self.saved[grp] = n + 1
        slug = re.sub(r"[^A-Za-z0-9-]+", "_", grp)[:90]
        d = FINDINGS / f"L1-{self.run_id}-{slug}-{n}"
        d.mkdir(parents=True, exist_ok=True)
        cases = [c for c, _ in items]
        text = B.Batch(cases, len(cases[0].steps)).program()
        (d / "batch.takt").write_text(text, encoding="utf-8-sig")
        (d / "batch.json").write_text(json.dumps({"steps": len(cases[0].steps),
                                                  "cases": [A.to_json(c) for c in cases]}), encoding="utf-8")
        info = items[0][1]
        meta = {"kind": f"L1-{cls}", "group": grp, "mode": self.mode, "run": self.run_id, "takt_codes": codes,
                "model": info.get("verdict"), "statement": statement_text(cases[0], info.get("nid", -1)),
                "takt": str(self.takt), "takt_sha256": M.sha256(self.takt), "taktfuzz": git_rev(),
                "generator": B.GENERATOR_VERSION, "time": time.strftime("%Y-%m-%d %H:%M:%S"), **extra}
        (d / "finding.json").write_text(json.dumps(meta, indent=1, ensure_ascii=False), encoding="utf-8")
        self.store.add_finding(self.run_id, None, f"L1-{cls}", grp, d, meta["statement"] or grp)

    def run(self, batches):
        t0 = time.monotonic()
        total = {}
        with ThreadPoolExecutor(self.workers) as pool:
            for res in pool.map(self.one, range(batches)):
                for k, v in self.record(*res).items():
                    total[k] = total.get(k, 0) + v
        self.store.tx("UPDATE runs SET state='finished', finished=?, next_index=? WHERE id=?", time.time(), batches,
                      self.run_id)
        self.log(f"L1 run {self.run_id} ({self.mode}): {batches} batches in {time.monotonic() - t0:.0f} s: "
                 + ", ".join(f"{k} {v}" for k, v in sorted(total.items())))
        return total


def report(store, run_id, log=print):
    rows = store.q("SELECT grp, SUM(n) n FROM l1 WHERE run_id=? GROUP BY grp ORDER BY grp", run_id)
    if not rows:
        return
    log("L1 groups (mode | class | model | takt):")
    for r in rows:
        log(f"  {r['n']:6}  {r['grp']}")


def queue_for_f2(l1run, cases_per_batch=40, steps=3, log=print):
    """Exploratory: cases both accept, as batches of kind `explore` of a new daemon run; returns the run id."""
    from .daemon.run import Daemon
    if not l1run.accepted:
        return None
    d = Daemon(l1run.workers, takt=l1run.takt, seed=l1run.seed, cases=cases_per_batch, steps=steps,
               kinds=("explore",), log=log, store=l1run.store)
    for i in range(0, len(l1run.accepted), cases_per_batch):
        b = B.Batch(l1run.accepted[i:i + cases_per_batch], steps)
        d.store.enqueue(d.run_id, "explore", b.to_json() | {"l1_run": l1run.run_id}, b.expected(), len(b.cases),
                        b.statements())
    return d
