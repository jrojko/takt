"""Register of the language constructs (ch. 12.1): what TaktFuzz checks of every item of the construct catalog
(TaktCompiler/docs/language-constructs/README.md).

Scope of an item:
- RUNTIME: its behaviour on the target matters; it counts as covered when a compared snapshot on L4 depended on it;
- STATIC: decided during compilation; checked without a simulator (rules on L1, or the same code as an equivalent
  program);
- OUT: not a subject of the fuzzer; the note says why.

`features` are patterns (fnmatch) of the coverage features that show the construct. `block` is the block of the plan
in DESIGN.md, ch. 12.1, that adds what is missing. An item with features and a block is covered in part (the note says
what is missing), with a block only not at all. tests/test_constructs.py keeps the register equal to the catalog and
checks that the generator really gives the features.
"""
from collections import namedtuple
from fnmatch import fnmatchcase

RUNTIME, STATIC, OUT = "runtime", "static", "out"
COVERED, PARTIAL, MISSING = "covered", "partial", "missing"

BLOCKS = {
    3: "date, time and reactive constructs",
    4: "declarations, properties, ports, events, groups",
    5: "JSON and the rest of strings",
    6: "constructs decided during compilation",
}

Item = namedtuple("Item", "scope features block note")


def run(*features, block=None, note=""):
    return Item(RUNTIME, features, block, note)


def todo(block, note=""):
    return Item(RUNTIME, (), block, note)


def checked(*features, note):
    """A static item that is done: `features` show the accepted form, the note names the rules of L1. The features are
    `Static:<item>:<variant>:<accept or code>` of the probes (statics/), `Dress:<kind>:*` of an equivalent program written
    with the construct (dress/) and those of the cases. tests/test_f16.py guards that they are really generated and that
    every probe is registered; the verdicts are compared by `python -m taktfuzz static`."""
    return Item(STATIC, features, None, note)


def out(note):
    return Item(OUT, (), None, note)


REJECTED = "rejected or deferred in the language"
INTEGRATION = "integration with Mosaic, ST, the web or Home Assistant, not the language"
OPTIMIZATION = "an optimization, not a construct; the O13 report shows it (ch. 8.4)"

