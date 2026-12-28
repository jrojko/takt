"""Evaluation rules of fragment 4 (structs, arrays of values, ?:, ++ and --, multiple assignment), written from the
specification. The values themselves are modelled in `interpreter.values` (Obj, Arr)."""
REF = "docs-web/src/content/docs/reference"

RULES = {
    "S-STRUCT-01": (f"{REF}/struktury.md", "a struct is a value: an assignment copies the whole content"),
    "S-ARR-01": (f"{REF}/vyrazy-operatori.md", "the address of a target, its indices included, is determined before the right side"),
    "S-TERN-01": (f"{REF}/vyrazy-operatori.md", "?: evaluates the condition and then only the chosen branch (D-055)"),
    "S-INC-01": (f"{REF}/prikazy-prirazeni.md", "++ and -- add or subtract one and store in the width of the target; the prefix "
                               "form gives the new value, the postfix form the original one"),
    "S-TUPLE-01": (f"{REF}/prikazy-prirazeni.md", "(a, b) = (x, y): the addresses of all targets left to right, then all values "
                                 "left to right, then the stores in the order of the targets"),
}
