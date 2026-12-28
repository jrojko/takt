"""`python -m taktfuzz metamorphic`: metamorphic testing on L0 (only the interpreter), in volume (ch. 5, point 3).

Every program is one generated case; each transformation is applied 1-3 times at random sites where its
precondition holds. T-IF-TERN rarely finds a site in generated code, so it also runs on the output of T-TERN-IF.
A difference is an error of the interpreter or of the transformation: the pair is saved to findings/L0-*/.
The counts per transformation version go to the store meta `transform_l0`; a version with L0_REQUIRED programs and
no difference may run on L4 (daemon `--metamorphic`).
"""
import json
import random
import time
from concurrent.futures import ProcessPoolExecutor

from .. import batch as B
from ..ast import scalars as A
from ..daemon.run import FINDINGS, STORE
from ..store.db import Store
from . import core as T

FRAGMENTS = (None, None, 1, 2, 3, 4, 9, 10, 11)     # worlds (5-8, 12 and 13, with 1-4 and 9-11) and the simple fragments


def one(seed):
    """Results of all transformations on the case of one seed: [(key, applications, same, original, variant)]."""
    rng = random.Random(seed)
    case = B.generate(seed, cases=1, fragment=rng.choice(FRAGMENTS)).cases[0]
    out = []
    for t in T.ALL:
        base = case
        if t.ID == "T-IF-TERN":
            base, _ = T.BY_ID["T-TERN-IF"].transform(case, rng, times=3)
        v, k = t.transform(base, rng, times=rng.randint(1, 3))
        if k:
            same = T.same_observations(base, v)
            out.append((t.key, k, same, None if same else A.to_json(base), None if same else A.to_json(v)))
    return seed, out


def run(programs, seed=None, workers=3, log=print):
    seed = seed if seed is not None else int(time.time())
    store = Store(STORE)
    counts = store.meta("transform_l0", {})
    new = {t.key: {"programs": 0, "applications": 0, "differences": 0} for t in T.ALL}
    t0 = time.monotonic()
    with ProcessPoolExecutor(workers) as pool:
        for s, results in pool.map(one, range(seed, seed + programs), chunksize=20):
            for key, k, same, orig, var in results:
                new[key]["programs"] += 1
                new[key]["applications"] += k
                if not same:
                    new[key]["differences"] += 1
                    d = FINDINGS / f"L0-{key.replace('@', 'v')}-{s}"
                    d.mkdir(parents=True, exist_ok=True)
                    (d / "original.json").write_text(json.dumps(orig), encoding="utf-8")
                    (d / "variant.json").write_text(json.dumps(var), encoding="utf-8")
                    for name, c in (("original.takt", orig), ("variant.takt", var)):
                        cc = A.from_json(c)
                        (d / name).write_text(B.Batch([cc], len(cc.steps)).program(), encoding="utf-8-sig")
                    log(f"L0 DIFFERENCE {key} seed {s}: {d}")
    for key, v in new.items():
        c = counts.setdefault(key, {"programs": 0, "applications": 0, "differences": 0})
        for f in v:
            c[f] += v[f]
    store.set_meta("transform_l0", counts)
    log(f"L0: {programs} programs from seed {seed} in {time.monotonic() - t0:.0f} s")
    for t in T.ALL:
        c, n = counts[t.key], new[t.key]
        state = "L4" if c["programs"] >= T.L0_REQUIRED and c["differences"] == 0 else "experimental"
        log(f"  {t.key:18} now {n['programs']:6} programs {n['applications']:6} applications "
            f"{n['differences']} differences; total {c['programs']} programs {c['differences']} differences: {state}")
    return new
