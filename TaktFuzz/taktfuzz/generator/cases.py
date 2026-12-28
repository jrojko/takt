"""The generator of a case: the most derived generator of the fragments in use."""
from dataclasses import replace

from ..ast import calls as C
from ..ast import flow as F
from ..ast import scalars as A
from ..ast.rewrite import map_nodes
from ..rules.calls import inferable
from ..rules.scalars import check_case
from ..ast.types import parse
from .reals import RealGen
from .scalars import ScalarGen
from .strings import StringGen
from .structs import StructGen
from .extra import ExtraGen
from .times import TimeGen
from .jsons import JsonGen
from .reactive import ReactiveGen
from .timers import TimerGen
from .calls import CallGen
from .refs import RefGen
from .cells import CellGen
from .lamps import LampGen
from .banks import BankGen
from .plants import PlantGen

# fragment -> generator of fragments 1..n; 9: the constructs of block 2 over fragments 1..4,
# 10: dates and times over fragment 9, 11: the reactive constructs over fragment 10; all of them also in every world,
# 12 and 13 are other worlds, 14 has a generated one; 15: JSON and the rest of strings over fragment 10, also in a part of
# the cases of every world
GENERATORS = {1: ScalarGen, 2: RealGen, 3: StringGen, 4: StructGen, 5: CallGen, 6: RefGen, 7: CellGen, 8: LampGen,
              9: ExtraGen, 10: TimeGen, 11: ReactiveGen, 12: TimerGen, 13: BankGen, 14: PlantGen, 15: JsonGen}
LATEST = max(GENERATORS)
# without a fragment: the generators of all worlds, each with fragments 1..4 and 9..11, and fragment 15 alone, full of JSON; BankGen half as often, because
# its large arrays take the place of other cases in the results of a batch
WORLDS = (CallGen, RefGen, CellGen, LampGen, TimerGen) * 2 + (BankGen,) + (PlantGen,) * 5 + (JsonGen,) * 2


def make_case(rng, fragment=None, **kw):
    gen = GENERATORS[fragment] if fragment else rng.choice(WORLDS)
    return infer(gen(rng, **kw).make(), rng)


def infer(case, rng, share=0.35):
    """L14: some locals of the case are written with `var`, where the value has exactly the declared type."""
    if not any(isinstance(n, C.Local) for n in locals_of(case)):
        return case
    ann = check_case(case)

    def one(n):
        if isinstance(n, C.Local) and n.value is not None and n.value.nid in ann and rng.random() < share:
            t = parse(n.type)
            if ann[n.value.nid].type == t and inferable(n.value, t):
                return replace(n, var=True)
        if isinstance(n, F.For) and len({getattr(x, "var", False) for x in n.init}) > 1:
            return replace(n, init=tuple(replace(x, var=False) for x in n.init))        # one word for all of them
        return n
    code = case.with_code(map_nodes(case.code(), one))
    if isinstance(case.world, str):
        return code
    return replace(code, world=map_nodes(case.world, one))


def locals_of(case):
    yield from A.walk(case.code())
    if not isinstance(case.world, str):
        yield from A.walk(case.world)
