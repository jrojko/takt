"""Rewriting of immutable AST trees."""
from dataclasses import fields as dc_fields, replace

from .scalars import Node


def substitute(node, old, new):
    """Copy of `node` with the node `old` (identity) replaced by `new`; `new` may be a tuple spliced into a block."""
    if isinstance(node, tuple):
        out = []
        changed = False
        for x in node:
            if x is old:
                changed = True
                if isinstance(new, tuple):
                    out.extend(new)
                else:
                    out.append(new)
            else:
                y = substitute(x, old, new)
                changed |= y is not x
                out.append(y)
        return tuple(out) if changed else node
    if not isinstance(node, Node):
        return node
    kw = {}
    for f in dc_fields(node):
        v = getattr(node, f.name)
        if v is old and not isinstance(new, tuple):
            kw[f.name] = new
        elif isinstance(v, (Node, tuple)):
            w = substitute(v, old, new)
            if w is not v:
                kw[f.name] = w
    return replace(node, **kw) if kw else node


def map_nodes(node, fn):
    """Copy of the tree with every node n replaced by fn(n) (children first); fn returns n to keep it."""
    if isinstance(node, tuple):
        out = tuple(map_nodes(x, fn) for x in node)
        return out if any(a is not b for a, b in zip(out, node)) else node
    if not isinstance(node, Node):
        return node
    kw = {}
    for f in dc_fields(node):
        v = getattr(node, f.name)
        if isinstance(v, (Node, tuple)):
            w = map_nodes(v, fn)
            if w is not v:
                kw[f.name] = w
    return fn(replace(node, **kw) if kw else node)
