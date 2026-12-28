"""Evaluation rules of fragment 5 (instances, method calls, return, emit), written from the specification."""
REF = "docs-web/src/content/docs/reference"

RULES = {
    "S-CALL-01": (f"{REF}/metody-a-volani.md", "the arguments are evaluated once, left to right, and converted to the parameters "
                                "as by an assignment (a struct is copied); then the body runs on the instance"),
    "S-CALL-02": (f"{REF}/metody-a-volani.md", "an omitted argument gets the default of the parameter at every call, also after "
                                "the method wrote the parameter or returned early"),
    "S-RET-01": (f"{REF}/metody-a-volani.md", "return ends the method; the value is converted to the result type"),
    "S-EMIT-01": (f"{REF}/uzivatelske-udalosti.md", "emit evaluates its arguments once in order, then runs the handlers of the "
                                       "emitting instance in the order of their declarations before the method "
                                       "continues"),
}
