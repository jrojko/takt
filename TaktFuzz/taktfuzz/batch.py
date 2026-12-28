"""Batch format (ch. 7.2): many independent cases in one Takt program.

A case without a component world is its own `type` with its own fields and one method per step. A case that
instantiates a world (fragments 5-7) lives directly in the program: its fields are program members with the prefix
`c<i>_`, its event handlers and steps are program members too (handlers and initialized references to interfaces
are allowed only in the program).

The program runs step k of every case in cycle k and copies the observed columns of each case into its own rows of
the result arrays, one per kind: obsI (integers, bool, time and tod), obsF (float), obsD (double), obsS (strings),
obsT (date and dt, read as LREAL seconds and compared in whole milliseconds):
obsX[offsetX(case) + step * columnsX(case) + j]. `step` counts the finished steps; the runner waits for it to reach
the number of steps and reads every array in one block. The expected values are one flat list: all of obsI, then
obsF, obsD, obsS and obsT.

A batch with a cyclic case (Case.cyclic: ticks, or a construct that depends on the time) lasts A.PERIOD cycles per step:
the step runs in the first of them, the snapshot is taken at the end of the last one. Such a program also logs
Cycle.Now of startup and of every cycle (`clock`), and the expected values are computed again from the observed log
(`given`), so they are exact although the time of the simulator is not repeatable. `skew` counts the cycles in which
Cycle.Now changed (expected 0). Both stand at the end of the flat list, the log is not compared.
"""
import hashlib
import json
import random
import re

from . import dress as dressing
from . import rules as _rules, interpreter as _interp, printer as _printer  # noqa: F401  (register fragments)
from .ast import flow as F
from .ast import scalars as A
from .ast import world
from .ast.bits import enum_lines
from .ast.types import BOOL, DOUBLE, ENUMS, FLOAT, UINT, is_bits, is_date, is_enum, is_str, is_temporal
from .coverage.core import Coverage
from .generator.cases import make_case
from .interpreter.scalars import observe, run_case
from .printer import scalars as P
from .printer.decls import global_lines
from .rules.scalars import check_case
from .semantics.reals import same

GENERATOR_VERSION = "f16.6"       # change whenever the same seed would give a different program
KINDS = "IFDST"
STATEMENTS = (A.If, F.Switch) + F.LOOPS      # counted besides the stores
ARRAYS = {"I": ("obsI", "int", "i"), "F": ("obsF", "float", "f"), "D": ("obsD", "double", "d"),
          "S": ("obsS", "string[32]", "s32"), "T": ("obsT", "dt", "t")}
S_CAP = 32
BYTES = {"I": 4, "F": 4, "D": 8, "S": S_CAP + 1, "T": 8}
RESULT_LIMIT = 58000            # bytes of the results the runner can address (EPSNET: 64 KiB of the register space, with globals)


def kind_of(t):
    if t == FLOAT:
        return "F"
    if t == DOUBLE:
        return "D"
    if is_str(t):
        return "S"
    if is_date(t):
        return "T"
    return "I"


def path_text(path, prefix, globals_=()):
    out = path[0] if path[0] in globals_ else prefix + path[0]
    for p in path[1:]:
        if isinstance(p, tuple):
            out += f"[{', '.join(str(k) for k in p)}]"
        else:
            out += f"[{p}]" if isinstance(p, int) else f".{p}"
    return out


def distinct(cases):
    """The cases with every generated world declared under names of its own: a variant of a case in the same batch has its
    own types and globals."""
    seen, out = set(), []
    for c in cases:
        tag = getattr(c.world, "name", None)
        if tag in seen and tag is not None:
            new = tag
            while new in seen:
                new += "x"
            c = A.from_json(json.loads(json.dumps(A.to_json(c)).replace(tag, new)))
            tag = new
        seen.add(tag)
        out.append(c)
    return tuple(out)


