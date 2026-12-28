"""A probe: sources and the verdict of the specification.

`§` in a text stands for the unique tag of the probe, so many probes are compiled together. The comment `//!` marks the
line of the expected error. A probe that must be accepted usually has `static assert`s, so a wrong value is found too.
Every rule of a verdict names its source in RULES, as in rules/.
"""
from dataclasses import dataclass, field

REF = "docs-web/src/content/docs/reference"
DOC = "TaktCompiler/docs/language-constructs"
MARK = "//!"
DEFINES = ("ZCLI", "Zcli")              # symbols of the command line in every check


@dataclass
class Probe:
    item: str                           # ids of the catalog, separated by spaces
    what: str                           # the variant, for the groups and the register
    files: list                         # texts
    code: str = None                    # None: accepted; else the codes of which one must be reported, "TK1002|TK2038"
    rule: str = ""
    warn: object = None                 # {(file, line)} of TK0015, or None: not compared
    target: str = "F2"
    solo: bool = False                  # has a program of its own: compiled alone
    line: tuple = None                  # (file, line) of the error; from the mark

    def __post_init__(self):
        if self.line is None:
            for k, t in enumerate(self.files):
                for n, x in enumerate(t.split("\n"), 1):
                    if MARK in x:
                        self.line = (k, n)

    def tagged(self, tag):
        return [t.replace("§", tag) for t in self.files]

    def features(self):
        out = "accept" if self.code is None else self.code.split("|")[0]
        return [f"Static:{i}:{self.what}:{out}" for i in self.item.split()]


def accept(item, what, *files, **kw):
    return Probe(item, what, list(files), None, **kw)


def reject(item, what, code, *files, **kw):
    return Probe(item, what, list(files), code, **kw)


RULES = {}


def rule(rid, source, statement):
    RULES[rid] = (source, statement)
    return rid


@dataclass
class Result:
    codes: dict = field(default_factory=dict)           # {(file, line): {codes of errors}}
    warnings: set = field(default_factory=set)          # {(file, line)} of TK0015

    def all(self):
        return sorted({c for v in self.codes.values() for c in v})


def classify(p, r):
    """Class of the comparison: agree, agree_accept or a difference."""
    codes = r.all()
    if p.code is None:
        if codes:
            return "model_accepts"
        return "agree_accept" if p.warn is None or p.warn == r.warnings else "warnings_differ"
    if not codes:
        return "takt_accepts"
    want = set(p.code.split("|"))
    if not want & set(codes):
        return "code_differs"
    if p.line is not None and not want & r.codes.get(p.line, set()):
        return "line_differs"
    return "agree"


GOOD = ("agree", "agree_accept")
