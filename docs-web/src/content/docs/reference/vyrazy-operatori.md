---
title: Expressions and operators
slug: vyrazy-operatori
description: An overview of operators by operand types, precedence and order of evaluation.
implementation: [generovani-xpro]
sidebar: { order: 110 }
grammars: [conditional, equality, relation, comparison, membership, switchExpr, switchArm, arithmeticPrefixDoc, arithmeticBinaryDoc, logicPrefixDoc, logicBinaryDoc, bitOperationDoc, bitSelectionDoc, comparisonChainDoc]
diagnostics: [TK2002, TK2003, TK2004, TK2013, TK2022, TK2027, TK2032, TK2052]
related: [typove-konverze, inkrementace-dekrementace, prikazy-rizeni, metody-a-volani, prikazy-prirazeni]
sources: [TaktCompiler/Takt.g4, TaktCompiler/Takt.ebnf, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs, TaktCompiler/src/Takt.Compiler/Binding/TypeRules.cs]
---

An expression yields a value when evaluated. Operators compute a new result from values, compare them or determine which part of the expression is evaluated at all. For example, the chained comparison `0 <= measured < 100` checks both limits and returns `bool`. The conditional operator `? :` uses this value to choose a result of type `int`.

~~~takt verify=body
int measured = 84;
bool valid = 0 <= measured < 100;
int command = valid ? measured : 0;
~~~

## Syntax of comparison and selection

![Conditional expression](/generated/syntax/conditional.svg "Conditional expression")
![Equality and inequality](/generated/syntax/equality.svg "Equality comparison")
![Relation, interface test and membership](/generated/syntax/relation.svg "Relation, interface test and membership")
![Operator of ordered comparison](/generated/syntax/comparison.svg "Operator of ordered comparison")
![Membership in a range, list or array](/generated/syntax/membership.svg "Membership in a range, list or array")
![switch expression](/generated/syntax/switchExpr.svg "switch expression")
![Arm of a switch expression](/generated/syntax/switchArm.svg "Arm of a switch expression")

## Arithmetic, logic and bits

The integers are `sbyte`, `byte`, `short`, `ushort`, `int` and `uint`. The real numbers are `float` and `double`. `word` and `dword` are bit strings, not numeric types. Ranges and literals are in the chapter [Scalar types](/skalarni-typy/).

### Arithmetic operators

~~~takt verify=body
short measured = 84;
short adjusted = measured + 1;    // 85, the result has type short
int remainder = 17 % 5;           // 2
~~~

![Unary arithmetic](/generated/syntax/arithmeticPrefixDoc.svg "Unary arithmetic operators")
![Binary arithmetic](/generated/syntax/arithmeticBinaryDoc.svg "Binary arithmetic operators")

