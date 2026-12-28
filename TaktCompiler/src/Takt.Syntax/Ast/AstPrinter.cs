using System.Globalization;
using System.Text;

namespace Takt.Syntax.Ast;

/// <summary>
/// Deterministic, human-readable dump of the AST (one node per line, two-space indent).
/// Used by <c>takt dump-ast</c> and by golden-file tests. Output does not depend on the
/// current culture and always uses '\n' line endings.
/// </summary>
public sealed class AstPrinter
{
    private readonly StringBuilder _sb = new();
    private readonly bool _withSpans;
    private int _indent;

    private AstPrinter(bool withSpans) => _withSpans = withSpans;

    public static string Print(Node node, bool withSpans = true)
    {
        var printer = new AstPrinter(withSpans);
        printer.Visit(node);
        return printer._sb.ToString();
    }

    private void Line(string text, Node node)
    {
        _sb.Append(' ', _indent * 2).Append(text);
        if (_withSpans)
        {
            _sb.Append("  @").Append(node.Span.ToShortString());
        }

        _sb.Append('\n');
    }

    private void Nested(Action action)
    {
        _indent++;
        action();
        _indent--;
    }

    private void Label(string label, Action action)
    {
        _sb.Append(' ', _indent * 2).Append(label).Append(':').Append('\n');
        Nested(action);
    }

