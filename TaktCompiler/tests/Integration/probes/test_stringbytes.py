import json, sys, pathlib
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1]))
from mosaic_sim import Plc, find_map, settle
endpoint, project = sys.argv[1:3]
if not endpoint.startswith("127.0.0.1:"):
    raise ValueError("This probe is only for a local simulator")
p = Plc(endpoint, find_map(project))
r = "__ROOT~"
def write(name,data):
    name = p._str_sym(name)
    p.c.write(p._zone(name), p._sym(name)[1], data+b"\0")
def read(name, capacity=48):
    name = p._str_sym(r+name)
    return p.c.read(p._zone(name), p._sym(name)[1], capacity+1).split(b"\0",1)[0]
def hexstr(s): return s.hex(" ").upper()
cases = [("ascii", b"AbCdEfZ", b"Z"), ("cp1250", bytes.fromhex("41 C8 E8 E9 8E 5A"), b"Z"),
         ("utf8", bytes.fromhex("41 C4 8C F0 9F 98 80 5A"), b"Z"),
         ("utf8-needle", bytes.fromhex("41 C4 8C F0 9F 98 80 5A"), bytes.fromhex("F0 9F 98 80"))]
literal = read("LITERALBYTES", 12)
assert literal == cases[2][1], (hexstr(literal), "literal bytes differ")
out = {"endpoint":endpoint,"literal":hexstr(literal),"cases":{}}
for label, s, needle in cases:
    write("G_SRC",s)
    write("G_NEEDLE",needle)
    settle()
    row = {"TAKT"+name:hexstr(read("TAKT"+name)) for name in ("LEFT","RIGHT","MID","INSERT","DELETE","REPLACE")}
    row.update({name:p.get(r+name) for name in ("TAKTLEN","TAKTFIND")})
    row["CUT"]=hexstr(read("CUT",2))
    row["UPPER"]=hexstr(read("UPPER",80))
    row["LOWER"]=hexstr(read("LOWER",80))
    row["UPPERLEN"]=p.get(r+"UPPERLEN")
    row["LOWERLEN"]=p.get(r+"LOWERLEN")
    row["SOURCE"]=hexstr(s)
    row["NEEDLE"]=hexstr(needle)
    out["cases"][label]=row
print(json.dumps(out, indent=2))
for label,s,needle in cases:
    row=out["cases"][label]
    expected={"LEFT":s[:2],"RIGHT":s[-2:],"MID":s[1:3],"INSERT":s[:2]+needle+s[2:],
              "DELETE":s[:2]+s[3:],"REPLACE":s[:2]+needle+s[3:]}
    for key, value in expected.items():
        assert row["TAKT"+key]==hexstr(value),(label,key,row["TAKT"+key],hexstr(value))
    assert row["TAKTLEN"] == len(s), row
    assert row["TAKTFIND"] == s.index(needle), row
    assert row["CUT"] == hexstr(s[:2]), row
    assert row["UPPER"] == hexstr(s.upper()) and row["LOWER"] == hexstr(s.lower()), row
    assert row["UPPERLEN"] == row["LOWERLEN"] == len(s), row
