"""Risk patterns of higher order and value classes (ch. 8.1, 8.2).

A pattern is a predicate over the AST that the interpreter checks where the node runs (with the run-time values
where the predicate needs them). It is recorded as a feature `Risk:<name>`, so it has dynamic and observable coverage
like every other feature, and targeting (`targets.py`) weights it by its risk.

Sources are historical findings and mutants of the tuning part only; a validation mutant never gives a pattern
(ch. 9.1).
"""
from ..ast import scalars as A

PATTERNS = {
    # name: (risk, source, statement)
    "self-append": (4, "S-APPEND-NO-COPY, X28, X11", "s += s: the suffix reads the target of the append"),
    "self-append:tracked": (8, "S-APPEND-NO-COPY, X30", "t += t on a string[N tracked] (the in-place append of X30)"),
    "self-copy": (4, "H-N-004", "a[i] = a[j] of strings with i == j at run time (the indices are not constants)"),
    "narrow-left-before-effects": (4, "N-006, H-D098", "& | ^ << >> with a narrow left operand and a right operand "
                                                       "with side effects (the left one is captured first)"),
    "narrow-shift-wide": (4, "H-D098", "<< or >> of a narrow operand whose value lies outside its type (it is "
                                       "narrowed before the shift)"),
    "deep-string-operand": (4, "H-N-005", "a string method or property of an element with a run-time index while "
                                          "at least four stack levels of left operands wait (double counts two)"),
    "right-effects": (3, "S-EVAL-ORDER", "a binary operation or comparison whose right operand has side effects"),
    "later-arg-effects": (3, "S-ARG-ORDER", "a call whose later argument has side effects"),
}

# value classes of a feature (suffix after the feature name) and their risk
VALUE_CLASSES = {
    "eq": (2, "S-LT-LE, S-LT-LE-REAL", "an ordering comparison of equal operands (< against <=)"),
    "high": (2, "S-GT-UNSIGNED, S-REM-SIGNED, S-ULF-*, H-R3-01", "a uint operand at or above 2^31"),
}

EFFECT_NODES = ("IncDec", "Call", "Sample", "Duration", "After", "Every", "Pulse", "Delay", "Blink", "Hold", "Repeat", "Then",
                "Control", "Emit", "JsonRead")              # ++, a call, or a construct with a hidden state


def has_effects(node):
    """The expression contains ++/--, a call (also of a method of every element of an array) or a construct with a
    hidden state (structural)."""
    return any(type(x).__name__ in EFFECT_NODES or type(x).__name__ == "Elem" and x.args is not None for x in A.walk(node))


def risk(feature):
    """The risk weight of a feature (1 for an ordinary one)."""
    if feature.startswith("Risk:"):
        return PATTERNS.get(feature[5:], (1,))[0]
    tail = feature.rsplit(":", 1)[-1]
    if tail in VALUE_CLASSES:
        return VALUE_CLASSES[tail][0]
    return 1
