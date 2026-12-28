"""Runtime test of tests/verify/StringArrays.takt: arrays of strings string[N][M] (D-051).
argv: <host:port> <project dir>"""
import sys
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
R = "__ROOT~"


def s(label, name, expected, capacity):
    v = p.get_str(name if name.startswith("G_") else R + name, capacity)
    p.check(f"{label}: {name} = {expected!r}", v == expected, repr(v))


def e(label, name, index, expected, capacity):
    v = p.get_str_elem(name if name.startswith("G_") else R + name, index, capacity)
    p.check(f"{label}: {name}[{index}] = {expected!r}", v == expected, repr(v))


p.set("G_IDX", 1)
p.set_str("G_GIN", "Zed")
settle(0.4)

e("member array initializer", "NAMES", 0, "Alice", 20)
e("constant index write", "NAMES", 2, "Cyril", 20)
e("element written from a global string", "NAMES", 4, "Zed", 20)
e("initializer element kept", "NAMES", 3, "Dora", 20)
s("dynamic index read", "PICKED", "Bob", 20)
s("constant index read", "CONSTPICK", "Dora", 20)
total = p.get(R + "TOTALLEN")
p.check(f"foreach over the array: total length 5+3+5+4+3 = 20", total == 20, total)
s("concatenation of elements", "JOINED", "Alice,Bob", 40)
p.check("element compared with a literal", p.get(R + "FOUND"))
e("global array initializer", "G_GDAYS", 0, "Po", 12)
eq_len = p.get(R + "LENOFDAY")
p.check("LEN of a global element", eq_len == 2, eq_len)
s("struct field default", "CONTACT~NAME", "Jana", 16)
e("struct array-of-strings default", "CONTACT~PHONES", 1, "222", 8)
s("element of a struct field read", "PHONE2", "222", 8)
e("element of a struct field written", "CONTACT~PHONES", 0, "999", 8)
e("element assignment truncates to the capacity 4", "SHORTONES", 1, "abcd", 4)
e("dynamic index source into a constant index target", "SHORTONES", 2, "Bob", 4)
s("local array of strings with start values, function result", "FROMLOCAL", "yyYyyY", 10)
e("element of an array in an element of a struct array (idx % 2)", "CONTACTS[1]~PHONES", 1, "Alice", 8)

p.set("G_IDX", 0)
settle(0.3)
s("dynamic index 0", "PICKED", "Alice", 20)
s("local array starts again from its start values", "FROMLOCAL", "xyyY", 10)
e("dynamic index 0 into the struct array", "CONTACTS[1]~PHONES", 0, "Alice", 8)
p.set("G_IDX", 4)
settle(0.3)
s("dynamic index 4", "PICKED", "Zed", 20)
p.finish()
