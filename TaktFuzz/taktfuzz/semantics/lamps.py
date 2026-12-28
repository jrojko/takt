"""Evaluation rules of fragment 8 (the world `lamps`), written from the specification. An `in` port bound to an
expression evaluates it at every read (`ast.worlds.Computed`)."""
REF = "docs-web/src/content/docs/reference"

RULES = {
    "S-LOCAL-01": (f"{REF}/deklarace-a-inicializace.md", "T x = v; declares a local of the block initialized as by an assignment"),
}
