using System.Collections.Immutable;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using Takt.Syntax.Diagnostics;
using static Takt.Compiler.SemanticErrors;
using B = Takt.Compiler.Symbols.BuiltinTypeSymbol;

namespace Takt.Compiler.Binding;

internal sealed partial class SemanticAnalyzer
{
    private void BindBody(CallableSymbol callable, ComponentTypeSymbol? owner, LookupContext lookup)
    {
        var body = callable switch
        {
            MethodSymbol { Declaration: { } d } => d.Body,
            FunctionSymbol f => f.Declaration.Body,
            _ => null,
        };
        if (body is null) return;

        _ctx = new BodyContext { Lookup = lookup, This = owner, Callable = callable };
        var parameters = new Dictionary<string, Symbol>(StringComparer.Ordinal);
        foreach (var p in callable.Parameters)
        {
            parameters.TryAdd(p.Name, p);
        }

        _ctx.Scopes.Add(parameters);
        var bound = BindBlock(body);
        _ctx.Scopes.Clear();
        callable.Body = bound;

        if (!callable.ReturnsVoid && !callable.ReturnType.IsError && EndReachable(bound))
        {
            Error(NotAllPathsReturn, callable.Location, callable.Name);
        }
    }

    private BoundBlock BindBlock(BlockStatement block)
    {
        _ctx.Scopes.Add(new Dictionary<string, Symbol>(StringComparer.Ordinal));
        var statements = block.Statements.Select(BindStatement).ToImmutableArray();
        _ctx.Scopes.RemoveAt(_ctx.Scopes.Count - 1);
        return new BoundBlock(block, statements);
    }

    /// <summary>An embedded statement gets its own scope.</summary>
    private BoundStatement BindEmbedded(Statement s)
    {
        if (s is BlockStatement b) return BindBlock(b);
        _ctx.Scopes.Add(new Dictionary<string, Symbol>(StringComparer.Ordinal));
        var bound = BindStatement(s);
        _ctx.Scopes.RemoveAt(_ctx.Scopes.Count - 1);
        return bound;
    }

