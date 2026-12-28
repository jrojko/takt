"""D-074 phase B experiment: the R-zone layout of a published ST struct in Mosaic (F2 and K), predicted by one rule and compared with
the .map of ProbePublicLayout and ProbePublicLayout2. Build both probes first (F2 and K):
  tests\\Integration\\Run-All.ps1 -Mode Compile -Target F2 -Programs ProbePublicLayout,ProbePublicLayout2   (and -Target K)
Rule (identical in F2 and K, 387 cells): members are packed in declaration order without alignment; consecutive BOOLs share a byte
(bit 0 first, the ninth BOOL opens the next byte); every other member, bool array, nested struct and string starts on a fresh byte;
sizes: USINT 1, INT 2, DINT/REAL 4, LREAL 8, STRING[n] n+1, bool[n] ceil(n/8) bytes; a struct ends on its last used byte; the roots
follow each other in declaration order without a gap, so the elements of a [Public(names)] array are roots with one stride."""
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, '..'))
from mosaic_sim import parse_map  # noqa: E402

WORK = os.path.join(HERE, '..', '..', '..', 'integration-work')
SIZE = {'bool': None, 'byte': 1, 'short': 2, 'ushort': 2, 'int': 4, 'uint': 4, 'float': 4, 'double': 8,
        'time': 4, 'tod': 4, 'date': 8, 'dt': 8, 'enum8': 1, 'enum16': 2, 'enum32': 4}
B, I, SH, BY, F, D, U, TM, TD, DA, DT, E8, E16, E32 = (('prim', n) for n in ('bool', 'int', 'short', 'byte', 'float', 'double', 'ushort', 'time', 'tod', 'date', 'dt', 'enum8', 'enum16', 'enum32'))


def size_of(t, structs):
    kind = t[0]
    if kind == 'prim':
        return SIZE[t[1]]
    if kind == 'string':
        return t[1] + 1
    if kind == 'array':
        return (t[1] + 7) // 8 if t[2] == B else t[1] * size_of(t[2], structs)
    return layout(structs[t[1]], structs)[1]


def layout(fields, structs):
    """({member: (byte, bit or None)}, size in bytes)"""
    pos, bit, offs = 0, None, {}
    for name, t in fields:
        if t == B:
            if bit is None or bit == 8:
                bit = 0
                pos += 1
            offs[name] = (pos - 1, bit)
            bit += 1
        else:
            bit = None
            offs[name] = (pos, None)
            pos += size_of(t, structs)
    return offs, pos


def flatten(prefix, t, base, structs, out):
    kind = t[0]
    if kind == 'struct':
        offs, _ = layout(structs[t[1]], structs)
        for name, ft in structs[t[1]]:
            p = f'{prefix}~{name.upper()}'
            if ft == B:
                out[p] = (base + offs[name][0], offs[name][1])
            else:
                flatten(p, ft, base + offs[name][0], structs, out)
    elif kind == 'array':
        for i in range(t[1]):
            if t[2] == B:
                out[f'{prefix}[{i}]'] = (base + i // 8, i % 8)
            else:
                flatten(f'{prefix}[{i}]', t[2], base + i * size_of(t[2], structs), structs, out)
    elif kind == 'string':
        for i in range(t[1] + 1):
            out[f'{prefix}[{i}]'] = (base + i, None)
    else:
        out[prefix] = (base, None)


def predict(roots, structs):
    out, pos = {}, 0
    for name, t in roots:
        flatten(name.upper(), t, pos, structs, out)
        pos += size_of(t, structs)
    return out


PROBES = {
    'ProbePublicLayout': (
        {'In': [('x', B), ('y', I)],
         'S': [('a', B), ('b', BY), ('c', B), ('d', B), ('e', SH), ('f', B), ('g', I), ('h', F), ('t', ('string', 8)),
               ('fl', ('array', 3, B)), ('inner', ('struct', 'In')), ('last', BY)],
         'P': [('a', B), ('b', B)], 'W': [('a', B), ('b', I)]},
        lambda s: [('one', s('S')), ('arr', ('array', 3, s('S'))), ('n0', s('S')), ('n1', s('S')), ('n2', s('S')),
                   ('p0', s('P')), ('p1', s('P')), ('p2', s('P')), ('p3', s('P')), ('w0', s('W')), ('w1', s('W')), ('w2', s('W')),
                   ('bits', ('array', 10, B))]),
    'ProbePublicLayout2': (
        {'Bb': [('p', B), ('q', B)],
         'E': [('head', BY), ('a', B), ('wide', ('array', 9, B)), ('b', B), ('pair', ('struct', 'Bb')), ('c', B), ('d', B), ('e1', B),
               ('e2', B), ('e3', B), ('e4', B), ('e5', B), ('e6', B), ('e7', B), ('big', D), ('one', ('string', 1)),
               ('pairs', ('array', 2, ('struct', 'Bb'))), ('nums', ('array', 2, I)), ('outflag', B), ('hidden', SH), ('tail', U)],
         'Nine': [(f'b{i}', B) for i in range(9)]},
        lambda s: [('e', s('E')), ('x0', s('E')), ('x1', s('E')), ('n0', s('Nine')), ('n1', s('Nine')), ('n2', s('Nine')),
                   ('plain', ('array', 2, s('E')))]),
    'ProbePublicLayout3': (
        {'Inner': [('f', B), ('v', BY)],
         'T': [('lead', B), ('dur', TM), ('g1', B), ('clock', TD), ('day', DA), ('g2', B), ('stamp', DT), ('eb', E8), ('g3', B),
               ('es', E16), ('ei', E32), ('g4', B), ('items', ('array', 2, ('struct', 'Inner'))), ('raw', ('array', 3, BY)),
               ('wide', ('array', 2, SH)), ('g5', B), ('tail', ('string', 3))],
         'Grid': [('corner', B), ('cells', ('array', 6, BY)), ('end', B), ('pair', ('array', 2, I))],
         'Odd': [('lead', B), ('a', I), ('b', SH), ('c', BY)]},
        lambda s: [('t', s('T')), ('u0', s('T')), ('u1', s('T')), ('grid', s('Grid')), ('o0', s('Odd')), ('o1', s('Odd')), ('o2', s('Odd')),
                   ('g_copy', s('Odd'))]),
}


def main():
    failed = 0
    for probe, (structs, roots) in PROBES.items():
        pred = predict(roots(lambda n: ('struct', n)), structs)
        maps = {'F2': os.path.join(WORK, probe, 'Sysgen', probe.upper() + '.map'),
                'K': os.path.join(WORK, 'K_' + probe, 'K_D2_TON', 'Sysgen', 'K_D2_TON.map')}
        for target, path in maps.items():
            if not os.path.exists(path):
                print(f'SKIP {probe} {target}: no {path}')
                continue
            m = parse_map(path)
            bad = [(n, m.get(n), want) for n, want in pred.items() if n not in m or (m[n][1], m[n][2]) != want]
            print(f'{"FAIL" if bad else "PASS"} {probe} {target}: {len(pred)} cells predicted, {len(bad)} different {bad[:5]}')
            failed += bool(bad)
    return failed


if __name__ == '__main__':
    sys.exit(main())
