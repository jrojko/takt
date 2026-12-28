"""Dressing: a printed batch rewritten to a program that by the specification compiles to the same code (DESIGN.md, ch. 15,
block 6). It is the proof for the constructs that disappear during compilation: names, namespaces, constants, aliases,
raw literals, `static if`, attributes, trailing commas, conditional calls and directives.

`dress(text, seed, kinds)` is repeatable, and the choices of one kind do not depend on the others, so a kind can be left out.
The result is one text: a line `//~ file NAME` starts another source file, `//~ defines A,B` gives the symbols of the
command line; `files` takes it apart for the compiler.
"""
import random
from collections import Counter

from . import kinds as K
from . import lex

KINDS = {"const": K.const, "alias": K.alias, "raw": K.raw, "conditional": K.conditional, "static_if": K.static_if,
         "static_assert": K.static_assert, "attributes": K.attributes, "commas": K.commas, "order": K.order, "places": K.places,
         "rename": K.rename, "layout": K.layout, "directives": K.directives}


def dress(text, seed, kinds=tuple(KINDS), cov=None, names=None):
    """The dressed text. `cov` counts the features, `names` gets {old: new} of the renamed identifiers."""
    cov = Counter() if cov is None else cov
    ls = lex.lines(text)
    crlf = False
    for name, f in KINDS.items():
        if name in kinds:
            more = ({} if names is None else names,) if name == "rename" else ()
            crlf = f(ls, random.Random(f"{seed}:{name}"), cov, *more) or crlf
    out = lex.text_of(ls)
    return out.replace("\r\n", "\n").replace("\n", "\r\n") if crlf else out


def files(text):
    """([(name, text)], defines) of a text that `dress` wrote; an ordinary program is one file."""
    out, defines = [["batch", []]], []
    for ln in text.split("\n"):
        s = ln.rstrip("\r")
        if s.startswith(K.FILE):
            out.append([s.split()[-1], []])
        elif s.startswith(K.DEFINES):
            defines = s.split()[-1].split(",")
        else:
            out[-1][1].append(ln)
    return [(n, "\n".join(x)) for n, x in out], defines