ITEMS = {
    "L01": checked("Static:L01:*:accept", "Static:L01:*:TK*", "Dress:rename", "Dress:layout:*", note="identifiers, contextual words, "
                   "comments and wrong characters; the same code with other names and white space"),
    "L02": checked("Static:L02:*:accept", "Static:L02:*:TK1001", "Static:L02:*:TK*", "Static:L02:plain variable:*", "Dress:order", "Dress:file",
                   note="the same code with the declarations in another order and in more files; TK1001"),
    "L03": checked("Static:L03:*:accept", "Static:L03:*:TK10*", "Static:L03:*:TK2034", "Dress:namespace:*", note="random trees of "
                   "namespaces and using, the found declaration by a constant or a size; relative qualification is not specified"),
    "L04": checked("Static:L04:*:accept", "Static:L04:*:TK10*", "Static:L04:*:TK2034", "Static:L04:relative:accept", "Static:L04:relative no member:TK1007",
                   "Static:L04:relative missing:TK1002", note="the order of the lookup in random "
                   "scopes; TK1002 to TK1007, TK1010, TK1011"),
    "L05": run("Call:*", "Cycle:Count", note="the harness of a batch: Takt or [Cycle] methods, startup, cycleStart, cycleEnd and "
               "[EndCycle]; [Task] and [Phase1..4] by a hand program (tests/test_f14.py); [Every*] has no specified period to "
               "compare, the restarts need a power cycle"),
    "L06": run("Call:gen", "Call:*"),
    "L07": run("Member"),
    "L08": run("Iface:gen.gen", "Iface:default", "Iface:*"),
    "L09": run("Store:P", "Read:Index:P"),
    "L10": run("Store:EByte", "Compare:==:E*", "Convert:E*", "EnumLit:*", "Switch:E*"),
    "L11": run("Prop:get:type", "Prop:get:program", "Prop:set:type", "Prop:set:program"),
    "L12": out("needs a power cycle of the PLC (TaktCompiler/tests/Integration/retention)"),
    "L13": run("Local:default", "Local:P", "Local:array", "Local:constants", "Local:*"),
    "L14": checked("Local:var:*", "Static:L14:*:accept", "Static:L14:*:TK20*", note="the type by the later use on L4 and by a ref "
                   "parameter on L1; TK2060, TK2061"),
    "L15": run("Call:gen", "Call:function", "Call:program", "Return:*"),
    "L16": run("Call:gen:ref", "Call:gen:out", "Arg:named", "Arg:named:reordered", "Arg:named:skipped"),
    "L17": run("Risk:right-effects", "Risk:later-arg-effects", "Risk:narrow-left-before-effects"),
    "L18": run("Call:*:default"),
    "L19": run("Call:out-discard"),
    "L20": run("Call:out-declaration"),
    "L21": checked("Static:L21:depth:accept", "Static:L21:depth:TK4010", "Static:L21:no cycle:accept", "Static:L21:*:TK4009",
                   note="random graphs with a path of the limit of F2, K and L and one more; the calls of IEC (TK4017) and the chain "
                   "of the initialization are not covered"),
    "L22": run("Index"),
    "L23": run("Index:bounds", "InArray:*"),
    "L24": run("IndexN:2", "IndexN:3", "Foreach:value:6"),
    "L25": run("Bulk:Shift:4", "Call:Bump", "Bulk:gen:*", "Elem:property"),
    "L26": run("Index", note="an index out of bounds stops the PLC, so only indices inside the bounds"),
    "L27": run("Call:Run", "Port:expression", "Call:gen"),
    "L28": run("RefLocal:*", "Call:Run"),
    "L29": run("RefLocal:*"),
    "L30": run("Foreach:ref:4"),
    "L31": run("Foreach:ref:2", "Agg:*:empty"),
    "L32": run("Read:Index:*", "Read:Member:*"),
    "L33": run("Call:gen", "Port:expression", note="the initial values are compared in the first snapshot; the order shows in "
               "references bound to references"),
    "L34": run("Call:Run", "Call:gen"),
    "L35": run("Prop:compound", "Prop:incdec"),
    "L36": checked("Static:L36:*:accept", "Static:L36:target:*", "Static:L36:unknown:*", "Static:L36:arguments:*", "Static:L36:sections:*", "Static:L36:life:accept", "Static:L36:repeated:TK5007",
                   "Static:L36:parameter:*", "Static:L36:result:*",
                   "Dress:attribute:joined", note="the attributes of the language and their targets; those of IEC, HA and the web are "
                   "an integration"),
    "L37": checked("Static:L37:*:accept", "Static:L37:*:TK*", "Dress:const:*", note="chains of random constant expressions on every "
                   "level, bounds, enums, constant arrays; the same code as with the values"),
    "L38": checked("Static:L38:*:accept", "Static:L38:*:TK2088", "Static:L38:*:TK1*", "Static:L38:bits *:accept", "Static:L38:bits *:TK205*",
                   "Dress:alias:*", "Dress:alias:bits", note="the same code as with the "
                   "target; every form of a path, also a range of bits"),
    "L39": checked("Static:L39:*:accept", "Static:L39:*:TK20*", note="operators, assignment, arguments and conversions of two typedefs "
                   "of random bases; the values on F2 by a hand program (HAND in tests/test_f16.py)"),
    "L40": checked("Static:L40:*:accept", "Static:L40:*:TK203*", "Dress:const:sizeof", "Dress:const:countof", "Dress:const:nameof",
                   note="random structs against an own model of the layout; TK2035"),
    "L41": checked("Static:L41:*:accept", "Static:L41:*:TK2034", "Static:L41:*:TK2033", "Dress:assert:*", note="on every level; the "
                   "code does not change"),
    "L42": checked("Static:L42:*:accept", "Static:L42:*:TK*", "Dress:staticIf:*", note="the same code as without the branch, the "
                   "other one does not type check; TK2039"),
    "L43": checked("Static:L43:matrix:accept", "Static:L43:wrong:TK2034", "Dress:const:implements", "Static:L43:early:accept",
                   note="matrices of types and interfaces; in bounds, enums and capacities"),
    "L44": run("Ternary:*"),
    "L45": run("Chain:true", "Chain:false:early", "Chain:false:last", "Chain:*:int", "Chain:*:float"),
    "L46": run("InRange:int:in", "InRange:int:out", "InRange:float:*", "InRange:E*", "InRange:reversed"),
    "L47": run("InList:int:match", "InList:string:match", "InList:none", "InList:empty", "InArray:*:match",
               "InArray:*:none"),
    "L48": run("Bit:read:byte", "Bit:read:word", "Bit:read:dword", "Bit:write:byte", "Bit:write:word",
               "Bit:write:dword"),
    "L49": run("BitRange:read:byte", "BitRange:read:word", "BitRange:read:dword", "BitRange:write:byte",
               "BitRange:write:word", "BitRange:write:dword", "BitRange:read:all", "BitRange:write:all"),
    "L50": run("HasFlag:HasAny", "HasFlag:HasAll", "HasFlag:*:zero-mask", "Flags:Set:*", "Flags:Clear:*",
               "Flags:Toggle:*", "BitNot:F*", "Binary:|:F*"),
    "L51": out(REJECTED),
    "L52": run("SwitchExpr:==", "SwitchExpr:<", "SwitchExpr:<=", "SwitchExpr:>", "SwitchExpr:>=", "SwitchExpr:default",
               "SwitchExpr:exhaustive", "SwitchExpr:bool", "SwitchExpr:int", "SwitchExpr:float"),
    "L53": run("TupleAssign:*"),
    "L54": out(REJECTED),
    "L55": run("MathFn:clamp:float", "MathFn:clamp:int", "MathFn:clamp:int:reversed", "Saturate:saturatingAdd:*:limit",
               "Saturate:saturatingSub:*:limit", "Saturate:saturatingAdd:int", "Saturate:saturatingSub:uint"),
    "L56": run("ArrProp:Length", "ArrProp:Rank", "ArrProp:LowerBound", "ArrProp:UpperBound", "ArrProp:GetLength",
               "ArrProp:GetLowerBound", "ArrProp:GetUpperBound"),
    "L57": checked("Static:L57:*:accept", "Static:L57:*:TK0001", "Dress:comma:*", note="every kind of list; the same code; TK0001 "
                   "where a list does not end or is empty"),

    "V01": run("Read:bool", "Read:int", "Read:float", "Read:double"),
    "V02": run("Binary:&:byte", "Binary:&:word", "Binary:|:dword", "BitNot:word", "Binary:<<:word", "Binary:>>:dword"),
    "V03": run("Lit:bool"),
    "V04": run("Lit:int", "Lit:uint", "Lit:radix:x", "Lit:radix:X", "Lit:radix:x_", "Lit:radix:b", "Lit:radix:o"),
    "V05": run("Lit:real"),
    "V06": run("Binary:+:*", "Binary:-:*", "Binary:[*]:*", "Binary:/:*", "Binary:%:*", "Neg:*"),
    "V07": run("Compare:==:*", "Compare:!=:*", "Compare:<:*", "Compare:<=:*", "Compare:>:*", "Compare:>=:*"),
    "V08": run("Not", "Logic:&&:*", "Logic:||:*"),
    "V09": run("Binary:&:*", "Binary:|:*", "Binary:^:*", "BitNot:*", "Logic:&:eager", "Logic:|:eager"),
    "V10": run("Binary:<<:*", "Binary:>>:*"),
    "V11": run("Bare:11:12:*", "Bare:11:11:left", "Bare:7:11:*", "Bare:5:7:*", "Bare:9:11:*", "Bare:4:9:*", "Bare:3:4:*",
               "Bare:2:2:right", "Bare:12:14:*", "Bare:14:14:"),
    "V12": run("Store:*"),
    "V13": run("Implicit:*"),
    "V14": run("Convert:*"),
    "V15": run("TypeConst:MinValue:*", "TypeConst:MaxValue:*", "TypeConst:BitCount:*"),
    "V16": run("RealProp:*", "Lit:special"),

    "B01": checked("Static:B01:path:accept", "Static:B01:argument:TK2035", "Dress:const:nameof", note="see L40"),
    "B02": checked("Static:B02:*:accept", "Static:B02:argument:TK2035", "Static:B02:wrong size:TK2034", "Static:B02:cyclic global:TK2113", "Static:B02:later member:accept",
                   "Static:B02:cyclic member:TK2113", "Dress:const:sizeof",
                   note="see L40"),
    "B03": checked("Static:B03:*:accept", "Static:B03:argument:TK2035", "Dress:const:countof", "Static:B03:later global:accept",
                   "Static:B03:cyclic global:TK2113", "Static:B03:later member:accept", "Static:B03:cyclic member:TK2113",
                   note="see L40"),

    "S01": run("Block"),
    "S02": run("If:then", "If:else"),
    "S03": run("Switch:case", "Switch:default", "Switch:none", "NoBreak"),
    "S04": run("While:0", "While:n"),
    "S05": run("DoWhile:1", "DoWhile:n"),
    "S06": run("For:0", "For:n", "For:no-condition"),
    "S07": run("Break"),
    "S08": run("Continue"),
    "S09": run("Return:value", "Return:void", "Return:loop"),
    "S10": run("Call:*", "IncDec:*"),
    "S11": out(REJECTED), "S12": out(REJECTED), "S13": out(REJECTED), "S14": out(REJECTED),

    "P01": checked("Static:P01:random:accept", "Static:P01:*:TK0013", "Static:P01:unknown inactive:accept", "Dress:if:*", note="random nested conditions; the active lines "
                   "by the places of #warning; an unknown directive in an inactive part is not specified"),
    "P02": checked("Static:P02:*:accept", "Static:P02:*:TK*", "Dress:if:symbol", "Dress:if:cli", note="#define, #undef, the symbols of "
                   "the project and of the target"),
    "P03": checked("Static:P03:random:accept", "Static:P03:error:TK0014", "Static:P03:error inactive:accept", note="the places of all "
                   "TK0015 and TK0014"),
    "P04": checked("Static:P04:random:accept", "Dress:if:region", note="a region changes nothing"),
    "P05": checked("Static:P05:*:accept", "Static:P05:*:TK*", "Dress:conditional:*", note="an active call by the recursion it closes, "
                   "an inactive one by the same code; the effects on F2 by a hand program (HAND in tests/test_f16.py)"),
    "P06": out("project file"),
    **{f"P{k:02}": out(INTEGRATION) for k in range(7, 28)},

    "T01": run("Read:time", "Read:tod", "Read:date", "Read:dt", "Store:time", "Store:tod", "Store:date", "Store:dt"),
    "T02": run("TimeLit:time"),
    "T03": run("TimeLit:date", "TimeLit:tod", "TimeLit:dt"),
    "T04": run("Time:+:*", "Time:-:*", "Time:[*]:*", "Time:/:*",
               note="time * uint is not modelled (DESIGN.md ch. 15)"),
    "T05": run("TimeProp:time.*", "TimeProp:tod.*", "TimeProp:date.*", "TimeProp:dt.*"),
    "T06": run("MakeTime:date:*", "MakeTime:tod:*", "MakeTime:dt:*", "TimeProp:dt.Date", "TimeProp:dt.TimeOfDay"),
    "R01": run("prev:first", "prev:yes", "prev:same"),
    "R02": run("rising:first", "rising:yes", "rising:no", "falling:first", "falling:yes", "falling:no"),
    "R03": run("changed:first", "changed:yes", "changed:no", "changed:string*"),
    "R04": run("duration:start", "duration:running", "duration:reset",
               note="the saturation needs 24 days without a pause"),
    "R05": run("after:off", "after:wait", "after:fire", "after:fired"),
    "R06": run("every:wait", "every:pulse", "every:missed"),
    "R07": run("once:run", "once:skip"),
    "R08": run("Cycle:first:*", "Cycle:Now:startup", note="shutdown is deferred in the language"),
    "R09": run("Phase:begin", "Phase:body", "Phase:end"),
    "R10": run("Cycle:first:yes", "Cycle:first:no"),
    "R11": run("Phase:startup"),
    "R12": run("pulse:active", "pulse:done"),
    "R13": run("blink:on", "blink:off"),
    "R14": run("repeat:event:*", "repeat:level:*", "repeat:zero"),
    "R15": run("delay:active", "delay:done"),
    "R16": run("hold:input", "hold:tail", "hold:off"),
    "R17": run("triggered:start:*", "triggered:restart:*", "triggered:completed", "triggered:off:*"),
    "R18": run("until:active", "until:*:trigger", "until:completed"),
    "R19": run("while:start:*", "while:off:*", "while:completed"),
    "R20": run("then:0:end", "then:1", "then:1:end", "then:2*", note="up to 255 phases, the generator writes a few"),
    "R21": run("Signal:*", "SignalProp:Active:*", "SignalProp:Completed:*"),
    "R22": run("Cycle:Now", "Cycle:Delta", "Cycle:Count", "Cycle:First:*"),
    "R23": run("elapsed:exact", "elapsed:limit"),

    "E01": run("Emit:gen:1", "On:path"),
    "E02": run("Emit:gen:0", "Emit:gen:1"),
    "E03": run("Emit:gen:1", "Emit:named"),
    "E04": run("Emit:gen:2", "On:paths"),
    "E05": run("Emit:bool:true", "Emit:bool:false", "Emit:bool:true:skips", "Emit:value"),
    "E06": run("On:interface"),
    "E07": out(REJECTED), "E08": out(REJECTED), "E09": out("a tool, not a construct"),

    "X01": checked("Static:X01:lines:accept", "Static:X01:*:TK0012", "Dress:raw:multi", note="the length, the beginning and the end by "
                   "static assert; the same code as with a common literal"),
    "X02": checked("Static:X02:lines:accept", "Static:X02:indentation:TK0012", "Dress:raw:multi", note="see X01"),
    "X03": checked("Static:X03:*:accept", "Dress:raw:single", "Dress:raw:quotes", note="see X01"),
    "X04": run("Interp"),
    "X05": checked("Dress:raw:template", "Static:X05:dollar:*", note="the same code as the common template; the text on F2 by a hand "
                   "program (HAND in tests/test_f16.py)"),
    "X06": run("Hole:real:F", "Hole:int:D"),
    "X07": run("Template:compact", "Template:compact:int", "Template:compact:str", "Template:compact:literal"),
    "X08": run("Template:json", "Template:json:str", "Template:json:bool", "Template:json:int", "Template:json:enum",
               "Template:json:real", "Template:json:null", "Template:json:escaped", "Json:store:whole", "Json:store:emptied",
               "Json:append:whole", "Json:append:skipped"),
    "X09": checked("Template:json", "Template:json:literal", note="TK0017 on L1 (R-TPL-03)"),
    "X10": run("Interp"),
    "X11": run("Compound:+:string*", "Risk:self-append"),
    "X12": out(REJECTED),
    "X13": checked("Json:store:emptied", note="TK2077 on L1 (R-TPL-05); the warnings TK2075 and TK2076 by the rule R-TPL-06 "
                   "against takt check in tests/check_warnings.py"),
    "X14": run("Lit:string", "Lit:string:escape", "Lit:string:utf8"),
    "X15": run("Store:string*:truncated", "Store:string*"),
    "X16": run("Read:Index:string*"),
    "X17": run("Binary:+:string"),
    "X18": run("Compare:*:string*"),
    "X19": run("StrProp:Length"),
    "X20": run("StrMethod:IndexOf"),
    "X21": run("StrMethod:Left", "StrMethod:Right"),
    "X22": run("StrMethod:Substring"),
    "X23": run("Binary:+:string"),
    "X24": run("StrMethod:Insert"),
    "X25": run("StrMethod:Remove"),
    "X26": run("StrMethod:Replace"),
    "X27": run("Convert:int->string*", "Convert:E*->string*", "Convert:string*->string*", "Convert:string*->int",
               "Convert:string*->uint", "Convert:text:bool", "Convert:text:bool:!",
               "Convert:text:bool:==", "Convert:text:bool:!=", note="a real, a word, a time and the text of a bool have a form that "
               "Mosaic defines; so has the reading of a text other than a decimal integer"),
    "X28": run("Compound:+:string*"),
    "X29": run("StrProp:Capacity", "StrProp:FreeSpace", "StrProp:IsEmpty", "StrProp:IsFull"),
    "X30": run("StrProp:Truncated"),
    "X31": run("StrMethod:Contains"),
    "X32": run("StrMethod:StartsWith"),
    "X33": run("StrMethod:EndsWith"),

    "A01": run("Foreach:ref:*", "Foreach:value:*"),
    "A02": run("Bulk:*"),
    "A03": run("Bulk:*"),
    "A04": run("Agg:any:*", "Agg:all:*", "Agg:none:*"),
    "A05": run("Agg:count:*"),
    "A06": run("Agg:sum:*", "Agg:min:*", "Agg:max:*", "Agg:avg:*"),
    "A07": run("Elem:member", "Elem:property"),
    "A08": run("Elem:member", "Elem:call"),
    "A09": run("Elem:call", "Agg:*:ref"),
    "A10": run("Iface:Unit.*", "Iface:Acc.*", "Iface:gen.gen"),
    "A11": run("Group:sum:items", "Group:any:*", "Group:all:*", "Group:min:items", "Group:max:items"),
    "A12": out(REJECTED), "A13": run("Group:void:items", "RefLocal:group"),
    "A14": run("Group:void:items", "Group:*:items", "Group:*:decided", "Group:*:empty"), "A15": run("Group:nested"),
    "A16": out(REJECTED),
    "A17": run("On:index", "On:array"),
    "A18": run("Watched:Aggregate"),
    "A19": out(REJECTED),
    "A20": run("Agg:min:empty", "Agg:max:empty", "Agg:avg:empty"),

    "J01": run("Json:parse:true", "Json:parse:false", "Json:value:int", "Json:value:real", "Json:value:bool", "Json:value:str",
               "Json:value:enum"),
    "J02": run("Json:tryGet:true", "Json:tryGet:false"),
    "J03": run("Json:absent"),
    "J04": run("Json:default:*"),
    "J05": run("Json:value:array", "Json:count:full", "Json:count:part", "Json:count:empty"),
    "J06": run("Json:serialize:JA", "Json:serialize:JB", "Json:serialize:JC", "Json:serialize:array"),
    "J07": run("Json:deserialize:true", "Json:deserialize:false", "Json:value:struct"),
    "J08": run("Json:serialize:JB", "Json:value:struct", note="three fixed structs (ast/world.py); the errors of the attributes "
               "(TK2083) by hand (DESIGN.md, ch. 15)"),
    "J09": run("Json:error:Syntax", "Json:error:Type", "Json:error:Range", "Json:error:Missing", "Json:error:Capacity",
               "Json:error:Depth", "Json:error:Duplicate", "Json:errorPosition", "Json:errorPosition:position"),
    "J10": run("Json:parse:false", "Json:deserialize:false", "Json:tryGet:false"),
    **{f"O{k:02}": out(OPTIMIZATION) for k in range(1, 17)},
}


