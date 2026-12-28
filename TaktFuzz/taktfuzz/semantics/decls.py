"""Evaluation rules of fragment 14 (block 4), written from the specification."""
REF = "docs-web/src/content/docs/reference"

RULES = {
    "S-PROP-01": (f"{REF}/komponenty-a-porty.md", "every read of a property runs its getter"),
    "S-PROP-02": (f"{REF}/komponenty-a-porty.md", "an assignment to a property runs its setter with the converted value; the receiver is "
                                "determined before the value (7.9)"),
    "S-PROP-03": (f"{REF}/komponenty-a-porty.md", "a compound assignment, ++ and -- run the getter once and then the setter"),
    "S-PORT-01": (f"{REF}/typovane-porty-a-io.md", "an in port bound to an expression evaluates it at every read, in the scope of the "
                                "declaration of the instance"),
    "S-NAMED-01": (f"{REF}/metody-a-volani.md", "named arguments are evaluated in the order of writing and given to the parameters by name"),
    "S-OUT-03": (f"{REF}/metody-a-volani.md", "out _ is a separate place of the type of the parameter"),
    "S-DEF-01": (f"{REF}/metody-a-volani.md", "an omitted argument has the default of the interface in a call through it, that of the "
                               "type in a direct call"),
    "S-LOCAL-02": (f"{REF}/deklarace-a-inicializace.md", "every run of a declaration without an initializer gives the default of the type"),
    "S-GROUP-01": (f"{REF}/rozhrani.md", "a void method of an array bound as one component runs for every element in order; the "
                                "arguments are evaluated once"),
    "S-GROUP-02": (f"{REF}/rozhrani.md", "a method with a result aggregates the results of the elements: any and all stop at the "
                                "first decisive one, sum is 0 and any false, all true for no element"),
    "S-EMIT-02": (f"{REF}/uzivatelske-udalosti.md", "the handlers of an event bool run in order until one returns true; the result is "
                                       "false without one"),
    "S-ON-02": (f"{REF}/uzivatelske-udalosti.md", "handlers named by different paths to one instance form one list in the order of the "
                                     "declarations"),
    "S-FUNC-01": (f"{REF}/metody-a-volani.md", "a free function has no state; a method of the program works with the members of the program"),
}
