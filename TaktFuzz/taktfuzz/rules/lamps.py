"""Typing rules of fragment 8 (the world `lamps`), written from the specification. The checks themselves are in
`rules.calls` (a local of a method) and `rules.structs` (R-RO-01)."""
REF = "docs-web/src/content/docs/reference"

RULES = {
    "R-LOCAL-01": (f"{REF}/deklarace-a-inicializace.md", "T x = v; in a method: v converts implicitly to T; x is visible to the rest of "
                                 "the block"),
}