def state(item):
    """covered, partial or missing by the register; None for an item out of scope."""
    if item.scope == OUT:
        return None
    if item.block is None:
        return COVERED
    return PARTIAL if item.features else MISSING


def matching(pattern, counts):
    """Sum of the counts of the features that match the pattern."""
    return sum(n for f, n in counts.items() if fnmatchcase(f, pattern))


def observed(item, counts):
    """The least observed pattern of the item: 0 when some pattern was never observed."""
    return min((matching(p, counts) for p in item.features), default=0)


def summary(counts):
    """{(scope, state): number of items} and the ids whose features the run did not observe on L4."""
    totals, unseen = {}, []
    for cid, item in ITEMS.items():
        key = (item.scope, state(item))
        totals[key] = totals.get(key, 0) + 1
        if item.features and observed(item, counts) == 0:
            unseen.append(cid)
    return totals, unseen


def report(counts, log=print, full=False):
    totals, unseen = summary(counts)
    n = lambda scope, st: totals.get((scope, st), 0)                                    # noqa: E731
    log("language constructs (coverage/constructs.py): " + "; ".join(
        f"{scope} {n(scope, COVERED)} covered, {n(scope, PARTIAL)} in part, {n(scope, MISSING)} missing"
        for scope in (RUNTIME, STATIC)) + f"; out of scope {n(OUT, None)}")
    log("  covered or in part, but not observed on L4 in this run: " + (", ".join(unseen) or "none"))
    for b, what in BLOCKS.items():
        ids = [c for c, i in ITEMS.items() if i.block == b]
        log(f"  block {b} ({what}): " + (" ".join(c + ("*" if ITEMS[c].features else "") for c in ids) or "done"))
    log("  (* covered in part)")
    if full:
        for cid, i in ITEMS.items():
            seen = f"{observed(i, counts):8}" if i.features else " " * 8
            where = f"block {i.block}" if i.block else ""
            log(f"  {cid} {i.scope:7} {state(i) or '-':8} {seen} {where:8} {i.note}".rstrip())