    private BoundStatement BindStatement(Statement s)
    {
        switch (s)
        {
            case BlockStatement b:
                return BindBlock(b);

            case LocalVariableStatement v:
                return BindLocal(v);

            case LocalConstantStatement local:
                BindLocalConstant(local.Definition);
                return new BoundBlock(local, []);

            case LocalAliasStatement local:
                BindLocalAlias(local.Alias);
                return new BoundBlock(local, []);

            case ExpressionStatement { Expression: CallExpression call } e when HasOutDeclarations(call):
            {
                List<BoundLocalDeclaration> locals = [];
                var expression = BindCall(call, isStatement: true, outLocals: locals);
                DeclareOutLocals(locals);
                return WrapOutLocals(locals, new BoundExpressionStatement(e, expression));
            }

            case ExpressionStatement { Expression: AssignmentExpression
                { IsParenthesized: false, Value: AssignmentExpression { IsParenthesized: false } } chain } e:
                return BindChainedAssignment(e, chain);

            case ExpressionStatement e:
                return new BoundExpressionStatement(e, BindExpressionStatement(e.Expression));

            case MultiAssignmentStatement multi:
                return BindMultiAssignment(multi);

            case EmitStatement emit:
                return new BoundExpressionStatement(emit, BindEmit(emit, emit.Event, emit.Arguments));

            case StaticAssertionStatement check:
                BindAssertion(check.Assertion);
                return new BoundBlock(check, []);

            case IfStatement { IsStatic: true } i:
            {
                var selected = BindCompileTimeCondition(i.Condition, StaticIfNotConstant) switch
                {
                    true => i.Then,
                    false => i.Else,
                    null => null,
                };
                return selected is null ? new BoundBlock(i, []) : BindEmbedded(selected);
            }

            case IfStatement i:
            {
                List<BoundLocalDeclaration>? locals = HasConditionOutDeclarations(i.Condition) ? [] : null;
                var cond = BindCondition(i.Condition, locals);
                var constant = cond.ConstantValue as bool?;
                var then = BindBranch(() => BindEmbedded(i.Then), constant);
                var els = i.Else is null ? null : BindBranch(() => BindEmbedded(i.Else), !constant);
                var statement = new BoundIf(i, cond, then, els);
                return WrapOutLocals(locals, statement);
            }

            case SwitchStatement selection:
                return BindSwitch(selection);

            case OnTimingStatement timing:
            {
                var trigger = BindTiming(timing.Trigger, ((NameExpression)timing.Trigger.Target).Name.Text);
                return new BoundIf(timing, trigger, BindBranch(() => BindEmbedded(timing.Body)), null);
            }

            case OnSampleStatement sample:
            {
                var trigger = BindSample(sample.Trigger, ((NameExpression)sample.Trigger.Target).Name.Text);
                return new BoundIf(sample, trigger, BindBranch(() => BindEmbedded(sample.Body)), null);
            }

            case OnRepeatStatement repeated:
            {
                var trigger = BindRepeat(repeated.Trigger);
                if (trigger is BoundRepeat { EventSource: false }) Error(OnRepeatLevel, repeated.Trigger.Span);
                return new BoundIf(repeated, trigger, BindBranch(() => BindEmbedded(repeated.Body)), null);
            }

            case OnceStatement once:
            {
                var owner = StatefulOwner("once", once);
                if (owner is null) return new BoundBlock(once, []);
                int slot = owner.AllocateState(B.Bool);
                return new BoundOnce(once, BindBranch(() => BindBlock(once.Body)), slot);
            }

            case WhileStatement w:
            {
                _ctx.LoopDepth++;
                var cond = BindCondition(w.Condition);
                var body = BindBranch(() => BindEmbedded(w.Body), cond.ConstantValue as bool?);
                _ctx.LoopDepth--;
                return new BoundWhile(w, cond, body);
            }

            case DoWhileStatement w:
            {
                _ctx.LoopDepth++;
                var body = BindEmbedded(w.Body);
                var condition = BindCondition(w.Condition);
                _ctx.LoopDepth--;
                return new BoundDoWhile(w, body, condition);
            }

            case ForStatement f:
                return BindFor(f);

            case ForeachStatement fe:
                return BindForeach(fe);

            case ReturnStatement r:
                return BindReturn(r);

            case BreakStatement br:
                if (_ctx.LoopDepth == 0 && _ctx.SwitchDepth == 0)
                    Error(JumpOutsideTarget, br.Span, "break", "a loop or switch");
                return new BoundBreak(br);

            case ContinueStatement c:
                if (_ctx.LoopDepth == 0) Error(JumpOutsideTarget, c.Span, "continue", "a loop");
                return new BoundContinue(c);

            case NoBreakStatement next:
                Error(NoBreakPlacement, next.Span);
                return new BoundBlock(next, []);

            default:
                throw new InvalidOperationException(s.GetType().Name);
        }
    }

    private BoundSwitch BindSwitch(SwitchStatement selection)
    {
        var selector = BindSwitchSelector(selection.Selector);
        var sections = ImmutableArray.CreateBuilder<BoundSwitchSection>();
        var seenCases = new HashSet<object>();
        var seenDefault = false;
        _ctx.SwitchDepth++;
        for (var i = 0; i < selection.Sections.Length; i++)
        {
            var section = selection.Sections[i];
            var cases = ImmutableArray.CreateBuilder<BoundExpression>();
            var hasDefault = false;
            foreach (var label in section.Labels)
            {
                if (label.Value is null)
                {
                    if (seenDefault) Error(SwitchDuplicateDefault, label.Span);
                    seenDefault = hasDefault = true;
                }
                else if (BindSwitchCase(label.Value, selector.Type, seenCases, label) is { } value)
                {
                    cases.Add(value);
                }
            }

            var bodySyntax = section.Body;
            var fallsToNext = bodySyntax.Statements.LastOrDefault() is NoBreakStatement;
            if (fallsToNext)
            {
                if (i + 1 == selection.Sections.Length) Error(NoBreakPlacement, bodySyntax.Statements[^1].Span);
                bodySyntax = bodySyntax with { Statements = bodySyntax.Statements.RemoveAt(bodySyntax.Statements.Length - 1) };
            }

            var body = BindBranch(() => BindBlock(bodySyntax));
            if (!fallsToNext && EndReachable(body)) Error(SwitchMissingExit, section.Labels[^1].Span);
            sections.Add(new BoundSwitchSection(cases.ToImmutable(), hasDefault, body, fallsToNext));
        }
        _ctx.SwitchDepth--;
        return new BoundSwitch(selection, selector, sections.ToImmutable());
    }

    private void BindAssertion(StaticAssertion assertion)
    {
        if (BindCompileTimeCondition(assertion.Condition, AssertionNotConstant) is false)
        {
            var message = assertion.Message?.Replace("\r", "\\r").Replace("\n", "\\n");
            Error(AssertionFailed, assertion.Span, string.IsNullOrEmpty(message) ? "" : $": {message}");
        }
    }

