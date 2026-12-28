"""X/Y register maps (.mapx/.mapy) for a project compiled in the Mosaic GUI.

MosaicL writes Sysgen/<project>.mapx and .mapy (inputs X, outputs Y of the I/O images); the Mosaic GUI does not, which
is the only way to build for series K. The symbol table ([MxLookupTable]) in the compiled <project>.prg holds what is
needed (records "NAME \\0 <comment, usually empty> \\0 VALUE"):

  * root I/O variables:  R0_P1_IN -> "T_MOD_IN %X4"; elementary ones carry the width in the address: "%X15" (byte),
    "%XW17", "%XL..", "%XF19" (REAL), "%X16.0" (BOOL); arrays: "%X9" / "%X1.0" (BOOL) / "T_B3 %X12" (element type),
    their array type comes from the IEC name list "in_ba \\0 T_BA10"
  * type definitions:    T_MOD_IN -> "TBIN_DI8 DI,REAL AI1";  T_S1 -> "BOOL A,ALIGNED BOOL [16] ARR,ALIGNED BOOL B,BYTE N";
    T_STAT_ARRAY -> "BYTE[32]";  T_BA10 -> "BOOL[16]" (BOOL arrays are rounded up to whole bytes)
  * modules behind CIB/COI masters: R8_P1_OUT -> "TCIB_..._OUT __ABSOLUTE(R0_P2_CIB_OUT~R8_P1_OUT)"
  * AT aliases:          TLACITKO -> "R0_P1_IN~DI~DI1", PAS2Z -> "IN_AS[2]~Z"

Layout (MosaicL maps and .pub of experiment X10 and of the real project): no alignment; consecutive BOOL members share
the bits of a byte, an ALIGNED member and every non-BOOL member start at the next whole byte; BOOL arrays are packed
8 elements per byte from bit 0 of a whole byte; arrays of other types (structures too) are placed element after element.
An anonymous BOOL array (x : ARRAY[..] OF BOOL) looks like a single BOOL root ("%X23.0"): it is taken as an array when
the .prg indexes it (NAME[i] in aliases or code), its length runs up to the next root (last root: highest index used).
Elementary roots without a type get it from the width (none BYTE, W INT, L DINT, F REAL) unless the .pub names it.
Output uses the MosaicL line format so mosaic_sim.parse_map reads it unchanged.

Every run also cross-checks the X/Y rows of <project>.pub (written by Mosaic with "Generovat soubor PUBLIC", addresses
straight from the compiler) against the computed layout; any difference or unresolved .pub row -> exit code 1.

usage: prg_iomap.py <project dir> [--compare <MosaicL .mapx/.mapy> ...] [--force] [--no-write] [--out <dir>]
Existing .mapx/.mapy (from MosaicL) are left untouched unless --force; --no-write only checks (e.g. a foreign project);
--out writes the maps to another folder (e.g. to compare with the MosaicL maps of the same project).
"""
import os
import re
import sys

SIZES = {"BYTE": 1, "USINT": 1, "SINT": 1, "CHAR": 1, "INT": 2, "UINT": 2, "WORD": 2, "DINT": 4, "UDINT": 4, "DWORD": 4,
         "REAL": 4, "TIME": 4, "POINTER": 4, "LREAL": 8, "LINT": 8, "ULINT": 8, "LWORD": 8, "DATE_AND_TIME": 4, "DATE": 4,
         "TIME_OF_DAY": 4}
BY_WIDTH = {"": "BYTE", "W": "INT", "L": "DINT", "F": "REAL"}
WIDTH = {2: "W", 4: "L"}   # MosaicL prefix in the rows (REAL: F); mosaic_sim only needs zone, byte, bit and type
_REC = re.compile(rb"([A-Za-z_][\w~.$]*)\x00\x00([^\x00]*)\x00")
_ROOT = re.compile(r"^(?:(\w+) )?%([XY])([LWF]?)(\d+)(?:\.(\d))?$")
_MEMBER = r"(?:ALIGNED )?\w+(?: ?\[\d+\])? \w+"
_MEMBERS = re.compile(rf"^{_MEMBER}(?:,{_MEMBER})*$")
_ARRAY = re.compile(r"^(\w+)\[(\d+)\]$")


