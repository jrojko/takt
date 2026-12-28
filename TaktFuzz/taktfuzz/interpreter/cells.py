"""Interpreter of fragment 7: blocks (out arguments, arrays of instances and their handlers are in `calls`)."""
from ..ast import cells as K
from .scalars import EXEC


def block(it, s):
    it.feat(s, "Block")
    it.under(s, it.block, s.body)


EXEC[K.Block] = block