class Batch:
    def __init__(self, cases, steps, dress=None):
        self.dress = dress                      # [seed, kinds] of the dressing of the text (dress/), or None
        self.cases = distinct(cases)
        self.steps = steps
        self.columns = [observe(c) for c in self.cases]
        self.count = {k: 0 for k in KINDS}
        self.offsets = {k: [] for k in KINDS}
        for cols in self.columns:
            for k in KINDS:
                self.offsets[k].append(self.count[k])
                self.count[k] += steps * sum(1 for _, t in cols if kind_of(t) == k)
        self.size = sum(self.count.values())
        self.cyclic = [i for i, c in enumerate(self.cases) if c.cyclic()]
        self.period = A.PERIOD if self.cyclic else 1
        self.cycles = self.steps * self.period

    def fitting(self):
        """The batch, without the last cases when the results would not fit below 64 KiB."""
        size = 0
        for i, cols in enumerate(self.columns):
            size += self.steps * sum(BYTES[kind_of(t)] for _, t in cols)
            if size > RESULT_LIMIT:
                return Batch(self.cases[:i], self.steps, self.dress)
        return self

    def in_program(self, i):
        return bool(self.cases[i].world)

    def prefix(self, i):
        return f"c{i}_" if self.in_program(i) else f"c{i}."

    # --- text

    def program(self, name="Batch"):
        """The text for the compiler; a dressed one may hold more files (dress.files)."""
        text = self.plain(name)
        return dressing.dress(text, *self.dress) if self.dress else text

    def plain(self, name="Batch"):
        lines = []
        worlds = []
        for c in self.cases:
            w = c.world_obj()
            if w is not None and w.name not in [x.name for x in worlds]:
                worlds.append(w)
        structs = set()
        for c in self.cases:
            structs |= world.structs_used(c)
        text = "\n".join(line for w in worlds if w.decl is not None for line in w.type_lines())
        structs |= {name for name in world.STRUCTS if re.search(rf"\b{name}\b", text)}
        lines += world.struct_lines(structs)
        for c in self.cases:
            if any(f.scope for f in c.fields):
                lines += global_lines(c) + [""]
        for w in worlds:
            lines += w.type_lines()
            lines.append("")
        for i, c in enumerate(self.cases):
            if not self.in_program(i):
                lines += P.case_type(c, f"Case{i}")
                lines.append("")
        lines += [f"program {name}", "{"]
        # the runner reads these: first, so that they stay below 64 KiB of the register space (an EPSNET address
        # has two bytes) also when the members of world cases are large
        lines.append("    int step;")
        if self.cyclic:
            lines += [f"    int[{self.cycles + 1}] clock;", "    int skew;", "    int sub;"]
        for k in KINDS:
            n = self.count[k]
            if n or k == "I":
                arr, t, _ = ARRAYS[k]
                decl = f"string[{S_CAP}][{n}]" if k == "S" else f"{t}[{max(n, 1)}]"
                lines.append(f"    {decl} {arr};")
        for i, c in enumerate(self.cases):
            if self.in_program(i):
                lines += ["    " + x for x in c.world_obj().case_members(c, f"c{i}_")]
            else:
                lines.append(f"    Case{i} c{i};")
        lines.append("")
        for i, c in enumerate(self.cases):
            if self.in_program(i):
                p = P.Printer(c.world_obj().program_names(c), f"c{i}_")
                for method, step in P.blocks_of(c):
                    lines += [f"    void C{i}{method}()", "    {"]
                    lines += p.block(step, "        ")
                    lines.append("    }")
        if self.cyclic:
            lines += self.cyclic_takt()
        else:
            lines += self.plain_takt()
        lines.append("}")
        text = "\n".join(lines) + "\n"
        enums = {name for name in ENUMS if re.search(rf"\b{name}\b", text)}
        return "".join(line + "\n" for line in enum_lines(enums)) + text

    def call(self, i, method):
        return f"C{i}{method}();" if self.in_program(i) else f"c{i}.{method}();"

    def observation(self, i, k):
        """The copies of the columns of case i after step k."""
        lines = []
        for kind in KINDS:
            cols = [(p, t) for p, t in self.columns[i] if kind_of(t) == kind]
            base = self.offsets[kind][i] + k * len(cols)
            shared = {f.name for f in self.cases[i].fields if f.scope}
            for j, (p, t) in enumerate(cols):
                lines.append(f"            {ARRAYS[kind][0]}[{base + j}] = {snap(path_text(p, self.prefix(i), shared), t)};")
        return lines

    def plain_takt(self):
        """The members that run a batch without ticks. The size of the results chooses the form of the native processes
        (chapter 11): Takt alone, two [Cycle] methods in the order of their declarations, or the snapshots in P64."""
        def chain(body):
            out = []
            for k in range(self.steps):
                out += [f"        {'if' if k == 0 else 'else if'} (step == {k})", "        {"]
                for i in range(len(self.cases)):
                    out += body(i, k)
                out.append("        }")
            return out

        def call(i, k):
            return [f"            {self.call(i, f'S{k}')}"]
        advance = [f"        if (step < {self.steps})", "        {", "            step = step + 1;", "        }", "    }"]
        form = self.size // self.steps % 3
        if form == 0:
            return ["    void Takt()", "    {"] + chain(lambda i, k: call(i, k) + self.observation(i, k)) + advance
        return ["    [Cycle]", "    void Takt()", "    {"] + chain(call) + ["    }", "    [Cycle]" if form == 1 else "    [EndCycle]",
                                                                             "    void Watch()", "    {"] + chain(self.observation) + advance

    def cyclic_takt(self):
        """The members that run a cyclic batch: the handlers of startup, cycleStart and cycleEnd, or methods with the
        attributes (R09, R11), and Takt."""
        def ticks(k):
            return [f"        {self.call(i, P.TICKS[k])}" for i, c in enumerate(self.cases) if c.ticks]

        def member(event, attribute, lines):
            head = [f"    on {event}"] if self.size % 2 else [f"    [{attribute}]", f"    void {attribute}Phase()"]
            return head + ["    {"] + lines + ["    }"]
        guard = [f"        if (step >= {self.steps}) {{ return; }}"]
        out = member("startup", "Startup", ["        clock[0] = (int)Cycle.Now;", *ticks(A.STARTUP)])
        out += member("cycleStart", "CycleStart",
                      guard + [f"        clock[1 + step * {self.period} + sub] = (int)Cycle.Now;", *ticks(A.BEGIN)])
        out += member("cycleEnd", "CycleEnd", guard + ticks(A.END))
        two = self.size // 2 % 2                        # two [Cycle] methods in the order of their declarations
        out += [*(["    [Cycle]"] if two else []), "    void Takt()", "    {", *guard, "        if (sub == 0)", "        {"]
        for k in range(self.steps):
            out += [f"            {'if' if k == 0 else 'else if'} (step == {k})", "            {"]
            out += [f"                {self.call(i, f'S{k}')}" for i in range(len(self.cases))]
            out.append("            }")
        out += ["        }", *ticks(A.BODY),
                f"        if ((int)Cycle.Now != clock[1 + step * {self.period} + sub]) {{ skew = skew + 1; }}",
                *(["    }", "    [Cycle]", "    void Watch()", "    {", *guard] if two else []), "        sub = sub + 1;", f"        if (sub == {self.period})", "        {"]
        for k in range(self.steps):
            out += [f"            {'if' if k == 0 else 'else if'} (step == {k})", "            {"]
            for i in range(len(self.cases)):
                out += ["    " + x for x in self.observation(i, k)]
            out.append("            }")
        return out + ["            sub = 0;", "            step = step + 1;", "        }", "    }"]

    def reads(self):
        """[(symbol, struct format, count)] of the result arrays, in the order of the expected values."""
        extra = [("__root.clock", "i", self.cycles + 1), ("__root.skew", "i", 1)] if self.cyclic else []
        return [(f"__root.{ARRAYS[k][0]}", ARRAYS[k][2], self.count[k]) for k in KINDS if self.count[k]] + extra

    # --- expectations

    def given(self, observed, coverage=None):
        """The expected values for the run that gave the observed ones: its clock decides the timed results."""
        clock = observed[self.size:self.size + self.cycles + 1] if self.cyclic else None
        return self.expected(coverage, None if clock is None or None in clock else clock)       # None: not from a run

    def expected(self, coverage=None, clock=None):
        """Flat list like the result arrays: a value, or None for a value defined by the target."""
        per_kind = {k: [] for k in KINDS}
        for c, cols in zip(self.cases, self.columns):
            rows, _ = run_case(c, check_case(c), coverage, clock)
            for row in rows:
                for kind in KINDS:
                    per_kind[kind] += [v for v, (_, t) in zip(row, cols) if kind_of(t) == kind]
        extra = [None] * (self.cycles + 1) + [0] if self.cyclic else []
        return [v for k in KINDS for v in per_kind[k]] + extra

    def locate(self, index):
        """flat index -> (case, step, column)"""
        base = 0
        for kind in KINDS:
            if index < base + self.count[kind]:
                index -= base
                for i, cols in enumerate(self.columns):
                    kc = [p for p, t in cols if kind_of(t) == kind]
                    lo = self.offsets[kind][i]
                    if lo <= index < lo + self.steps * len(kc):
                        k, j = divmod(index - lo, len(kc))
                        return i, k, path_text(kc[j], "")
            base += self.count[kind]
        if self.cyclic and index <= base + self.cycles + 1:
            index -= base
            return self.cyclic[0], self.steps - 1, "skew" if index > self.cycles else f"clock[{index}]"
        raise IndexError(index)

    def statements(self):
        return sum(1 for c in self.cases for n in A.walk(c.code()) if hasattr(n, "writes") or isinstance(n, STATEMENTS))

    def to_json(self):
        return {"steps": self.steps, "cases": [A.to_json(c) for c in self.cases]} | ({"dress": self.dress} if self.dress else {})

    @staticmethod
    def from_json(data):
        return Batch([A.from_json(c) for c in data["cases"]], data["steps"], data.get("dress"))

    def sub(self, indices):
        return Batch([self.cases[i] for i in indices], self.steps, self.dress)


