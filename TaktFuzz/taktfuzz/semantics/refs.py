"""Evaluation rules of fragment 6 (references, interfaces, foreach, aggregates, bulk calls), written from the
specification."""
REF = "docs-web/src/content/docs/reference"

RULES = {
    "S-REF-01": (f"{REF}/reference.md", "a reference is bound once to its target; reads and writes go to the target"),
    "S-REF-02": (f"{REF}/metody-a-volani.md", "a ref parameter is the place of the argument: the method writes the caller's place"),
    "S-IFACE-01": (f"{REF}/rozhrani.md", "a call through an interface reference runs the method of the instance it refers "
                                "to; one instance may be in several arrays (shared identity)"),
    "S-FOREACH-01": (f"{REF}/prikazy-rizeni.md", "foreach walks the elements in index order; over an array of values the variable "
                                 "is a copy of the element made when the element is reached"),
    "S-AGG-01": (f"{REF}/metody-a-volani.md", "an aggregate determines the array once, evaluates the arguments of the element "
                               "calls once in the order of writing, then projects every element in index order"),
    "S-AGG-02": (f"{REF}/metody-a-volani.md", "an integer sum wraps as + on int (uint keeps uint); a real sum and avg follow the "
                               "real addition of the target; avg divides by the length"),
    "S-AGG-03": (f"{REF}/metody-a-volani.md", "min and max start from the first element; a real NaN element makes the result NaN"),
    "S-AGG-04": (f"{REF}/metody-a-volani.md", "an empty array: sum 0, min, max and avg the empty: value (evaluated only then), any "
                               "false, all and none true, count 0"),
    "S-AGG-05": (f"{REF}/metody-a-volani.md", "any stops at the first true, all at the first false, none at the first true; count "
                               "walks the whole array"),
    "S-BULK-01": (f"{REF}/metody-a-volani.md", "a bulk call determines the array once, evaluates the arguments once, then calls "
                                "the method on every element in index order"),
}