| Operator | Allowed operands | Type of the result |
| --- | --- | --- |
| `+x` | An integer or real number, `time` | The type of the operand |
| `-x` | An integer or real number, `time`; a run-time `uint` is not allowed | For an integer constant and for run-time `byte` and `ushort` the result is `int`, otherwise the type of the operand |
| `a + b`, `a - b` | Compatible numbers, two operands of the same numeric nominal type or an allowed combination of time types | The common numeric type or the original nominal type; for time according to [time arithmetic](/datum-a-cas/#arithmetic) |
| `a + b` | Two strings | A [string expression](/retezce-kodovani/) |
| `a * b`, `a / b` | Compatible numbers or an allowed combination of `time` and an integer | The common numeric type, for time `time` |
| `a % b` | Compatible integers | The common integer type |

A common numeric type arises only if the operands have the same type, if an integer constant can adapt to the other operand, or if one type can be widened to the other. For example, `shortValue + 1` returns `short` if `shortValue` is of type `short`. Variables of type `int` and `uint` have no common implicit numeric type; the exact rules are in the chapter [Type conversions](/typove-konverze/). The compiler rejects an unsupported pair of types (error [TK2002](/diagnostika-taktu/#tk2002)); a similar diagnostic applies to a unary operator (error [TK2003](/diagnostika-taktu/#tk2003)). Constant division by zero is a compile-time error (error [TK2022](/diagnostika-taktu/#tk2022)); the behavior of run-time division by zero depends on the platform.

A negative integer constant always has the type `int`, even if the operand is `uint`: `-((uint)2)` is −2.

:::caution[Handle division by zero before the computation]
Takt does not check the divisor at run time. Integer division by zero gave the result −1 both in the F2 simulator and on a CP-1001. Real division by zero usually gives NaN instead of infinity according to IEEE 754. The result is determined by the target PLC, so do not rely on it. Thanks to the short circuit of `&&`, the condition `divisor != 0 && value / divisor > limit` skips a division by zero.
:::

### Logical operators

~~~takt verify=body
bool ready = true;
bool blocked = false;
bool allowed = ready && !blocked;
~~~

![Negation of a condition](/generated/syntax/logicPrefixDoc.svg "Logical negation")
![Operation with two logical operands](/generated/syntax/logicBinaryDoc.svg "Binary logical operators")

Both the operands and the result in this table have the type `bool`.

| Operator | Result | Evaluation |
| --- | --- | --- |
| `!x` | Inverts the truth of the value `x`. | Evaluates `x`. |
| `a && b` | True if both conditions hold. | `b` only if `a` holds. |
| `a \|\| b` | True if at least one condition holds. | `b` only if `a` does not hold. |
| `a & b` | True if both conditions hold. | Both sides. |
| `a \| b` | True if at least one condition holds. | Both sides. |
| `a ^ b` | True if exactly one condition holds. | Both sides. |

The short circuit of `&&` makes it possible to check an index before reading an element, for example `index >= 0 && index < values.Length && values[index] != 0`. With `&`, the element would be read even if the condition were not met.

### Bit operators and bit selection

~~~takt verify=body
word reg = 0x1234;
word high = reg & 0xFF00;  // 0x1200
bool selected = reg[2];   // true
uint low = reg[0..3];     // 4
~~~

![Masks, negation and shifts](/generated/syntax/bitOperationDoc.svg "Bit operators")
![Index and slice of bits](/generated/syntax/bitSelectionDoc.svg "Selecting a bit and a slice")

| Operator | Allowed operands | Type of the result |
| --- | --- | --- |
| `a & b`, `a \| b`, `a ^ b` | Compatible integers or bit strings, or two operands of the same enumeration with `[Flags]` | The common integer or bit type, or the original enumeration type |
| `~x` | An integer, a bit string or an enumeration with `[Flags]` | The type of the operand; negation of all bits in its width |
| `a << n`, `a >> n` | On the left `byte`, `ushort`, `uint`, `word`, `dword` or a non-negative constant of type `int`; on the right an integer | The type of the left operand; `uint` for a non-negative constant of type `int` on the left |
| `reg[i]` | `byte`, `word` or `dword`; `i` is a bit index. | `bool` |
| `reg[lo..hi]` | `byte`, `word` or `dword`; both bounds are constant. | `uint` |

In an `&`, `|` or `^` operation with a bit string, an integer constant can be used as a mask in the width of the bit string, for example `reg & ~0x00FF`. In general, this does not apply to a variable of an integer type. The operator `~` keeps the width; for example, `~(byte)0x0F` has the value `0xF0` and the type `byte`.

An operand of a narrow integer type is converted to the width of its type before the operation, see [intermediate results](/skalarni-typy/#integer-arithmetic). Bits shifted out of the type are lost even for constants: `const uint b = 8454531 << 17;` is 50724864. The compiler rejects only a result that does not fit in the target, for example `const int x = 1 << 31;` (error [TK2004](/diagnostika-taktu/#tk2004)).

A right shift fills in zeros from the left. A constant shift distance must be in the range 0 to 31 (error [TK2027](/diagnostika-taktu/#tk2027)). At run time, only the five lowest bits of the distance are used, that is, the distance modulo 32.

Index 0 denotes the lowest bit; a dynamic index is subject to a bounds check. A slice includes both bounds, and the lowest selected bit is at position 0 in the result. Writing to a slice requires a writable register; the stored value must fit in it, and the other bits do not change.

## Comparison, membership and selection

### Equality and ordering

~~~takt verify=body
int measured = 84;
bool inRange = 0 <= measured < 100;
bool full = measured == 100;
~~~

| Operator | Allowed operands | Type of the result |
| --- | --- | --- |
| `==`, `!=` | Two `bool` values, compatible numbers, compatible bit operands, compatible time types, two strings, the same enumeration type or the same nominal scalar type | `bool` |
| `<`, `<=`, `>`, `>=` | Compatible numbers and time types, two strings, the same enumeration or the same numeric nominal type | `bool` |

Whole arrays, structures and instances are not compared with these operators. `bool`, `word` and `dword` support equality, not ordered comparison. Time values can have the same type or form the pair `date` and `dt`, in which `date` is taken as `dt` at midnight. String comparison uses the order of bytes.

A special rule of evaluation applies to a [chained comparison](#chained-comparison).

:::note[Comparing NaN on a PLC]
The default mode follows the rules of IEEE 754 for NaN: `NaN == NaN` is false, `NaN != NaN` is true, and ordered comparisons with NaN do not hold. The project option `"realComparisons": "platform"` switches run-time code to comparisons according to the target; computations of constants stay IEEE. The particular differences are described in [Platforms](/platformy-plc/).
:::

### Membership in a range, list or array

~~~takt verify=body
int value = 5;
bool within = value in 1..10;
bool selected = value in [2, 5, 8];
~~~

| Operator | Allowed operands | Type of the result |
| --- | --- | --- |
| `x in lo..hi` | `x`, `lo` and `hi` must be comparable in one ordered type | `bool` |
| `x in [a, b]` or `x in values` | A scalar or string value `x`; the elements must be comparable with it for equality | `bool` |

The range `x in lo..hi` includes both limits and evaluates `x`, `lo` and `hi` in the order in which they are written. The compiler rejects two reversed constant limits (error [TK2052](/diagnostika-taktu/#tk2052)); if they are reversed only at run time, the result is `false`.

For `x in [a, b]`, `x` is evaluated once and the search proceeds from the left to the first match. An empty list gives `false`, but `x` is evaluated anyway. For `x in values`, `x` is captured first, then an addressable array is selected once, and the search is similar to a `foreach` pass.

### Testing a static type

~~~takt verify=full
interface IDevice { void Off(); }
type Device : IDevice { void Off() { } }
static assert(Device implements IDevice);
~~~

| Operator | Allowed operands | Type of the result |
| --- | --- | --- |
| `obj implements IDevice` | An expression with a static type and the name of an interface | A constant `bool` |

`obj implements IDevice` tests the relation between the static type of `obj` and the interface `IDevice`. It tests neither a run-time instance nor the value of a reference. Both forms and the limitations of the test are described in the section [Testing a static type](/rozhrani/#testing-a-static-type-implements).

### Selecting a resulting value

~~~takt verify=body
int position = -3;
int direction = position switch { < 0 => -1, 0 => 0, _ => 1 };
int magnitude = position < 0 ? -position : position;
~~~

| Operator | Allowed operands | Type of the result |
| --- | --- | --- |
| `c ? a : b` | A `bool` condition, compatible values `a` and `b` | The common type of the branches |
| `x switch { … }` | A scalar selection value, allowed patterns and compatible results of the arms | The common type of the branches |

The operator `c ? a : b` requires a condition of type `bool` (error [TK2013](/diagnostika-taktu/#tk2013)). It evaluates only the selected branch. The type of the result, however, is determined from both branches: for example, of two string capacities the larger is used, and the combination of `date` and `dt` gives `dt`. If there is no common type, the compiler rejects the expression (error [TK2032](/diagnostika-taktu/#tk2032)).

A `switch` expression evaluates the selection value once and tries the individual patterns in the order in which they are written. Patterns with a value use a constant convertible to the type of the selection value. For example, `< 0` tests ordering and `0` alone equality. Only the result of the first matching arm is evaluated. The catch-all arm `_`, if any, is the last one; without it, completeness must be provable for `bool`, an integer or an enumeration.

## Precedence and order of evaluation

Precedence determines how the parts of an expression are grouped. The order of evaluation determines when the required operands are actually evaluated.

### Operator precedence

~~~takt verify=body
int first = 2 + 3 * 4;     // 14
int second = (2 + 3) * 4;  // 20
~~~

The table is sorted from the highest precedence to the lowest. One row means the same precedence. Ordinary binary operations at the same level group from the left; for example, `a - b - c` is `(a - b) - c`. Chained comparisons have their own rule, and the conditional operator binds from the right. Parentheses can change the default grouping.

| Construct | Notation |
| --- | --- |
| Member access, index, call, postfix operator | `a.b`, `a[i]`, `f(x)`, `x++`, `x--` |
| Unary operator, conversion and prefix operator | `!x`, `-x`, `+x`, `~x`, `&x`, `(T)x`, `++x`, `--x` |
| `switch` expression | `x switch { … }` |
| Multiplication, division, remainder | `*`, `/`, `%` |
| Addition and subtraction | `+`, `-` |
| Shifts | `<<`, `>>` |
| Ordered comparison, interface, membership | `<`, `<=`, `>`, `>=`, `implements`, `in` |
| Equality and inequality | `==`, `!=` |
| Bitwise or logical AND | `&` |
| Bitwise or logical XOR | `^` |
| Bitwise or logical OR | `\|` |
| Short-circuit AND | `&&` |
| Short-circuit OR | `\|\|` |
| Conditional expression | `c ? a : b` |
| Time sequence and its control | `then`, followed by `triggered`, `until`, `while` |

Separate [assignment statements](/prikazy-prirazeni/) are not value expressions. Details about the time operators are in the chapter [Time signals and sequences](/casove-sekvence/).

:::tip[Comparison takes precedence over bitwise AND]
The expression `(register & mask) != 0` first applies the mask. Without the parentheses, `mask != 0` would be computed first, that is, a `bool` value, which is not a valid second operand of a bit operation with a register.
:::

### Order of evaluation

~~~takt verify=body
int index = 0;
int value = index++ * 10 + index++;  // value is 1, index is 2
~~~

Operands with side effects are evaluated from left to right exactly once, if the operator needs them. In the example, the first `index++` provides `0` and the second `1`. In a call, the receiver is determined first. The compiler captures the address of a `ref` or `out` at the place of the argument. Details about pure arguments and default values are in the chapter [Methods and calls](/metody-a-volani/).

The compiler can move a pure read without a call: if two bounds checks would fail and there is no other effect, the order of these errors is not guaranteed.

### Chained comparison

A chained comparison compares **neighboring pairs** and returns `true` only if all of them hold. For example, `0 <= measured < 100` means "at least 0 and less than 100". The lower limit belongs to the range, the upper does not.

~~~takt verify=body
int measured = 84;
bool valid = 0 <= measured < 100;    // true
bool atLimit = 0 <= 100 < 100;      // false
~~~

![A chain of at least two ordered comparisons](/generated/syntax/comparisonChainDoc.svg "Chained comparison")

| Notation | Compared pairs |
| --- | --- |
| `a <= b < c` | `a <= b` and `b < c` |
| `a >= b > c` | `a >= b` and `b > c` |
| `a < b > c` | `a < b` and `b > c`; nothing is tested between `a` and `c`. |

`<`, `<=`, `>` and `>=` can be chained. Equality `==` and inequality `!=` are not part of this chain. The compatibility of types and possible conversions are judged separately for every neighboring pair.

### When a further operand is skipped

The pairs are tried from left to right. As soon as one does not hold, the whole chain returns `false` and the remaining operands are not evaluated. The middle value is captured once and used in both neighboring comparisons. That is why a manual expansion with `&&` that calls the same middle function twice does not have to behave the same.

~~~takt verify=body
int sample = -1;
int upper = 100;
bool valid = 0 <= sample++ < upper++;
// valid is false, sample is 0, upper stays 100.
~~~

The first pair compares `0` with the original value of `sample`, that is, with `-1`. The second pair would use the same value `-1`, not the new value `0`. But the first test did not pass, so `upper++` is not executed at all. This is exactly why the notation has side effects that cannot be relied on if they are to occur at every evaluation of the condition.

:::caution[Reversed limits or the wrong direction]
`100 <= measured < 0` is a valid notation, but for a measurement of type `int` it is always `false`: no value is at once at least 100 and less than 0. Takt does not infer a range from such a chain, nor does it check the order of its outer values.

`0 <= measured > 100`, on the other hand, does not limit the upper end at all: the second pair requires `measured` to be **greater** than 100. If both ends are to belong to the range, that corresponds to `0 <= measured <= 100` or [`measured in 0..100`](#membership-in-a-range-list-or-array). In addition, the `in` notation rejects reversed constant limits.
:::

The order in which targets and values are evaluated is described in [Assignment statements](/prikazy-prirazeni/).
