"""Mutants of the compiler (ch. 9.1): set H (historical) and set S (semantic, by hand).

A mutant is a list of text edits against the compiler sources (paths relative to TaktCompiler/). Every `old` must
occur exactly once in its file; line endings follow the file. The edits are applied only to a copy of the sources in a
temporary directory (`git archive`), never to the working tree (ch. 9.2).

H reverts the effect of a fixed bug with the smallest change, not the whole commit: later commits moved the code,
and a minimal revert keeps the mutant about the bug alone. `source` names the bug (FINDINGS.md).

The split into a tuning and a validation part is in mutation/manifest.json (TaktFuzz/mutation), not here.
"""
from dataclasses import dataclass, field

LOW = "src/Takt.Compiler/IR/FunctionLowering.cs"
INTERP = "src/Takt.Compiler/IR/FunctionLowering.Interpolation.cs"
NODES = "src/Takt.Compiler/IR/IrNodes.cs"
EMIT = "src/Takt.Backend.XPro/XProEmitter.cs"
SPLIT = "src/Takt.Backend.XPro/XProEmitter.Split.cs"
EXPR = "src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs"
REACT = "src/Takt.Compiler/IR/FunctionLowering.Reactive.cs"
CALENDAR = "src/Takt.Compiler/Calendar/CalendarRuntime.takt"
EVENTS = "src/Takt.Compiler/Binding/SemanticAnalyzer.Events.cs"
GROUPS = "src/Takt.Compiler/Binding/SemanticAnalyzer.Groups.cs"
INIT = "src/Takt.Compiler/IR/IrLowering.cs"
PARSE = "src/Takt.Syntax/Parsing/AstBuilder.cs"
SCAN = "src/Takt.Compiler/Json/JsonRuntime.takt"
JSON = "src/Takt.Compiler/IR/FunctionLowering.Json.cs"
PRE = "src/Takt.Syntax/Parsing/Preprocessor.cs"
TEMPLATE = "src/Takt.Syntax/Parsing/AstBuilder.Interpolation.cs"
LOOKUP = "src/Takt.Compiler/Binding/SemanticAnalyzer.Lookup.cs"
DECLS = "src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs"
ALIASES = "src/Takt.Compiler/Binding/SemanticAnalyzer.Aliases.cs"
ATTRS = "src/Takt.Compiler/Binding/SemanticAnalyzer.Attributes.cs"
STATE = "src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs"
RULES = "src/Takt.Compiler/Binding/TypeRules.cs"
CONSTS = "src/Takt.Compiler/Binding/SemanticAnalyzer.Initializers.cs"
DEPTH = "src/Takt.Compiler/Analysis/DependencyAnalysis.cs"


@dataclass(frozen=True)
class Mutant:
    id: str
    set: str                    # H or S
    what: str
    source: str = ""            # H: the bug (FINDINGS.md); S: the kind of mutation (ch. 9.1)
    edits: tuple = field(default=())


