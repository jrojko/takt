"""Known problems: of the platform (not of the compiler, not of the model), and findings in the compiler that wait for the
decision (N-...).

A case whose interpreter run executes such a construct stays in generation, so the problem is not forgotten, but it
runs in its own batch of kind `known`. Its failure on the target is recorded in the table `known` of the store and in
the report with a link to its description, not as a new finding each time. When the target runs the case
after all, the daemon writes the finding `known_changed`: the vendor may have fixed it.
"""
from .coverage.core import Coverage
from .interpreter.scalars import run_case
from .rules.scalars import check_case
from .semantics import scalars as S

ISSUES = {
    "TECO-DIV-MIN-DINT": {
        "feature": S.PLATFORM_DIV_OVF,
        "rule": "S-DIV-OVF",
        "report": "docs/developers/platform.md, Integer division",
        "summary": "int.MinValue / -1 and % -1 at run time stop the F2 simulator (STATUS_INTEGER_OVERFLOW); "
                   "the physical CP-1001 gives MinValue and 0",
        "expected_outcomes": ("not_run",),      # on F2; the daemon also accepts infra for a simulator that died
    },
}

BY_FEATURE = {v["feature"]: k for k, v in ISSUES.items()}


def issues_of(case):
    """Ids of the known platform problems the case executes (interpreter run)."""
    cov = Coverage()
    run_case(case, check_case(case), cov)
    return sorted({BY_FEATURE[f] for f in cov.dynamic if f in BY_FEATURE})


def split(batch):
    """(indices of ordinary cases, [(index, issues)] of cases with a known platform problem)."""
    plain, known = [], []
    for i, c in enumerate(batch.cases):
        ids = issues_of(c)
        if ids:
            known.append((i, ids))
        else:
            plain.append(i)
    return plain, known


def describe(issue):
    i = ISSUES[issue]
    return f"{issue} ({i['rule']}): {i['summary']}; see {i['report']}"
