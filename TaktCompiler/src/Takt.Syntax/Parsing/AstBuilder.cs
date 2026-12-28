using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Antlr4.Runtime;
using Antlr4.Runtime.Misc;
using Antlr4.Runtime.Tree;
using Takt.Syntax.Ast;
using Takt.Syntax.Diagnostics;
using Takt.Syntax.Generated;
using Takt.Syntax.Text;
using P = Takt.Syntax.Generated.TaktParser;

namespace Takt.Syntax.Parsing;

/// <summary>
/// Converts a syntactically valid ANTLR parse tree into the Takt AST.
/// Only called when the parser reported no errors, so all mandatory children exist.
/// Literal range errors are reported to <see cref="_diagnostics"/>.
/// </summary>
internal sealed partial class AstBuilder
{
    private readonly string _filePath;
    private bool _readsJson;
    private bool _composesCalendar;
    private bool _usesTangent;
    private readonly DiagnosticBag _diagnostics;

    public AstBuilder(string filePath, DiagnosticBag diagnostics)
    {
        _filePath = filePath;
        _diagnostics = diagnostics;
    }

    // --- spans --------------------------------------------------------------

    private SourceSpan Span(ParserRuleContext ctx) => Span(ctx.Start, ctx.Stop ?? ctx.Start);

    private SourceSpan Span(ITerminalNode node) => Span(node.Symbol, node.Symbol);

    private SourceSpan Span(IToken start, IToken stop)
    {
        var (endLine, endColumn) = EndPosition(stop);
        return new SourceSpan(_filePath, start.Line, start.Column + 1, endLine, endColumn,
            start.StartIndex, stop.StopIndex + 1);
    }