class Root:
    def __init__(self, typ, zone, width, byte, bit):
        self.typ, self.zone, self.width, self.byte, self.bit = typ, zone, width, byte, bit
        self.guessed = False   # type only from the address width


def read_prg(path):
    data = open(path, "rb").read()
    types, roots = {}, {}
    for m in _REC.finditer(data):
        key, val = m.group(1).decode("cp1250", "replace"), m.group(2).decode("cp1250", "replace")
        r = _ROOT.match(val)
        if r:
            roots[key.upper()] = Root(r.group(1), r.group(2), r.group(3), int(r.group(4)),
                                      int(r.group(5)) if r.group(5) is not None else None)
        elif key.isupper() and (_MEMBERS.match(val) or _ARRAY.match(val)) and key not in SIZES:
            types.setdefault(key, val)
    # "QBA11 -> OUT_BA[11]" (AT alias of an element) looks like an array type: keep arrays of known element types only
    for key in [k for k, v in types.items() if _ARRAY.match(v)]:
        elem = _ARRAY.match(types[key]).group(1).upper()
        if elem not in SIZES and elem != "BOOL" and (elem not in types or _ARRAY.match(types[elem])):
            del types[key]

    def name_list_type(name):
        # IEC name list "in_ba \0 T_BA10" (the same name also ends AT alias records -> accept a known type only)
        found = [m.group(1).decode().upper()
                 for m in re.finditer(rb"(?i)\x00" + re.escape(name.encode()) + rb"\x00(\w+)\x00", data)]
        return next((t for t in found if t in types), None)

    ordered = {z: sorted((r.byte, n) for n, r in roots.items() if r.zone == z) for z in "XY"}
    for name, root in roots.items():
        listed = name_list_type(name)
        if root.typ:
            a = _ARRAY.match(types.get(listed or "", ""))
            if a and a.group(1) == root.typ.upper():   # array of structures: the root names the element type
                root.typ = listed
            continue
        if listed:
            root.typ = listed
            continue
        if root.bit is not None:
            # BOOL or anonymous BOOL array: array only if the program indexes it
            idx = [int(i) for i in re.findall(rb"(?i)(?<![\w~])" + re.escape(name.encode()) + rb"\[(\d+)\]", data)]
            if not idx:
                root.typ = "BOOL"
                continue
            following = [b for b, n in ordered[root.zone] if b > root.byte]
            count = (following[0] - root.byte) * 8 if following else (max(idx) // 8 + 1) * 8
            root.typ = f"BOOL[{count}]"
            continue
        root.typ, root.guessed = BY_WIDTH[root.width], True

    # Modules behind a CIB/COI master are members of the master's image structure:
    #   R8_P1_OUT \0\0 TCIB_C_HM_1113M_OUT __ABSOLUTE(R0_P2_CIB_OUT~R8_P1_OUT)
    absolute = {}
    for m in _REC.finditer(data):
        a = re.match(r"^\w+ __ABSOLUTE\(([\w~]+)\)$", m.group(2).decode("cp1250", "replace"))
        if a:
            absolute[m.group(1).decode("cp1250", "replace").upper()] = a.group(1).upper()

    def resolve(path):
        head, _, rest = path.partition("~")
        for _ in range(8):   # nested masters
            base = head.split("[")[0]
            if base not in absolute:
                break
            head, _, inner = absolute[base].partition("~")
            rest = inner + ("~" + rest if rest else "")
        return head + ("~" + rest if rest else "")

    # AT aliases of I/O members: TLACITKO \0 <comment> \0 R0_P1_IN~DI~DI1 (comment usually empty; the .pub lists the alias)
    aliases = {}
    for m in re.finditer(rb"(?<=\x00)(?=([A-Za-z_]\w*)\x00([^\x00]{0,200})\x00([A-Za-z_][\w~\[\]]*)\x00)", data):
        key, val = m.group(1).decode("cp1250", "replace").upper(), m.group(3).decode("cp1250", "replace").upper()
        if key in roots:
            continue
        head = val.split("~")[0].split("[")[0]
        if head in roots or head in absolute:
            aliases[key] = resolve(val)
    for name in absolute:   # the module name itself (R8_P1_OUT~DOS~DO6 in a .pub)
        aliases.setdefault(name, resolve(name))
    return types, roots, aliases


def _members(definition):
    """[(type, name, aligned)] of a structure definition; "ALIGNED BOOL [16] ARR" -> ("BOOL[16]", "ARR", True)."""
    out = []
    for member in definition.split(","):
        tokens = member.split()
        aligned = tokens[0] == "ALIGNED"
        if aligned:
            tokens = tokens[1:]
        out.append(("".join(tokens[:-1]).upper(), tokens[-1], aligned))
    return out


class Layout:
    def __init__(self, types):
        self.types = types

    def place(self, typ, name, byte, rows, bit=None):
        """Places typ at byte; returns the first free byte after it. rows get (byte, bit, leaf type, name)."""
        typ = typ.upper()
        if typ == "BOOL":
            rows.append((byte, bit or 0, "BOOL", name))
            return byte + 1
        if typ in SIZES:
            rows.append((byte, None, typ, name))
            return byte + SIZES[typ]
        a = _ARRAY.match(typ) or _ARRAY.match(self.types.get(typ, ""))
        if a:
            return self.place_array(a.group(1), int(a.group(2)), name, byte, rows)
        if typ not in self.types:
            raise SystemExit(f"prg_iomap: unknown type {typ} ({name})")
        bitpos = 0
        for mtype, mname, aligned in _members(self.types[typ]):
            full = f"{name}~{mname}" if name else mname
            if mtype == "BOOL" and not aligned:
                rows.append((byte, bitpos, "BOOL", full))
                bitpos += 1
                if bitpos == 8:
                    byte, bitpos = byte + 1, 0
                continue
            if bitpos:
                byte, bitpos = byte + 1, 0
            if mtype == "BOOL":   # ALIGNED BOOL: starts a byte, the next BOOLs may share it
                rows.append((byte, 0, "BOOL", full))
                bitpos = 1
                continue
            byte = self.place(mtype, full, byte, rows)
        return byte + (1 if bitpos else 0)

    def place_array(self, elem, count, name, byte, rows):
        if elem.upper() == "BOOL":   # packed bits from bit 0 of a whole byte, rounded up to whole bytes
            for i in range(count):
                rows.append((byte + i // 8, i % 8, "BOOL", f"{name}[{i}]{{{i}}}"))
            return byte + (count + 7) // 8
        for i in range(count):
            byte = self.place(elem, f"{name}[{i}]{{{i}}}", byte, rows)
        return byte


def render(zone, roots, layout, source):
    out = [f"'{zone}' register area map", f";* generated by prg_iomap.py from {source} (Mosaic GUI writes no .mapx/.mapy)"]
    for name, root in sorted(roots.items(), key=lambda r: (r[1].byte, r[1].bit or 0)):
        if root.zone != zone:
            continue
        typ = root.typ.upper()
        if typ == "BOOL" or typ in SIZES:   # elementary root: one header row, like MosaicL
            prefix = "F" if typ == "REAL" else WIDTH.get(SIZES.get(typ, 1), "")
            size = SIZES.get(typ, 1)
            at = f"{root.byte}.{root.bit or 0}" if typ == "BOOL" else str(root.byte)
            span = f"{at:<4}:{root.byte + size - 1:4}   " if size > 1 else f"{at:<5}\t "
            note = "  (type from the address width)" if root.guessed else ""
            out.append(f"{zone}{prefix:<3} {span}= {typ} {name}\t; {note}")
            continue
        rows = []
        end = layout.place(typ, name, root.byte, rows)
        a = _ARRAY.match(typ) or _ARRAY.match(layout.types.get(typ, ""))
        head = f"= {a.group(1)} {name} [{a.group(2)}]" if a else f"={typ} {name}"
        span = f"{root.byte:<4}:{end - 1:4}   " if end - root.byte > 1 else f"{root.byte:<4}\t "
        out.append(f"{zone}    {span}{head}\t; ")
        for byte, bit, ltype, lname in rows:
            if ltype == "BOOL":
                out.append(f"\t{zone}{byte}.{bit}\t  >> BOOL  {lname}")
            else:
                prefix = "F" if ltype == "REAL" else WIDTH.get(SIZES[ltype], "")
                out.append(f"\t{zone}{prefix}{byte}\t  > {ltype}  {lname}")
    out += ["", "No errors.", "", ";* Map completed.", ""]
    return "\r\n".join(out)


def leaves(path):
    """(zone, byte, bit, type, name) of every leaf row and elementary root of a map file, for --compare.
    Array index notes ({3}, {@} of the padding of BOOL arrays) are dropped: the .prg does not know the declared length."""
    leaf = re.compile(r"^\s+([XY])[LWF]?(\d+)(?:\.(\d))?\s+>+\s*(\w+)\s+([\w~\[\]{}@]+)")
    root = re.compile(r"^([XY])[LWF]?\s+(\d+)(?:\.(\d))?\s*(?::\s*[\d.]+\s*)?=\s*(\w+)\s+(\w+)\s*;")   # elementary roots
    out = set()
    for line in open(path, encoding="cp1250", errors="replace"):
        m = leaf.match(line) or root.match(line)
        if m and (m.re is leaf or m.group(4).upper() in SIZES or m.group(4).upper() == "BOOL"):
            name = re.sub(r"\{[^}]*\}", "", m.group(5)).upper()
            bit = int(m.group(3)) if m.group(3) else (0 if m.group(4).upper() == "BOOL" else None)
            out.add((m.group(1), int(m.group(2)), bit, m.group(4).upper(), name))
    return out


def computed_leaves(roots, layout):
    """name -> (zone, byte, bit, type) of every leaf; roots whose type cannot be laid out are listed in errors."""
    out, errors = {}, []
    for name, root in roots.items():
        rows = []
        try:
            layout.place(root.typ, name, root.byte, rows, root.bit)
        except SystemExit as e:
            errors.append(f"{name}: {e}")
            continue
        for byte, bit, ltype, lname in rows:
            out[re.sub(r"\{[^}]*\}", "", lname).upper()] = (root.zone, byte, bit, ltype)
    return out, errors


def check_pub(pub_path, roots, aliases, layout):
    """Cross-check: X/Y rows of the Mosaic .pub (addresses straight from the compiler) against the layout computed from
    the .prg. The .pub names AT aliases (Tlacitko -> R0_P1_IN~DI~DI1) or member paths. Returns the number of mismatches.
    A root whose type was only guessed from the address width takes the type of its .pub row (same size only)."""
    leaves_, errors = computed_leaves(roots, layout)
    checked, mismatches, unresolved, other = 0, [], [], 0
    row = re.compile(r"^(\S+)\s+([RXY])\s+(\w)\s+(\d+)\s+(?:\.(\d)\s+)?(\w+)\s+PUB_\w+")
    for line in open(pub_path, encoding="cp1250", errors="replace"):
        m = row.match(line)
        if not m:
            continue
        name, zone, byte, bit, typ = m.group(1), m.group(2), int(m.group(4)), m.group(5), m.group(6).upper()
        if zone == "R":
            other += 1   # R zone: the .prg has no addresses (the .map has them)
            continue
        key = name.upper().replace(".", "~")
        head, _, rest = key.partition("~")
        path = aliases.get(key) or (aliases[head] + "~" + rest if rest and head in aliases else key)
        got = leaves_.get(path)
        if got is None:
            unresolved.append(name)
            continue
        root = roots.get(path)
        if root is not None and root.guessed and SIZES.get(typ) == SIZES.get(root.typ):
            root.typ, root.guessed = typ, False   # e.g. %XW17 is UINT, not INT
            got = (got[0], got[1], got[2], typ)
        checked += 1
        want = (zone, byte, int(bit) if bit is not None else (0 if typ == "BOOL" else None), typ)
        if got != want:
            mismatches.append((name, path, "pub", want, "prg", got))
    print(f"prg_iomap: .pub check {os.path.basename(pub_path)}: {checked} X/Y rows compared, {len(mismatches)} different, "
          f"{len(unresolved)} not found in the .prg layout, {other} R rows not applicable")
    for mm in mismatches[:20]:
        print("  DIFFERENT", mm)
    if unresolved:
        print("  not found:", unresolved[:20])
    for e in errors[:10]:
        print("  layout skipped:", e)
    return len(mismatches) + len(unresolved)


def main(argv):
    force = "--force" in argv
    no_write = "--no-write" in argv
    argv = [a for a in argv if a not in ("--force", "--no-write")]
    out_dir = None
    if "--out" in argv:
        i = argv.index("--out")
        out_dir = os.path.abspath(argv[i + 1])
        argv = argv[:i] + argv[i + 2:]
    compare = []
    if "--compare" in argv:
        i = argv.index("--compare")
        compare, argv = argv[i + 1:], argv[:i]
    project = os.path.abspath(argv[0])
    sysgen = out_dir or os.path.join(project, "Sysgen")
    prgs = [f for f in os.listdir(project) if f.lower().endswith(".prg")]
    if len({p.lower() for p in prgs}) != 1:   # case-insensitive file system: PROJ.PRG and proj.prg are one file
        raise SystemExit(f"prg_iomap: expected one .prg in {project}, found {prgs}")
    stem = os.path.splitext(prgs[0])[0]
    types, roots, aliases = read_prg(os.path.join(project, prgs[0]))
    layout = Layout(types)
    # The .pub check first: it also fixes the types guessed from the address width before the maps are written.
    pubs = [f for f in os.listdir(project) if f.lower() == stem.lower() + ".pub"]
    pub_failed = bool(pubs and roots and check_pub(os.path.join(project, pubs[0]), roots, aliases, layout))
    written = []
    for zone, ext in (("X", ".mapx"), ("Y", ".mapy")):
        target = os.path.join(sysgen, stem + ext)
        if no_write or not any(r.zone == zone for r in roots.values()):
            continue
        if os.path.exists(target) and not force and not out_dir:
            print(f"prg_iomap: {target} exists (MosaicL?), kept")
            continue
        text = render(zone, roots, layout, prgs[0])   # first compute: an error must not leave an empty map behind
        os.makedirs(sysgen, exist_ok=True)
        with open(target, "w", encoding="cp1250", newline="") as f:
            f.write(text)
        written.append(target)
    guessed = sorted(n for n, r in roots.items() if r.guessed)
    print(f"prg_iomap: {len(roots)} I/O roots, wrote {[os.path.basename(w) for w in written] or 'nothing'}"
          + (f"; type from the address width only: {guessed}" if guessed else ""))
    if pub_failed:
        return 1
    if compare:
        mine = set()
        for w in (os.path.join(sysgen, stem + e) for e in (".mapx", ".mapy")):
            if os.path.exists(w):
                mine |= leaves(w)
        ref = set()
        for c in compare:
            ref |= leaves(c)
        if mine == ref:
            print(f"prg_iomap: SAME as reference ({len(ref)} rows)")
            return 0
        print("prg_iomap: DIFFERENT; only generated:", sorted(mine - ref)[:20], "only reference:", sorted(ref - mine)[:20])
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
