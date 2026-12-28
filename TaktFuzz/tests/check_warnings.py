"""TK2075 and TK2076 of takt check against R-TPL-06, by hand: python tests/check_warnings.py TAKT_EXE [BATCHES] [FRAGMENT]

The number of warnings of every generated case is compared. A length the specification leaves open (a real number in
a text) allows either answer.
"""
import collections
import random
import re
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT))

import taktfuzz.rules.scalars as RS                                     # noqa: E402
from taktfuzz import l1                                                 # noqa: E402
from taktfuzz.batch import Batch                                        # noqa: E402
from taktfuzz.generator.cases import make_case                          # noqa: E402

CASES = 40


def expected(case, made):
    made.clear()
    RS.check_case(case)
    return collections.Counter(code for checker in made for _, code in checker.warnings)


def main(takt, batches=4, fragment=15):
    made, init = [], RS.Checker.__init__

    def record(self, *args, **kw):
        init(self, *args, **kw)
        made.append(self)

    RS.Checker.__init__ = record
    total, differences = collections.Counter(), 0
    with tempfile.TemporaryDirectory(prefix="taktfuzz-w") as tmp:
        for s in range(batches):
            cases = [make_case(random.Random(7000 * (s + 1) + k), fragment or None) for k in range(CASES)]
            want = [expected(c, made) for c in cases]
            text = Batch(cases, 3).program()
            f = Path(tmp) / "w.takt"
            f.write_text(text, encoding="utf-8-sig")
            out = subprocess.run([str(Path(takt).resolve()), "check", str(f)], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
                                 encoding="utf-8", errors="replace").stdout
            where, got = l1.case_lines(text), collections.defaultdict(collections.Counter)
            for line, code in re.findall(r"\((\d+),\d+\): warning (TK207[56])", out):
                got[where.get(int(line))][code] += 1
            for k, w in enumerate(want):
                for code in ("TK2075", "TK2076"):
                    total[code] += w[code]
                    if not w[code] <= got[k][code] <= w[code] + w[None]:
                        differences += 1
                        print(f"batch {s} case {k}: {code} expected {w[code]}, takt {got[k][code]}")
    print(f"{batches * CASES} cases, warnings expected {dict(total)}, differences {differences}")
    return 1 if differences else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1], *map(int, sys.argv[2:])))
