"""Typing rules of fragment 7 (out parameters, blocks); the out arguments are checked in `rules.calls.argument`."""
from ..ast import cells as K
from .scalars import STMT

REF = "docs-web/src/content/docs/reference"

RULES = {
    "R-BLOCK-01": (f"{REF}/prikazy-rizeni.md", "a block { ... } opens a new scope of locals"),
}


def block(c, s):
    c.block(s.body)


STMT[K.Block] = block