    internal static (int Line, int Column) EndPosition(IToken token)
    {
        var line = token.Line;
        var column = token.Column + 1;
        if (token.Type == TokenConstants.EOF) return (line, column);
        var text = token.Text ?? string.Empty;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is '\r' or '\n')
            {
                if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                line++;
                column = 1;
            }
            else column++;
        }
        return (line, column);
    }

    private Identifier Id(ITerminalNode node) => new(node.GetText(), Span(node));

    // --- compilation unit ---------------------------------------------------

    public CompilationUnit Build(P.CompilationUnitContext ctx)
    {
        var usings = ctx.usingDirective().Select(Using).ToImmutableArray();
        var namespaces = ctx.namespaceDeclaration().Select(Namespace).ToImmutableArray();
        var declarations = ctx.declaration().SelectMany(Declarations).ToImmutableArray();
        return new CompilationUnit(_filePath, usings, namespaces, declarations, Span(ctx)) { ReadsJson = _readsJson, ComposesCalendar = _composesCalendar, UsesTangent = _usesTangent };
    }

    private UsingDirective Using(P.UsingDirectiveContext ctx) => new(QName(ctx.qualifiedName()), Span(ctx));

    private NamespaceDeclaration Namespace(P.NamespaceDeclarationContext ctx) =>
        new(QName(ctx.qualifiedName()),
            ctx.usingDirective().Select(Using).ToImmutableArray(),
            ctx.declaration().SelectMany(Declarations).ToImmutableArray(),
            Span(ctx));

    private QualifiedName QName(P.QualifiedNameContext ctx) =>
        new(ctx.Identifier().Select(Id).ToImmutableArray(), Span(ctx));

    // --- attributes ---------------------------------------------------------

    private ImmutableArray<AttributeNode> Attributes(IEnumerable<P.AttributeSectionContext> sections) =>
        sections.SelectMany(s => s.attribute()).Select(Attribute).ToImmutableArray();

    private AttributeNode Attribute(P.AttributeContext ctx)
    {
        var args = ctx.attributeArguments()?.attributeArgument()
            .Select(a => new AttributeArgument(
                a.Identifier() is { } name ? Id(name) : null,
                Expr(a.logicalOrExpression()),
                Span(a)))
            .ToImmutableArray() ?? ImmutableArray<AttributeArgument>.Empty;
        return new AttributeNode(QName(ctx.qualifiedName()), args, Span(ctx));
    }

    // --- declarations -------------------------------------------------------

    // Give downstream passes ordinary declarations in source order. The shared type
    // and modifiers are written only once; each name and initializer has its own span.
    private IEnumerable<Declaration> Declarations(P.DeclarationContext ctx)
    {
        if (ctx.globalDeclaration() is not { } global)
        {
            yield return Declaration(ctx);
            yield break;
        }

        var attrs = Attributes(ctx.attributeSection());
        var type = Type(global.typeName());
        var names = global.variableDeclarator();
        for (var i = 0; i < names.Length; i++)
        {
            var name = names[i];
            yield return new GlobalDeclaration(attrs, global.RETAIN() is not null, type, Id(name.Identifier()),
                DeclaratorInitializer(name), DeclaratorSpan(ctx, name, i, names.Length));
        }
    }

    private SourceSpan DeclaratorSpan(ParserRuleContext group, P.VariableDeclaratorContext name, int index, int count) =>
        count == 1 ? Span(group) : index == 0 ? Span(group.Start, name.Stop) : Span(name);

    private Initializer? DeclaratorInitializer(P.VariableDeclaratorContext ctx) =>
        ctx.initializer() is { } init ? Initializer(init) : null;

    private Declaration Declaration(P.DeclarationContext ctx)
    {
        if (ctx.constantDeclaration() is { } constant)
        {
            return new ConstantDeclaration(Constant(constant));
        }

        if (ctx.typeAliasDeclaration() is { } alias)
        {
            return Alias(alias);
        }

        if (ctx.nominalTypeDeclaration() is { } nominal)
        {
            return new NominalTypeDeclaration(Id(nominal.Identifier(1)), Type(nominal.typeName()), Span(nominal));
        }

        if (ctx.staticAssertion() is { } assertion)
        {
            return new StaticAssertionDeclaration(Id(assertion.Identifier(0)), Assertion(assertion));
        }

        var attrs = Attributes(ctx.attributeSection());
        var span = Span(ctx);

        if (ctx.typeDeclaration() is { } t)
        {
            return new TypeDeclaration(attrs, Id(t.Identifier()),
                t.qualifiedName().Select(QName).ToImmutableArray(),
                t.typeMember().SelectMany(Members).ToImmutableArray(), span);
        }

        if (ctx.structDeclaration() is { } sd)
        {
            return new StructDeclaration(attrs, Id(sd.Identifier()), sd.typeMember().SelectMany(Members).ToImmutableArray(), span);
        }

        if (ctx.programDeclaration() is { } p)
        {
            return new ProgramDeclaration(attrs, p.Identifier() is { } name ? Id(name) : new Identifier("<program>", Span(p.PROGRAM())),
                p.typeMember().SelectMany(Members).ToImmutableArray(), span);
        }

        if (ctx.interfaceDeclaration() is { } i)
        {
            return new InterfaceDeclaration(attrs, Id(i.Identifier()),
                i.interfaceMember().Select(member => member.interfaceMethod()).Where(m => m is not null)
                    .Select(m => Signature(m.resultType(), m.Identifier(), m.parameterList(), m)
                        with { Attributes = Attributes(m.attributeSection()) })
                    .ToImmutableArray(),
                span)
            {
                Events = i.interfaceMember().Where(member => member.eventDeclaration() is not null)
                    .Select(member => Event(member.eventDeclaration(), Attributes(member.attributeSection()), Span(member)))
                    .ToImmutableArray(),
            };
        }

        if (ctx.enumDeclaration() is { } e)
        {
            return new EnumDeclaration(attrs, Id(e.Identifier()),
                e.typeName() is { } underlying ? Type(underlying) : null,
                e.enumItem().Select(EnumMember).ToImmutableArray(),
                span);
        }

        if (ctx.functionDeclaration() is { } f)
        {
            return new FunctionDeclaration(attrs,
                Signature(f.resultType(), f.Identifier(), f.parameterList(), f),
                Block(f.block()), span);
        }

        if (ctx.externDeclaration() is { } x)
        {
            return new ExternDeclaration(attrs, Type(x.typeName()), Id(x.Identifier()), span);
        }

        throw new InvalidOperationException($"Unhandled declaration at {span}");
    }

    private EnumItem EnumMember(P.EnumItemContext ctx)
    {
        var initializer = ctx.expression() is { } expression ? Expr(expression) : null;
        long? literal = initializer switch
        {
            LiteralExpression { Kind: LiteralKind.Integer, Value: long value } => value,
            UnaryExpression { Operator: UnaryOperator.Minus, Operand: LiteralExpression { Kind: LiteralKind.Integer, Value: long value } } => -value,
            _ => null,
        };
        return new EnumItem(Id(ctx.Identifier()), literal, Span(ctx)) { Initializer = initializer };
    }

    private TypeAliasDeclaration Alias(P.TypeAliasDeclarationContext ctx)
    {
        var name = Id(ctx.Identifier(1));
        var target = ctx.aliasTarget();
        if (target.typeName() is not { } type)
            return new TypeAliasDeclaration(name, null, Span(ctx)) { Path = Conditional(target.conditionalExpression()) };

        var path = PathOf(type);
        // lights[0] is an element, not an array type of zero elements
        var onlyElement = path is not null && (type.arrayDimensions()
            .SelectMany(group => group.arrayDimension())
            .Any(dimension => dimension.arrayBound() is [var bound] && (bound.GetText() is "0" || bound.GetText().StartsWith('-'))));
        return new TypeAliasDeclaration(name, onlyElement ? null : Type(type), Span(ctx)) { Path = path };
    }

    /// <summary>The expression a type name also spells (<c>a.b[1][2, 3]</c>, a range of bits <c>w[4..7]</c>), or null.</summary>
    private Expression? PathOf(P.TypeNameContext ctx)
    {
        if (ctx.qualifiedName() is not { } qualified) return null;
        var parts = QName(qualified).Parts;
        Expression path = new NameExpression(parts[0], parts[0].Span);
        foreach (var part in parts.Skip(1))
            path = new MemberAccessExpression(path, part, SourceSpan.Cover(path.Span, part.Span));

        var groups = ctx.arrayDimensions();
        if (ctx.Identifier() is not null || groups.Length != ctx.LBRACK().Length) return null;
        foreach (var group in groups)
        {
            var dimensions = group.arrayDimension();
            if (dimensions.Any(dimension => dimension.DOTDOT() is not null))
            {
                if (dimensions.Length != 1 || group != groups[^1]) return null;
                return new BitRangeExpression(path, Conditional(dimensions[0].arrayBound(0).conditionalExpression()),
                    Conditional(dimensions[0].arrayBound(1).conditionalExpression()), Span(ctx));
            }

            var indices = dimensions.Select(dimension => Conditional(dimension.arrayBound(0).conditionalExpression())).ToList();
            path = new IndexExpression(path, indices[0], Span(ctx)) { MoreIndices = [.. indices.Skip(1)] };
        }

        return path;
    }

    private EventDeclaration Event(P.EventDeclarationContext ctx, ImmutableArray<AttributeNode> attrs, SourceSpan span)
    {
        var parameters = ctx.parameterList()?.parameter().Select(Parameter).ToImmutableArray()
            ?? ImmutableArray<Parameter>.Empty;
        var type = ctx.eventResultType()?.BOOL() is { } node ? Id(node) : null;
        return new EventDeclaration(Id(ctx.Identifier(1)), parameters, span)
        {
            Attributes = attrs,
            ReturnType = type is null ? null : new TypeReference(new QualifiedName([type], type.Span), false, null, type.Span),
        };
    }

    private IEnumerable<MemberDeclaration> Members(P.TypeMemberContext ctx)
    {
        if (ctx.fieldDeclaration() is not { } field)
        {
            yield return Member(ctx);
            yield break;
        }

        var attrs = Attributes(ctx.attributeSection());
        var type = Type(field.typeName());
        var names = field.variableDeclarator();
        for (var i = 0; i < names.Length; i++)
        {
            var name = names[i];
            yield return new FieldDeclaration(attrs, type, Id(name.Identifier()), DeclaratorInitializer(name),
                DeclaratorSpan(ctx, name, i, names.Length)) { IsReadOnly = field.readonlyModifier() is not null };
        }
    }

    private MemberDeclaration Member(P.TypeMemberContext ctx)
    {
        if (ctx.typeAliasDeclaration() is { } alias)
        {
            return new AliasMember(Alias(alias));
        }

        if (ctx.constantDeclaration() is { } constant)
        {
            return new ConstantMember(Constant(constant));
        }

        if (ctx.staticAssertion() is { } assertion)
        {
            return new StaticAssertionMember(Id(assertion.Identifier(0)), Assertion(assertion));
        }

        var attrs = Attributes(ctx.attributeSection());
        var span = Span(ctx);

        if (ctx.eventDeclaration() is { } eventDeclaration)
        {
            return Event(eventDeclaration, attrs, span);
        }

        if (ctx.eventHandlerDeclaration() is { } eventHandler)
        {
            var parameters = eventHandler.parameterList()?.parameter().Select(Parameter).ToImmutableArray()
                ?? ImmutableArray<Parameter>.Empty;
            var body = eventHandler.handlerBody().block() is { } block
                ? Block(block)
                : new BlockStatement([Statement(eventHandler.handlerBody().statement())], Span(eventHandler.handlerBody().statement()));
            var source = Id(eventHandler.eventSource().Identifier());
            var steps = eventHandler.eventSource().eventSourceStep();
            var index = steps.LastOrDefault() is { } last && last.typeName() is { } indexType
                ? new Parameter(ParameterMode.Value, Type(indexType), Id(last.Identifier()), Span(last))
                : null;
            foreach (var step in steps.Where(step => step.typeName() is not null && (index is null || step != steps[^1])))
                _diagnostics.Add(SyntaxErrors.UnexpectedToken.Create(Span(step),
                    "an index variable is allowed only on the last step of an event source"));
            return new EventHandlerDeclaration(source, Id(eventHandler.Identifier(1)), parameters, body, span)
            {
                SourcePath = EventSource(source, eventHandler.eventSource()),
                SourceIndex = index,
                Attributes = attrs,
            };
        }

        if (ctx.lifecycleHandler() is { } handler)
        {
            return new LifecycleHandler(Id(handler.Identifier(1)), Block(handler.block()), span);
        }

        if (ctx.portDeclaration() is { } port)
        {
            var kind = port.IN() is not null ? PortKind.In : port.OUT() is not null ? PortKind.Out : PortKind.Ref;
            return new PortDeclaration(attrs, kind, Type(port.typeName()), Id(port.Identifier()), span)
            {
                Initializer = port.initializer() is { } binding ? Initializer(binding) : null,
            };
        }

        if (ctx.propertyDeclaration() is { } property)
        {
            return Property(attrs, property, span);
        }

        var method = ctx.methodDeclaration();
        return new MethodDeclaration(attrs,
            Signature(method.resultType(), method.Identifier(), method.parameterList(), method),
            Block(method.block()), span);
    }

    private PropertyDeclaration Property(ImmutableArray<AttributeNode> attrs,
        P.PropertyDeclarationContext ctx, SourceSpan span)
    {
        var declared = ctx.propertyAccessor();
        var accessors = declared.Length > 0
            ? declared.Select(PropertyAccessor).ToImmutableArray()
            : [new PropertyAccessor(false, Expr(ctx.expression()), null, Span(ctx))];
        return new PropertyDeclaration(attrs, Type(ctx.typeName()), Id(ctx.Identifier()), accessors, span);
    }

    private PropertyAccessor PropertyAccessor(P.PropertyAccessorContext ctx)
    {
        var isSetter = string.Equals(ctx.Identifier().GetText(), "set", StringComparison.Ordinal);
        if (ctx.expression() is { } expression)
        {
            return new PropertyAccessor(isSetter, Expr(expression), null, Span(ctx));
        }

        return new PropertyAccessor(isSetter, null, Block(ctx.block()), Span(ctx));
    }

    private ConstantDefinition Constant(P.ConstantDeclarationContext ctx) =>
        ctx.arrayInitializer() is { } array
            ? new(Type(ctx.typeName()), Id(ctx.Identifier(1)), null, Span(ctx),
                new ArrayInitializer(array.initializer().Select(Initializer).ToImmutableArray(), Span(array)))
            : new(Type(ctx.typeName()), Id(ctx.Identifier(1)), Expr(ctx.expression()), Span(ctx));

    private MethodSignature Signature(P.ResultTypeContext result, ITerminalNode name,
        P.ParameterListContext? parameters, ParserRuleContext whole)
    {
        var returnType = result.VOID() is not null ? null : Type(result.typeName());
        var ps = parameters?.parameter().Select(Parameter).ToImmutableArray() ?? ImmutableArray<Parameter>.Empty;
        // The signature ends at ')'; the body is not part of it.
        var close = whole.children.OfType<ITerminalNode>().First(t => t.Symbol.Type == TaktLexer.RPAREN);
        return new MethodSignature(returnType, Id(name), ps, Span(whole.Start, close.Symbol));
    }

    private Parameter Parameter(P.ParameterContext ctx)
    {
        var mode = ctx.IN() is not null ? ParameterMode.In
            : ctx.OUT() is not null ? ParameterMode.Out
            : ctx.REF() is not null ? ParameterMode.Ref
            : ParameterMode.Value;
        return new Parameter(mode, Type(ctx.typeName()), Id(ctx.Identifier()), Span(ctx))
        {
            Default = ctx.expression() is { } initializer ? Expr(initializer) : null,
        };
    }

    private QualifiedName TypeName(P.QualifiedNameContext? name, P.BuiltinTypeContext? builtin) =>
        name is not null ? QName(name) : new([new Identifier(builtin!.GetText(), Span(builtin))], Span(builtin));

    private TypeReference Type(P.TypeNameContext ctx)
    {
        // bracket groups in order (at most two, D-051); each is empty or a list of dimensions (D-054)
        var groups = new List<P.ArrayDimensionsContext?>();
        var tracked = false;
        for (var i = 1; i < ctx.ChildCount; i++)
        {
            if (ctx.GetChild(i) is not ITerminalNode { Symbol.Type: TaktLexer.LBRACK }) continue;
            groups.Add(ctx.GetChild(i + 1) as P.ArrayDimensionsContext);
            if (groups.Count == 1 && i + 2 < ctx.ChildCount && ctx.GetChild(i + 2) is ITerminalNode modifier
                && string.Equals(modifier.GetText(), "tracked", StringComparison.Ordinal)) tracked = true;
        }

        var name = TypeName(ctx.qualifiedName(), ctx.builtinType());
        if (!groups.All(g => g is null || g.arrayDimension().All(d => d.arrayBound().All(IsLiteralBound))))
        {
            // L37: constant expressions are evaluated by the semantic analysis
            ImmutableArray<ImmutableArray<DimensionSyntax>?> pending =
                [.. groups.Select(g => g is null ? (ImmutableArray<DimensionSyntax>?)null : [.. g.arrayDimension().Select(PendingDimension)])];
            return new TypeReference(name, true, null, Span(ctx))
            {
                PendingGroups = pending,
                Inner = (groups.Count > 1, null),
                IsTracked = tracked,
            };
        }

        var (reference, invalidCapacity) = TypeReference.Create(name,
            [.. groups.Select(g => g is null ? (ImmutableArray<ArrayDimension>?)null : [.. g.arrayDimension().Select(Dimension)])],
            tracked, Span(ctx));
        if (invalidCapacity is not null) _diagnostics.Error(SyntaxErrors.InvalidArrayLength, Span(ctx), invalidCapacity);
        return reference;
    }

    private static bool IsLiteralBound(P.ArrayBoundContext bound)
    {
        var text = bound.GetText().AsSpan();
        if (text.StartsWith("-")) text = text[1..];
        return !text.IsEmpty && !text.ContainsAnyExceptInRange('0', '9');
    }

    private DimensionSyntax PendingDimension(P.ArrayDimensionContext ctx)
    {
        var bounds = ctx.arrayBound();
        var upper = Conditional(bounds[^1].conditionalExpression());
        var lower = bounds.Length == 2 ? Conditional(bounds[0].conditionalExpression()) : null;
        var text = string.Join("..", bounds.Select(b => b.Start.InputStream.GetText(
            new Antlr4.Runtime.Misc.Interval(b.Start.StartIndex, b.Stop.StopIndex))));
        return new DimensionSyntax(lower, upper, text, Span(ctx));
    }

    /// <summary><c>n</c> = 0 .. n − 1, <c>a..b</c> with a ≤ b; a negative length or bounds reversed is TK0006 (D-054).</summary>
    private ArrayDimension Dimension(P.ArrayDimensionContext ctx)
    {
        var bounds = ctx.arrayBound();
        static long Bound(P.ArrayBoundContext b)
        {
            var text = b.GetText();
            var negative = text.StartsWith('-');
            var magnitude = text[(negative ? 1 : 0)..];
            var radix = IntegerRadix(magnitude);
            var success = radix == 10
                ? long.TryParse(WithoutSeparators(magnitude), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                : TryParseBasedInteger(magnitude, radix, out value);
            return !success ? (negative ? -long.MaxValue : long.MaxValue) : negative ? -value : value;
        }

        if (bounds.Length == 1)
        {
            var n = Bound(bounds[0]);
            if (n is > 0 and <= int.MaxValue && !bounds[0].GetText().StartsWith('-')) return new ArrayDimension(0, (int)n);
            _diagnostics.Error(SyntaxErrors.InvalidArrayLength, Span(ctx), ctx.GetText());
            return new ArrayDimension(0, 1);
        }

        var lo = Bound(bounds[0]);
        var hi = Bound(bounds[1]);
        if (lo >= int.MinValue && hi <= int.MaxValue && hi >= lo && hi - lo < int.MaxValue) return new ArrayDimension((int)lo, (int)(hi - lo + 1));
        _diagnostics.Error(SyntaxErrors.InvalidArrayLength, Span(ctx), ctx.GetText());
        return new ArrayDimension(0, 1);
    }

    // --- initializers -------------------------------------------------------

    private Initializer Initializer(P.InitializerContext ctx)
    {
        if (ctx.objectInitializer() is { } obj)
        {
            return new ObjectInitializer(
                obj.memberInitializer()
                    .Select(m => new MemberInitializer(Id(m.Identifier()), Initializer(m.initializer()), Span(m)))
                    .ToImmutableArray(),
                Span(obj)) { Attributes = Attributes(obj.attributeSection()) };
        }

        if (ctx.arrayInitializer() is { } arr)
        {
            return new ArrayInitializer(arr.initializer().Select(Initializer).ToImmutableArray(), Span(arr));
        }

        return new ExpressionInitializer(Expr(ctx.expression()), Span(ctx));
    }

    // --- statements ---------------------------------------------------------

    private Expression EventSource(Identifier source, P.EventSourceContext ctx)
    {
        Expression path = new NameExpression(source, source.Span);
        foreach (var step in ctx.eventSourceStep())
        {
            var span = SourceSpan.Cover(source.Span, Span(step));
            if (step.typeName() is not null) continue; // A17: the index variable; the path ends with the array
            if (step.Identifier() is { } member)
            {
                path = new MemberAccessExpression(path, Id(member), span);
            }
            else
            {
                var indices = step.expression();
                path = new IndexExpression(path, Expr(indices[0]), span)
                {
                    MoreIndices = indices.Skip(1).Select(Expr).ToImmutableArray(),
                };
            }
        }

        return path;
    }

    private BlockStatement Block(P.BlockContext ctx) =>
        new(ctx.blockItem().SelectMany(BlockItems).ToImmutableArray(), Span(ctx));

    private IEnumerable<Statement> BlockItems(P.BlockItemContext item)
    {
        // A list in an existing block must not introduce another scope.
        if (item.statement()?.variableStatement() is { } variable)
            return LocalVariables(variable.variableInitializer(), variable);
        return [BlockItem(item)];
    }

    private Statement BlockItem(P.BlockItemContext item) =>
        item.GetChild(0) switch
        {
            P.StatementContext statement => Statement(statement),
            P.StaticAssertionContext assertion => new StaticAssertionStatement(Assertion(assertion)),
            P.ConstantDeclarationContext constant => new LocalConstantStatement(Constant(constant)),
            P.TypeAliasDeclarationContext alias => new LocalAliasStatement(Alias(alias)),
            _ => throw new InvalidOperationException($"Unhandled block item at {Span(item)}"),
        };

    private StaticAssertion Assertion(P.StaticAssertionContext ctx)
    {
        var message = ctx.StringLiteral() is { } quoted ? Unescape(quoted.GetText())
            : ctx.RawStringLiteral() is { } raw ? ParseRawString(raw.GetText(), Span(raw))
            : null;
        return new StaticAssertion(Expr(ctx.expression()), message, Span(ctx));
    }

    private Statement Statement(P.StatementContext ctx)
    {
        var span = Span(ctx);
        switch (ctx.GetChild(0))
        {
            case P.BlockContext b:
                return Block(b);
            case P.VariableStatementContext v:
                // An embedded statement (e.g. the body of 'if') already has its own scope.
                var variables = LocalVariables(v.variableInitializer(), v);
                return variables.Length == 1 ? variables[0] : new BlockStatement([.. variables], span);
            case P.MultiAssignmentStatementContext multi:
                return new MultiAssignmentStatement([.. multi._targets.Select(Expr)], [.. multi._values.Select(Expr)], span);
            case P.ExpressionStatementContext e:
                return new ExpressionStatement(Expr(e.expression()), span);
            case P.IfStatementContext i:
                return If(i, span);
            case P.SwitchStatementContext s:
                return Switch(s, span);
            case P.StaticIfStatementContext i:
                return If(i.ifStatement(), span) with { IsStatic = true };
            case P.OnceStatementContext once:
                return new OnceStatement(Block(once.block()), span);
            case P.WhileStatementContext w:
                return new WhileStatement(Expr(w.expression()), Statement(w.statement()), span);
            case P.DoWhileStatementContext w:
                return new DoWhileStatement(Statement(w.statement()), Expr(w.expression()), span);
            case P.ForStatementContext f:
                return For(f, span);
            case P.ForeachStatementContext fe:
                return new ForeachStatement(fe.REF() is not null, Type(fe.typeName()), Id(fe.Identifier()),
                    Expr(fe.expression()), Statement(fe.statement()), span);
            case P.OnTriggerStatementContext trigger:
                return OnTrigger(trigger, span);
            case P.EmitStatementContext emit:
                var expression = Emit(emit.emitExpression());
                return new EmitStatement(expression.Event, expression.Arguments, span);
            case P.ReturnStatementContext r:
                return new ReturnStatement(r.expression() is { } value ? Expr(value) : null, span);
            case ITerminalNode t when t.Symbol.Type == TaktLexer.BREAK:
                return new BreakStatement(span);
            case ITerminalNode t when t.Symbol.Type == TaktLexer.CONTINUE:
                return new ContinueStatement(span);
            case P.NoBreakStatementContext:
                return new NoBreakStatement(span);
            default:
                throw new InvalidOperationException($"Unhandled statement at {span}");
        }
    }

    private SwitchStatement Switch(P.SwitchStatementContext ctx, SourceSpan span)
    {
        var sections = ImmutableArray.CreateBuilder<SwitchSection>();
        var labels = ImmutableArray.CreateBuilder<SwitchLabel>();
        var entries = ctx.switchLabelBody();
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            var label = entry.switchLabel();
            labels.Add(new SwitchLabel(label.expression() is { } value ? Expr(value) : null, Span(label)));
            var items = entry.blockItem();
            if (items.Length == 0 && i + 1 < entries.Length) continue;

            var sectionSpan = SourceSpan.Cover(labels[0].Span, Span(entry));
            var body = new BlockStatement(items.SelectMany(BlockItems).ToImmutableArray(), sectionSpan);
            sections.Add(new SwitchSection(labels.ToImmutable(), body, sectionSpan));
            labels.Clear();
        }

        return new SwitchStatement(Expr(ctx.expression()), sections.ToImmutable(), span);
    }

    private Statement OnTrigger(P.OnTriggerStatementContext ctx, SourceSpan span)
    {
        var identifier = ctx.triggerName().Identifier();
        var target = new NameExpression(Id(identifier), Span(identifier));
        var args = ctx.argumentList()?.argument().Select(Argument).ToImmutableArray()
            ?? ImmutableArray<Argument>.Empty;
        var trigger = new CallExpression(target, args, Span(identifier.Symbol, ctx.RPAREN().Symbol));
        var body = Statement(ctx.statement());
        return target.Name.Text switch
        {
            "after" or "every" => new OnTimingStatement(trigger, body, span),
            "repeat" => new OnRepeatStatement(trigger, body, span),
            _ => new OnSampleStatement(trigger, body, span),
        };
    }

    private IfStatement If(P.IfStatementContext ctx, SourceSpan span) =>
        new(Expr(ctx.expression()), Statement(ctx.statement(0)),
            ctx.ELSE() is not null ? Statement(ctx.statement(1)) : null, span);

    private ImmutableArray<LocalVariableStatement> LocalVariables(
        P.VariableInitializerContext ctx, ParserRuleContext group)
    {
        var type = Type(ctx.typeName());
        var names = ctx.variableDeclarator();
        var result = ImmutableArray.CreateBuilder<LocalVariableStatement>(names.Length);
        for (var i = 0; i < names.Length; i++)
        {
            var name = names[i];
            result.Add(new LocalVariableStatement(ctx.REF() is not null, type, Id(name.Identifier()),
                DeclaratorInitializer(name), DeclaratorSpan(group, name, i, names.Length)));
        }
        return result.MoveToImmutable();
    }

    private ForStatement For(P.ForStatementContext ctx, SourceSpan span)
    {
        // for ( [init] ; [cond] ; [iter] ) body  – locate the parts relative to the two ';'.
        var declarations = ImmutableArray<LocalVariableStatement>.Empty;
        var initExpressions = ImmutableArray<Expression>.Empty;
        Expression? condition = null;
        var iterators = ImmutableArray<Expression>.Empty;

        var semicolons = 0;
        foreach (var child in ctx.children)
        {
            switch (child)
            {
                case ITerminalNode t when t.Symbol.Type == TaktLexer.SEMI:
                    semicolons++;
                    break;
                case P.VariableInitializerContext v:
                    declarations = LocalVariables(v, v);
                    break;
                case P.ExpressionListContext list when semicolons == 0:
                    initExpressions = list.expression().Select(Expr).ToImmutableArray();
                    break;
                case P.ExpressionListContext list:
                    iterators = list.expression().Select(Expr).ToImmutableArray();
                    break;
                case P.ExpressionContext e:
                    condition = Expr(e);
                    break;
            }
        }

        return new ForStatement(declarations, initExpressions, condition, iterators, Statement(ctx.statement()), span);
    }

    // --- expressions --------------------------------------------------------

    private Expression Expr(P.ExpressionContext ctx) => Assignment(ctx.assignmentExpression());

    private Expression Assignment(P.AssignmentExpressionContext ctx)
    {
        var left = Conditional(ctx.conditionalExpression());
        if (ctx.assignmentExpression() is { } right)
        {
            return new AssignmentExpression(left, Assignment(right), Span(ctx))
            {
                IsAppend = ctx.PLUS_ASSIGN() is not null,
                OtherCompoundOperator = ((ITerminalNode)ctx.GetChild(1)).Symbol.Type switch
                {
                    TaktLexer.MINUS_ASSIGN => BinaryOperator.Subtract,
                    TaktLexer.STAR_ASSIGN => BinaryOperator.Multiply,
                    TaktLexer.SLASH_ASSIGN => BinaryOperator.Divide,
                    TaktLexer.PERCENT_ASSIGN => BinaryOperator.Remainder,
                    TaktLexer.SHL_ASSIGN => BinaryOperator.ShiftLeft,
                    TaktLexer.SHR_ASSIGN => BinaryOperator.ShiftRight,
                    _ => null,
                },
                BitwiseOperator = ((ITerminalNode)ctx.GetChild(1)).Symbol.Type switch
                {
                    TaktLexer.PIPE_ASSIGN => BinaryOperator.BitwiseOr,
                    TaktLexer.AMP_ASSIGN => BinaryOperator.BitwiseAnd,
                    TaktLexer.CARET_ASSIGN => BinaryOperator.BitwiseXor,
                    _ => null,
                },
            };
        }

        var phases = ctx.thenOperand();
        if (phases.Length > 0)
        {
            var last = phases[^1];
            left = new ThenExpression([left, .. phases.Select(phase => Conditional(phase.conditionalExpression()))],
                Span(ctx.conditionalExpression().Start, last.Stop));
        }

        var modifiers = ctx.reactiveModifier();
        return modifiers.Length == 0
            ? left
            : new ReactiveExpression(left, modifiers.Select(Modifier).ToImmutableArray(), Span(ctx));
    }

    private ReactiveModifier Modifier(P.ReactiveModifierContext ctx) => new(
        ctx.WHILE() is not null ? ReactiveModifierKind.While
            : ctx.Identifier().GetText() == "until" ? ReactiveModifierKind.Until : ReactiveModifierKind.Triggered,
        Conditional(ctx.conditionalExpression()), Span(ctx));

    private Expression Conditional(P.ConditionalExpressionContext ctx)
    {
        var condition = Expr(ctx.logicalOrExpression());
        var branches = ctx.conditionalExpression();
        return branches.Length == 2
            ? new ConditionalExpression(condition, Conditional(branches[0]), Conditional(branches[1]), Span(ctx))
            : condition;
    }

    private Expression Expr(P.LogicalOrExpressionContext ctx) => LeftAssociative(ctx, c => c switch
    {
        P.LogicalAndExpressionContext x => Expr(x),
        _ => null,
    });

    private Expression Expr(P.LogicalAndExpressionContext ctx) => LeftAssociative(ctx, Operand);

    private Expression? Operand(IParseTree c) => c switch
    {
        P.BitwiseOrExpressionContext x => LeftAssociative(x, Operand),
        P.BitwiseXorExpressionContext x => LeftAssociative(x, Operand),
        P.BitwiseAndExpressionContext x => LeftAssociative(x, Operand),
        P.EqualityExpressionContext x => LeftAssociative(x, Operand),
        P.RelationalExpressionContext x => Relational(x),
        P.ShiftExpressionContext x => LeftAssociative(x, Operand),
        P.AdditiveExpressionContext x => LeftAssociative(x, Operand),
        P.MultiplicativeExpressionContext x => LeftAssociative(x, Operand),
        P.SwitchExpressionContext x => SwitchValue(x),
        _ => null,
    };

    private Expression SwitchValue(P.SwitchExpressionContext ctx)
    {
        var result = Unary(ctx.unaryExpression());
        foreach (var suffix in ctx.switchExpressionSuffix())
        {
            var arms = suffix.switchArm().Select(arm => new SwitchExpressionArm(
                arm.switchPattern().expression() is { } pattern ? Expr(pattern) : null,
                Expr(arm.expression()), Span(arm))
            {
                Relation = arm.switchPattern().comparisonOperator() is { } relation ? BinaryOp(relation.Start.Type) : null,
            });
            result = new SwitchExpression(result, arms.ToImmutableArray(), SourceSpan.Cover(result.Span, Span(suffix)));
        }

        return result;
    }

    private Expression Relational(P.RelationalExpressionContext ctx)
    {
        var result = LeftAssociative(ctx.shiftExpression(), Operand);
        foreach (var child in ctx.children.Skip(1))
        {
            switch (child)
            {
                case P.ImplementsSuffixContext test:
                {
                    var name = TypeName(test.qualifiedName(), test.builtinType());
                    result = new ImplementsExpression(result, name, SourceSpan.Cover(result.Span, name.Span));
                    break;
                }
                case P.ComparisonTailContext tail:
                {
                    var operators = tail.comparisonOperator().Select(op => BinaryOp(op.Start.Type)).ToImmutableArray();
                    var operands = ImmutableArray.Create(result).AddRange(tail.shiftExpression().Select(expr => LeftAssociative(expr, Operand)));
                    var span = SourceSpan.Cover(result.Span, operands[^1].Span);
                    result = operators.Length == 1
                        ? new BinaryExpression(operators[0], result, operands[1], span)
                        : new ComparisonChainExpression(operands, operators, span);
                    break;
                }
                case P.MembershipSuffixContext membership:
                {
                    var span = SourceSpan.Cover(result.Span, Span(membership));
                    if (membership.LBRACK() is not null)
                    {
                        result = new ListMembershipExpression(result, membership.expression().Select(Expr).ToImmutableArray(), span);
                    }
                    else
                    {
                        var operand = LeftAssociative(membership.shiftExpression(0), Operand);
                        result = membership.DOTDOT() is null
                            ? new ArrayMembershipExpression(result, operand, span)
                            : new RangeMembershipExpression(result, operand, LeftAssociative(membership.shiftExpression(1), Operand), span);
                    }
                    break;
                }
            }
        }
        return result;
    }

    /// <summary>Folds <c>operand (op operand)*</c> into left-associative binary nodes.</summary>
    private Expression LeftAssociative(ParserRuleContext ctx, Func<IParseTree, Expression?> operand)
    {
        Expression? result = null;
        BinaryOperator? pending = null;
        foreach (var child in ctx.children)
        {
            if (child is ITerminalNode t)
            {
                pending = BinaryOp(t.Symbol.Type);
                continue;
            }

            var value = operand(child) ?? throw new InvalidOperationException($"Unexpected operand {child.GetType().Name}");
            result = result is null
                ? value
                : new BinaryExpression(pending!.Value, result, value, SourceSpan.Cover(result.Span, value.Span));
        }

        return result!;
    }

    private static BinaryOperator BinaryOp(int tokenType) => tokenType switch
    {
        TaktLexer.OR_OR => BinaryOperator.LogicalOr,
        TaktLexer.AND_AND => BinaryOperator.LogicalAnd,
        TaktLexer.EQ => BinaryOperator.Equal,
        TaktLexer.NE => BinaryOperator.NotEqual,
        TaktLexer.LT => BinaryOperator.Less,
        TaktLexer.LE => BinaryOperator.LessOrEqual,
        TaktLexer.GT => BinaryOperator.Greater,
        TaktLexer.GE => BinaryOperator.GreaterOrEqual,
        TaktLexer.PLUS => BinaryOperator.Add,
        TaktLexer.MINUS => BinaryOperator.Subtract,
        TaktLexer.STAR => BinaryOperator.Multiply,
        TaktLexer.SLASH => BinaryOperator.Divide,
        TaktLexer.PERCENT => BinaryOperator.Remainder,
        TaktLexer.AMP => BinaryOperator.BitwiseAnd,
        TaktLexer.PIPE => BinaryOperator.BitwiseOr,
        TaktLexer.CARET => BinaryOperator.BitwiseXor,
        TaktLexer.SHL => BinaryOperator.ShiftLeft,
        TaktLexer.SHR => BinaryOperator.ShiftRight,
        _ => throw new InvalidOperationException($"Not a binary operator token: {tokenType}"),
    };

    private Expression Unary(P.UnaryExpressionContext ctx)
    {
        if (ctx.postfixExpression() is { } postfix)
        {
            return Postfix(postfix);
        }

        if (ctx.qualifiedName() is not null || ctx.builtinType() is not null)
        {
            var name = TypeName(ctx.qualifiedName(), ctx.builtinType());
            return new CastExpression(new TypeReference(name, false, null, name.Span), Unary(ctx.unaryExpression()), Span(ctx));
        }

        var tokenType = ((ITerminalNode)ctx.GetChild(0)).Symbol.Type;
        if (tokenType is TaktLexer.INCREMENT or TaktLexer.DECREMENT)
            return new UpdateExpression(Unary(ctx.unaryExpression()), tokenType == TaktLexer.INCREMENT, false, Span(ctx));

        var op = tokenType switch
        {
            TaktLexer.NOT => UnaryOperator.Not,
            TaktLexer.PLUS => UnaryOperator.Plus,
            TaktLexer.MINUS => UnaryOperator.Minus,
            TaktLexer.AMP => UnaryOperator.AddressOf,
            TaktLexer.TILDE => UnaryOperator.BitwiseNot,
            var other => throw new InvalidOperationException($"Not a unary operator token: {other}"),
        };
        var operandContext = ctx.unaryExpression();
        var operandPostfix = operandContext.postfixExpression();
        // The signed minimum has a magnitude one greater than the positive TIME range.
        if (op == UnaryOperator.Minus && operandPostfix is { ChildCount: 1 }
            && operandPostfix.primaryExpression().literal()?.TimeLiteral() is { } time)
        {
            var timeSpan = Span(time);
            var operand = new LiteralExpression(LiteralKind.Time,
                ParseTime(time.GetText(), timeSpan, -(long)int.MinValue), time.GetText(), timeSpan);
            return new UnaryExpression(op, operand, Span(ctx));
        }
        return new UnaryExpression(op, Unary(operandContext), Span(ctx));
    }

    private Expression Postfix(P.PostfixExpressionContext ctx)
    {
        var result = Primary(ctx.primaryExpression());
        var children = ctx.children;
        for (var i = 1; i < children.Count; i++)
        {
            var token = ((ITerminalNode)children[i]).Symbol;
            switch (token.Type)
            {
                case TaktLexer.DOT:
                {
                    var member = (ITerminalNode)children[++i];
                    _readsJson |= result is NameExpression { Name.Text: "json" }
                        && member.GetText() is "parse" or "tryGet" or "deserialize" or "error" or "errorPosition";
                    result = new MemberAccessExpression(result, Id(member), Span(ctx.Start, member.Symbol));
                    break;
                }
                case TaktLexer.LBRACK:
                {
                    var index = Expr((P.ExpressionContext)children[++i]);
                    if (children[i + 1] is ITerminalNode { Symbol.Type: TaktLexer.DOTDOT })
                    {
                        i++;
                        var upper = Expr((P.ExpressionContext)children[++i]);
                        var rangeEnd = ((ITerminalNode)children[++i]).Symbol;
                        result = new BitRangeExpression(result, index, upper, Span(ctx.Start, rangeEnd));
                        break;
                    }

                    var more = ImmutableArray.CreateBuilder<Expression>();
                    while (children[i + 1] is ITerminalNode { Symbol.Type: TaktLexer.COMMA })
                    {
                        i++;
                        if (children[i + 1] is not P.ExpressionContext nextIndex) break;
                        more.Add(Expr(nextIndex));
                        i++;
                    }

                    var close = ((ITerminalNode)children[++i]).Symbol;
                    result = new IndexExpression(result, index, Span(ctx.Start, close)) { MoreIndices = more.ToImmutable() };
                    break;
                }
                case TaktLexer.LPAREN:
                {
                    var args = ImmutableArray<Argument>.Empty;
                    if (children[i + 1] is P.ArgumentListContext list)
                    {
                        args = list.argument().Select(Argument).ToImmutableArray();
                        i++;
                    }

                    var close = ((ITerminalNode)children[++i]).Symbol;
                    _composesCalendar |= args.Length >= 3 && result is NameExpression { Name.Text: "date" or "tod" or "dt" };
                    _usesTangent |= args.Length == 1 && result is NameExpression { Name.Text: "tan" };
                    result = new CallExpression(result, args, Span(ctx.Start, close));
                    break;
                }
                case TaktLexer.INCREMENT or TaktLexer.DECREMENT:
                    result = new UpdateExpression(result, token.Type == TaktLexer.INCREMENT, true, Span(ctx.Start, token));
                    break;
                default:
                    throw new InvalidOperationException($"Unexpected postfix token {token.Text}");
            }
        }

        return result;
    }

    private Argument Argument(P.ArgumentContext ctx)
    {
        var span = Span(ctx);
        if (ctx.jsonMapping() is { } mapping)
        {
            return new Argument(ArgumentKind.Positional, null, JsonMapping(mapping), span);
        }

        if (ctx.typeName() is { } type)
        {
            var declaredName = Id(ctx.Identifier());
            return new Argument(ArgumentKind.Out, null,
                new OutVariableDeclaration(Type(type), declaredName, SourceSpan.Cover(Span(type), declaredName.Span)), span);
        }

        var value = Expr(ctx.expression());
        if (ctx.Identifier() is { } name && ctx.COLON() is not null)
        {
            return new Argument(ArgumentKind.Named, Id(name), value, span) { IsRef = ctx.REF() is not null };
        }

        if (ctx.OUT() is not null)
        {
            return new Argument(ArgumentKind.Out, null, value, span);
        }

        if (ctx.REF() is not null)
        {
            return new Argument(ArgumentKind.Ref, null, value, span);
        }

        return new Argument(ArgumentKind.Positional, null, value, span);
    }

    private JsonMappingExpression JsonMapping(P.JsonMappingContext ctx) =>
        new([.. ctx.jsonEntry().Select(JsonEntry)], Span(ctx));

    private JsonEntry JsonEntry(P.JsonEntryContext ctx)
    {
        var key = ctx.StringLiteral().Symbol;
        var keySpan = Span(ctx.StringLiteral());
        var name = Unescape(key.Text);
        var optional = ctx.QUESTION() is not null;
        if (ctx.jsonMapping() is { } nested)
            return new JsonEntry(name, optional, JsonMapping(nested), null, null, keySpan, Span(ctx));

        return new JsonEntry(name, optional, Postfix(ctx.postfixExpression()),
            ctx.conditionalExpression() is { } fallback ? Conditional(fallback) : null,
            ctx.jsonCount() is { } count ? Postfix(count.postfixExpression()) : null, keySpan, Span(ctx));
    }

    private Expression Primary(P.PrimaryExpressionContext ctx)
    {
        if (ctx.emitExpression() is { } emit) return Emit(emit);

        if (ctx.Identifier() is { } id)
        {
            return new NameExpression(Id(id), Span(ctx));
        }

        if (ctx.builtinType() is { } builtin)
            return new NameExpression(new Identifier(builtin.GetText(), Span(builtin)), Span(ctx));

        if (ctx.literal() is { } lit)
        {
            return Literal(lit);
        }

        // Keep the inner span, but do not turn an assignment inside parentheses into a chain link.
        var grouped = Expr(ctx.expression());
        return grouped is AssignmentExpression assignment ? assignment with { IsParenthesized = true } : grouped;
    }

    private EmitExpression Emit(P.EmitExpressionContext ctx) =>
        new(Id(ctx.Identifier(1)), ctx.argumentList()?.argument().Select(Argument).ToImmutableArray()
            ?? ImmutableArray<Argument>.Empty, Span(ctx));

    private Expression Literal(P.LiteralContext ctx)
    {
        var span = Span(ctx);
        if (ctx.Identifier() is { } modifier)
        {
            var template = ((ITerminalNode)ctx.GetChild(1)).Symbol;
            var textWithPrefix = ctx.Start.InputStream.GetText(Interval.Of(ctx.Start.StartIndex, ctx.Stop.StopIndex));
            var prefix = modifier.GetText();
            if (prefix == "compact" && template.Type == TaktLexer.RawStringLiteral)
            {
                return new LiteralExpression(LiteralKind.String,
                    CompactString(ParseRawString(template.Text, span)), textWithPrefix, span);
            }
            if (prefix is "json" or "compact"
                && template.Type is TaktLexer.RawStringLiteral or TaktLexer.InterpolatedRawString)
                return Interpolated(template, prefix, textWithPrefix, span);

            if (template.Type is TaktLexer.InterpolatedString or TaktLexer.InterpolatedRawString)
                return Interpolated(template, null, textWithPrefix, span) is InterpolatedStringExpression interpolation
                    ? interpolation with { EncodingPrefix = prefix }
                    : new LiteralExpression(LiteralKind.String, "", textWithPrefix, span) { EncodingPrefix = prefix };
            return new LiteralExpression(LiteralKind.String,
                template.Type == TaktLexer.RawStringLiteral ? ParseRawString(template.Text, span) : Unescape(template.Text),
                textWithPrefix, span) { EncodingPrefix = prefix };
        }

        var token = ((ITerminalNode)ctx.GetChild(0)).Symbol;
        var text = token.Text;
        if (token.Type is TaktLexer.InterpolatedString or TaktLexer.InterpolatedRawString)
            return Interpolated(token, null, text, span);
        return token.Type switch
        {
            TaktLexer.TRUE => new LiteralExpression(LiteralKind.Bool, true, text, span),
            TaktLexer.FALSE => new LiteralExpression(LiteralKind.Bool, false, text, span),
            TaktLexer.IntegerLiteral => new LiteralExpression(LiteralKind.Integer,
                ParseInteger((ITerminalNode)ctx.GetChild(0)) ?? 0L, text, span),
            TaktLexer.HexLiteral or TaktLexer.BinaryLiteral or TaktLexer.OctalLiteral =>
                new LiteralExpression(LiteralKind.Integer, ParseBasedInteger(text, span), text, span),
            TaktLexer.RealLiteral => new LiteralExpression(LiteralKind.Real,
                double.Parse(WithoutSeparators(text), NumberStyles.Float, CultureInfo.InvariantCulture), text, span),
            TaktLexer.TimeLiteral => new LiteralExpression(LiteralKind.Time, ParseTime(text, span), text, span),
            TaktLexer.StringLiteral => new LiteralExpression(LiteralKind.String, Unescape(text), text, span),
            TaktLexer.RawStringLiteral => new LiteralExpression(LiteralKind.String, ParseRawString(text, span), text, span),
            TaktLexer.DateLiteral => new LiteralExpression(LiteralKind.Date, ParseDate(text, text[1..], span), text, span),
            TaktLexer.TodLiteral => new LiteralExpression(LiteralKind.TimeOfDay, ParseClock(text, text[1..], span), text, span),
            TaktLexer.DtLiteral => new LiteralExpression(LiteralKind.DateAndTime, ParseDateAndTime(text, span), text, span),
            _ => throw new InvalidOperationException($"Unexpected literal token {text}"),
        };
    }

    // --- date and time literals (D-047) ---------------------------------------------------------------

    private static readonly DateOnly CalendarEpoch = new(1970, 1, 1);

    /// <summary><c>yyyy-mm-dd</c> → seconds since 1970-01-01 (DATE is LREAL seconds in Mosaic, experiment X13).</summary>
    private double ParseDate(string literal, string text, SourceSpan span)
    {
        var parts = text.Split('-');
        if (parts.Length != 3
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var y)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m)
            || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var d)
            || y < 1 || y > 9999 || m < 1 || m > 12 || d < 1 || d > DateTime.DaysInMonth(y, m))
        {
            _diagnostics.Error(SyntaxErrors.InvalidDateTime, span, literal, "no such calendar date");
            return 0;
        }

        return (new DateOnly(y, m, d).DayNumber - CalendarEpoch.DayNumber) * 86400.0;
    }

    /// <summary><c>hh:mm[:ss[.f]]</c> → milliseconds since midnight (TIME_OF_DAY is 32-bit ms, experiment X13).</summary>
    private long ParseClock(string literal, string text, SourceSpan span)
    {
        var parts = text.Split(':');
        var fraction = "";
        if (parts.Length == 3 && parts[2].IndexOf('.') is var dot and >= 0)
        {
            fraction = parts[2][(dot + 1)..];
            parts[2] = parts[2][..dot];
        }

        int h = 0, mi = 0, s = 0;
        var ok = parts.Length is 2 or 3
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out h)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out mi)
            && (parts.Length == 2 || int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out s));
        if (!ok || h > 23 || mi > 59 || s > 59)
        {
            _diagnostics.Error(SyntaxErrors.InvalidDateTime, span, literal, "the time of day must lie between 00:00 and 23:59:59.999");
            return 0;
        }

        if (fraction.Length > 3)
        {
            _diagnostics.Error(SyntaxErrors.InvalidDateTime, span, literal, "at most 3 decimal places (milliseconds)");
            return 0;
        }

        var ms = fraction.Length == 0 ? 0 : int.Parse(fraction.PadRight(3, '0'), CultureInfo.InvariantCulture);
        return ((h * 60L + mi) * 60 + s) * 1000 + ms;
    }

    /// <summary><c>@yyyy-mm-ddThh:mm[:ss[.f]]</c> → seconds since 1970-01-01.</summary>
    private double ParseDateAndTime(string literal, SourceSpan span)
    {
        var text = literal[1..];
        // The lexer has already matched the separator between date and clock.
        var clockStart = text.IndexOf('T');

        var errors = _diagnostics.Items.Count;
        var date = ParseDate(literal, text[..clockStart], span);
        if (_diagnostics.Items.Count != errors) return 0;
        return date + ParseClock(literal, text[(clockStart + 1)..], span) / 1000.0;
    }

    private static string WithoutSeparators(string text) => text.Replace("_", "", StringComparison.Ordinal);

    private static int IntegerRadix(string text) => text.Length >= 2 && text[0] == '0' ? text[1] switch
    {
        'x' or 'X' => 16,
        'o' or 'O' => 8,
        'b' or 'B' => 2,
        _ => 10,
    } : 10;

    /// <summary>The lexer has already checked digits and separators. The value must fit in UDINT.</summary>
    private static bool TryParseBasedInteger(string text, int radix, out long value)
    {
        value = 0;
        foreach (var ch in text.AsSpan(2))
        {
            if (ch == '_') continue;
            var digit = ch is >= '0' and <= '9' ? ch - '0' : (ch | 32) - 'a' + 10;
            if (value > (uint.MaxValue - digit) / radix) return false;
            value = value * radix + digit;
        }
        return true;
    }

    private long ParseBasedInteger(string text, SourceSpan span)
    {
        if (TryParseBasedInteger(text, IntegerRadix(text), out var value)) return value;
        _diagnostics.Error(SyntaxErrors.IntegerOutOfRange, span, text);
        return 0;
    }

    private long? ParseInteger(ITerminalNode node)
    {
        var text = node.GetText();
        if (long.TryParse(WithoutSeparators(text), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        {
            return value;
        }

        _diagnostics.Error(SyntaxErrors.IntegerOutOfRange, Span(node), text);
        return null;
    }

    /// <summary>Time literal value in milliseconds (IEC TIME, 32-bit ms in Mosaic).</summary>
    private long ParseTime(string text, SourceSpan span, long maximum = int.MaxValue)
    {
        long total = 0;
        long previousUnit = long.MaxValue;
        var remaining = text.AsSpan();
        while (!remaining.IsEmpty)
        {
            int numberEnd = 0;
            while (char.IsAsciiDigit(remaining[numberEnd]) || remaining[numberEnd] is '.' or '_') numberEnd++;
            int unitEnd = numberEnd;
            while (unitEnd < remaining.Length && char.IsAsciiLetter(remaining[unitEnd])) unitEnd++;

            long unit = remaining[numberEnd..unitEnd] switch
            {
                "ms" => 1,
                "s" => 1_000,
                "m" or "min" => 60_000,
                "h" => 3_600_000,
                "d" => 86_400_000,
                _ => throw new InvalidOperationException("Unknown time unit"),
            };
            if (unit >= previousUnit)
            {
                _diagnostics.Error(SyntaxErrors.InvalidTimeLiteral, span, text,
                    "units must occur once, in decreasing order");
                return 0;
            }

            var number = remaining[..numberEnd];
            if (number.Contains('_')) number = WithoutSeparators(number.ToString()).AsSpan();
            int point = number.IndexOf('.');
            var whole = point < 0 ? number : number[..point];
            if (!long.TryParse(whole, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                || count > (maximum - total) / unit)
            {
                _diagnostics.Error(SyntaxErrors.TimeOutOfRange, span, text);
                return 0;
            }
            total += count * unit;

            if (point >= 0)
            {
                var fraction = number[(point + 1)..].TrimEnd('0');
                // Even a day (the largest unit) cannot represent a whole number of milliseconds
                // with more than ten significant decimal places. The products below fit in Int64.
                if (fraction.Length > 10)
                {
                    _diagnostics.Error(SyntaxErrors.InvalidTimeLiteral, span, text,
                        "fraction must represent a whole number of milliseconds");
                    return 0;
                }
                long numerator = 0;
                long denominator = 1;
                foreach (char digit in fraction)
                {
                    numerator = numerator * 10 + digit - '0';
                    denominator *= 10;
                }
                long scaled = numerator * unit;
                if (scaled % denominator != 0)
                {
                    _diagnostics.Error(SyntaxErrors.InvalidTimeLiteral, span, text,
                        "fraction must represent a whole number of milliseconds");
                    return 0;
                }
                total += scaled / denominator;
            }

            previousUnit = unit;
            remaining = remaining[unitEnd..];
            if (remaining.StartsWith("_", StringComparison.Ordinal)) remaining = remaining[1..];
        }

        if (total > maximum)
        {
            _diagnostics.Error(SyntaxErrors.TimeOutOfRange, span, text);
            return 0;
        }

        return total;
    }

    private string ParseRawString(string text, SourceSpan span)
    {
        var value = text[3..^3].Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        int firstBreak = value.IndexOf('\n');
        if (firstBreak < 0) return value;

        int lastBreak = value.LastIndexOf('\n');
        var indent = value[(lastBreak + 1)..];
        if (!IsIndentation(value.AsSpan(0, firstBreak)) || !IsIndentation(indent))
        {
            _diagnostics.Error(SyntaxErrors.InvalidRawString, span,
                "multiline delimiters must be on separate lines from the content");
            return string.Empty;
        }
        if (firstBreak == lastBreak) return string.Empty;

        var lines = value[(firstBreak + 1)..lastBreak].Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (IsIndentation(lines[i]))
            {
                lines[i] = string.Empty;
            }
            else if (lines[i].StartsWith(indent, StringComparison.Ordinal))
            {
                lines[i] = lines[i][indent.Length..];
            }
            else
            {
                _diagnostics.Error(SyntaxErrors.InvalidRawString, span,
                    "each nonblank line must start with the closing delimiter's indentation");
                return string.Empty;
            }
        }
        return string.Join('\n', lines);
    }

    private static bool IsIndentation(ReadOnlySpan<char> text)
    {
        return text.IndexOfAnyExcept(' ', '\t') < 0;
    }

    private static string CompactString(string text)
    {
        var result = new StringBuilder(text.Length);
        bool spacePending = false;
        foreach (char c in text)
        {
            if (c is ' ' or '\t' or '\r' or '\n')
            {
                spacePending = result.Length > 0;
                continue;
            }

            if (spacePending) result.Append(' ');
            result.Append(c);
            spacePending = false;
        }
        return result.ToString();
    }

    private static string Unescape(string quoted)
    {
        var sb = new StringBuilder(quoted.Length);
        for (var i = 1; i < quoted.Length - 1; i++)
        {
            var c = quoted[i];
            if (c != '\\')
            {
                sb.Append(c);
                continue;
            }

            var next = quoted[++i];
            sb.Append(next switch
            {
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                _ => next, // \\ and \"
            });
        }

        return sb.ToString();
    }
}