    private bool? BindCompileTimeCondition(Expression syntax, DiagnosticDescriptor notConstant)
    {
        _ctx.InCompileTimeCondition = true;
        var condition = BindValue(syntax);
        _ctx.InCompileTimeCondition = false;

        if (condition.Type.IsError) return null;
        if (condition.Type == B.Bool && condition.ConstantValue is bool result) return result;
        Error(notConstant, syntax.Span);
        return null;
    }

    /// <summary>Only assignments, updates and calls may be statements (D-009).</summary>
    private BoundExpression BindExpressionStatement(Expression e)
    {
        switch (e)
        {
            case AssignmentExpression a:
                return BindAssignment(a);
            case UpdateExpression u:
                return BindUpdate(u);
            case CallExpression c:
                return BindCall(c, isStatement: true);
            default:
                var bound = BindValue(e);
                Error(InvalidStatement, e.Span);
                return bound;
        }
    }

    private BoundExpression BindCondition(Expression e, List<BoundLocalDeclaration>? outLocals = null)
    {
        var cond = outLocals is null ? BindValue(e) : BindOutCondition(e, outLocals);
        if (!cond.Type.IsError && cond.Type != B.Bool)
        {
            Error(ConditionNotBool, e.Span, cond.Type.DisplayName);
        }

        return cond;
    }

    private static bool HasOutDeclarations(CallExpression call) => call.Arguments.Any(arg => arg.Value is OutVariableDeclaration);

    private static bool HasConditionOutDeclarations(Expression condition) => condition switch
    {
        BinaryExpression { Operator: BinaryOperator.LogicalAnd } and =>
            HasConditionOutDeclarations(and.Left) || HasConditionOutDeclarations(and.Right),
        CallExpression call => HasOutDeclarations(call),
        _ => false,
    };

    /// <summary>
    /// L20: calls that are operands of a chain of <c>&amp;&amp;</c> may declare their <c>out</c> variables. Such a local
    /// is initialized before the <c>if</c> and is visible to the following operands, both branches and the rest of
    /// the enclosing block; a call that the short circuit skips leaves the initial value.
    /// </summary>
    private BoundExpression BindOutCondition(Expression e, List<BoundLocalDeclaration> outLocals)
    {
        switch (e)
        {
            case BinaryExpression { Operator: BinaryOperator.LogicalAnd } and:
            {
                var left = BindOutCondition(and.Left, outLocals);
                var right = BindBranch(() => BindOutCondition(and.Right, outLocals), left.ConstantValue as bool?);
                return BindBinary(and, left, right);
            }

            case CallExpression call when HasOutDeclarations(call):
            {
                List<BoundLocalDeclaration> declared = [];
                var bound = BindCall(call, outLocals: declared);
                DeclareOutLocals(declared);
                outLocals.AddRange(declared);
                return bound;
            }

            default:
                return BindValue(e);
        }
    }

    private void DeclareOutLocals(List<BoundLocalDeclaration>? locals)
    {
        if (locals is null) return;
        // No local is visible to any argument of the call that declares it.
        foreach (var local in locals) DeclareLocal(local.Local, ((OutVariableDeclaration)local.Syntax).Name);
    }

    private static BoundStatement WrapOutLocals(List<BoundLocalDeclaration>? locals, BoundStatement statement) =>
        locals is { Count: > 0 } ? new BoundBlock(statement.Syntax, [.. locals, statement]) : statement;

    private void DeclareLocal(Symbol local, Identifier name)
    {
        CheckTaskName(name);
        if (_ctx.Scopes.Any(scope => scope.ContainsKey(name.Text)))
        {
            Error(LocalRedeclared, name.Span, name.Text);
            return;
        }

        _ctx.Scopes[^1][name.Text] = local;
    }

    private void BindLocalConstant(ConstantDefinition definition)
    {
        var constant = new ConstantSymbol(definition, _ctx.Lookup, _ctx.This);
        ResolveConstantType(constant);
        EvaluateConstant(constant, definition, inLocalScope: true);
        DeclareLocal(constant, definition.Name);
    }

