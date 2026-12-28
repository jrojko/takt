"""Simple targeting by coverage (ch. 8.3, first version).

The generator makes a pool of `pool * cases` candidate cases. The interpreter runs every candidate and gives the
features whose result reached a compared snapshot (observable coverage, ch. 8.1). The batch takes greedily the
candidate with the largest gain

    sum over its observable features f of  risk(f) / sqrt(seen(f) + 1)

where seen(f) counts the cases of this run (the batches before, and the cases taken so far) that observed f. A
feature that the run rarely observes, and a risk pattern (patterns.py), pulls its case in; a frequent one adds
little. The state depends only on the generated batches in the order of their index, so a run with the same seed
gives the same batches whatever the simulators do (the control and the mutants of a campaign compare the same
batches).
"""
import math
from collections import Counter

from ..interpreter.scalars import run_case
from ..rules.scalars import check_case
from .core import Coverage
from .patterns import risk


def observable_features(case):
    cov = Coverage()
    run_case(case, check_case(case), cov)
    return frozenset(cov.observable)


class Targeting:
    def __init__(self, pool=2, seen=None):
        self.pool = pool
        self.seen = Counter(seen or {})

    def gain(self, features):
        return sum(risk(f) / math.sqrt(self.seen[f] + 1) for f in features)

    def select(self, candidates, n):
        """n of the candidate cases, greedily by gain; updates the counts."""
        feats = [observable_features(c) for c in candidates]
        left = list(range(len(candidates)))
        chosen = []
        for _ in range(min(n, len(left))):
            best = max(left, key=lambda i: (self.gain(feats[i]), -i))
            left.remove(best)
            chosen.append(best)
            self.seen.update(feats[best])
        return [candidates[i] for i in sorted(chosen)]

    def to_json(self):
        return {"pool": self.pool, "seen": dict(self.seen)}

    @staticmethod
    def from_json(data):
        return Targeting(data.get("pool", 2), data.get("seen"))