M = Mutant
MUTANTS = (
    # --- H: historical, reverts of fixed bugs
    M("H-R3-01", "H", "byte and ushort compute unsigned again (1 - 2 = 4294967295)", "R3-01",
      ((NODES, "public bool ComputesSigned => IsSigned || Kind is IrScalar.Byte or IrScalar.UShort;",
        "public bool ComputesSigned => IsSigned;"),)),
    M("H-R3-02", "H", "a method active twice in different instances keeps its parameters in the shared block", "R3-02",
      ((LOW, "SavesParameters = IsVirtual || callable is MethodSymbol own && _l.IsReentrant(own);",
        "SavesParameters = IsVirtual;"),)),
    M("H-R3-03", "H", "EXTB right after EXTW: no EXTW is removed before the narrowing to sbyte", "R3-03",
      ((EMIT, 'while (RemoveLast("EXTW")) { }', "// mutant H-R3-03"),)),
    M("H-R3-04", "H", "?: and switch keep a narrow result in a temporary of the declared type", "R3-04",
      ((LOW, "var type = _l.MapType(ce.Type, at);\n        var result = Temp(IntermediateStorage(type));",
        "var type = _l.MapType(ce.Type, at);\n        var result = Temp(type);"),
       (LOW, "var type = _l.MapType(selection.Type, selection.Syntax.Span);\n        var result = Temp(IntermediateStorage(type));",
        "var type = _l.MapType(selection.Type, selection.Syntax.Span);\n        var result = Temp(type);"))),
    M("H-R3-05", "H", "text of an sbyte or short intermediate converts with the width of its type", "R3-05",
      ((EMIT, "{ Kind: IrScalar.Byte or IrScalar.UShort or IrScalar.SByte or IrScalar.Short }",
        "{ Kind: IrScalar.Byte or IrScalar.UShort }"),)),
    M("H-R3-06", "H", "a captured string receiver may take a temporary that code already lowered uses", "R3-06",
      ((LOW, "\n            && (unusedFrom is not int from || !_stringReleasedAt.TryGetValue(slot, out var released) || released <= from));",
        ");"),)),
    M("H-R3-07", "H", "min and max of a narrow projection store the result in the declared type", "R3-07",
      ((LOW, "var result = Temp(extrema ? IntermediateStorage(resultType) : resultType);",
        "var result = Temp(resultType);"),)),
    M("H-R3-08", "H", "format F rounds the double product, not the exact binary value", "R3-08",
      ((INTERP, "        RoundOnBinaryValue(part, scaled, fraction, scale);\n", ""),)),
    M("H-R3-09", "H", "fractional double constants are loaded from their decimal text again", "R3-09",
      ((EMIT, "if (!double.IsFinite(value) || Math.Abs(value) >= 9007199254740992.0 || value != Math.Floor(value))",
        "if (!double.IsFinite(value))"),)),
    M("H-D098", "H", "a narrow intermediate is shifted in 32 bits ((a - b) >> 1 for byte)", "D-098",
      ((LOW, "if (op is IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor or IrBinaryOp.Shl or IrBinaryOp.Shr) left = InTypeWidth(left);",
        "if (op is IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor) left = InTypeWidth(left);"),)),
    M("H-N-001", "H", "only one EXTW is removed before EXTB ((sbyte)((short)s))", "N-001",
      ((EMIT, 'while (RemoveLast("EXTW")) { }', 'RemoveLast("EXTW");'),)),
    M("H-N-002", "H", "the buffer of an interpolation hole has the width of the narrow type", "N-002",
      ((INTERP, "var textType = raw.Type is IrScalarType { IsNarrowInteger: true } && MayLeaveRange(raw)",
        "var textType = false"),)),
    M("H-N-003", "H", "a reused string temporary keeps its larger type (TK9001)", "N-003",
      ((LOW, "var place = new IrLocalPlace(local.Name, new IrStringType(capacity, tracked));",
        "var place = new IrLocalPlace(local.Name, local.Type);"),)),
    M("H-N-004", "H", "a[i] = a[j] of strings clears the target even when i == j", "N-004",
      ((LOW, "if (!text.IsTracked && value is IrLoad { Place: var aliased } && aliased != target",
        "if (false && value is IrLoad { Place: var aliased } && aliased != target"),)),
    M("H-N-005", "H", "the stack depth counts the address of a string operand as one level", "N-005",
      ((EMIT, "        IrStringOp op => StringOpDepth(op),\n", ""),
       (EMIT, "CheckDepth((a[i].Type is IrStringType ? StringOperandDepth(a[i]) : Depth(a[i])) + i);",
        "if (a[i].Type is not IrStringType) CheckDepth(Depth(a[i]) + i);"),
       (SPLIT, "a.Type is IrStringType ? StringOperand(a, i) : Fit(a, i)", "a.Type is IrStringType ? StringOperand(a, 0) : Fit(a, i)"))),

    # --- S: semantic, by hand
    M("S-LT-LE", "S", "integer < compiles as <=", "Lt<->Le",
      ((EMIT, 'case IrBinaryOp.Lt: Ins(signed ? "LTS" : "LT"); break;',
        'case IrBinaryOp.Lt: Ins(signed ? "GTS" : "GT"); Ins("NEG", "", "<="); break;'),)),
    M("S-LT-LE-REAL", "S", "float < compiles as <= (equality flag)", "Lt<->Le",
      ((EMIT, 'case IrBinaryOp.Lt: Ins("LTF"); break;',
        'case IrBinaryOp.Lt: Ins("LTF"); Ins("LD", "%S0.0", ""); Ins("OR", "", "<="); break;'),)),
    M("S-GT-UNSIGNED", "S", "integer > is always unsigned", "signed/unsigned",
      ((EMIT, 'case IrBinaryOp.Gt: Ins(signed ? "GTS" : "GT"); break;', 'case IrBinaryOp.Gt: Ins("GT"); break;'),)),
    M("S-DIV-UNSIGNED", "S", "integer / is always unsigned", "signed/unsigned",
      ((EMIT, 'case IrBinaryOp.Div: Ins(signed ? "DIVS" : "DIVL"); break;', 'case IrBinaryOp.Div: Ins("DIVL"); break;'),)),
    M("S-REM-SIGNED", "S", "integer % is always signed (uint above 2^31)", "signed/unsigned",
      ((EMIT, 'case IrBinaryOp.Rem: Ins(signed ? "MODS" : "MOD"); break;', 'case IrBinaryOp.Rem: Ins("MODS"); break;'),)),
    M("S-ULF-SIGNED", "S", "implicit integer -> float is always signed (uint above 2^31)", "signed/unsigned",
      ((EMIT, "var signed = from is IrScalarType { ComputesSigned: true };", "var signed = from is IrScalarType;"),)),
    M("S-ULF-EXPLICIT", "S", "explicit (float) of an integer is always signed (uint above 2^31)", "signed/unsigned",
      ((EMIT, 'Ins(from.ComputesSigned ? "ILF" : "ULF", "", from.ComputesSigned ? "dint -> real" : "udint -> real");\n            return;',
        'Ins("ILF", "", "dint -> real");\n            return;'),)),
    M("S-EXT-SHORT", "S", "explicit (short) uses EXTB", "EXT* swap",
      ((EMIT, 'Ins("EXTW", "", "low 16 bits with sign");', 'Ins("EXTB", "", "low 16 bits with sign");'),)),
    M("S-EXT-LOAD-SBYTE", "S", "a loaded sbyte is not sign-extended", "EXT* omitted",
      ((EMIT, 'if (type is IrScalarType { Kind: IrScalar.SByte }) Ins("EXTB", "", "sint -> 32 bit with sign");', ""),)),
    M("S-SHL-MASK", "S", "<< of a narrow unsigned type keeps the bits above its width", "omitted truncation",
      ((EMIT, 'case IrBinaryOp.Shl: Ins("SHL", "", "count modulo 32"); Mask(b.Type); break;',
        'case IrBinaryOp.Shl: Ins("SHL", "", "count modulo 32"); break;'),)),
    M("S-BYTE-TRUNC", "S", "explicit (byte) keeps the bits above 8", "omitted truncation",
      ((EMIT, 'Ins("LD", "udint $000000FF");\n                Ins("AND", "", "low 8 bits");', ""),)),
    M("S-EVAL-ORDER", "S", "the left operand is read after the statements of the right one", "evaluation order",
      ((LOW, "var right = Expr(b.Right);\n                if (_body.Count != beforeRight) left = CaptureValue(left, beforeRight);",
        "var right = Expr(b.Right);"),)),
    M("S-ARG-ORDER", "S", "an earlier argument is read after the statements of a later one", "evaluation order",
      ((LOW, "values[earlier] = CaptureValue(values[earlier], before);", "values[earlier] = values[earlier];"),)),
    M("S-NO-SHORT-CIRCUIT", "S", "&& and || evaluate the right operand always", "evaluation order",
      ((LOW, "if (b.Operator is BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr && NeedsShortCircuit(b.Right))",
        "if (b.Operator is BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr && false)"),)),
    M("S-APPEND-NO-COPY", "S", "s += t appends from a source that may be the target without a copy", "omitted copy",
      ((LOW, "if (addition is IrLoad { Place: var source } && !AreDisjointStrings(target, source)",
        "if (false && addition is IrLoad { Place: var source } && !AreDisjointStrings(target, source)"),)),
    M("S-TRK-SUFFIX-FLAG", "S", "+= on a tracked string ignores the Truncated flag of a tracked suffix", "omitted flag",
      ((LOW, "if (suffix.Type is IrStringType { IsTracked: true })",
        "if (false && suffix.Type is IrStringType { IsTracked: true })"),)),
    M("S-STR-CAPACITY", "S", "a built string is cut one character before its capacity", "temporary width",
      ((EMIT, 'Ins("LD", Num(capacity));\n        Ins("DST", "", "string destination");',
        'Ins("LD", Num(capacity - 1));\n        Ins("DST", "", "string destination");'),)),
    # control flow (block 1)
    M("S-DO-CONTINUE", "S", "continue in do skips the test", "jump target",
      ((LOW, "_jumpTargets.Push((test, end));", "_jumpTargets.Push((top, end));"),)),
    M("S-FOR-BREAK", "S", "break in for runs the iterators once more", "jump target",
      ((LOW, "_jumpTargets.Push((next, end));\n                LowerStatement(f.Body);\n                _jumpTargets.Pop();\n"
             "                _body.Add(new IrLabel(next));",
        "var left = NewLabel();\n                _jumpTargets.Push((next, left));\n                LowerStatement(f.Body);\n"
        "                _jumpTargets.Pop();\n                _body.Add(new IrJump(next));\n"
        "                _body.Add(new IrLabel(left));\n                foreach (var it in f.Iterators)\n"
        "                    LowerStatement(new BoundExpressionStatement(it.Syntax, it));\n"
        "                _body.Add(new IrJump(end));\n                _body.Add(new IrLabel(next));"),)),
    M("S-WHILE-CONTINUE", "S", "continue in while ends the loop", "jump target",
      ((LOW, "_jumpTargets.Push((top, end));", "_jumpTargets.Push((end, end));"),)),
    M("S-SWITCH-BREAK", "S", "break of a switch inside a loop ends the loop", "jump target",
      ((LOW, "_body.Add(new IrJump(_jumpTargets.Peek().Break));",
        "_body.Add(new IrJump((_jumpTargets.Any(t => t.Continue.HasValue)\n"
        "                    ? _jumpTargets.First(t => t.Continue.HasValue) : _jumpTargets.Peek()).Break));"),)),
    M("S-SWITCH-DEFAULT", "S", "no match enters the last section when there is a default", "wrong section",
      ((LOW, "if (section.HasDefault) fallback = labels[i];", "if (section.HasDefault) fallback = labels[^1];"),)),
    M("S-SWITCH-NOBREAK", "S", "nobreak leaves the switch", "wrong section",
      ((LOW, "LowerStatement(selection.Sections[i].Body);",
        "LowerStatement(selection.Sections[i].Body);\n            _body.Add(new IrJump(end));"),)),
    M("S-SWITCH-SELECTOR", "S", "the selector of switch is evaluated for every label", "evaluation order",
      ((LOW, "var selector = CaptureValue(Expr(selection.Selector, root: true));\n        var end = NewLabel();",
        "var selector = Expr(selection.Selector, root: true);\n        var end = NewLabel();"),)),
    M("S-SWX-ORDER", "S", "the arms of a switch expression are tried from the last one", "evaluation order",
      ((LOW, "for (var i = 0; i + 1 < selection.Arms.Length; i++)",
        "for (var i = selection.Arms.Length - 2; i >= 0; i--)"),)),
    M("S-SWX-NAN", "S", "a relational label tests the opposite relation, so NaN matches it", "NaN",
      ((LOW, "var matches = Comparison(ComparisonOperator(comparison), selector, value);\n"
             "        _body.Add(new IrJumpIfFalse(new IrUnary(IrUnaryOp.Not, matches, IrTypes.Bool), label));",
        "var opposite = Comparison(ComparisonOperator(comparison switch\n        {\n"
        "            BinaryOperator.Less => BinaryOperator.GreaterOrEqual,\n"
        "            BinaryOperator.LessOrEqual => BinaryOperator.Greater,\n"
        "            BinaryOperator.Greater => BinaryOperator.LessOrEqual,\n"
        "            _ => BinaryOperator.Less,\n        }), selector, value);\n"
        "        _body.Add(new IrJumpIfFalse(opposite, label));"),)),
    # bits, enums, ranges, bounds, saturation, priority (block 2)
    M("S-BIT-READ-ORDER", "S", "a selected bit reads the register after the effects of its index", "evaluation order",
      ((LOW, "if (_body.Count != beforeIndex) register = CaptureValue(register, beforeIndex);", ""),)),
    M("S-BIT-WRITE-STALE", "S", "a write of bits keeps the other bits from before the right side", "evaluation order",
      ((LOW, "        IrExpr inserted;\n        switch (assignment.Value.ConstantValue)",
        "        var stale = CaptureValue(new IrLoad(target));\n        IrExpr inserted;\n"
        "        switch (assignment.Value.ConstantValue)"),
       (LOW, "new IrBinary(IrBinaryOp.And, new IrLoad(target), keepMask, target.Type);",
        "new IrBinary(IrBinaryOp.And, stale, keepMask, target.Type);"))),
    M("S-RANGE-READ-MASK", "S", "a read of a bit range keeps the bits above it", "omitted truncation",
      ((LOW, "return selection.Width == 32 ? bits\n", "return selection.Width > 0 ? bits\n"),)),
    M("S-RANGE-WRITE-KEEP", "S", "a write of a bit range does not clear its old bits", "omitted truncation",
      ((LOW, "new IrBinary(IrBinaryOp.Or, kept, inserted, target.Type);",
        "new IrBinary(IrBinaryOp.Or, new IrLoad(target), inserted, target.Type);"),)),
    M("S-FLAGS-OLD", "S", "Set, Clear, Toggle read the target after the effects of the mask", "evaluation order",
      ((LOW, "if (_body.Count != beforeMask) original = CaptureValue(original, beforeMask);", ""),)),
    M("S-CHAIN-LAST", "S", "only the last pair of a chained comparison decides", "wrong branch",
      ((LOW, "            _body.Add(new IrJumpIfFalse(test, end));\n            if (!list) first = next;",
        "            if (list) _body.Add(new IrJumpIfFalse(test, end));\n            if (!list) first = next;"),)),
    M("S-IN-UPPER", "S", "x in lo..hi does not contain hi", "Lt<->Le",
      ((LOW, "Compare(sequence.Comparisons[1], first, upper), IrTypes.Bool);",
        "Comparison(IrBinaryOp.Lt, ConvertOperand(first, sequence.Comparisons[1].Left), "
        "ConvertOperand(upper, sequence.Comparisons[1].Right)), IrTypes.Bool);"),)),
    M("S-IN-LIST-FIRST", "S", "x in [...] tests only the first item", "wrong branch",
      ((LOW, "if (list) test = new IrUnary(IrUnaryOp.Not, test, IrTypes.Bool);", ""),)),
    M("S-SAT-32", "S", "saturatingAdd and Sub compute in 32 bits", "omitted extension",
      ((LOW, "new IrBinary(op, new IrConvert(left, IrTypes.Double), new IrConvert(right, IrTypes.Double), "
             "IrTypes.Double);",
        "new IrBinary(op, left, right, _l.MapType(arithmetic.Type, at));"),)),
    M("S-CLAMP-ORDER", "S", "clamp reads an earlier argument after the effects of a later one", "evaluation order",
      ((LOW, "for (var k = i - 1; k >= 0; k--) values[k] = CaptureValue(values[k], before);", ""),)),
    M("S-DIM-STRIDE", "S", "m[i, j] multiplies i by the size of its own dimension", "wrong address",
      ((LOW, "new IrBinary(IrBinaryOp.Mul, flat, new IrConst(IrTypes.Int, (long)d.Length), IrTypes.Int)",
        "new IrBinary(IrBinaryOp.Mul, flat, new IrConst(IrTypes.Int, (long)ai.Dimensions[k - 1].Length), "
        "IrTypes.Int)"),)),
    M("S-HAS-ALL", "S", "HasAll is true when any bit of the mask is set", "wrong operator",
      ((EXPR, "var receiver = test.All ? Complement(call, test.Receiver, test.Type.Underlying) : test.Receiver;",
        "var receiver = test.Receiver;"),
       (EXPR, "var comparison = test.All ? BinaryOperator.Equal : BinaryOperator.NotEqual;",
        "var comparison = BinaryOperator.NotEqual;"))),
    M("S-SHIFT-RIGHT-ASSOC", "S", "a << b >> c groups from the right", "priority",
      ((PARSE, "var result = LeftAssociative(ctx.shiftExpression(), Operand);",
        "var result = RightAssociative(ctx.shiftExpression());"),
       (PARSE, "    private Expression SwitchValue(P.SwitchExpressionContext ctx)",
        "    private Expression RightAssociative(P.ShiftExpressionContext ctx)\n    {\n"
        "        var parts = ctx.children.Select(Operand).OfType<Expression>().ToArray();\n"
        "        if (parts.Length != 3) return LeftAssociative(ctx, Operand);\n"
        "        var ops = ctx.children.OfType<ITerminalNode>().Select(t => BinaryOp(t.Symbol.Type))"
        ".ToArray();\n"
        "        return new BinaryExpression(ops[0], parts[0], new BinaryExpression(ops[1], parts[1], parts[2],\n"
        "            SourceSpan.Cover(parts[1].Span, parts[2].Span)), Span(ctx));\n    }\n\n"
        "    private Expression SwitchValue(P.SwitchExpressionContext ctx)"))),
    # dates and times (block 3)
    M("S-DAY-TRUNC", "S", "the day of a dt before 1970 rounds toward zero", "rounding",
      ((LOW, "var wholeDays = new IrUnary(IrUnaryOp.FloorDouble, days, IrTypes.Double);", "var wholeDays = days;"),)),
    M("S-WEEKDAY-NEG", "S", "DayOfWeek does not normalize a negative remainder", "sign",
      ((LOW, "Integer(IrBinaryOp.Add, Integer(IrBinaryOp.Rem, mondayBased, 7), 7);",
        "Integer(IrBinaryOp.Add, Integer(IrBinaryOp.Rem, mondayBased, 7), 0);"),)),
    M("S-DIFF-LIMIT", "S", "a difference of dates above the largest time is not limited", "omitted limit",
      ((LOW, "return LowerIntegerClamp(milliseconds, int.MinValue, int.MaxValue, IrTypes.Time);",
        "return LowerIntegerClamp(milliseconds, int.MinValue, uint.MaxValue, IrTypes.Time);"),)),
    M("S-SHIFT-ROUND", "S", "a dt shifted by a time drops its milliseconds instead of rounding them", "rounding",
      ((LOW, "return new IrUnary(IrUnaryOp.RoundDouble, milliseconds, IrTypes.Double);",
        "return new IrUnary(IrUnaryOp.FloorDouble, milliseconds, IrTypes.Double);"),)),
    M("S-LEAP-400", "S", "date(y, m, d) does not know the leap years divisible by 400", "calendar",
      ((CALENDAR, "(year % 100 != 0 || year % 400 == 0)", "(year % 100 != 0)"),)),
    # reactive constructs (block 3)
    M("S-RISING-FIRST", "S", "rising gives an edge when its first sample is true", "initial state",
      ((EXPR, "owner.StateStartsTrue.Add(previous);", "_ = previous;"),)),
    M("S-CHANGED-FIRST", "S", "changed is true at the first sample", "initial state",
      ((LOW, "previousValue ? current : new IrConst(IrTypes.Bool, false)));",
        "previousValue ? current : new IrConst(IrTypes.Bool, true)));"),)),
    M("S-ONCE-AFTER", "S", "once marks its block done only after the block", "statement order",
      ((LOW, "                _body.Add(new IrAssign(state, new IrConst(IrTypes.Bool, true)));\n"
             "                LowerStatement(once.Body);",
        "                LowerStatement(once.Body);\n"
        "                _body.Add(new IrAssign(state, new IrConst(IrTypes.Bool, true)));"),)),
    M("S-AFTER-AGAIN", "S", "after fires in every evaluation once the interval has elapsed", "omitted latch",
      ((LOW, "if (timing.Operator == TimingOperator.After)",
        "if (timing.Operator == TimingOperator.After && timing.Interval < 0)"),)),
    M("S-EVERY-PHASE", "S", "every starts its next period at the late evaluation", "lost phase",
      ((LOW, "reached = new IrBinary(IrBinaryOp.Rem, overdue, limit, IrTypes.UInt);",
        "reached = new IrConst(IrTypes.UInt, 0L);"),)),
    M("S-PHASE-GT", "S", "a phase of a reactive node ends one millisecond late", "Ge<->Gt",
      ((REACT, "JumpUnless(new IrBinary(IrBinaryOp.Ge, delta,", "JumpUnless(new IrBinary(IrBinaryOp.Gt, delta,"),)),
    M("S-BLINK-SWAP", "S", "blink(on, off) measures each phase with the other interval", "wrong operand",
      ((REACT, "JumpUnless(new IrLoad(off), chosen);", "JumpUnless(Not(new IrLoad(off)), chosen);"),)),
    M("S-REPEAT-DONE", "S", "a finished repeat lets further events through", "omitted latch",
      ((REACT, "JumpUnless(Not(new IrLoad(done)), end);", ""),)),
    M("S-THEN-SAME", "S", "the next phase of then starts in the evaluation that ends the previous one", "wrong branch",
      ((REACT, "                Mark(running);\n                _body.Add(new IrJump(end));\n                Mark(next);",
        "                _body.Add(new IrJump(next));\n                Mark(running);\n"
        "                _body.Add(new IrJump(end));\n                Mark(next);"),)),
    M("S-UNTIL-LAST", "S", "a trigger wins over until", "priority",
      ((REACT, "if (until is not null) JumpUnless(Not(until), cancel!.Value);",
        "if (until is not null) JumpUnless(trigger is null ? Not(until)\n"
        "            : new IrBinary(IrBinaryOp.Or, trigger, Not(until), IrTypes.Bool), cancel!.Value);"),)),
    M("S-RESET-FIRST", "S", "an activation resets only the first hidden value of its operand", "omitted reset",
      ((REACT, "foreach (var slot in reactive.ResetSlots)", "foreach (var slot in reactive.ResetSlots.Take(1))"),)),
    M("S-ELAPSED-WRAP", "S", "elapsed does not stop at the largest time", "omitted limit",
      ((EMIT, """                Ins("LD", "udint 2147483647");
                Ins("MIN", "", "elapsed(): unsigned, stops at the largest time");
""", ""),)),
    M("S-DELTA-FIRST", "S", "Cycle.Delta of the first cycle is not zero", "initial state",
      ((EMIT, """            Ins("LD", _names.Global(clock.Running.Name));
            Ins("AND", "", "0 in the first cycle");
""", ""),)),
    # declarations, properties, ports, events and groups (block 4)
    M("S-CONSUME-ALL", "S", "emit of an event bool runs the handlers after the one that returned true", "omitted jump",
      ((LOW, "                _body.Add(new IrJump(end!.Value));\n            }\n            _body.Add(new IrLabel(skip));",
        "            }\n            _body.Add(new IrLabel(skip));"),)),
    M("S-HANDLER-ORDER", "S", "handlers run from the last declared one", "statement order",
      ((LOW, "foreach (var (source, handler, position) in emit.Event.Subscriptions)",
        "foreach (var (source, handler, position) in Enumerable.Reverse(emit.Event.Subscriptions))"),)),
    M("S-HANDLER-INDEX", "S", "a handler of an array gets the index from the other end", "wrong operand",
      ((EVENTS, "new BoundLiteral(written.Syntax, B.Int, (long)i));", "new BoundLiteral(written.Syntax, B.Int, (long)(length - 1 - i)));"),)),
    M("S-HANDLER-FIRST", "S", "a handler of an array subscribes to its first element only", "omitted iteration",
      ((EVENTS, "if (!Subscribe(element, declaration, method, indexed ? i : null, registered)) break;",
        "Subscribe(element, declaration, method, indexed ? i : null, registered);\n                if (i >= 0) break;"),)),
    M("S-EMIT-CAPTURE", "S", "a handler sees arguments of emit changed by the handlers before it", "evaluation order",
      ((LOW, "var arguments = CaptureValueArguments(emit.Arguments);", "var arguments = LowerArguments(emit.Arguments);"),)),
    M("S-EMIT-NOBODY", "S", "emit of an event bool without handlers is true", "initial state",
      ((LOW, "return emit.Event.ReturnsVoid ? null : new IrConst(IrTypes.Bool, false);",
        "return emit.Event.ReturnsVoid ? null : new IrConst(IrTypes.Bool, true);"),)),
    M("S-NAMED-ORDER", "S", "named arguments are evaluated in the order of the parameters", "evaluation order",
      ((LOW, "var sourceOrder = BoundArgument.InSourceOrder(args).ToArray();",
        "var sourceOrder = args.Select((a, k) => (Argument: a, Parameter: k)).ToArray();"),)),
    M("S-DEFAULT-OWNER", "S", "a direct call uses the default of the interface", "wrong operand",
      ((LOW, "if (resting.Declaration.Default is not null && SameConstant(omitted.ConstantValue, resting.DefaultValue))",
        "if (resting.Declaration.Default is not null)"),)),
    M("S-LOCAL-ARRAY", "S", "a local array ignores its initializer", "initial state",
      ((LOW, "_body.Add(new IrInitArray(place, values));", "_body.Add(new IrInitArray(place, values.Clear()));"),)),
    M("S-LOCAL-STRUCT", "S", "a local struct keeps the values of the last call", "initial state",
      ((LOW, "        _body.Add(new IrAssign(place, new IrLoad(new IrStructZeroPlace(place.Type))));\n", ""),)),
    M("S-PROP-PREFIX", "S", "++ of a property stores the old value", "wrong operand",
      ((LOW, "_body.Add(new IrEval(MakeCall(property.Property.Setter!, receiver, [value], IrTypes.Void)));\n        else\n"
             "            _body.Add(new IrAssign(target!, value));\n        return update.Postfix",
        "_body.Add(new IrEval(MakeCall(property.Property.Setter!, receiver,\n"
        "                [update.Syntax is UpdateExpression ? original : value], IrTypes.Void)));\n        else\n"
        "            _body.Add(new IrAssign(target!, value));\n        return update.Postfix"),)),
    M("S-INIT-ORDER", "S", "the defaults of a type overwrite the initializer of the instance", "statement order",
      ((INIT, "        // Descendants may forward this instance's ports. The type's defaults run before the overrides below.\n"
              "        if (InitName(child) is { } childInit)\n        {\n"
              "            body.Add(new IrEval(new IrCall(childInit, instance, [], IrTypes.Void)));\n        }\n", ""),
       (INIT, """                    Error(mi.Syntax.Span, $"initializer of '{child.Name}.{mi.Member.Name}'");
                    break;
            }
        }
    }
""", """                    Error(mi.Syntax.Span, $"initializer of '{child.Name}.{mi.Member.Name}'");
                    break;
            }
        }

        if (InitName(child) is { } childInit)
            body.Add(new IrEval(new IrCall(childInit, instance, [], IrTypes.Void)));
    }
"""))),
    M("S-SLICE-COUNT", "S", "a ref T[] member does not see its last element", "off by one",
      ((INIT, "new IrConst(IrTypes.UInt, (long)arr.Elements.Length)));",
        "new IrConst(IrTypes.UInt, Math.Max(0L, arr.Elements.Length - 1L))));"),)),
    M("S-REF-FIRST", "S", "every element of a ref array is bound to the target of the first one", "wrong operand",
      ((INIT, "BindPortSlot(body, Element(storage, i, elementType), array.Element, element, self, element.Syntax.Span);",
        "BindPortSlot(body, Element(storage, i, elementType), array.Element, arr.Elements[0], self, element.Syntax.Span);"),)),
    M("S-GROUP-ALL", "S", "[Aggregate(all)] of a group gives any", "wrong operator",
      ((GROUPS, '"all" => ArrayAggregate.All,', '"all" => ArrayAggregate.Any,'),)),
    M("S-GROUP-MAX", "S", "[Aggregate(max)] of a group gives min", "wrong operator",
      ((GROUPS, '"max" => ArrayAggregate.Max,', '"max" => ArrayAggregate.Min,'),)),
    M("S-GROUP-LENGTH", "S", "groups of one element type share the adapter of the first length", "wrong key",
      ((GROUPS, "var key = (iface, array.Element, byReference, length);",
        "var key = (iface, array.Element, byReference, length < 0 ? length : 0);"),)),
    # JSON and the rest of the strings (block 5)
    M("S-JSON-HEX", "S", "a lower case hex digit of \\u00e8 is read one lower", "off by one",
      ((SCAN, "return (int)c - 87;", "return (int)c - 88;"),)),
    M("S-JSON-SURROGATE", "S", "the low half of a surrogate pair is one lower", "off by one",
      ((SCAN, "(high - 0xD800) * 1024 + (low - 0xDC00);", "(high - 0xD800) * 1024 + (low - 0xDC01);"),)),
    M("S-JSON-DEPTH", "S", "only 31 nested containers are accepted", "off by one",
      ((SCAN, "if (depth >= 32)", "if (depth >= 31)"),)),
    M("S-JSON-LEADING-ZERO", "S", "a number may start with a needless zero", "missing check",
      ((SCAN, "if (taktJsonText[at] == 48) at = at + 1;\n    else\n    {",
        "if (taktJsonText[at] == 48 && (taktJsonText[at + 1] < 48 || taktJsonText[at + 1] > 57)) at = at + 1;\n    else\n    {"),)),
    M("S-JSON-KEY-PREFIX", "S", "a key of the message that starts the mapped key matches it", "missing check",
      ((SCAN, "return taktJsonKey[i] == 0;", "return true;"),)),
    M("S-JSON-DUPLICATE", "S", "the last of two equal keys counts", "missing check",
      ((SCAN, "                taktJsonFail(JsonError.Duplicate, at);\n                return -1;\n",
        "                found = value;\n"),)),
    M("S-JSON-LOW", "S", "the lowest value of a signed type is out of range", "off by one",
      ((SCAN, "if (magnitude > (uint)(-(low + 1)) + 1)", "if (magnitude > (uint)(-(low + 1)))"),)),
    M("S-JSON-EXPONENT", "S", "an integer ignores an exponent", "missing check",
      ((SCAN, "if (taktJsonText[at] == 46 || taktJsonText[at] == 101 || taktJsonText[at] == 69)\n    {\n        taktJsonFail(JsonError.Type, start);",
        "if (taktJsonText[at] == 46)\n    {\n        taktJsonFail(JsonError.Type, start);"),)),
    M("S-JSON-CAPACITY", "S", "a text one byte longer than the target is cut instead of refused", "off by one",
      ((SCAN, "if (length >= capacity)", "if (length > capacity)"),)),
    M("S-JSON-FORMFEED", "S", "the escape \\f gives a line feed", "wrong constant",
      ((SCAN, "if (c == 102) return 12;", "if (c == 102) return 10;"),)),
    M("S-JSON-SKIP", "S", "a skipped text ends at an escaped quote", "missing check",
      ((SCAN, "            if (c == 92) at = at + 1;\n            else if (c == 34)", "            if (c == 34)"),)),
    M("S-JSON-SCALE", "S", "digits after the point do not shift a real number above 9 digits", "wrong constant",
      ((SCAN, "if (fraction) scale = scale - 1;", "if (fraction && digits <= 9) scale = scale - 1;"),)),
    M("S-JSON-DEFAULT", "S", "defaults are stored although a later value is refused", "statement order",
      ((JSON, "if (write && t.Default is { } fallback)", "if (t.Default is { } fallback)"),)),
    M("S-JSON-SHORT", "S", "an array without count may have fewer elements", "missing check",
      ((JSON, "                Fail(JsonMissingError, position);\n", ""),)),
    M("S-JSON-OPTIONAL", "S", "a missing optional object is an error", "missing check",
      ((JSON, "if (!write && !member.IsOptional)", "if (!write && !(member.IsOptional && member.Value is JsonTargetShape))"),)),
    M("S-JSON-FLAGS", "S", "the lowest flag of a [Flags] enum is refused", "wrong operand",
      ((JSON, "new IrUnary(IrUnaryOp.BitNot, Constant(mask), number.Type)",
        "new IrUnary(IrUnaryOp.BitNot, Constant(mask & (mask - 1)), number.Type)"),)),
    M("S-JSON-COUNT", "S", "count is the capacity of the array", "wrong operand",
      ((JSON, "new IrConvert(new IrLoad(index), count!.Type, Explicit: true)",
        "new IrConvert(Int(length), count!.Type, Explicit: true)"),)),
    M("S-TPL-LIMIT", "S", "a JSON text that fits exactly is dropped", "wrong operator",
      ((INTERP, "new IrBinary(IrBinaryOp.Gt, total, Int(template.Limit), IrTypes.Bool)",
        "new IrBinary(IrBinaryOp.Ge, total, Int(template.Limit), IrTypes.Bool)"),)),
    M("S-TPL-FLAG", "S", "a dropped JSON text does not set Truncated", "wrong flag",
      ((INTERP, "        SetTruncated(message);\n        _body.Add(new IrLabel(keep));", "        _body.Add(new IrLabel(keep));"),)),
    M("S-TPL-SOURCE-LOSS", "S", "a JSON template forgets that the text of a hole was cut", "wrong flag",
      ((INTERP, "        if (source.Type is IrStringType { IsTracked: true })\n"
                "            When(new IrStringOp(\"TRUNCATED\", [source], IrTypes.Bool), () => SetTruncated(result));\n", ""),)),
    M("S-TPL-TAB", "S", "a tab in a JSON text is written as \\u0009", "missing case",
      ((INTERP, '("\\r", "\\\\r"), ("\\t", "\\\\t") })', '("\\r", "\\\\r") })'),)),
    M("S-TPL-APPEND", "S", "+= skips a JSON text that fills the target exactly", "wrong operator",
      ((INTERP, "new IrBinary(IrBinaryOp.Gt, TextLength(new IrLoad(message)), remaining, IrTypes.Bool)",
        "new IrBinary(IrBinaryOp.Ge, TextLength(new IrLoad(message)), remaining, IrTypes.Bool)"),)),
    M("S-STR-ESCAPE", "S", "\\r in a text literal is a line feed", "wrong constant",
      ((PARSE, "                'r' => '\\r',\n                't'", "                'r' => '\\n',\n                't'"),)),
    M("S-STR-RAW-BLANK", "S", "a raw text drops its blank lines", "missing case",
      ((PARSE, "return string.Join('\\n', lines);", "return string.Join('\\n', lines.Where(line => line.Length > 0));"),)),
    # block 6: constructs decided during compilation
    M("S-PRE-ELIF", "S", "#elif is active although an earlier branch was taken", "missing condition",
      ((PRE, "branch.Active = branch.ParentActive && !branch.Taken && condition;", "branch.Active = branch.ParentActive && condition;"),)),
    M("S-PRE-PRIORITY", "S", "!= in a condition is ||", "wrong operator",
      ((PRE, "else if (Take(\"!=\")) value = value != Unary();", "else if (Take(\"!=\")) value |= Unary();"),)),
    M("S-PRE-RAW", "S", "a # line inside a multiline comment is a directive", "missing case",
      ((PRE, "(!active || _state == LexicalState.Code)", "(!active || _state != LexicalState.RawString)"),)),
    M("S-PRE-UNDEF", "S", "#undef in a file has no effect on [Conditional]", "wrong constant",
      ((PRE, "new PreprocessorSymbolChange(at.EndOffset, symbol, IsDefined: false)",
        "new PreprocessorSymbolChange(at.EndOffset, symbol, IsDefined: true)"),)),
    M("S-COND-ORDER", "S", "[Conditional] reads the last change of a symbol in the file, also below the call", "missing condition",
      ((ATTRS, "if (change.Offset <= offset && change.Symbol == symbol)", "if (change.Symbol == symbol)"),)),
    M("S-COND-INTERFACE", "S", "[Conditional] on a method of the first interface is accepted", "missing check",
      ((ATTRS, "t.Interfaces.Any(contract => contract.Methods.Any(required => required.Name == m.Name))",
        "t.Interfaces.Skip(1).Any(contract => contract.Methods.Any(required => required.Name == m.Name))"),)),
    M("S-ATTR-TARGET", "S", "[Aggregate] is accepted on a method of a type", "missing check",
      ((ATTRS, 'AggregateAttribute => target == "interface method",', 'AggregateAttribute => target is "interface method" or "method",'),)),
    M("S-RAW-INDENT", "S", "a raw text keeps the indentation of the closing delimiter", "wrong operand",
      ((PARSE, "lines[i] = lines[i][indent.Length..];", "lines[i] = lines[i][(indent.Length / 2)..];"),)),
    M("S-RAW-ERROR", "S", "a line with less indentation than the closing delimiter is accepted", "missing check",
      ((PARSE, "if (IsIndentation(lines[i]))\n            {\n                lines[i] = string.Empty;",
        "if (IsIndentation(lines[i]) || !lines[i].StartsWith(indent, StringComparison.Ordinal))\n            {\n"
        "                lines[i] = lines[i].Trim();"),)),
    M("S-RAW-BRACE", "S", "a single brace of a raw template is dropped", "wrong constant",
      ((TEMPLATE, "for (var k = 0; k < run; k++) template.Add(c, i + k);", "for (var k = 1; k < run; k++) template.Add(c, i + k);"),)),
    M("S-NS-OUTER", "S", "names of the global namespace come before those of the enclosing namespaces", "wrong order",
      ((LOOKUP, "        for (var ns = context.Namespace; ns is not null; ns = ns.Parent)\n",
        "        if (_c.GlobalNamespace.Lookup(name) is { } outer) return [outer];\n"
        "        for (var ns = context.Namespace; ns is not null; ns = ns.Parent)\n"),)),
    M("S-NS-AMBIGUOUS", "S", "two using with the same name are not ambiguous", "missing check",
      ((LOOKUP, "        if (viaUsing.Count > 0)\n        {\n            return viaUsing;",
        "        if (viaUsing.Count > 0)\n        {\n            return viaUsing.Take(1).ToList();"),)),
    M("S-SCOPE-MEMBER", "S", "a member comes before a local of the same name", "wrong order",
      ((EXPR, "for (var i = _ctx.Scopes.Count - 1; i >= 0; i--)\n        {\n            if (_ctx.Scopes[i].TryGetValue(name, out var local))",
        "for (var i = _ctx.Scopes.Count - 1; i >= 0; i--)\n        {\n"
        "            if (_ctx.This?.LookupMember(name) is null && _ctx.Scopes[i].TryGetValue(name, out var local))"),)),
    M("S-SCOPE-REDECLARED", "S", "a local may have the name of one in an enclosing block", "missing check",
      ((STATE, "if (_ctx.Scopes.Any(scope => scope.ContainsKey(name.Text)))", "if (_ctx.Scopes[^1].ContainsKey(name.Text))"),)),
    M("S-ALIAS-BIND", "S", "a local alias is bound where it is used", "wrong scope",
      ((ALIASES, "if (alias.Scopes is { } scopes) _ctx.Scopes.AddRange(scopes);",
        "if (alias.Scopes is { } scopes) _ctx.Scopes.AddRange(use?.Scopes ?? scopes);"),)),
    M("S-ALIAS-INDEX", "S", "an alias of an element with a dynamic index is accepted", "missing check",
      ((ALIASES, "element.Index.ConstantValue is not null && IsStaticPath(element.Array)", "IsStaticPath(element.Array)"),)),
    M("S-TYPEDEF-OPERATOR", "S", "values of one typedef can be multiplied", "missing check",
      ((EXPR, "                operandType = resultType = TypeRules.CommonNumericType(left, right);\n                break;\n\n"
        "            case BinaryOperator.Remainder:",
        "                operandType = resultType = SameNominalNumericType(left, right) ?? TypeRules.CommonNumericType(left, right);\n"
        "                break;\n\n            case BinaryOperator.Remainder:"),)),
    M("S-TYPEDEF-CONVERT", "S", "a typedef converts straight to another one", "missing check",
      ((RULES, "        if (source is NominalScalarTypeSymbol nominalSource)\n            return target is",
        "        if (source is NominalScalarTypeSymbol one && target is NominalScalarTypeSymbol two)\n"
        "            return CanConvertExplicit(one.Underlying, two.Underlying);\n"
        "        if (source is NominalScalarTypeSymbol nominalSource)\n            return target is"),)),
    M("S-SIZE-BITS", "S", "a ninth bool in a row shares the byte of the first eight", "wrong constant",
      ((EXPR, "bits = (bits + 1) % 8;", "bits = (bits + 1) % 16;"),)),
    M("S-SIZE-TRACKED", "S", "sizeof of a tracked string is that of a plain one", "missing case",
      ((EXPR, "text.Capacity + (text.IsTracked ? 2 : 1)", "text.Capacity + 1"),)),
    M("S-IMPLEMENTS-SELF", "S", "an interface does not implement itself", "missing case",
      ((EXPR, "type == iface || type is ComponentTypeSymbol component && component.Interfaces.Contains(iface)",
        "type is ComponentTypeSymbol component && component.Interfaces.Contains(iface)"),)),
    M("S-STATIC-IF", "S", "the rejected branch of static if is checked too", "wrong scope",
      ((STATE, "return selected is null ? new BoundBlock(i, []) : BindEmbedded(selected);",
        "if (i.Else is not null && selected == i.Then) BindEmbedded(i.Else);\n"
        "                return selected is null ? new BoundBlock(i, []) : BindEmbedded(selected);"),)),
    M("S-ENUM-NEXT", "S", "a member after one with an initializer counts from its position", "wrong operand",
      ((DECLS, "EvaluateEnumMember(e, ordinal - 1, item) + 1L;",
        "(e.Declaration.Items[ordinal - 1].Initializer is null ? EvaluateEnumMember(e, ordinal - 1, item) + 1L : (long)ordinal);"),)),
    M("S-CONST-TEXT", "S", "a constant text may be one byte longer than its capacity", "wrong operator",
      ((CONSTS, "textLength && textLength > str.Capacity)", "textLength && textLength > str.Capacity + 1)"),)),
    M("S-VAR-NARROW", "S", "var of a narrow integer is an int", "wrong type",
      ((STATE, "if (IsLocalValueType(initializer.Type)) local.Type = initializer.Type;",
        "if (IsLocalValueType(initializer.Type)) local.Type = initializer.Type is BuiltinTypeSymbol { IsInteger: true } and not BuiltinTypeSymbol "
        "{ Kind: BuiltinKind.UInt } ? BuiltinTypeSymbol.Int : initializer.Type;"),)),
    M("S-DEPTH-LIMIT", "S", "a chain of calls one deeper than the limit is accepted", "wrong operator",
      ((DEPTH, "            if (depth > entry.Limit)\n", "            if (depth > entry.Limit + 1)\n"),)),
)

# Fixes of open findings that HEAD does not have yet: applied to the control and to every mutant, so that a bug of the
# compiler that the generator already finds does not count as a killed mutant: (file, old text, new text). Empty them
# when the fix is in HEAD (`apply_edits` fails then).
PENDING = ()

BY_ID = {m.id: m for m in MUTANTS}