    private BoundStatement BindLocal(LocalVariableStatement v)
    {
        if (!v.IsRef && IsSignalType(v.Type)) return BindSignal(v);

        if (!v.IsRef && UsesInferredType(v.Type)) return BindInferredLocal(v);

        var type = ResolveType(v.Type, _ctx.Lookup);
        var local = new LocalSymbol(v.Name.Text, v.Name.Span, v.IsRef, isReadOnly: false) { Type = type };
        BoundExpression? init = null;
        BoundArrayInitializer? arrayInit = null;
        var element = type is ArrayTypeSymbol at ? at.Element : type;

        if (!type.IsError)
        {
            if (element is ComponentTypeSymbol or IecFbTypeSymbol)
            {
                Error(NotSupported, v.Type.Span, "local instances (instances are static; declare them as members)");
                local.Type = ErrorTypeSymbol.Instance;
            }
            else if (element is InterfaceSymbol && (!v.IsRef || type is ArrayTypeSymbol))
            {
                Error(InterfaceByValue, v.Type.Span, element.DisplayName);
                local.Type = ErrorTypeSymbol.Instance;
            }
            else if (v.IsRef && type is ArrayTypeSymbol)
            {
                Error(NotSupported, v.Type.Span, "local reference arrays");
                local.Type = ErrorTypeSymbol.Instance;
            }
            else if (type is ArrayTypeSymbol { Length: null })
            {
                Error(ArrayLengthRequired, v.Type.Span, v.Name.Text);
                local.Type = ErrorTypeSymbol.Instance;
            }
            else if (type is ArrayTypeSymbol { Element: StructTypeSymbol } && !v.IsRef)
            {
                Error(NotSupported, v.Type.Span, "local arrays of structs (declare them as members)");
                local.Type = ErrorTypeSymbol.Instance;
            }
            else if (element is StructTypeSymbol { Iec.HasInitialValues: true } iec && !v.IsRef)
            {
                Error(NotSupported, v.Type.Span, $"Takt variables of the IEC struct '{iec.Name}', which has initial values");
                local.Type = ErrorTypeSymbol.Instance;
            }
        }

        if (local.Type is ArrayTypeSymbol && _ctx.This is { IsProgram: false } owner && HasAttribute(owner.Attributes, IecExportAttribute))
        {
            Error(XProTargetLimitation, local.Location,
                $"local array '{local.Name}' in a method of [IecExport] type '{owner.FullName}' (ST adapter VAR_TEMP layout)");
        }

        if (v.IsRef)
        {
            if (v.Initializer is ExpressionInitializer ei)
            {
                init = BindReferenceTarget(ei.Expression, local.Type, RefKind.Ref, v.Name.Text, staticContext: false);
            }
            else
            {
                Error(RefLocalInit, v.Name.Span, v.Name.Text);
            }
        }
        else if (v.Initializer is ArrayInitializer && local.Type is ArrayTypeSymbol)
        {
            // Constant elements, exact length - the same rule as for array members; the values become a table (D-036).
            arrayInit = BindDataInitializer(v.Initializer, local.Type, v.Name.Text) as BoundArrayInitializer;
        }
        else if (v.Initializer is not null && !local.Type.IsError)
        {
            init = BindLocalValueInitializer(v.Initializer, local.Type, v.Name.Text);
        }
        else if (v.Initializer is ExpressionInitializer bad)
        {
            BindValue(bad.Expression);
        }

        DeclareLocal(local, v.Name);
        if (v.IsRef && init is not null) _dependencyAliases[local] = (init, false);
        return new BoundLocalDeclaration(v, local, init, arrayInit);
    }

    private bool UsesInferredType(TypeReference syntax) =>
        !syntax.IsArray && syntax.Name.Parts is [{ Text: "var" }]
        && !LookupName("var", _ctx.Lookup).Any(symbol => symbol is TypeSymbol || symbol is TypeAliasSymbol alias && !IsValueAlias(alias));

    private static bool IsLocalValueType(TypeSymbol type) =>
        type.IsValue || type is StructTypeSymbol and not StructTypeSymbol { Iec.HasInitialValues: true };

    private BoundLocalDeclaration BindInferredLocal(LocalVariableStatement declaration)
    {
        BoundExpression? initializer = null;
        var local = new LocalSymbol(declaration.Name.Text, declaration.Name.Span, isRef: false, isReadOnly: false);
        if (declaration.Initializer is ExpressionInitializer expression)
        {
            initializer = BindValue(expression.Expression);
            if (IsLocalValueType(initializer.Type)) local.Type = initializer.Type;
            else if (!initializer.Type.IsError) Error(VarType, expression.Span, initializer.Type.DisplayName);
        }
        else
        {
            Error(VarInitializer, declaration.Initializer?.Span ?? declaration.Type.Span);
        }

        DeclareLocal(local, declaration.Name);
        return new BoundLocalDeclaration(declaration, local, initializer);
    }

