"""Evaluation rules of fragment 7 (out parameters, arrays of instances, handlers of a whole array), written from the
specification."""
REF = "docs-web/src/content/docs/reference"

RULES = {
    "S-OUT-01": (f"{REF}/metody-a-volani.md", "an out parameter is the place of the argument: the method writes the caller's "
                               "place directly, also before it emits or returns"),
    "S-OUT-02": (f"{REF}/deklarace-a-inicializace.md", "out T x declares a local that starts with the default of its type each time the "
                               "call runs"),
    "S-ON-01": (f"{REF}/uzivatelske-udalosti.md", "an event of an element of an array of instances runs the handlers of the "
                                     "array in their order; on a[int i] gets the index of the element"),
}
