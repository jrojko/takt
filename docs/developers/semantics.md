# Semantics and sources of truth

Each rule is decided in one place. Everything else only refers to it.

| Area | Decided by | Explained by |
| --- | --- | --- |
| notation | [Takt.g4](../../TaktCompiler/Takt.g4) | [Takt.ebnf](../../TaktCompiler/Takt.ebnf) and the handbook diagrams made from it |
| meaning of constructs | the [language reference](../../docs-web/src/content/docs/reference) of the handbook | [Takt in practice](../../docs-web/src/content/docs/praxe), [catalog of constructs](../../TaktCompiler/docs/language-constructs/README.md) |
| reactive expressions R12–R21 | [common rules](../../TaktCompiler/docs/language-constructs/reactivity-rules.md) | [cycle and reactivity](../../TaktCompiler/docs/language-constructs/cycle-and-reactivity.md) |
| processes of a program | [L05](../../TaktCompiler/docs/language-constructs/L05-program-processes.md) | |
| contracts for the web and Home Assistant | [contract specification](../../TaktCompiler/docs/takt-contract-specification.md) | |
| diagnostics | descriptors in the code | [list](../../TaktCompiler/docs/diagnostics.md), [handbook catalog](../../docs-web/src/content/docs/reference) |
| reasons and consequences | [design decisions](../../TaktCompiler/docs/design-decisions.md) | |

Neither a test nor the behaviour of the compiler decides a rule. When they disagree with it, it is a bug or an unresolved question and belongs in the [open points](open-points.md).

## Four kinds of claims

| Kind | What it means | Where it belongs |
| --- | --- | --- |
| **Rule of the language** | an approved meaning that a program may rely on | language reference of the handbook |
| **Behaviour of the compiler** | what the current version rejects or how it creates the code; it can change | decisions, TK9001, TK2008 |
| **Property of the platform** | what the PLC or Mosaic does and Takt does not compensate | [platform](platform.md) |
| **Known bug** | a conflict with a rule | [open points](open-points.md) |

An incomplete implementation does not change a rule. The text must not be edited just to match a bug, and neither must the expected result of a test.

## Rules that people get wrong most often

Each of them is decided and held by tests. The link leads to the reason.

- Operands and arguments are evaluated in the order they are written, the address of the target before the right side. [D-027](../../TaktCompiler/docs/design-decisions.md#d-027-order-of-evaluation-of-calls-in-expressions)
- `&&`, `||` and `?:` do not evaluate the part that was not chosen, unlike ST. A stateful expression in it does not advance. [D-035](../../TaktCompiler/docs/design-decisions.md#d-035-short-circuit-evaluation-of--and-)
- Arithmetic of narrow types computes in 32 bits and only the store truncates. A bitwise operator takes an operand in the width of its type. [D-030](../../TaktCompiler/docs/design-decisions.md#d-030-scalar-types-on-the-stack-and-arrays), [D-098](../../TaktCompiler/docs/design-decisions.md#d-098-unary-minus-the-common-type-and-narrow-intermediate-results)
- Comparison with NaN follows the setting `realComparisons`; the default is IEEE 754. [D-062](../../TaktCompiler/docs/design-decisions.md#d-062-comparison-of-real-numbers-with-nan)
- The target decides division by zero at run time and overflow of real numbers. [D-097](../../TaktCompiler/docs/design-decisions.md#d-097-the-target-decides-division-by-zero-at-run-time)
- Hidden state (`rising`, `once`, `duration` …) belongs to one place in the source and one instance. It changes only when that place is reached.
- Bindings and initial values are set at both a warm and a cold restart; `global retain` is never set. [D-013](../../TaktCompiler/docs/design-decisions.md#d-013-initialization-of-bindings-and-default-values)

## Limits of the current compiler

TK9001 reports a form that is valid in the language but not supported by the backend. TK2008 reports a limit that the semantics already knows. Causes:

| Limit | Reason |
| --- | --- |
| a method shared by several interfaces, an array of instances with a port `ref T[]` | [D-032](../../TaktCompiler/docs/design-decisions.md#d-032-unsupported-forms-tk9001) |
| two run-time indexes in one path, an index followed by a member through a reference | [D-040](../../TaktCompiler/docs/design-decisions.md#d-040-arrays-of-iec-fb-instances-and-members-of-an-element-with-a-dynamic-index), [D-043](../../TaktCompiler/docs/design-decisions.md#d-043-a-member-of-an-instance-through-a-reference) |
| a structure as the result of a function, a local array of structures | [D-049](../../TaktCompiler/docs/design-decisions.md#d-049-data-structures-struct-next-to-components-type) |
| an initial value and publishing of `global retain` | [D-013](../../TaktCompiler/docs/design-decisions.md#d-013-initialization-of-bindings-and-default-values), [D-034](../../TaktCompiler/docs/design-decisions.md#d-034-public-public_api-and-home-assistant-through-an-st-mirror) |
| a local array in a method and a nested instance in a type with `[IecExport]` | [D-036](../../TaktCompiler/docs/design-decisions.md#d-036-a-local-array-in-the-y-frame), [D-029](../../TaktCompiler/docs/design-decisions.md#d-029-iec-export-through-an-st-adapter) |

Some limits depend on the form of an address, so `takt build` reports them and `takt check` does not.

## How to change a rule

1. Describe the difference between the current and the proposed behaviour and the impact on existing programs. The project owner approves a change of semantics.
2. Record the decision under the next free D number; leave a link at the one it replaces.
3. Change the handbook, the compiler, the tests and the TaktFuzz reference model in one commit.