    /// <summary>Run-time initializer of a value local; array locals use an inline element list.</summary>
    private BoundExpression? BindLocalValueInitializer(Initializer initializer, TypeSymbol type, string name)
    {
        switch (initializer, type)
        {
            case (ExpressionInitializer ei, { IsValue: true } or StructTypeSymbol):
                return Convert(BindValue(ei.Expression), type, ei.Expression);
            case (ObjectInitializer oi, StructTypeSymbol):
                foreach (var attribute in oi.Attributes)
                    Error(AttributeTarget, attribute.Name.Span, attribute.Name.FullName, "a local initializer");
                Error(NotSupported, oi.Span, "an initializer { … } of a local struct (assign its fields)");
                return null;
            case (ObjectInitializer oi, _):
                Error(ObjectInitOnNonComponent, oi.Span, type.DisplayName);
                return null;
            default:
                Error(CannotConvert, initializer.Span, "initializer", type.DisplayName);
                return null;
        }
    }

    private BoundStatement BindFor(ForStatement f)
    {
        _ctx.Scopes.Add(new Dictionary<string, Symbol>(StringComparer.Ordinal));
        var inits = ImmutableArray.CreateBuilder<BoundStatement>();
        foreach (var declaration in f.Declarations)
        {
            if (!declaration.IsRef && IsSignalType(declaration.Type))
            {
                Error(SignalUsage, declaration.Type.Span, "it cannot be declared in the header of 'for'");
            }
            inits.Add(BindLocal(declaration));
        }

        foreach (var e in f.InitExpressions)
        {
            inits.Add(new BoundExpressionStatement(e, BindExpressionStatement(e)));
        }

        _ctx.LoopDepth++;
        var cond = f.Condition is null ? null : BindCondition(f.Condition);
        var iterators = BindBranch(() => f.Iterators.Select(BindExpressionStatement).ToImmutableArray(),
            cond?.ConstantValue is false ? false : null);
        var body = BindBranch(() => BindEmbedded(f.Body), cond is null ? true : cond.ConstantValue as bool?);
        _ctx.LoopDepth--;
        _ctx.Scopes.RemoveAt(_ctx.Scopes.Count - 1);
        return new BoundFor(f, inits.ToImmutable(), cond, iterators, body);
    }

    private BoundStatement BindForeach(ForeachStatement fe)
    {
        var collection = BindValue(fe.Collection);
        var declared = ResolveType(fe.Type, _ctx.Lookup);
        var variable = new LocalSymbol(fe.Name.Text, fe.Name.Span, fe.IsRef, isReadOnly: true)
        {
            Type = declared,
            IsReadOnlyReference = fe.IsRef && WhyNotWritable(collection) is not null,
        };

        if (collection.Type is ArrayTypeSymbol at)
        {
            var referenceArray = collection is BoundVariableAccess { Variable.RefKind: not RefKind.None };
            if (referenceArray && !fe.IsRef)
            {
                Error(ForeachMismatch, fe.Type.Span, $"'{DescribeExpr(fe.Collection)}' is a reference array; iterate it with 'foreach (ref {at.Element.DisplayName} {fe.Name.Text} in …)'");
            }
            else if (!referenceArray && fe.IsRef)
            {
                Error(ForeachMismatch, fe.Type.Span, $"'ref' iteration requires a reference array; '{DescribeExpr(fe.Collection)}' holds values");
            }

            if (!declared.IsError && !declared.IsSameType(at.Element))
            {
                Error(ForeachMismatch, fe.Type.Span, $"iteration variable type '{declared.DisplayName}' does not match element type '{at.Element.DisplayName}'");
            }
        }
        else if (!collection.Type.IsError)
        {
            Error(ForeachMismatch, fe.Collection.Span, $"foreach requires an array, '{DescribeExpr(fe.Collection)}' is '{collection.Type.DisplayName}'");
        }

        _ctx.Scopes.Add(new Dictionary<string, Symbol>(StringComparer.Ordinal));
        DeclareLocal(variable, fe.Name);
        _dependencyAliases[variable] = (collection, true);
        _ctx.LoopDepth++;
        var body = BindBranch(() => BindEmbedded(fe.Body));
        _ctx.LoopDepth--;
        _ctx.Scopes.RemoveAt(_ctx.Scopes.Count - 1);
        return new BoundForeach(fe, variable, collection, body);
    }

