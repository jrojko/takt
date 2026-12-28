"""Evaluation rules of control flow, written from the specification."""
from .scalars import compare

REF = "docs-web/src/content/docs/reference"

RULES = {
    "S-WHILE-01": (f"{REF}/prikazy-rizeni.md", "while tests its condition before every iteration, with its side effects"),
    "S-DO-01": (f"{REF}/prikazy-rizeni.md", "do runs the body at least once and tests after it; continue goes to the test, break "
                            "skips it"),
    "S-FOR-01": (f"{REF}/prikazy-rizeni.md", "for runs the initializer once, then test, body, iterators; continue goes to the "
                             "iterators, break skips them; a missing condition is true"),
    "S-JUMP-01": (f"{REF}/prikazy-rizeni.md", "break ends the nearest loop or switch, continue the iteration of the nearest loop, "
                              "also from inside a switch"),
    "S-SWITCH-01": (f"{REF}/prikazy-rizeni.md", "switch evaluates the selector once and enters the section of the equal label, else "
                                "default, else nothing runs"),
    "S-SWITCH-02": (f"{REF}/prikazy-rizeni.md", "nobreak enters the next section directly, without a test, also a default one"),
    "S-SWX-01": (f"{REF}/vyrazy-operatori.md", "a switch expression evaluates the selector once, tries the labels in the order of "
                               "writing and evaluates only the chosen arm; NaN matches no label (IEEE mode)"),
}


def matches(op, v, label, t):
    """The selector value v (an integer: the 32-bit intermediate) against a label of the selector type t."""
    return bool(compare(op, v, label, t))