    private void Visit(Node node)
    {
        switch (node)
        {
            case CompilationUnit cu:
                Line("CompilationUnit", cu);
                Nested(() =>
                {
                    foreach (var u in cu.Usings) Visit(u);
                    foreach (var n in cu.Namespaces) Visit(n);
                    foreach (var d in cu.Declarations) Visit(d);
                });
                break;

            case UsingDirective u:
                Line($"Using {u.Name}", u);
                break;

            case NamespaceDeclaration ns:
                Line($"Namespace {ns.Name}", ns);
                Nested(() =>
                {
                    foreach (var u in ns.Usings) Visit(u);
                    foreach (var d in ns.Declarations) Visit(d);
                });
                break;

            case AttributeNode a:
                Line($"Attribute {a.Name}", a);
                Nested(() =>
                {
                    foreach (var arg in a.Arguments) Visit(arg);
                });
                break;

            case AttributeArgument arg:
                Line(arg.Name is null ? "Arg" : $"Arg {arg.Name}", arg);
                Nested(() => Visit(arg.Value));
                break;

            case TypeDeclaration t:
                Line(t.Interfaces.IsEmpty ? $"Type {t.Name}" : $"Type {t.Name} : {string.Join(", ", t.Interfaces)}", t);
                Nested(() =>
                {
                    Attributes(t.Attributes);
                    foreach (var m in t.Members) Visit(m);
                });
                break;

            case StaticAssertionDeclaration assertion:
                Visit(assertion.Assertion);
                break;

            case ConstantDeclaration constant:
                Visit(constant.Definition);
                break;

            case TypeAliasDeclaration alias:
                if (alias.Target is not null) Line($"TypeAlias {alias.Name} = {alias.Target}", alias);
                else
                {
                    Line($"Alias {alias.Name}", alias);
                    Nested(() => Visit(alias.Path!));
                }

                break;

            case NominalTypeDeclaration nominal:
                Line($"Typedef {nominal.UnderlyingType} {nominal.Name}", nominal);
                break;

            case AliasMember alias:
                Visit(alias.Alias);
                break;

            case LocalAliasStatement alias:
                Visit(alias.Alias);
                break;

            case ConstantMember constant:
                Visit(constant.Definition);
                break;

            case LocalConstantStatement constant:
                Visit(constant.Definition);
                break;

            case ConstantDefinition constant:
                Line($"Const {constant.Type} {constant.Name}", constant);
                Nested(() => { if (constant.Value is { } value) Visit(value); else Visit(constant.Elements!); });
                break;

            case StaticAssertionMember assertion:
                Visit(assertion.Assertion);
                break;

            case StaticAssertionStatement assertion:
                Visit(assertion.Assertion);
                break;

            case StaticAssertion assertion:
                Line(assertion.Message is null ? "StaticAssert" : $"StaticAssert {System.Text.Json.JsonSerializer.Serialize(assertion.Message)}", assertion);
                Nested(() => Visit(assertion.Condition));
                break;

            case StructDeclaration sd:
                Line($"Struct {sd.Name}", sd);
                Nested(() =>
                {
                    Attributes(sd.Attributes);
                    foreach (var m in sd.Members) Visit(m);
                });
                break;

            case ProgramDeclaration p:
                Line($"Program {p.Name}", p);
                Nested(() =>
                {
                    Attributes(p.Attributes);
                    foreach (var m in p.Members) Visit(m);
                });
                break;

            case LifecycleHandler handler:
                Line($"On {handler.Phase}", handler);
                Nested(() => Visit(handler.Body));
                break;

            case EventDeclaration e:
                Line(e.ReturnType is { } eventType ? $"Event {eventType} {e.Name}" : $"Event {e.Name}", e);
                Nested(() =>
                {
                    foreach (var parameter in e.Parameters) Visit(parameter);
                });
                break;

            case EventHandlerDeclaration handler:
                Line($"EventHandler {handler.Source}.{handler.Event}", handler);
                Nested(() =>
                {
                    if (handler.SourcePath is not NameExpression) Label("source", () => Visit(handler.SourcePath));
                    if (handler.SourceIndex is { } sourceIndex) Label("index", () => Visit(sourceIndex));
                    foreach (var parameter in handler.Parameters) Visit(parameter);
                    Visit(handler.Body);
                });
                break;

            case InterfaceDeclaration i:
                Line($"Interface {i.Name}", i);
                Nested(() =>
                {
                    Attributes(i.Attributes);
                    foreach (var m in i.Methods) Visit(m);
                    foreach (var e in i.Events) Visit(e);
                });
                break;

            case EnumDeclaration e:
                Line(e.UnderlyingType is null ? $"Enum {e.Name}" : $"Enum {e.Name} : {e.UnderlyingType.Name.FullName}", e);
                Nested(() =>
                {
                    Attributes(e.Attributes);
                    foreach (var item in e.Items)
                    {
                        Line(item.Value is null ? $"Item {item.Name}" : $"Item {item.Name} = {item.Value.Value.ToString(CultureInfo.InvariantCulture)}", item);
                        if (item.Value is null && item.Initializer is { } initializer) Nested(() => Visit(initializer));
                    }
                });
                break;

            case FunctionDeclaration f:
                Line("Function", f);
                Nested(() =>
                {
                    Attributes(f.Attributes);
                    Visit(f.Signature);
                    Visit(f.Body);
                });
                break;

            case GlobalDeclaration g:
                Line($"Global{(g.IsRetain ? " retain" : "")} {g.Type} {g.Name}", g);
                Nested(() =>
                {
                    Attributes(g.Attributes);
                    if (g.Initializer is not null) Visit(g.Initializer);
                });
                break;

            case ExternDeclaration x:
                Line($"Extern {x.Type} {x.Name}", x);
                Nested(() => Attributes(x.Attributes));
                break;

            case PortDeclaration port:
                Line($"Port {port.Kind.ToString().ToLowerInvariant()} {port.Type} {port.Name}", port);
                Nested(() =>
                {
                    Attributes(port.Attributes);
                    if (port.Initializer is not null) Visit(port.Initializer);
                });
                break;

            case FieldDeclaration field:
                Line($"Field {(field.IsReadOnly ? "readonly " : "")}{field.Type} {field.Name}", field);
                Nested(() =>
                {
                    Attributes(field.Attributes);
                    if (field.Initializer is not null) Visit(field.Initializer);
                });
                break;

            case MethodDeclaration m:
                Line("Method", m);
                Nested(() =>
                {
                    Attributes(m.Attributes);
                    Visit(m.Signature);
                    Visit(m.Body);
                });
                break;

            case PropertyDeclaration p:
                Line($"Property {p.Type} {p.Name}", p);
                Nested(() =>
                {
                    Attributes(p.Attributes);
                    foreach (var accessor in p.Accessors) Visit(accessor);
                });
                break;

            case PropertyAccessor accessor:
                Line(accessor.IsSetter ? "Accessor set" : "Accessor get", accessor);
                Nested(() =>
                {
                    if (accessor.Expression is not null) Visit(accessor.Expression);
                    if (accessor.Body is not null) Visit(accessor.Body);
                });
                break;

            case MethodSignature s:
                var ps = string.Join(", ", s.Parameters.Select(p =>
                    (p.Mode == ParameterMode.Value ? "" : p.Mode.ToString().ToLowerInvariant() + " ") + $"{p.Type} {p.Name}"));
                Line($"Signature {(s.ReturnType?.ToString() ?? "void")} {s.Name}({ps})", s);
                Nested(() =>
                {
                    foreach (var parameter in s.Parameters.Where(p => p.Default is not null)) Visit(parameter);
                });
                break;

            case Parameter parameter:
                Line($"Parameter {(parameter.Mode == ParameterMode.Value ? "" : parameter.Mode.ToString().ToLowerInvariant() + " ")}{parameter.Type} {parameter.Name}", parameter);
                if (parameter.Default is { } value) Nested(() => Visit(value));
                break;

            case ExpressionInitializer ei:
                Visit(ei.Expression);
                break;

            case ObjectInitializer oi:
                Line("ObjectInit", oi);
                Nested(() =>
                {
                    foreach (var mi in oi.Members)
                    {
                        Line($"Member {mi.Name} =", mi);
                        Nested(() => Visit(mi.Value));
                    }
                });
                break;

            case ArrayInitializer ai:
                Line($"ArrayInit [{ai.Elements.Length}]", ai);
                Nested(() =>
                {
                    foreach (var e in ai.Elements) Visit(e);
                });
                break;

            case BlockStatement b:
                Line("Block", b);
                Nested(() =>
                {
                    foreach (var s in b.Statements) Visit(s);
                });
                break;

            case LocalVariableStatement v:
                Line($"Local {(v.IsRef ? "ref " : "")}{v.Type} {v.Name}", v);
                Nested(() =>
                {
                    if (v.Initializer is not null) Visit(v.Initializer);
                });
                break;

            case MultiAssignmentStatement multi:
                Line("MultiAssign", multi);
                Nested(() =>
                {
                    foreach (var target in multi.Targets) Visit(target);
                    foreach (var value in multi.Values) Visit(value);
                });
                break;

            case ExpressionStatement es:
                Line("ExprStmt", es);
                Nested(() => Visit(es.Expression));
                break;

            case EmitStatement emit:
                Line($"Emit {emit.Event}", emit);
                Nested(() =>
                {
                    foreach (var argument in emit.Arguments) Visit(argument);
                });
                break;

            case EmitExpression emit:
                Line($"EmitValue {emit.Event}", emit);
                Nested(() =>
                {
                    foreach (var argument in emit.Arguments) Visit(argument);
                });
                break;

            case IfStatement i:
                Line(i.IsStatic ? "StaticIf" : "If", i);
                Nested(() =>
                {
                    Label("cond", () => Visit(i.Condition));
                    Label("then", () => Visit(i.Then));
                    if (i.Else is not null) Label("else", () => Visit(i.Else));
                });
                break;

            case SwitchStatement s:
                Line("Switch", s);
                Nested(() =>
                {
                    Label("selector", () => Visit(s.Selector));
                    foreach (var section in s.Sections) Visit(section);
                });
                break;

            case SwitchSection section:
                Line("SwitchSection", section);
                Nested(() =>
                {
                    foreach (var label in section.Labels) Visit(label);
                    Visit(section.Body);
                });
                break;

            case SwitchLabel label:
                Line(label.Value is null ? "Default" : "Case", label);
                if (label.Value is { } caseValue) Nested(() => Visit(caseValue));
                break;

            case OnceStatement once:
                Line("Once", once);
                Nested(() => Visit(once.Body));
                break;

            case WhileStatement w:
                Line("While", w);
                Nested(() =>
                {
                    Label("cond", () => Visit(w.Condition));
                    Label("body", () => Visit(w.Body));
                });
                break;

            case DoWhileStatement w:
                Line("DoWhile", w);
                Nested(() =>
                {
                    Label("body", () => Visit(w.Body));
                    Label("cond", () => Visit(w.Condition));
                });
                break;

            case ForStatement f:
                Line("For", f);
                Nested(() =>
                {
                    if (!f.Declarations.IsEmpty) Label("init", () => { foreach (var d in f.Declarations) Visit(d); });
                    if (!f.InitExpressions.IsEmpty) Label("init", () => { foreach (var e in f.InitExpressions) Visit(e); });
                    if (f.Condition is not null) Label("cond", () => Visit(f.Condition));
                    if (!f.Iterators.IsEmpty) Label("iter", () => { foreach (var e in f.Iterators) Visit(e); });
                    Label("body", () => Visit(f.Body));
                });
                break;

            case ForeachStatement fe:
                Line($"Foreach {(fe.IsRef ? "ref " : "")}{fe.Type} {fe.Name}", fe);
                Nested(() =>
                {
                    Label("in", () => Visit(fe.Collection));
                    Label("body", () => Visit(fe.Body));
                });
                break;

            case OnTimingStatement timing:
                Line("OnTiming", timing);
                Nested(() =>
                {
                    Label("trigger", () => Visit(timing.Trigger));
                    Label("body", () => Visit(timing.Body));
                });
                break;

            case OnSampleStatement sample:
                Line("OnSample", sample);
                Nested(() =>
                {
                    Label("trigger", () => Visit(sample.Trigger));
                    Label("body", () => Visit(sample.Body));
                });
                break;

            case OnRepeatStatement repeated:
                Line("OnRepeat", repeated);
                Nested(() =>
                {
                    Label("trigger", () => Visit(repeated.Trigger));
                    Label("body", () => Visit(repeated.Body));
                });
                break;

            case ReturnStatement r:
                Line("Return", r);
                Nested(() =>
                {
                    if (r.Value is not null) Visit(r.Value);
                });
                break;

            case BreakStatement br:
                Line("Break", br);
                break;

            case NoBreakStatement br:
                Line("NoBreak", br);
                break;

            case ContinueStatement c:
                Line("Continue", c);
                break;

            case NameExpression n:
                Line($"Name {n.Name}", n);
                break;

            case InterpolatedStringExpression interpolation:
                Line($"Interpolated {interpolation.Kind.ToString().ToLowerInvariant()}", interpolation);
                Nested(() =>
                {
                    foreach (var part in interpolation.Parts)
                    {
                        if (part is InterpolationHole hole)
                        {
                            Line(hole.Format is null ? "Hole" : $"Hole {hole.Format}", hole);
                            Nested(() => Visit(hole.Value));
                        }
                        else Line($"Text {((InterpolationText)part).Value.Length}", part);
                    }
                });
                break;

            case LiteralExpression lit:
                Line($"Literal {lit.Kind.ToString().ToLowerInvariant()} {FormatLiteral(lit)}", lit);
                break;

            case CastExpression cast:
                Line($"Cast {cast.TargetType.Name.FullName}", cast);
                Nested(() => Visit(cast.Operand));
                break;

            case UnaryExpression u:
                Line($"Unary {u.Operator}", u);
                Nested(() => Visit(u.Operand));
                break;

            case UpdateExpression update:
                Line($"{(update.Postfix ? "Postfix" : "Prefix")} {(update.Increment ? "Increment" : "Decrement")}", update);
                Nested(() => Visit(update.Target));
                break;

            case BinaryExpression bin:
                Line($"Binary {bin.Operator}", bin);
                Nested(() =>
                {
                    Visit(bin.Left);
                    Visit(bin.Right);
                });
                break;

            case ArrayMembershipExpression array:
                Line("ArrayMembership", array);
                Nested(() =>
                {
                    Visit(array.Value);
                    Visit(array.Collection);
                });
                break;

            case ImplementsExpression test:
                Line($"Implements {test.InterfaceName}", test);
                Nested(() => Visit(test.Subject));
                break;

            case ComparisonChainExpression chain:
                Line($"ComparisonChain {string.Join(" ", chain.Operators)}", chain);
                Nested(() => { foreach (var operand in chain.Operands) Visit(operand); });
                break;

            case RangeMembershipExpression range:
                Line("RangeMembership", range);
                Nested(() =>
                {
                    Visit(range.Value);
                    Visit(range.Lower);
                    Visit(range.Upper);
                });
                break;

            case ListMembershipExpression list:
                Line("ListMembership", list);
                Nested(() =>
                {
                    Visit(list.Value);
                    foreach (var item in list.Items) Visit(item);
                });
                break;

            case AssignmentExpression asg:
                Line((asg.BitwiseOperator ?? asg.OtherCompoundOperator) is { } compoundOperator
                    ? $"{compoundOperator}Assign" : asg.IsAppend ? "AppendAssign" : "Assign", asg);
                Nested(() =>
                {
                    Visit(asg.Target);
                    Visit(asg.Value);
                });
                break;

            case ThenExpression sequence:
                Line("Then", sequence);
                Nested(() =>
                {
                    foreach (var operand in sequence.Operands) Visit(operand);
                });
                break;

            case ReactiveExpression reactive:
                Line("Reactive", reactive);
                Nested(() =>
                {
                    Visit(reactive.Operand);
                    foreach (var modifier in reactive.Modifiers)
                        Label(modifier.Kind.ToString().ToLowerInvariant(), () => Visit(modifier.Condition));
                });
                break;

            case MemberAccessExpression ma:
                Line($"Member .{ma.Member}", ma);
                Nested(() => Visit(ma.Target));
                break;

            case IndexExpression ix:
                Line("Index", ix);
                Nested(() =>
                {
                    Visit(ix.Target);
                    Visit(ix.Index);
                    foreach (var more in ix.MoreIndices) Visit(more);
                });
                break;

            case BitRangeExpression range:
                Line("BitRange", range);
                Nested(() =>
                {
                    Visit(range.Target);
                    Visit(range.Lower);
                    Visit(range.Upper);
                });
                break;

            case SwitchExpression selection:
                Line("SwitchExpression", selection);
                Nested(() =>
                {
                    Label("selector", () => Visit(selection.Selector));
                    foreach (var arm in selection.Arms) Visit(arm);
                });
                break;

            case SwitchExpressionArm arm:
                Line(arm.Relation is { } relation ? $"CaseArm {relation}" : arm.Pattern is null ? "DefaultArm" : "CaseArm", arm);
                Nested(() =>
                {
                    if (arm.Pattern is not null) Label("pattern", () => Visit(arm.Pattern));
                    Label("value", () => Visit(arm.Value));
                });
                break;

            case ConditionalExpression ce:
                Line("Conditional", ce);
                Nested(() =>
                {
                    Visit(ce.Condition);
                    Visit(ce.WhenTrue);
                    Visit(ce.WhenFalse);
                });
                break;

            case CallExpression call:
                Line($"Call ({call.Arguments.Length} args)", call);
                Nested(() =>
                {
                    Visit(call.Target);
                    foreach (var a in call.Arguments) Visit(a);
                });
                break;

            case JsonMappingExpression mapping:
                Line("JsonMapping", mapping);
                Nested(() =>
                {
                    foreach (var entry in mapping.Entries) Visit(entry);
                });
                break;

            case JsonEntry entry:
                Line($"JsonEntry \"{entry.Key}\"{(entry.IsOptional ? "?" : "")}", entry);
                Nested(() =>
                {
                    Visit(entry.Target);
                    if (entry.Default is not null) Visit(entry.Default);
                    if (entry.Count is not null) Visit(entry.Count);
                });
                break;

            case Argument arg:
                var head = arg.Kind switch
                {
                    ArgumentKind.Named => $"Arg {arg.Name}:",
                    ArgumentKind.Out => "Arg out",
                    ArgumentKind.Ref => "Arg ref",
                    _ => "Arg",
                };
                Line(head, arg);
                Nested(() => Visit(arg.Value));
                break;

            case OutVariableDeclaration output:
                Line($"OutVariable {output.Type} {output.Name}", output);
                break;

            default:
                throw new InvalidOperationException($"AstPrinter: unhandled node {node.GetType().Name}");
        }
    }

    private void Attributes(IEnumerable<AttributeNode> attributes)
    {
        foreach (var a in attributes) Visit(a);
    }

    private static string FormatLiteral(LiteralExpression lit) => lit.Kind switch
    {
        LiteralKind.Bool => (bool)lit.Value ? "true" : "false",
        LiteralKind.Integer => ((long)lit.Value).ToString(CultureInfo.InvariantCulture),
        LiteralKind.Real => ((double)lit.Value).ToString("R", CultureInfo.InvariantCulture),
        LiteralKind.Time => $"{((long)lit.Value).ToString(CultureInfo.InvariantCulture)}ms ({lit.Text})",
        LiteralKind.String => lit.Text,
        LiteralKind.Date or LiteralKind.DateAndTime => $"{((double)lit.Value).ToString("R", CultureInfo.InvariantCulture)}s ({lit.Text})",
        LiteralKind.TimeOfDay => $"{((long)lit.Value).ToString(CultureInfo.InvariantCulture)}ms ({lit.Text})",
        _ => lit.Text,
    };
}