    private BoundStatement BindReturn(ReturnStatement r)
    {
        var callable = _ctx.Callable!;
        if (r.Value is null)
        {
            if (!callable.ReturnsVoid && !callable.ReturnType.IsError)
            {
                Error(ReturnMismatch, r.Span, $"'{callable.Name}' must return a value of type '{callable.ReturnType.DisplayName}'");
            }

            return new BoundReturn(r, null);
        }

        var value = BindValue(r.Value);
        if (callable.ReturnsVoid)
        {
            Error(ReturnMismatch, r.Value.Span, $"'{callable.Name}' returns void; a return value is not allowed");
            return new BoundReturn(r, value);
        }

        return new BoundReturn(r, Convert(value, callable.ReturnType, r.Value));
    }

    // --- Flow analysis --------------------------------------------------------------------------

    [Flags]
    private enum FlowExit { None = 0, FallThrough = 1, Break = 2, Continue = 4 }

    internal static bool EndReachable(BoundStatement statement) => (GetExits(statement) & FlowExit.FallThrough) != 0;

    internal static bool CanContinueLoop(BoundStatement body) =>
        (GetExits(body) & (FlowExit.FallThrough | FlowExit.Continue)) != 0;

    private static FlowExit GetExits(BoundStatement? statement) => statement switch
    {
        BoundReturn => FlowExit.None,
        BoundBreak => FlowExit.Break,
        BoundContinue => FlowExit.Continue,
        BoundBlock block => GetBlockExits(block),
        BoundIf { Condition.ConstantValue: true } branch => GetExits(branch.Then),
        BoundIf { Condition.ConstantValue: false } branch => GetExits(branch.Else),
        BoundIf branch => GetExits(branch.Then) | GetExits(branch.Else),
        BoundOnce once => FlowExit.FallThrough | GetExits(once.Body),
        BoundWhile w => GetLoopExits(w.Body, w.Condition.ConstantValue is true),
        BoundFor f => GetLoopExits(f.Body, f.Condition is null || f.Condition.ConstantValue is true),
        BoundDoWhile w => GetLoopExits(w.Body, w.Condition.ConstantValue is true, testAfterBody: true),
        BoundForeach { Collection.Type: ArrayTypeSymbol { Length: > 0 } } loop =>
            GetLoopExits(loop.Body, alwaysRepeats: false, testAfterBody: true),
        BoundSwitch selection => GetSwitchExits(selection),
        _ => FlowExit.FallThrough,
    };

    private static FlowExit GetLoopExits(BoundStatement body, bool alwaysRepeats, bool testAfterBody = false)
    {
        if (!testAfterBody && !alwaysRepeats) return FlowExit.FallThrough;

        var exits = GetExits(body);
        var leaves = (exits & FlowExit.Break) != 0
            || (!alwaysRepeats && (exits & (FlowExit.FallThrough | FlowExit.Continue)) != 0);
        return leaves ? FlowExit.FallThrough : FlowExit.None;
    }

    private static FlowExit GetBlockExits(BoundBlock block)
    {
        var exits = FlowExit.FallThrough;
        foreach (var statement in block.Statements)
        {
            if ((exits & FlowExit.FallThrough) == 0) break;
            exits = (exits & ~FlowExit.FallThrough) | GetExits(statement);
        }

        return exits;
    }

    private static FlowExit GetSwitchExits(BoundSwitch selection)
    {
        var constant = selection.Selector.ConstantValue;
        FlowExit? matched = null;
        FlowExit? fallback = null;
        var possible = FlowExit.None;
        var following = FlowExit.FallThrough;
        var caseCount = 0;
        for (var i = selection.Sections.Length - 1; i >= 0; i--)
        {
            var section = selection.Sections[i];
            var exits = GetExits(section.Body);
            var completed = exits & FlowExit.Continue;
            if ((exits & FlowExit.Break) != 0) completed |= FlowExit.FallThrough;
            if ((exits & FlowExit.FallThrough) != 0)
                completed |= section.FallsToNext ? following : FlowExit.FallThrough;

            following = completed;
            possible |= completed;
            if (section.HasDefault) fallback = completed;
            if (constant is not null && section.Cases.Any(c => Equals(c.ConstantValue, constant))) matched = completed;
            caseCount += section.Cases.Length;
        }

        if (constant is not null) return matched ?? fallback ?? FlowExit.FallThrough;
        var exhaustive = fallback.HasValue || selection.Selector.Type == B.Bool && caseCount == 2;
        return exhaustive ? possible : possible | FlowExit.FallThrough;
    }
}