def differences(expected, observed):
    """Indices where a compared value differs (None is not compared; NaN equals NaN)."""
    return [i for i, (e, g) in enumerate(zip(expected, observed)) if e is not None and not same(e, g)]


def snap(path, t):
    if t == BOOL:
        return f"({path} ? 1 : 0)"
    if t == UINT or is_bits(t) or is_enum(t) or is_temporal(t) and not is_date(t):
        return f"(int){path}"
    return path


def batch_seed(run_seed, index):
    return int.from_bytes(hashlib.sha256(f"{run_seed}:{index}".encode()).digest()[:8], "little") >> 1


def generate(seed, cases=40, steps=3, targeting=None, **kw):
    """A batch of `cases` cases; with targeting (coverage/targets.py) chosen from a pool of candidates."""
    rng = random.Random(seed)
    if targeting is None or targeting.pool <= 1:
        return Batch([make_case(rng, steps=steps, **kw) for _ in range(cases)], steps).fitting()
    pool = [make_case(rng, steps=steps, **kw) for _ in range(round(targeting.pool * cases))]
    return Batch(targeting.select(pool, cases), steps).fitting()


def structural(batch):
    cov = Coverage()
    for c in batch.cases:
        for n in A.walk(c.code()):
            cov.structural[type(n).__name__] += 1
    return cov


def digest(text):
    return hashlib.sha256(text.encode()).hexdigest()


def dumps(obj):
    return json.dumps(obj, separators=(",", ":"))
