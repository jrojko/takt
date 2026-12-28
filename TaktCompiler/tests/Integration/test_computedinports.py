"""Runtime coverage for computed `in` bindings in ComputedInPorts.takt."""
import sys

from mosaic_sim import Plc, find_map, settle

p = Plc(sys.argv[1], find_map(sys.argv[2]))

p.set("G_SOURCE", 10)
p.set("G_BIAS", 3)
p.set("G_CHANGING", 10)
p.set("G_STEP", True)
settle(0.3)

# Two reads within one invocation must re-evaluate the binding after source changes.
pair = p.get("G_REPEATED")
p.check("same-cycle reads observe source change", pair == 1011, pair)
p.check("nested forwarding uses the Relay instance context", p.get("G_RESULT") == 13, p.get("G_RESULT"))
p.check("the same getter uses a second instance's fields", p.get("G_SECONDINSTANCE") == 19,
        p.get("G_SECONDINSTANCE"))
p.check("group adapter sums live reference and computed inputs", p.get("G_GROUPED") == 25, p.get("G_GROUPED"))
p.check("reactive rising handler observes the computed-port source", p.get("G_REACTIVEEDGES") == 1,
        p.get("G_REACTIVEEDGES"))
p.check("reactive after handler observes the computed-port source", p.get("G_AFTERHITS") == 1, p.get("G_AFTERHITS"))
p.check("computed string in an indexed port array", p.get_str("G_MESSAGERESULT", 12) == "low",
        p.get_str("G_MESSAGERESULT", 12))

# The value is recomputed on the next cycle after an external source update.
p.set("G_SOURCE", 40)
p.set("G_CHANGING", 40)
p.set("G_STEP", True)
settle(0.3)
pair = p.get("G_REPEATED")
p.check("updated source is visible on the next cycle", pair == 4041, pair)
p.check("interface group follows the updated binding", p.get("G_GROUPED") == 85, p.get("G_GROUPED"))
p.check("computed string follows the updated source", p.get_str("G_MESSAGERESULT", 12) == "high",
        p.get_str("G_MESSAGERESULT", 12))

# A function call in the binding executes as part of the read and uses Main's globals.
calls = p.get("G_GETTERCALLS")
p.set("G_SOURCE", 70)
p.set("G_SELECTOR", 1)
p.set("G_STEP", True)
settle(0.3)
p.check("getter binding uses current source and bias", p.get("G_GETTERRESULT") == 73,
        p.get("G_GETTERRESULT"))
p.check("interface group forwards the getter-backed binding", p.get("G_GROUPED") == 119, p.get("G_GROUPED"))
p.check("getter binding is reevaluated for reads and interface dispatch", p.get("G_GETTERCALLS") == calls + 3,
        p.get("G_GETTERCALLS"))
p.check("reference string in the same port array", p.get_str("G_MESSAGERESULT", 12) == "reference",
        p.get_str("G_MESSAGERESULT", 12))

p.set("G_SOURCE", 0)
settle(0.3)
p.check("reactive falling handler observes the computed-port source", p.get("G_FALLINGEDGES") == 1,
        p.get("G_FALLINGEDGES"))

p.finish()
