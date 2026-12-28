"""Runtime test of tests/verify/Strings.takt: string[N] (D-050). argv: <host:port> <project dir>"""
import sys
from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))
R = "__ROOT~"


def s(label, name, expected, capacity):
    v = p.get_str(name if name.startswith("G_") else R + name, capacity)
    p.check(f"{label}: {name} = {expected!r}", v == expected, repr(v))


def eq(label, name, expected):
    v = p.get(R + name)
    p.check(f"{label}: {name} = {expected}", v == expected, v)


p.set("G_NIN", 42)
p.set("G_FIN", 2.5)
p.set_str("G_SIN", "1234")
settle(0.5)

s("global initial value", "G_GNAME", "Foxtrot", 20)
s("string written by the test", "G_SIN", "1234", 80)
s("literal", "SMALL", "Ahoj", 10)
s("concatenation of variable, literals and a global", "GREETING", "Ahoj, Foxtrot!", 40)
s("assignment truncates to the capacity 5", "CUT", "Ahoj,", 5)
eq("LEN", "LEN", 14)
eq("IndexOf is zero-based", "POS", 6)
eq("IndexOf without a match", "NOTFOUND", -1)
s("string(int)", "NUMTEXT", "42", 80)
real = p.get_str(R + "REALTEXT", 80)
p.check(f"string(float) starts with 2.5: {real!r}", real.startswith("2.5"), repr(real))
eq("int(string) of a string written by the test", "PARSED", 1234)

p.check("== with a literal", p.get(R + "EQ"))
p.check("!= of two variables", p.get(R + "NE"))
p.check("< byte by byte", p.get(R + "LT"))
p.check(">= equal strings", p.get(R + "GE"))

s("LEFT", "LEFT", "Ahoj", 20)
s("RIGHT", "RIGHT", "Foxtrot!", 20)
s("Substring(6, 3): 3 bytes from index 6", "MID", "Fox", 20)
s("Insert(2, 'XY'): XY starts at index 2", "INS", "AhXYoj", 20)
s("Remove(0, 2)", "DEL", "oj, Foxtrot!", 20)
s("Replace(1, 2, '**')", "REP", "A**j", 20)
s("s = s.Left(3) + '-' + s reads the old value", "SELF", "abc-abcdef", 20)

text = p.get_str(R + "MSG~TEXT", 16)
p.check(f"string field of a struct: default 'init', appended every cycle, truncated to 16: {text!r}",
        text.startswith("init/") and len(text) == 16, repr(text))
s("struct with a string copied as a block", "MSGCOPY~TEXT", text, 16)
eq("other field of the copy", "MSGCOPY~CODE", 42)
s("value parameter string[10] and out parameter", "VIAOUT", "Hi Foxtrot", 20)
s("function returning a string", "VIAVALUE", "Ahoj, Foxtrot!", 20)
p.check("the function ran", p.get(R + "ECHOES") > 0)

s("ConvertLib STRING_TO_UPPER(ref string[80])", "UPPER", "AHOJ, FOXTROT!", 80)
eq("its result (length)", "UPPERLEN", 14)
eq("ConvertLib STRING_TO_INT_EX(input string[80])", "EXPARSED", 321)
fmt = p.get_str(R + "FORMATTED", 80)
p.check(f"ToStringLib DINT_TO_STRINGF returns a string containing 42: {fmt!r}", "42" in fmt, repr(fmt))
s("local string starts empty, string function result", "LOCAL3", "0xy", 3)
p.check("comparison of Czech literals", p.get(R + "CZECH"))
s("CP1250 bytes of a Czech literal", "CZTEXT", "Žluťoučký kůň", 20)

p.set("G_NIN", -7)
p.set_str("G_SIN", "-55")
settle(0.3)
s("string(int) negative", "NUMTEXT", "-7", 80)
eq("int(string) negative", "PARSED", -55)
p.finish()
