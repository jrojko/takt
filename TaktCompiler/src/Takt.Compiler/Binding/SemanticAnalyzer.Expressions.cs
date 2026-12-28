using System.Collections.Immutable;
using System.Globalization;
using Takt.Compiler.Analysis;
using Takt.Compiler.Builtins;
using Takt.Compiler.Iec;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using Takt.Syntax.Text;
using static Takt.Compiler.SemanticErrors;
using B = Takt.Compiler.Symbols.BuiltinTypeSymbol;

namespace Takt.Compiler.Binding;

internal sealed partial class SemanticAnalyzer
{
    /// <summary>State of the body or initializer currently being bound.</summary>
    private sealed class BodyContext
    {
        public required LookupContext Lookup { get; init; }
        public ComponentTypeSymbol? This { get; init; }
        /// <summary>D-114: the struct in whose declaration the expression stands; nameof, sizeof and countof see its fields.</summary>
        public StructTypeSymbol? Struct { get; init; }
        public bool InIntrospection { get; set; }
        public CallableSymbol? Callable { get; init; }
        public EnumTypeSymbol? EnumInitializer { get; init; }
        /// <summary>Field whose initializer is bound (declaration-order checks), or null.</summary>
        public FieldSymbol? InitField { get; init; }
        /// <summary>Reference member of the root program whose initializer is bound (A15), or null.</summary>
        public PortSymbol? InitPort { get; init; }
        public List<Dictionary<string, Symbol>> Scopes { get; } = [];
        public int LoopDepth { get; set; }
        public int SwitchDepth { get; set; }
        public bool InCompileTimeCondition { get; set; }
        public bool OmittingCallArguments { get; set; }
        public bool ConditionalExecution { get; set; }
        public bool UnreachableExecution { get; set; }
        public AggregateProjection? Projection { get; set; }
        /// <summary>Depth of operands of reactive expressions around the expression being bound.</summary>
        public int ReactiveOperandDepth { get; set; }
        /// <summary>State flags and counters in allocation order; an activation clears those of its operand.</summary>
        public List<int> ResetSlots { get; } = [];
    }

    private sealed class AggregateProjection(string name)
    {
        public string Name { get; } = name;
        public BoundExpression? Collection { get; set; }
        public LocalSymbol? Element { get; set; }
        public List<BoundCall> Calls { get; } = [];
    }

    private BodyContext _ctx = null!;

    // --- Name resolution results ----------------------------------------------------------------

    private abstract record Resolved;
    private sealed record RExpr(BoundExpression Expr) : Resolved;
    private sealed record RContainer(Symbol Container) : Resolved;
    private sealed record RCallable(Symbol Callee, BoundExpression? Receiver) : Resolved;
    private sealed record RArrayMethod(MethodSymbol Method, BoundExpression Collection) : Resolved;
    private sealed record RFlagTest(EnumTypeSymbol Type, BoundExpression Receiver, bool All) : Resolved;
    private sealed record RFlagUpdate(EnumTypeSymbol Type, BoundExpression Receiver, string Name) : Resolved;
    private sealed record RStringMethod(BoundExpression Receiver, BuiltinMember Member) : Resolved;
    private sealed record RProjectedMethod(MethodSymbol Method, BoundVariableAccess Receiver) : Resolved;
    private sealed record RType(TypeSymbol Type) : Resolved;
    private sealed record RConstant(ConstantSymbol Symbol) : Resolved;
    private sealed record RError : Resolved;

    private Resolved Resolve(Expression e) => e switch
    {
        NameExpression n => ResolveName(n),
        MemberAccessExpression m => ResolveMember(m),
        _ => new RExpr(BindCore(e)),
    };

    private Resolved ResolveName(NameExpression n, bool allowBuiltinType = false)
    {
        if (_c.Options.IncludeEditorSymbols && n.Name.Text == Compilation.EditorProbeName)
            CollectEditorScopeSymbols(_ctx.Lookup);
        if (IsTasksNamespace(n))
        {
            Error(TaskUse, n.Span, "'Tasks' must be qualified with a native task and one of its members");
            return new RError();
        }

        var name = n.Name.Text;
        for (var i = _ctx.Scopes.Count - 1; i >= 0; i--)
        {
            if (_ctx.Scopes[i].TryGetValue(name, out var local))
            {
                return FromSymbol(local, n, null);
            }
        }

        if (_ctx.This is { } component)
        {
            // only nameof, sizeof and countof look ahead: a plain name still means what it did before the member is declared
            var member = component.LookupMember(name);
            if (_ctx.InIntrospection && !TryFindMember(component, name, n.Span, aliases: true, out member)) return new RError();
            if (member is not null) return FromSymbol(member, n, null);
        }

        if (_ctx is { InIntrospection: true, Struct: { } data })
        {
            if (!TryFindField(data, name, n.Span, out var field)) return new RError();
            if (field is not null) return FromSymbol(field, n, null);
        }

        if (_ctx.This?.Aliases.GetValueOrDefault(name) is { } memberAlias)
        {
            return FromSymbol(memberAlias, n, null);
        }

        if (_ctx.EnumInitializer is { } enumType && enumType.TryGetMemberOrdinal(name, out var ordinal))
        {
            return ResolveEnumMember(enumType, ordinal, n, enumType.Underlying);
        }

        var candidates = LookupName(name, _ctx.Lookup);
        if (candidates.Count == 0)
        {
            if (allowBuiltinType && B.ByName.TryGetValue(name, out var builtin))
                return new RType(builtin);
            Error(NameNotFound, n.Span, name);
            return new RError();
        }

        if (candidates.Count > 1)
        {
            Error(Ambiguous, n.Span, name, DescribeCandidates(candidates));
            return new RError();
        }

        return FromSymbol(candidates[0], n, null);
    }

    private Resolved FromSymbol(Symbol symbol, Node syntax, BoundExpression? receiver)
    {
        if (_c.Options.IncludeEditorSymbols)
        {
            var span = syntax switch
            {
                NameExpression name => name.Name.Span,
                MemberAccessExpression member => member.Member.Span,
                _ => SourceSpan.None,
            };
            if (span != SourceSpan.None) _c.EditorSymbolUses.Add(new EditorSymbolUse(span, symbol));
        }
        switch (symbol)
        {
            case ConstantSymbol constant:
                return new RConstant(constant);
            case TypeAliasSymbol alias when IsValueAlias(alias):
                return ResolveValueAlias(alias);
            case TypeAliasSymbol alias:
                var type = ResolveTypeAlias(alias, syntax.Span);
                return type.IsError ? new RError() : new RType(type);
            case VariableSymbol v:
                if (v is IecVariableSymbol iv && iv.Type.IsError)
                {
                    Error(IecTypeNotSupported, syntax.Span, iv.Variable.Name, iv.Variable.Type);
                }

                if (v is GlobalSymbol global && !EnsureGlobalType(global, syntax.Span)) return new RError();

                return new RExpr(new BoundVariableAccess(syntax, receiver, v));
            case PropertySymbol property:
                return new RExpr(new BoundPropertyAccess(syntax, receiver, property));
            case EventSymbol evt:
                Error(EventUse, syntax.Span, $"event '{evt.Name}' can only be raised with 'emit' by its declaring component");
                return new RError();
            case CallableSymbol or IecFunctionSymbol:
                return new RCallable(symbol, receiver);
            case NamespaceSymbol or IecContainerSymbol:
                return new RContainer(symbol);
            case TypeSymbol t:
                return new RType(t);
            default:
                return new RError();
        }
    }

    private Resolved ResolveMember(MemberAccessExpression m, bool allowArrayMethod = false) =>
        IsTasksNamespace(m.Target) ? ResolveTaskMember(m, null)
        : m.Target is MemberAccessExpression task && IsTasksNamespace(task.Target) ? ResolveTaskMember(m, task)
        : IsCycleNamespace(m.Target)
            ? new RExpr(BindCycleMember(m))
            : IsJsonNamespace(m.Target) && BindJsonStatus(m) is { } status
                ? new RExpr(status)
                : ResolveMember(m, m.Target is NameExpression name ? ResolveName(name, allowBuiltinType: true) : Resolve(m.Target),
                    allowArrayMethod);

    private Resolved ResolveMember(MemberAccessExpression m, Resolved target, bool allowArrayMethod = false)
    {
        var name = m.Member.Text;
        if (target is RConstant constantTarget)
        {
            target = new RExpr(BindConstantValue(m.Target, constantTarget.Symbol));
        }
        if (target is RExpr { Expr: BoundPropertyAccess accessor })
        {
            target = new RExpr(ReadProperty(accessor));
        }
        if (name == Compilation.EditorProbeName)
        {
            RecordEditorProbe(target);
            if (_c.Options.IncludeEditorSymbols) CollectEditorProbeSymbols(target);
        }
        switch (target)
        {
            case RError:
                return target;

            case RContainer { Container: NamespaceSymbol ns }:
            {
                var s = ns.Lookup(name);
                if (s is null)
                {
                    Error(MemberNotFound, m.Member.Span, ns.FullName, name);
                    return new RError();
                }

                return FromSymbol(s, m, null);
            }

            case RContainer { Container: IecContainerSymbol c }:
            {
                var found = c.Lookup(name);
                if (found.Count == 0)
                {
                    Error(MemberNotFound, m.Member.Span, c.FullName, name);
                    return new RError();
                }

                if (found.Count > 1)
                {
                    Error(Ambiguous, m.Member.Span, name, DescribeCandidates(found));
                    return new RError();
                }

                return FromSymbol(found[0], m, null);
            }

            case RType { Type: EnumTypeSymbol et }:
                if (et.TryGetMemberOrdinal(name, out var ordinal))
                {
                    return ResolveEnumMember(et, ordinal, m, et);
                }

                Error(MemberNotFound, m.Member.Span, et.FullName, name);
                return new RError();

            case RType { Type: ComponentTypeSymbol ct } when ct.LookupMember(name) is ConstantSymbol constant:
                RecordEditorSymbolUse(m.Member.Span, constant);
                return new RConstant(constant);

            case RType { Type: B or NominalScalarTypeSymbol } t:
                if (BuiltinMembers.Find(t.Type, name, isStatic: true) is { } constantMember && constantMember.IsAvailable(t.Type)
                    && BindScalarTypeProperty(m, t.Type, constantMember.Id) is { } scalarProperty)
                {
                    RecordBuiltinUse(m, constantMember, t.Type);
                    return new RExpr(scalarProperty);
                }
                Error(MemberNotFound, m.Member.Span, t.Type.DisplayName, name);
                return new RError();

            case RType t:
                Error(WrongSymbolKind, m.Target.Span, t.Type.DisplayName, t.Type.KindName, "value (only constants are static members)");
                return new RError();

            case RCallable c:
                Error(WrongSymbolKind, m.Target.Span, c.Callee.Name, c.Callee.KindName, "value");
                return new RError();

            case RExpr { Expr: var expr }:
                if (expr is BoundVariableAccess { Variable: LocalSymbol { Signal: { } snapshot } })
                {
                    return BindSignalMember(m, snapshot);
                }
                if (BindBuiltinMember(m, expr, allowArrayMethod) is { } builtinMember) return builtinMember;
                switch (expr.Type)
                {
                    case { IsError: true }:
                        return new RError();
                    case ComponentTypeSymbol ct:
                        if (!TryFindMember(ct, name, m.Member.Span, aliases: false, out var found)) return new RError();
                        if (found is { } member)
                        {
                            if (member is ConstantSymbol constant)
                            {
                                Error(ConstantNeedsType, m.Member.Span, constant.Name, ct.FullName);
                                return new RError();
                            }
                            return FromSymbol(member, m, expr);
                        }

                        break;
                    case InterfaceSymbol i:
                        if (i.LookupMethod(name) is { } method)
                        {
                            RecordEditorSymbolUse(m.Member.Span, method);
                            return new RCallable(method, expr);
                        }

                        if (i.LookupEvent(name) is { } contractEvent)
                        {
                            return FromSymbol(contractEvent, m, expr);
                        }

                        break;
                    case StructTypeSymbol st:
                        if (!TryFindField(st, name, m.Member.Span, out var declaredField)) return new RError();
                        if (declaredField is { } structField)
                        {
                            RecordEditorSymbolUse(m.Member.Span, structField);
                            if (structField.Type.IsError && st.Iec is { } iecStruct)
                            {
                                var declared = iecStruct.Members.First(x => IecNameComparer.Instance.Equals(x.Name, structField.Name));
                                Error(IecTypeNotSupported, m.Member.Span, $"{st.Name}.{structField.Name}",
                                    declared.Length is { } n ? $"ARRAY[{declared.Lower}..{declared.Lower + n - 1}] OF {declared.Type}" : declared.Type);
                            }

                            return new RExpr(new BoundVariableAccess(m, expr, structField));
                        }

                        break;
                    case IecFbTypeSymbol fb:
                        if (fb.LookupMember(name) is { } fbMember)
                        {
                            RecordEditorSymbolUse(m.Member.Span, fbMember);
                            if (fbMember.Type.IsError)
                            {
                                Error(IecTypeNotSupported, m.Member.Span, $"{fb.Name}.{fbMember.Name}", fbMember.Parameter.Type);
                            }
                            else if (fbMember.Parameter.Direction == IecParameterDirection.InOut)
                            {
                                // D-071: the instance holds only the address handed over by the call, never a value to read or write
                                Error(FbCallArguments, m.Member.Span, $"'{fb.Name}.{fbMember.Name}' is a VAR_IN_OUT: it is bound in the call ({fbMember.Name}: ref variable), not read or assigned");
                            }

                            return new RExpr(new BoundVariableAccess(m, expr, fbMember));
                        }

                        break;
                    case ArrayTypeSymbol array when _ctx.Projection is { } projection:
                        return ResolveProjectedMember(m, expr, array, projection, allowArrayMethod);
                    case ArrayTypeSymbol array when allowArrayMethod:
                        if (FindArrayElementMethod(array, name) is { } methodOnElement)
                        {
                            return new RArrayMethod(methodOnElement, expr);
                        }
                        break;
                }

                Error(MemberNotFound, m.Member.Span, expr.Type.DisplayName, name);
                return new RError();
        }

        return new RError();
    }

    private Resolved ResolveEnumMember(EnumTypeSymbol enumeration, int ordinal, Expression syntax, TypeSymbol type)
    {
        if (_c.Options.IncludeEditorSymbols && ordinal >= 0 && ordinal < enumeration.Members.Count)
        {
            var entry = enumeration.Members[ordinal];
            var location = enumeration.Declaration.Items.FirstOrDefault(m => m.Name.Text == entry.Name)?.Name.Span ?? SourceSpan.None;
            var span = syntax switch
            {
                NameExpression name => name.Name.Span,
                MemberAccessExpression member => member.Member.Span,
                _ => SourceSpan.None,
            };
            RecordEditorSymbolUse(span, new EditorSyntheticSymbol(entry.Name, "enum member", location));
        }
        return EvaluateEnumMember(enumeration, ordinal, syntax) is long value
            ? new RExpr(new BoundLiteral(syntax, type, value))
            : new RError();
    }

    private static BoundLiteral? BindScalarTypeProperty(MemberAccessExpression syntax, TypeSymbol type, BuiltinMemberId member)
    {
        var representation = type.Representation!;
        if (representation.IsIntegral)
        {
            var (min, max) = representation.IntegerRange;
            return member switch
            {
                BuiltinMemberId.MinValue => new BoundLiteral(syntax, type, min),
                BuiltinMemberId.MaxValue => new BoundLiteral(syntax, type, max),
                BuiltinMemberId.BitCount => new BoundLiteral(syntax, B.Int, 8L * representation.Size),
                _ => null,
            };
        }

        if (!representation.IsReal) return null;
        double maxFinite = representation == B.Float ? float.MaxValue : double.MaxValue;
        double? value = member switch
        {
            BuiltinMemberId.MinValue => -maxFinite,
            BuiltinMemberId.MaxValue => maxFinite,
            BuiltinMemberId.NaN => double.NaN,
            BuiltinMemberId.PositiveInfinity => double.PositiveInfinity,
            BuiltinMemberId.NegativeInfinity => double.NegativeInfinity,
            _ => null,
        };
        return value is double real ? new BoundLiteral(syntax, type, real) : null;
    }

    private static BoundExpression BindRealProperty(MemberAccessExpression syntax, BoundExpression receiver, BuiltinMemberId member)
    {
        var test = member switch
        {
            BuiltinMemberId.IsNaN => RealPredicate.IsNaN,
            BuiltinMemberId.IsFinite => RealPredicate.IsFinite,
            BuiltinMemberId.IsInfinity => RealPredicate.IsInfinity,
            _ => throw new InvalidOperationException(),
        };

        bool? constant = receiver.ConstantValue is double value ? test switch
        {
            RealPredicate.IsNaN => double.IsNaN(value),
            RealPredicate.IsFinite => double.IsFinite(value),
            RealPredicate.IsInfinity => double.IsInfinity(value),
            _ => throw new InvalidOperationException(),
        } : null;
        return new BoundRealPredicate(syntax, receiver, test, constant);
    }

    private static BoundExpression? BindStringProperty(MemberAccessExpression syntax, BoundExpression receiver,
        BuiltinMemberId member)
    {
        var typeCapacity = receiver.Type is StringTypeSymbol type ? type.Capacity : StringTypeSymbol.DefaultCapacity;
        var capacity = new BoundLiteral(syntax, B.Int, (long)typeCapacity);
        if (member == BuiltinMemberId.StringCapacity) return capacity;
        if (member == BuiltinMemberId.StringTruncated)
            return ByteString.LengthOf(receiver.ConstantValue) is not null ? new BoundLiteral(syntax, B.Bool, false)
                : new BoundStringCall(syntax, B.Bool, "TRUNCATED", [receiver]);

        long? length = ByteString.LengthOf(receiver.ConstantValue);
        BoundExpression size = length is long n ? new BoundLiteral(syntax, B.Int, n)
            : new BoundStringCall(syntax, B.Int, "LEN", [receiver]);
        return member switch
        {
            BuiltinMemberId.StringLength => size,
            BuiltinMemberId.StringFreeSpace => new BoundBinary(syntax, B.Int, BinaryOperator.Subtract, capacity, size, typeCapacity - length),
            BuiltinMemberId.StringIsEmpty => new BoundBinary(syntax, B.Bool, BinaryOperator.Equal, size, new BoundLiteral(syntax, B.Int, 0L),
                length.HasValue ? length == 0 : null),
            BuiltinMemberId.StringIsFull => new BoundBinary(syntax, B.Bool, BinaryOperator.Equal, size, capacity,
                length.HasValue ? length == typeCapacity : null),
            _ => null,
        };
    }

    private BoundExpression? BindTimeProperty(MemberAccessExpression syntax, BoundExpression receiver, B type, BuiltinMemberId member)
    {
        switch (type.Kind, member)
        {
            case (BuiltinKind.DateAndTime, BuiltinMemberId.Date):
                return BindExplicitScalarConversion(syntax, receiver, B.Date);
            case (BuiltinKind.DateAndTime, BuiltinMemberId.TimeOfDay):
                return BindExplicitScalarConversion(syntax, receiver, B.TimeOfDay);
            case (BuiltinKind.Date or BuiltinKind.DateAndTime, BuiltinMemberId.DayOfWeek):
            {
                long? weekday = null;
                if (receiver.ConstantValue is double seconds)
                {
                    var day = (long)Math.Floor(seconds / TypeRules.SecondsPerDay) + TypeRules.EpochMondayOffset;
                    weekday = (day % 7 + 7) % 7 + 1;
                }
                return new BoundDayOfWeek(syntax, receiver, weekday);
            }
            case (BuiltinKind.Date or BuiltinKind.DateAndTime,
                BuiltinMemberId.Year or BuiltinMemberId.Month or BuiltinMemberId.Day):
            {
                var part = member switch
                {
                    BuiltinMemberId.Year => CalendarPart.Year,
                    BuiltinMemberId.Month => CalendarPart.Month,
                    _ => CalendarPart.Day,
                };
                long? value = receiver.ConstantValue is double at
                    ? TypeRules.CalendarPartOfDay((long)Math.Floor(at / TypeRules.SecondsPerDay), part)
                    : null;
                return new BoundCalendarPart(syntax, receiver, part, value);
            }
            case (BuiltinKind.DateAndTime or BuiltinKind.TimeOfDay, BuiltinMemberId.Hour):
                return BindClockPart(syntax, receiver, 3_600_000);
            case (BuiltinKind.DateAndTime or BuiltinKind.TimeOfDay, BuiltinMemberId.Minute):
                return BindClockPart(syntax, receiver, 60_000, 60);
            case (BuiltinKind.DateAndTime or BuiltinKind.TimeOfDay, BuiltinMemberId.Second):
                return BindClockPart(syntax, receiver, 1_000, 60);
            case (BuiltinKind.DateAndTime or BuiltinKind.TimeOfDay, BuiltinMemberId.Millisecond):
                return BindClockPart(syntax, receiver, 1, 1_000);
            case (BuiltinKind.Time, BuiltinMemberId.TotalMilliseconds):
                return BindExplicitScalarConversion(syntax, receiver, B.Int);
            case (BuiltinKind.Time, BuiltinMemberId.TotalSeconds):
                return BindTimeTotal(syntax, receiver, 1_000.0);
            case (BuiltinKind.Time, BuiltinMemberId.TotalMinutes):
                return BindTimeTotal(syntax, receiver, 60_000.0);
            case (BuiltinKind.Time, BuiltinMemberId.TotalHours):
                return BindTimeTotal(syntax, receiver, 3_600_000.0);
            case (BuiltinKind.Time, BuiltinMemberId.TotalDays):
                return BindTimeTotal(syntax, receiver, 86_400_000.0);
            default:
                return null;
        }
    }

    private BoundExpression BindTimeTotal(Node syntax, BoundExpression receiver, double millisecondsPerUnit)
    {
        var milliseconds = BindExplicitScalarConversion(syntax, receiver, B.Int);
        var numerator = BindExplicitScalarConversion(syntax, milliseconds, B.Double);
        var divisor = new BoundLiteral(syntax, B.Double, millisecondsPerUnit);
        var constant = FoldBinary(syntax, BinaryOperator.Divide, numerator.ConstantValue, millisecondsPerUnit, B.Double, wide: true);
        return new BoundBinary(syntax, B.Double, BinaryOperator.Divide, numerator, divisor, constant);
    }

    private BoundExpression BindClockPart(MemberAccessExpression syntax, BoundExpression receiver, long unit, long? modulus = null)
    {
        var clock = receiver.Type == B.DateAndTime
            ? BindExplicitScalarConversion(syntax, receiver, B.TimeOfDay)
            : receiver;
        var part = BindExplicitScalarConversion(syntax, clock, B.Int);
        if (unit > 1) part = Arithmetic(BinaryOperator.Divide, part, unit);
        return modulus is { } count ? Arithmetic(BinaryOperator.Remainder, part, count) : part;

        BoundBinary Arithmetic(BinaryOperator op, BoundExpression value, long operand) =>
            new(syntax, B.Int, op, value, new BoundLiteral(syntax, B.Int, operand),
                FoldBinary(syntax, op, value.ConstantValue, operand, B.Int));
    }

    // --- Values -------------------------------------------------------------------------------

    /// <summary>Binds an expression whose value is used.</summary>
    private BoundExpression BindValue(Expression e) => BindValue(e, propertyTarget: false);

    private BoundExpression BindValue(Expression e, bool propertyTarget, bool allowConstantArray = false)
    {
        switch (Resolve(e))
        {
            case RConstant constant:
                return BindConstantValue(e, constant.Symbol, allowConstantArray);
            case RExpr { Expr: BoundPropertyAccess property } when !propertyTarget:
                return ReadProperty(property);
            case RExpr { Expr: var expr }:
                if (expr.Type == B.Void)
                {
                    Error(VoidValue, e.Span, "the call");
                    return new BoundError(e);
                }

                if (InputSource(expr) is { } input && expr.Type is not ArrayTypeSymbol)
                    RecordEdge(input, e, expr);
                else if (expr is BoundVariableAccess { Variable: LocalSymbol local }
                    && _dependencyAliases.TryGetValue(local, out var alias) && alias.Elements && InputSource(alias.Target) is { } arrayInput)
                    RecordEdge(arrayInput, e, alias.Target, elements: true);
                return expr;
            case RContainer c:
                Error(WrongSymbolKind, e.Span, c.Container.Name, c.Container.KindName, "value");
                return new BoundError(e);
            case RType t:
                Error(WrongSymbolKind, e.Span, t.Type.DisplayName, t.Type.KindName, "value");
                return new BoundError(e);
            case RCallable c:
                Error(WrongSymbolKind, e.Span, c.Callee.Name, c.Callee.KindName, "value; call it with ()");
                return new BoundError(e);
            default:
                return new BoundError(e);
        }
    }

    private BoundExpression ReadProperty(BoundPropertyAccess access)
    {
        if (access.Property.Getter is not { } getter) return new BoundError(access.Syntax);
        RecordEdge(getter, access.Syntax, access.Receiver);
        return new BoundCall(access.Syntax, access.Type, access.Receiver, getter, []);
    }

    private BoundExpression BindConstantValue(Expression syntax, ConstantSymbol constant, bool allowConstantArray = false)
    {
        EvaluateConstant(constant, syntax);
        if (constant.Type is ArrayTypeSymbol constantArray)
        {
            if (allowConstantArray) return constant.Value is null ? new BoundError(syntax) : new BoundConstantArray(syntax, constantArray, constant);
            if (constant.Value is not null) Error(ConstArrayUse, syntax.Span, constant.Name,
                "it can only be read element by element; no assignment, 'ref', VAR_IN_OUT or copy");
            return new BoundError(syntax);
        }

        return constant.Value is { } value
            ? new BoundLiteral(syntax, constant.Type, value)
            : new BoundError(syntax);
    }

    private BoundExpression BindCore(Expression e) => e switch
    {
        LiteralExpression l => BindLiteral(l),
        InterpolatedStringExpression i => BindInterpolation(i),
        UnaryExpression u => BindUnary(u),
        CastExpression cast => BindCast(cast),
        UpdateExpression u => BindUpdate(u),
        BinaryExpression b => BindBinary(b),
        ComparisonChainExpression c => BindComparisonChain(c),
        RangeMembershipExpression r => BindRangeMembership(r),
        ListMembershipExpression l => BindListMembership(l),
        ArrayMembershipExpression a => BindArrayMembership(a),
        ImplementsExpression test => BindImplements(test),
        AssignmentExpression a => BindNestedAssignment(a),
        IndexExpression i => BindIndex(i),
        BitRangeExpression r => BindBitRange(r),
        ConditionalExpression c => BindConditional(c),
        SwitchExpression selection => BindSwitchExpression(selection),
        EmitExpression emit => BindEmit(emit, emit.Event, emit.Arguments),
        CallExpression c => BindCall(c),
        ReactiveExpression r => BindReactive(r),
        ThenExpression t => BindThen(t),
        OutVariableDeclaration o => RejectOutDeclaration(o),
        JsonMappingExpression mapping => RejectJsonMapping(mapping),
        _ => throw new InvalidOperationException(e.GetType().Name),
    };

    private BoundExpression RejectJsonMapping(JsonMappingExpression mapping)
    {
        Error(JsonMapping, mapping.Span, "{ \"key\": out target } is allowed only as the second argument of json.parse");
        return new BoundError(mapping);
    }

    private BoundExpression BindNestedAssignment(AssignmentExpression a)
    {
        Error(AssignmentInExpression, a.Span);
        return BindAssignment(a);
    }

    private BoundExpression BindLiteral(LiteralExpression l)
    {
        switch (l.Kind)
        {
            case LiteralKind.Bool:
                return new BoundLiteral(l, B.Bool, l.Value);
            case LiteralKind.Integer:
            {
                var v = (long)l.Value;
                if (v <= int.MaxValue) return new BoundLiteral(l, B.Int, v);
                if (v <= uint.MaxValue) return new BoundLiteral(l, B.UInt, v);
                Error(ConstantOutOfRange, l.Span, l.Text, "uint");
                return new BoundError(l);
            }
            case LiteralKind.Real:
            {
                // Parse straight to REAL precision; parsing via double can round a midpoint twice.
                var v = float.Parse(l.Text.Replace("_", "", StringComparison.Ordinal), NumberStyles.Float, CultureInfo.InvariantCulture);
                if (float.IsFinite(v)) return new BoundLiteral(l, B.Float, (double)v);
                // D-053: a literal beyond the REAL range is a double (1.5e300); used as a double, any real literal
                // takes its exact double value (ExactDouble).
                var d = (double)l.Value;
                if (double.IsFinite(d)) return new BoundLiteral(l, B.Double, d);
                Error(ConstantOutOfRange, l.Span, l.Text, B.Double.DisplayName);
                return new BoundError(l);
            }
            case LiteralKind.Time:
                return new BoundLiteral(l, B.Time, l.Value);
            case LiteralKind.Date:
                return new BoundLiteral(l, B.Date, l.Value);
            case LiteralKind.TimeOfDay:
                return new BoundLiteral(l, B.TimeOfDay, l.Value);
            case LiteralKind.DateAndTime:
                return new BoundLiteral(l, B.DateAndTime, l.Value);
            default:
            {
                var value = EncodeLiteralText((string)l.Value, l.EncodingPrefix ?? _c.Options.StringLiteralEncoding, l.Span);
                return value is null ? new BoundError(l)
                    : new BoundLiteral(l, new StringTypeSymbol(Math.Max(1, ByteString.LengthOf(value)!.Value)), value);
            }
        }
    }

    private object? EncodeLiteralText(string text, string? name, SourceSpan at)
    {
        byte[]? bytes = null;
        if (name is null)
            bytes = Cp1250.Encode(text);
        else if (LiteralEncoding.Resolve(name) is not { } encoding)
        {
            Error(StringLiteralEncoding, at, $"uses unsupported encoding '{name}' (use UTF-8 or an ASCII-compatible single-byte encoding)");
            return null;
        }
        else
        {
            try { bytes = encoding.GetBytes(text); }
            catch (System.Text.EncoderFallbackException) { }
        }

        if (bytes is null || bytes.Length > StringTypeSymbol.MaxCapacity || Array.IndexOf(bytes, (byte)0) >= 0)
        {
            Error(StringLiteralEncoding, at, bytes is null ? $"contains a character not representable in {name ?? "Windows-1250"}"
                : bytes.Length > StringTypeSymbol.MaxCapacity ? "is longer than 255 bytes" : "contains a zero byte");
            return null;
        }
        return name is null ? text : new ByteString(System.Text.Encoding.Latin1.GetString(bytes));
    }

    private BoundExpression BindUnary(UnaryExpression u)
    {
        if (u.Operator == UnaryOperator.AddressOf)
        {
            Error(AddressOfMisuse, u.Span,
                "'&' creates a reference; it can only be used where a reference is expected (binding of an in/out/ref member, ref variable or reference array element)");
            return new BoundError(u);
        }

        var operand = BindValue(u.Operand);
        if (operand.Type.IsError) return new BoundError(u);
        var c = operand.ConstantValue;

        switch (u.Operator)
        {
            case UnaryOperator.Not when operand.Type == B.Bool:
                return new BoundUnary(u, B.Bool, u.Operator, operand, c is bool b ? !b : null);

            case UnaryOperator.Plus when operand.Type is B { IsNumeric: true } or B { Kind: BuiltinKind.Time }:
                return new BoundUnary(u, operand.Type, u.Operator, operand, c);

            // D-048: ~ keeps the type; the value is complemented within its width (~byte(0x0F) = 0xF0)
            case UnaryOperator.BitwiseNot when operand.Type is B { IsIntegral: true } bt:
                return Complement(u, operand, bt);

            case UnaryOperator.BitwiseNot when operand.Type is EnumTypeSymbol { IsFlags: true } flags:
                return Complement(u, operand, flags.Underlying);

            case UnaryOperator.Minus when operand.Type is B t && (t.IsNumeric || t.Kind == BuiltinKind.Time):
            {
                if (c is long lc)
                {
                    // Negated integer constants are typed int (e.g. -5, -2147483648).
                    var type = t.Kind == BuiltinKind.Time ? t : (TypeSymbol)B.Int;
                    if (!TypeRules.FitsConstant(-lc, type))
                    {
                        Error(ConstantOutOfRange, u.Span, (-lc).ToString(CultureInfo.InvariantCulture), type.DisplayName);
                        return new BoundError(u);
                    }

                    return new BoundUnary(u, type, u.Operator, operand, -lc);
                }

                if (c is double dc) return new BoundUnary(u, t, u.Operator, operand, -dc);

                if (t.Kind is BuiltinKind.UInt)
                {
                    break;
                }

                // byte/ushort are widened to int before negation.
                var resultType = t.Kind is BuiltinKind.Byte or BuiltinKind.UShort ? B.Int : t;
                return new BoundUnary(u, resultType, u.Operator, Convert(operand, resultType, u.Operand), null);
            }
        }

        Error(UnaryOperatorType, u.Span, TypeRules.OperatorText(u.Operator), operand.Type.DisplayName);
        return new BoundError(u);
    }

    private static BoundUnary Complement(Node syntax, BoundExpression operand, B representation) =>
        new(syntax, operand.Type, UnaryOperator.BitwiseNot, operand,
            operand.ConstantValue is long bits ? TypeRules.Wrap(~bits, representation) : null);

    private BoundExpression BindBinary(BinaryExpression b)
    {
        var left = BindValue(b.Left);
        var constant = left.ConstantValue as bool?;
        var right = b.Operator switch
        {
            BinaryOperator.LogicalAnd => BindBranch(() => BindValue(b.Right), constant),
            BinaryOperator.LogicalOr => BindBranch(() => BindValue(b.Right), !constant),
            _ => BindValue(b.Right),
        };
        return BindBinary(b, left, right);
    }

    private BoundExpression BindBinary(BinaryExpression b, BoundExpression left, BoundExpression right)
    {
        if (left.Type.IsError || right.Type.IsError) return new BoundError(b);

        if (left.Type is StringTypeSymbol || right.Type is StringTypeSymbol)
        {
            return BindStringBinary(b, left, right);
        }

        var op = b.Operator;
        TypeSymbol? operandType = null;
        TypeSymbol? resultType = null;

        switch (op)
        {
            case BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr:
                if (left.Type == B.Bool && right.Type == B.Bool) operandType = resultType = B.Bool;
                break;

            case BinaryOperator.Equal or BinaryOperator.NotEqual:
                if (left.Type == B.Bool && right.Type == B.Bool) operandType = B.Bool;
                else if (TimeComparisonType(left.Type, right.Type) is { } tt) operandType = tt;
                else if (left.Type is (EnumTypeSymbol or NominalScalarTypeSymbol) && left.Type.IsSameType(right.Type))
                    operandType = left.Type;
                else if (TypeRules.CommonBitwiseType(left, right) is { IsBitString: true } bits) operandType = bits;
                else operandType = TypeRules.CommonNumericType(left, right);
                resultType = operandType is null ? null : B.Bool;
                break;

            // D-048: & | ^ on two bools (both sides evaluated) or on integers / bit strings
            case BinaryOperator.BitwiseAnd or BinaryOperator.BitwiseOr or BinaryOperator.BitwiseXor:
                if (left.Type is EnumTypeSymbol { IsFlags: true } flags && flags.IsSameType(right.Type))
                {
                    operandType = resultType = flags;
                    break;
                }

                operandType = resultType = left.Type == B.Bool && right.Type == B.Bool
                    ? B.Bool
                    : TypeRules.CommonBitwiseType(left, right);
                if (operandType is B { IsBitString: true } bitString)
                {
                    left = BitsOf(left, bitString);
                    right = BitsOf(right, bitString);
                }

                break;

            case BinaryOperator.ShiftLeft or BinaryOperator.ShiftRight:
                return BindShift(b, left, right);

            case BinaryOperator.Less or BinaryOperator.LessOrEqual or BinaryOperator.Greater or BinaryOperator.GreaterOrEqual:
                operandType = RelationalOperandType(left, right);
                resultType = operandType is null ? null : B.Bool;
                break;

            case BinaryOperator.Add when left.Type == B.Time && right.Type is B { IsCalendar: true }:
            case BinaryOperator.Add or BinaryOperator.Subtract when left.Type is B { IsCalendar: true } && right.Type == B.Time:
                return BindCalendarShift(b, left, right);

            case BinaryOperator.Subtract when left.Type is B { IsCalendar: true } && right.Type is B { IsCalendar: true }:
                return BindCalendarDifference(b, left, right);

            // D-047: tod ± time → tod, time + tod → tod, tod − tod → time (32-bit ms like the ST compiler, no wrap at midnight)
            case BinaryOperator.Add when left.Type == B.TimeOfDay && right.Type == B.Time
                                      || left.Type == B.Time && right.Type == B.TimeOfDay:
            case BinaryOperator.Subtract when left.Type == B.TimeOfDay && right.Type == B.Time:
            {
                var constant = FoldBinary(b, op, left.ConstantValue, right.ConstantValue, B.TimeOfDay);
                return new BoundBinary(b, B.TimeOfDay, op, left, right, constant);
            }

            case BinaryOperator.Subtract when left.Type == B.TimeOfDay && right.Type == B.TimeOfDay:
            {
                var constant = FoldBinary(b, op, left.ConstantValue, right.ConstantValue, B.Time);
                return new BoundBinary(b, B.Time, op, left, right, constant);
            }

            case BinaryOperator.Add or BinaryOperator.Subtract:
                operandType = SameNominalNumericType(left, right)
                    ?? (left.Type == B.Time && right.Type == B.Time ? B.Time : TypeRules.CommonNumericType(left, right));
                resultType = operandType;
                break;

            case BinaryOperator.Multiply or BinaryOperator.Divide:
                if (left.Type == B.Time && right.Type is B { IsInteger: true }
                    || op == BinaryOperator.Multiply && right.Type == B.Time && left.Type is B { IsInteger: true })
                {
                    return FinishTimeScaling(b, left, right);
                }

                operandType = resultType = TypeRules.CommonNumericType(left, right);
                break;

            case BinaryOperator.Remainder:
                operandType = resultType = TypeRules.CommonNumericType(left, right) is B { IsInteger: true } i ? i : null;
                break;
        }

        if (operandType is null || resultType is null)
        {
            Error(BinaryOperatorTypes, b.Span, TypeRules.OperatorText(op), left.Type.DisplayName, right.Type.DisplayName);
            return new BoundError(b);
        }

        left = Convert(left, operandType, b.Left);
        right = Convert(right, operandType, b.Right);
        var folded = operandType is B { IsCalendar: true }
            ? FoldCalendarComparison(op, left.ConstantValue, right.ConstantValue)
            : FoldBinary(b, op, left.ConstantValue, right.ConstantValue, resultType, wide: operandType.Representation == B.Double);
        return new BoundBinary(b, resultType, op, left, right, folded);
    }

    private static TypeSymbol? RelationalOperandType(BoundExpression left, BoundExpression right) =>
        TimeComparisonType(left.Type, right.Type)
        ?? SameNominalNumericType(left, right)
        ?? (left.Type is EnumTypeSymbol && left.Type.IsSameType(right.Type) ? left.Type : TypeRules.CommonNumericType(left, right));

    private static TypeSymbol? SameNominalNumericType(BoundExpression left, BoundExpression right) =>
        left.Type is NominalScalarTypeSymbol { Underlying.IsNumeric: true } nominal && nominal.IsSameType(right.Type) ? nominal : null;

    private BoundExpression BindComparisonChain(ComparisonChainExpression chain)
    {
        var operands = chain.Operands.Select(BindValue).ToImmutableArray();
        var comparisons = chain.Operators.Select((op, index) => BindComparison(op, operands[index], operands[index + 1]));
        return FinishComparisons(chain, ComparisonSequenceKind.Chain, operands, comparisons);
    }

    private BoundExpression BindRangeMembership(RangeMembershipExpression range)
    {
        var value = BindValue(range.Value);
        var lower = BindValue(range.Lower);
        var upper = BindValue(range.Upper);
        if (value.Type.IsError || lower.Type.IsError || upper.Type.IsError) return new BoundError(range);

        // Use the same comparison type on both sides so the value belongs to one ordered interval.
        if (value.Type is not StringTypeSymbol || lower.Type is not StringTypeSymbol || upper.Type is not StringTypeSymbol)
        {
            TypeSymbol?[] candidates = [RelationalOperandType(value, lower), RelationalOperandType(value, upper),
                RelationalOperandType(lower, upper)];
            var type = candidates.FirstOrDefault(t => t is not null && TypeRules.CanConvert(value, t)
                && TypeRules.CanConvert(lower, t) && TypeRules.CanConvert(upper, t));
            if (type is null)
            {
                Error(RangeMembershipTypes, range.Span, value.Type.DisplayName, lower.Type.DisplayName, upper.Type.DisplayName);
                return new BoundError(range);
            }

            value = Convert(value, type, range.Value);
            lower = Convert(lower, type, range.Lower);
            upper = Convert(upper, type, range.Upper);
        }

        if (lower.ConstantValue is not null && upper.ConstantValue is not null
            && BindComparison(BinaryOperator.Greater, lower, upper).ConstantValue is true)
        {
            Error(ReversedRangeMembership, SourceSpan.Cover(range.Lower.Span, range.Upper.Span));
            return new BoundError(range);
        }

        return FinishComparisons(range, ComparisonSequenceKind.Range, [value, lower, upper],
            [BindComparison(BinaryOperator.GreaterOrEqual, value, lower), BindComparison(BinaryOperator.LessOrEqual, value, upper)]);
    }

    private BoundExpression BindListMembership(ListMembershipExpression list)
    {
        var value = BindValue(list.Value);
        var operands = ImmutableArray.Create(value).AddRange(list.Items.Select(BindValue));
        if (value.Type.IsError) return new BoundError(list);
        if (!value.Type.IsValue)
        {
            Error(MembershipValueType, list.Value.Span, value.Type.DisplayName);
            return new BoundError(list);
        }

        var comparisons = operands.Skip(1).Select(item => BindComparison(BinaryOperator.Equal, value, item));
        return FinishComparisons(list, ComparisonSequenceKind.List, operands, comparisons);
    }

    private BoundExpression BindArrayMembership(ArrayMembershipExpression search)
    {
        var value = BindValue(search.Value);
        var collection = BindValue(search.Collection);
        if (value.Type.IsError || collection.Type.IsError) return new BoundError(search);
        if (!value.Type.IsValue)
        {
            Error(MembershipValueType, search.Value.Span, value.Type.DisplayName);
            return new BoundError(search);
        }

        if (collection.Type is not ArrayTypeSymbol { Element.IsValue: true } array
            || collection is not (BoundVariableAccess or BoundElementAccess))
        {
            Error(ArrayMembershipOperand, search.Collection.Span, collection.Type.DisplayName);
            return new BoundError(search);
        }

        var element = new LocalSymbol("<membership element>", search.Collection.Span, isRef: false, isReadOnly: true)
            { Type = array.Element };
        var item = new BoundVariableAccess(search.Collection, null, element);
        if (InputSource(collection) is { } input) RecordEdge(input, search, collection, elements: true);
        return BindComparison(BinaryOperator.Equal, value, item) is BoundBinary comparison
            ? new BoundArrayMembership(search, collection, element, comparison)
            : new BoundError(search);
    }

    private BoundExpression BindComparison(BinaryOperator op, BoundExpression left, BoundExpression right)
    {
        var leftSyntax = (Expression)left.Syntax;
        var rightSyntax = (Expression)right.Syntax;
        var syntax = new BinaryExpression(op, leftSyntax, rightSyntax, SourceSpan.Cover(leftSyntax.Span, rightSyntax.Span));
        return BindBinary(syntax, left, right);
    }

    private static BoundExpression FinishComparisons(Expression syntax, ComparisonSequenceKind kind, ImmutableArray<BoundExpression> operands,
        IEnumerable<BoundExpression> comparisons)
    {
        var pairs = comparisons.ToImmutableArray();
        if (pairs.Any(pair => pair is not BoundBinary)) return new BoundError(syntax);
        bool? constant = null;
        if (operands.All(operand => operand.ConstantValue is not null) && pairs.All(pair => pair.ConstantValue is bool))
        {
            constant = kind == ComparisonSequenceKind.List
                ? pairs.Any(pair => pair.ConstantValue is true)
                : pairs.All(pair => pair.ConstantValue is true);
        }

        return new BoundComparisonSequence(syntax, kind, operands, pairs.Cast<BoundBinary>().ToImmutableArray(), constant);
    }

    private static BoundCalendarShift BindCalendarShift(BinaryExpression syntax, BoundExpression left, BoundExpression right)
    {
        double? first = TypeRules.CalendarShiftMilliseconds(left.ConstantValue);
        double? second = TypeRules.CalendarShiftMilliseconds(right.ConstantValue);
        double? seconds = (syntax.Operator == BinaryOperator.Subtract ? first - second : first + second) / 1_000.0;
        return new BoundCalendarShift(syntax, syntax.Operator, left, right, seconds);
    }

    private static BoundCalendarDifference BindCalendarDifference(BinaryExpression syntax, BoundExpression left, BoundExpression right)
    {
        var difference = TypeRules.CalendarShiftMilliseconds(left.ConstantValue) - TypeRules.CalendarShiftMilliseconds(right.ConstantValue);
        long? milliseconds = difference is double value ? (long)Math.Clamp(value, int.MinValue, int.MaxValue) : null;
        return new BoundCalendarDifference(syntax, left, right, milliseconds);
    }

    /// <summary>
    /// Operand type of a comparison of time values (D-047): <c>time</c>, <c>tod</c> or <c>date</c>/<c>dt</c> with the
    /// same type; a <c>date</c> compared with a <c>dt</c> is widened to <c>dt</c> (its midnight).
    /// </summary>
    private static TypeSymbol? TimeComparisonType(TypeSymbol left, TypeSymbol right) => (left, right) switch
    {
        (B { Kind: BuiltinKind.Time }, B { Kind: BuiltinKind.Time }) => B.Time,
        (B { Kind: BuiltinKind.TimeOfDay }, B { Kind: BuiltinKind.TimeOfDay }) => B.TimeOfDay,
        (B { Kind: BuiltinKind.Date }, B { Kind: BuiltinKind.Date }) => B.Date,
        (B { IsCalendar: true }, B { IsCalendar: true }) => B.DateAndTime,
        _ => null,
    };

    /// <summary>Comparison of two LREAL seconds at full double precision (FoldBinary folds REAL in single precision).</summary>
    private static object? FoldCalendarComparison(BinaryOperator op, object? l, object? r) => (l, r) switch
    {
        (double x, double y) => op switch
        {
            BinaryOperator.Equal => x == y,
            BinaryOperator.NotEqual => x != y,
            BinaryOperator.Less => x < y,
            BinaryOperator.LessOrEqual => x <= y,
            BinaryOperator.Greater => x > y,
            BinaryOperator.GreaterOrEqual => x >= y,
            _ => null,
        },
        _ => null,
    };

    /// <summary>
    /// An integer constant used with a bit string in <c>&amp; | ^</c> that does not fit it as a number is taken by its
    /// two's-complement bits in the width of the bit string (D-048): <c>w &amp; ~0x00FF</c> masks with <c>0xFF00</c>.
    /// </summary>
    private static BoundExpression BitsOf(BoundExpression value, B bitString) =>
        value is { Type: B { IsInteger: true }, ConstantValue: long c } && !TypeRules.FitsConstant(c, bitString)
            ? new BoundConversion(value.Syntax, bitString, value, TypeRules.Wrap(c, bitString), IsExplicit: true)
            : value;

    /// <summary>
    /// <c>x &lt;&lt; n</c>, <c>x &gt;&gt; n</c> (D-048): <c>x</c> is an unsigned integer or a bit string (a non-negative
    /// <c>int</c> constant counts as <c>uint</c>, so <c>1 &lt;&lt; n</c> works), <c>n</c> any integer. The result has the type
    /// of <c>x</c>; bits shifted out of its width are lost (xPRO SHL/SHR shift all 32 bits, the count modulo 32).
    /// </summary>
    private BoundExpression BindShift(BinaryExpression b, BoundExpression left, BoundExpression right)
    {
        if (left.Type == B.Int && left.ConstantValue is long lc && lc >= 0)
        {
            left = Convert(left, B.UInt, b.Left);
        }

        if (left.Type is not B { IsUnsignedIntegral: true } type || right.Type is not B { IsInteger: true })
        {
            Error(BinaryOperatorTypes, b.Span, TypeRules.OperatorText(b.Operator), left.Type.DisplayName, right.Type.DisplayName);
            return new BoundError(b);
        }

        if (right.ConstantValue is long n && n is < 0 or > 31)
        {
            Error(ShiftCount, b.Right.Span, n);
            return new BoundError(b);
        }

        object? constant = (left.ConstantValue, right.ConstantValue) switch
        {
            (long v, long count) => b.Operator == BinaryOperator.ShiftLeft
                ? TypeRules.Wrap(v << (int)count, type)
                : v >> (int)count,
            _ => null,
        };
        return new BoundBinary(b, type, b.Operator, left, right, constant);
    }

    /// <summary><c>time * integer</c>, <c>integer * time</c>, <c>time / integer</c> → time.</summary>
    private BoundExpression FinishTimeScaling(BinaryExpression b, BoundExpression left, BoundExpression right)
    {
        // Keep the source order: an alias can bind to the syntax of its target.
        if (left.Type == B.Time)
            right = Convert(right, B.Int, b.Right);
        else
            left = Convert(left, B.Int, b.Left);
        var constant = FoldBinary(b, b.Operator, left.ConstantValue, right.ConstantValue, B.Time);
        return new BoundBinary(b, B.Time, b.Operator, left, right, constant);
    }

    private object? FoldBinary(Node syntax, BinaryOperator op, object? l, object? r, TypeSymbol resultType, bool wide = false)
    {
        // A known integral zero is invalid even when the dividend is only known at runtime.
        if (op is BinaryOperator.Divide or BinaryOperator.Remainder && r is 0L)
        {
            Error(DivisionByZero, syntax.Span);
            return null;
        }

        if (l is null || r is null) return null;
        if (wide && l is double dl && r is double dr)
        {
            // D-053: double constants are folded in double precision (LREAL)
            return (object?)(op switch
            {
                BinaryOperator.Add => (object)(dl + dr),
                BinaryOperator.Subtract => dl - dr,
                BinaryOperator.Multiply => dl * dr,
                BinaryOperator.Divide => dl / dr,
                BinaryOperator.Equal => dl == dr,
                BinaryOperator.NotEqual => dl != dr,
                BinaryOperator.Less => dl < dr,
                BinaryOperator.LessOrEqual => dl <= dr,
                BinaryOperator.Greater => dl > dr,
                BinaryOperator.GreaterOrEqual => dl >= dr,
                _ => null,
            }) is { } folded && (folded is not double fd || double.IsFinite(fd)) ? folded : null;
        }

        object? result;
        switch (l, r)
        {
            case (bool x, bool y):
                result = op switch
                {
                    BinaryOperator.LogicalAnd => x && y,
                    BinaryOperator.LogicalOr => x || y,
                    BinaryOperator.BitwiseAnd => x & y,
                    BinaryOperator.BitwiseOr => x | y,
                    BinaryOperator.BitwiseXor => x ^ y,
                    BinaryOperator.Equal => x == y,
                    BinaryOperator.NotEqual => x != y,
                    _ => null,
                };
                break;
            case (long x, long y):
                result = op switch
                {
                    BinaryOperator.Add => x + y,
                    BinaryOperator.Subtract => x - y,
                    BinaryOperator.Multiply => x * y,
                    BinaryOperator.Divide => x / y,
                    BinaryOperator.Remainder => x % y,
                    BinaryOperator.BitwiseAnd => x & y,
                    BinaryOperator.BitwiseOr => x | y,
                    BinaryOperator.BitwiseXor => x ^ y,
                    BinaryOperator.Equal => x == y,
                    BinaryOperator.NotEqual => x != y,
                    BinaryOperator.Less => x < y,
                    BinaryOperator.LessOrEqual => x <= y,
                    BinaryOperator.Greater => x > y,
                    BinaryOperator.GreaterOrEqual => x >= y,
                    _ => null,
                };
                break;
            case (double left, double right):
            {
                var x = (float)left;
                var y = (float)right;
                result = op switch
                {
                    BinaryOperator.Add => x + y,
                    BinaryOperator.Subtract => x - y,
                    BinaryOperator.Multiply => x * y,
                    BinaryOperator.Divide => x / y,
                    BinaryOperator.Equal => x == y,
                    BinaryOperator.NotEqual => x != y,
                    BinaryOperator.Less => x < y,
                    BinaryOperator.LessOrEqual => x <= y,
                    BinaryOperator.Greater => x > y,
                    BinaryOperator.GreaterOrEqual => x >= y,
                    _ => null,
                };
                break;
            }
            default:
                result = null;
                break;
        }

        if (result is long v && !TypeRules.FitsConstant(v, resultType))
        {
            Error(ConstantOutOfRange, syntax.Span, v.ToString(CultureInfo.InvariantCulture), resultType.DisplayName);
            return null;
        }

        // Keep the double representation of REAL constants in bound nodes and IR.
        // Leave nonfinite results to the runtime when a constant is not required.
        if (result is float real) return float.IsFinite(real) ? (double)real : null;

        return result;
    }

    /// <summary>
    /// <c>+</c> concatenates two strings, <c>== != &lt; &lt;= &gt; &gt;=</c> compare them byte by byte (SCMP, D-050).
    /// Two constants are concatenated at compile time.
    /// </summary>
    private BoundExpression BindStringBinary(BinaryExpression b, BoundExpression left, BoundExpression right)
    {
        if (left.Type is not StringTypeSymbol lhs || right.Type is not StringTypeSymbol rhs)
        {
            Error(BinaryOperatorTypes, b.Span, TypeRules.OperatorText(b.Operator), left.Type.DisplayName, right.Type.DisplayName);
            return new BoundError(b);
        }

        switch (b.Operator)
        {
            case BinaryOperator.Add:
            {
                object? constant = null;
                if (ByteString.LengthOf(left.ConstantValue) is int x && ByteString.LengthOf(right.ConstantValue) is int y)
                {
                    if (x + y <= StringTypeSymbol.MaxCapacity)
                        constant = left.ConstantValue is string ls && right.ConstantValue is string rs ? ls + rs
                            : new ByteString(ByteString.AsBytes(left.ConstantValue) + ByteString.AsBytes(right.ConstantValue));
                    else if (left.ConstantValue is ByteString || right.ConstantValue is ByteString)
                    {
                        Error(StringLiteralEncoding, b.Span, "concatenation is longer than 255 bytes");
                        return new BoundError(b);
                    }
                }
                var result = new BoundBinary(b, StringTypeSymbol.Expression, b.Operator, left, right, constant);
                return lhs.IsTracked || rhs.IsTracked ? TrackStringExpression(result) : result;
            }
            case BinaryOperator.Equal or BinaryOperator.NotEqual or BinaryOperator.Less or BinaryOperator.LessOrEqual
                or BinaryOperator.Greater or BinaryOperator.GreaterOrEqual:
                // two constants compare in the byte order of SCMP (TaktFuzz N-019)
                var folded = ByteString.AsBytes(left.ConstantValue) is { } a && ByteString.AsBytes(right.ConstantValue) is { } z
                    ? FoldBinary(b, b.Operator, (long)string.CompareOrdinal(a, z), 0L, B.Bool) : null;
                return new BoundBinary(b, B.Bool, b.Operator, left, right, folded);
            default:
                Error(BinaryOperatorTypes, b.Span, TypeRules.OperatorText(b.Operator), left.Type.DisplayName, right.Type.DisplayName);
                return new BoundError(b);
        }
    }

    /// <summary>
    /// Converts a branch of <c>?:</c> or a switch expression to their common type. The capacity of that type is no
    /// destination: a template in the branch is checked once, against the place which receives the value (TaktFuzz N-013).
    /// </summary>
    private BoundExpression ConvertBranch(BoundExpression value, TypeSymbol type, Node syntax) =>
        value.Type is StringTypeSymbol && type is StringTypeSymbol text
            ? text.IsTracked ? TrackStringExpression(value) : value
            : Convert(value, type, syntax);

    /// <summary>Applies an implicit conversion or reports TK2001.</summary>
    private BoundExpression Convert(BoundExpression value, TypeSymbol target, Node syntax)
    {
        if (target is StringTypeSymbol destination && value.Type is StringTypeSymbol) value = FitTemplate(value, destination);
        if (value.Type.IsError || target.IsError || value.Type.IsSameType(target))
        {
            return value;
        }

        // D-050: strings of any capacity are compatible values; the copy truncates to the target
        if (value.Type is StringTypeSymbol && target is StringTypeSymbol text)
        {
            return text.IsTracked ? TrackStringExpression(value) : value;
        }

        if (TypeRules.CanConvert(value, target))
        {
            // REAL folding can overflow or round a divisor to zero even for finite LREAL expressions.
            object? constant = target == B.Double ? ExactDouble(value) : null;
            if (constant is double exact && !double.IsFinite(exact)
                && (value.ConstantValue is not double original || double.IsFinite(original)))
                return new BoundConversion(value.Syntax, target, DoubleOperation(value), null);
            if (constant is null && value.ConstantValue is { } c)
                constant = TypeRules.ConvertConstant(c, target);
            return new BoundConversion(value.Syntax, target, value, constant);
        }

        if (value.ConstantValue is long c2 && value.Type is B { IsInteger: true } && target is B { IsIntegral: true })
        {
            Error(ConstantOutOfRange, syntax.Span, c2.ToString(CultureInfo.InvariantCulture), target.DisplayName);
        }
        else
        {
            Error(CannotConvert, syntax.Span, value.Type.DisplayName, target.DisplayName);
        }

        return new BoundError(value.Syntax);
    }

    // Preserve loss at each capacity-limited operation inside a tracked value expression, up to a copy or call boundary.
    private static BoundExpression TrackStringExpression(BoundExpression value) => value switch
    {
        BoundBinary { Operator: BinaryOperator.Add, Type: StringTypeSymbol type } b => b with
        {
            Type = new StringTypeSymbol(type.Capacity, tracked: true),
            Left = TrackStringExpression(b.Left),
            Right = TrackStringExpression(b.Right),
        },
        BoundInterpolation { Type: StringTypeSymbol type } template => template with
        {
            Type = new StringTypeSymbol(type.Capacity, tracked: true),
            Parts = [.. template.Parts.Select(part => part.Value is { Type: StringTypeSymbol } text
                ? part with { Value = TrackStringExpression(text) } : part)],
        },
        BoundStringMethod { Type: StringTypeSymbol type } method => method with
        {
            Type = new StringTypeSymbol(type.Capacity, tracked: true),
            Receiver = TrackStringExpression(method.Receiver),
            Arguments = [.. method.Arguments.Select(TrackStringExpression)],
        },
        BoundStringCall { Type: StringTypeSymbol type } call => call with
        {
            Type = new StringTypeSymbol(type.Capacity, tracked: true),
            Arguments = [.. call.Arguments.Select(TrackStringExpression)],
        },
        BoundConditional { Type: StringTypeSymbol type } conditional => conditional with
        {
            Type = new StringTypeSymbol(type.Capacity, tracked: true),
            WhenTrue = TrackStringExpression(conditional.WhenTrue),
            WhenFalse = TrackStringExpression(conditional.WhenFalse),
        },
        BoundSwitchExpression { Type: StringTypeSymbol type } selection => selection with
        {
            Type = new StringTypeSymbol(type.Capacity, tracked: true),
            Arms = [.. selection.Arms.Select(arm => arm with { Value = TrackStringExpression(arm.Value) })],
        },
        // string(text) is the same text: a tracked target still learns that it is incomplete (D-112)
        BoundConversion { IsExplicit: true, Type: StringTypeSymbol type, Operand.Type: StringTypeSymbol } conversion => conversion with
        {
            Type = new StringTypeSymbol(type.Capacity, tracked: true),
            Operand = TrackStringExpression(conversion.Operand),
        },
        _ => value,
    };

    private BoundExpression BindIndex(IndexExpression i)
    {
        var array = BindValue(i.Target, propertyTarget: false, allowConstantArray: true);
        var syntaxes = ImmutableArray.Create(i.Index).AddRange(i.MoreIndices);
        var indices = syntaxes.Select(BindValue).ToImmutableArray();
        if (array.Type.IsError) return new BoundError(i);
        if (array.Type is B { SupportsBitSelection: true })
        {
            if (indices.Length == 1) return BindBitIndex(i, array, indices[0]);
            Error(IndexCount, i.Span, DescribeExpr(i.Target), 1, indices.Length);
            return new BoundError(i);
        }

        if (array.Type is not ArrayTypeSymbol at)
        {
            Error(NotIndexable, i.Target.Span, array.Type.DisplayName);
            return new BoundError(i);
        }

        if (indices.Length != at.Rank)
        {
            Error(IndexCount, i.Span, DescribeExpr(i.Target), at.Rank, indices.Length);
            return new BoundError(i);
        }

        var ok = true;
        for (var k = 0; k < indices.Length; k++)
        {
            var index = indices[k];
            if (index.Type.IsError)
            {
                ok = false;
            }
            else if (index.Type is not B { IsInteger: true })
            {
                Error(IndexNotInteger, syntaxes[k].Span, index.Type.DisplayName);
                ok = false;
            }
            else if (index.ConstantValue is long c && !at.Dimensions.IsDefaultOrEmpty && at.Dimensions[k] is var d && (c < d.Lower || c > d.Upper))
            {
                Error(IndexOutOfRange, syntaxes[k].Span, c, DescribeExpr(i.Target),
                    d.Lower == 0 ? $"length {d.Length}" : $"bounds {d.Lower}..{d.Upper}");
                ok = false;
            }
        }

        if (!ok) return new BoundElementAccess(i, at.Element, array, indices[0]);
        if (at.IsPlain) return new BoundElementAccess(i, at.Element, array, indices[0]);

        // D-054: bounds and dimensions become the index into the one block of elements (row by row, like ST, X15)
        long? flat = 0;
        foreach (var (index, d) in indices.Zip(at.Dimensions))
        {
            flat = flat is { } f && index.ConstantValue is long c ? f * d.Length + (c - d.Lower) : null;
        }

        return new BoundElementAccess(i, at.Element, array, new BoundArrayIndex(i, indices, at.Dimensions, flat));
    }

    private BoundExpression BindBitIndex(IndexExpression syntax, BoundExpression receiver, BoundExpression index)
    {
        if (index.Type.IsError) return new BoundError(syntax);
        if (index.Type is not B { IsInteger: true })
        {
            Error(BitSelectionIndices, syntax.Index.Span);
            return new BoundError(syntax);
        }

        return index.ConstantValue is long
            ? BindBitSelection(syntax, receiver, index, index, B.Bool)
            : new BoundBitSelection(syntax, B.Bool, receiver, Low: 0, Width: 1, DynamicIndex: index);
    }

    private BoundExpression BindBitRange(BitRangeExpression range) =>
        BindBitSelection(range, BindValue(range.Target), BindValue(range.Lower), BindValue(range.Upper), B.UInt);

    private BoundExpression BindBitSelection(Expression syntax, BoundExpression receiver, BoundExpression lower,
        BoundExpression upper, B resultType)
    {
        if (receiver.Type.IsError || lower.Type.IsError || upper.Type.IsError) return new BoundError(syntax);
        if (receiver.Type is not B { SupportsBitSelection: true } register)
        {
            Error(BitRangeReceiver, receiver.Syntax.Span, receiver.Type.DisplayName);
            return new BoundError(syntax);
        }

        var indices = SourceSpan.Cover(lower.Syntax.Span, upper.Syntax.Span);
        if (lower.Type is not B { IsInteger: true } || lower.ConstantValue is not long low
            || upper.Type is not B { IsInteger: true } || upper.ConstantValue is not long high)
        {
            Error(BitSelectionIndices, indices);
            return new BoundError(syntax);
        }

        var max = register.Size * 8 - 1;
        if (low < 0 || low > high || high > max)
        {
            Error(BitIndexBounds, indices, low, high, max, register.DisplayName);
            return new BoundError(syntax);
        }

        return new BoundBitSelection(syntax, resultType, receiver, (int)low, (int)(high - low + 1));
    }

    /// <summary>
    /// <c>c ? a : b</c> (D-055): a bool condition; the type of the branches is their common type – the same type, numbers
    /// with the widening of binary operators (constants adapt), strings (the larger capacity), date/dt. A constant
    /// condition selects its branch at compile time (both are still checked).
    /// </summary>
    private BoundExpression BindConditional(ConditionalExpression c)
    {
        var condition = BindValue(c.Condition);
        var constantCondition = condition.ConstantValue as bool?;
        var whenTrue = BindBranch(() => BindValue(c.WhenTrue), constantCondition);
        var whenFalse = BindBranch(() => BindValue(c.WhenFalse), !constantCondition);
        if (condition.Type.IsError || whenTrue.Type.IsError || whenFalse.Type.IsError) return new BoundError(c);
        if (condition.Type != B.Bool)
        {
            Error(ConditionNotBool, c.Condition.Span, condition.Type.DisplayName);
            return new BoundError(c);
        }

        TypeSymbol? type = (whenTrue.Type, whenFalse.Type) switch
        {
            (StringTypeSymbol a, StringTypeSymbol b) => new StringTypeSymbol(Math.Max(a.Capacity, b.Capacity), a.IsTracked || b.IsTracked),
            (var a, var b) when a.IsSameType(b) && a is not (ComponentTypeSymbol or InterfaceSymbol or ArrayTypeSymbol or IecFbTypeSymbol or StructTypeSymbol) => a,
            (B { IsCalendar: true }, B { IsCalendar: true }) => B.DateAndTime,
            _ => TypeRules.CommonNumericType(whenTrue, whenFalse),
        };
        if (type is null)
        {
            Error(ConditionalTypes, c.Span, whenTrue.Type.DisplayName, whenFalse.Type.DisplayName);
            return new BoundError(c);
        }

        whenTrue = ConvertBranch(whenTrue, type, c.WhenTrue);
        whenFalse = ConvertBranch(whenFalse, type, c.WhenFalse);
        var constant = condition.ConstantValue is bool chosen ? (chosen ? whenTrue : whenFalse).ConstantValue : null;
        return new BoundConditional(c, type, condition, whenTrue, whenFalse, constant);
    }

    private BoundExpression BindSwitchSelector(Expression syntax)
    {
        var selector = BindValue(syntax);
        if (!selector.Type.IsError && !selector.Type.IsScalar)
        {
            Error(SwitchSelector, syntax.Span, selector.Type.DisplayName);
            return new BoundError(syntax);
        }

        return selector;
    }

    private BoundExpression? BindSwitchCase(Expression syntax, TypeSymbol selectorType, HashSet<object> seenCases, Node label)
    {
        var value = BindSwitchConstant(syntax, selectorType);
        if (value is null || seenCases.Add(value.ConstantValue!)) return value;

        Error(SwitchDuplicateCase, label.Span);
        return null;
    }

    private BoundExpression? BindSwitchConstant(Expression syntax, TypeSymbol selectorType)
    {
        var previous = _ctx.InCompileTimeCondition;
        _ctx.InCompileTimeCondition = true;
        var value = BindValue(syntax);
        _ctx.InCompileTimeCondition = previous;
        if (value.Type.IsError) return null;
        if (value.ConstantValue is null)
        {
            Error(SwitchCaseConstant, syntax.Span);
            return null;
        }

        if (selectorType.IsError) return null;
        var converted = Convert(value, selectorType, syntax);
        return converted.Type.IsError ? null : converted;
    }

    private BoundExpression BindSwitchExpression(SwitchExpression selection)
    {
        var selector = BindSwitchSelector(selection.Selector);
        var valid = !selector.Type.IsError;
        var boundArms = ImmutableArray.CreateBuilder<BoundSwitchArm>();
        var seenCases = new HashSet<object>();
        int? selectedArm = null;

        for (var i = 0; i < selection.Arms.Length; i++)
        {
            var arm = selection.Arms[i];
            BoundBinary? test = null;
            if (arm.Pattern is { } syntax)
            {
                var pattern = arm.Relation is null ? BindSwitchCase(syntax, selector.Type, seenCases, syntax)
                    : BindSwitchConstant(syntax, selector.Type);
                if (pattern is not null)
                {
                    var comparison = new BinaryExpression(arm.Relation ?? BinaryOperator.Equal,
                        selection.Selector, syntax, arm.Span);
                    test = BindBinary(comparison, selector, pattern) as BoundBinary;
                    if (test?.ConstantValue is true) selectedArm ??= i;
                }
                valid &= test is not null;
            }
            else if (i + 1 < selection.Arms.Length)
            {
                Error(SwitchExpressionDefault, arm.Span);
                valid = false;
            }

            bool? reachable = selector.ConstantValue is null ? null : selectedArm is { } selected ? selected == i : arm.Pattern is null;
            var value = BindBranch(() => BindValue(arm.Value), reachable);
            valid &= !value.Type.IsError;
            boundArms.Add(new BoundSwitchArm(test, value));
        }

        if (!valid) return new BoundError(selection);

        var arms = boundArms.ToImmutable();
        if (arms.IsEmpty || arms[^1].Test is not null && !SwitchPatternsCoverSelector(selector.Type, arms))
        {
            Error(SwitchExpressionDefault, selection.Span);
            return new BoundError(selection);
        }

        if (selector.ConstantValue is not null) selectedArm ??= arms.Length - 1;
        var values = arms.Select(arm => arm.Value).ToImmutableArray();
        var type = SwitchResultType(values);
        if (type is null)
        {
            Error(SwitchExpressionTypes, selection.Span, string.Join(", ", values.Select(v => v.Type.DisplayName).Distinct()));
            return new BoundError(selection);
        }

        var converted = arms.Select(arm => arm with { Value = ConvertBranch(arm.Value, type, arm.Value.Syntax) });
        return new BoundSwitchExpression(selection, type, selector, converted.ToImmutableArray(), selectedArm);
    }

    private static bool SwitchPatternsCoverSelector(TypeSymbol type, ImmutableArray<BoundSwitchArm> arms)
    {
        if (type == B.Bool)
        {
            return arms.Any(arm => arm.Test!.Right.ConstantValue is true)
                && arms.Any(arm => arm.Test!.Right.ConstantValue is false);
        }

        (long Min, long Max)? domain = type switch
        {
            EnumTypeSymbol enumeration => enumeration.Underlying.IntegerRange,
            // Narrow integer expressions can retain 32-bit intermediates (D-030); byte and ushort ones are signed (R3-01).
            { Representation: { IsInteger: true, IsSigned: true } } => (int.MinValue, int.MaxValue),
            _ when type == B.Byte || type == B.UShort => (int.MinValue, int.MaxValue),
            { Representation: { IsInteger: true } } => (0, uint.MaxValue),
            _ => null,
        };
        if (domain is not { } bounds) return false;

        var ranges = arms.Select(arm => PatternRange(arm.Test!, bounds)).OrderBy(range => range.Min);
        var next = bounds.Min;
        foreach (var range in ranges)
        {
            if (range.Max < next) continue;
            if (range.Min > next) return false;
            if (range.Max >= bounds.Max) return true;
            next = range.Max + 1;
        }

        return false;

        static (long Min, long Max) PatternRange(BoundBinary test, (long Min, long Max) bounds)
        {
            var value = (long)test.Right.ConstantValue!;
            return test.Operator switch
            {
                BinaryOperator.Equal => (value, value),
                BinaryOperator.Less => (bounds.Min, value - 1),
                BinaryOperator.LessOrEqual => (bounds.Min, value),
                BinaryOperator.Greater => (value + 1, bounds.Max),
                BinaryOperator.GreaterOrEqual => (value, bounds.Max),
                _ => throw new InvalidOperationException(test.Operator.ToString()),
            };
        }
    }

    private static TypeSymbol? SwitchResultType(ImmutableArray<BoundExpression> values)
    {
        if (values.All(v => v.Type is StringTypeSymbol))
            return new StringTypeSymbol(values.Max(v => ((StringTypeSymbol)v.Type).Capacity),
                values.Any(v => v.Type is StringTypeSymbol { IsTracked: true }));
        if (values.Any(v => !v.Type.IsScalar)) return null;

        // Prefer the narrowest arm type that all values can reach, including adaptable constants.
        var candidates = values.Select(v => v.Type).Distinct()
            .Where(type => values.All(value => TypeRules.CanConvert(value, type))).ToArray();
        if (candidates.Length == 1) return candidates[0];
        var builtins = candidates.OfType<B>().ToArray();
        return builtins.FirstOrDefault(type => builtins.All(other => other == type || TypeRules.IsWidening(type, other)));
    }

    // --- Assignment and writability --------------------------------------------------------------

    /// <summary>L53: each pair is checked like a plain assignment of a variable, field or element.</summary>
    private BoundStatement BindMultiAssignment(MultiAssignmentStatement syntax)
    {
        var targets = syntax.Targets.Select(target => BindValue(target, propertyTarget: true)).ToList();
        var values = syntax.Values.Select(BindValue).ToList();
        if (targets.Count != values.Count)
        {
            Error(MultiAssignmentCount, syntax.Span, targets.Count, values.Count);
            return new BoundMultiAssignment(syntax, []);
        }

        var assignments = ImmutableArray.CreateBuilder<BoundAssignment>(targets.Count);
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            var written = syntax.Targets[i];
            if (target.Type.IsError || values[i].Type.IsError) continue;
            if (target is BoundPropertyAccess or BoundBitSelection)
            {
                Error(MultiAssignmentTarget, written.Span);
                continue;
            }

            if (targets.Take(i).Any(earlier => SameSelectorExpression(earlier, target)))
            {
                Error(MultiAssignmentDuplicate, written.Span, DescribeExpr(written));
                continue;
            }

            var pair = new AssignmentExpression(written, syntax.Values[i],
                SourceSpan.Cover(written.Span, syntax.Values[i].Span));
            if (CompleteAssignment(pair, target, values[i]) is BoundAssignment assignment) assignments.Add(assignment);
        }

        return new BoundMultiAssignment(syntax, assignments.ToImmutable());
    }

    private BoundStatement BindChainedAssignment(ExpressionStatement statement, AssignmentExpression first)
    {
        var links = new List<AssignmentExpression>();
        var link = first;
        while (true)
        {
            if (link.IsAppend || link.OtherCompoundOperator is not null || link.BitwiseOperator is not null)
            {
                Error(ChainedAssignment, link.Span, "only simple '=' can be chained");
                return new BoundBlock(statement, []);
            }
            links.Add(link);
            if (link.Value is not AssignmentExpression { IsParenthesized: false } next) break;
            link = next;
        }

        var targets = ImmutableArray.CreateBuilder<BoundExpression>(links.Count);
        TypeSymbol? sharedType = null;
        var valid = true;
        foreach (var item in links)
        {
            var target = BindValue(item.Target, propertyTarget: true);
            targets.Add(target);
            if (target.Type.IsError)
            {
                valid = false;
                continue;
            }

            if (!target.Type.IsScalar || target is not (BoundVariableAccess or BoundElementAccess or BoundPropertyAccess))
            {
                Error(ChainedAssignment, item.Target.Span, "a target must be a scalar variable, field, array element or property");
                valid = false;
                continue;
            }

            sharedType ??= target.Type;
            if (!target.Type.IsSameType(sharedType))
            {
                Error(ChainedAssignment, item.Target.Span, $"all targets must have the same scalar type (expected {sharedType.DisplayName}, found {target.Type.DisplayName})");
                valid = false;
            }

            if (target is BoundPropertyAccess property)
            {
                if (property.Property.Setter is null)
                {
                    Error(PropertyUse, item.Target.Span, property.Property.Name, "is read-only");
                    valid = false;
                }
            }
            else if (!CheckWritable(target, item.Target)) valid = false;
        }

        var source = BindValue(link.Value);
        if (!valid || sharedType is null || source.Type.IsError)
            return new BoundBlock(statement, []);

        var value = Convert(source, sharedType, link.Value);
        if (value.Type.IsError) return new BoundBlock(statement, []);
        for (var i = targets.Count - 1; i >= 0; i--)
            if (targets[i] is BoundPropertyAccess property)
                RecordEdge(property.Property.Setter!, property.Syntax, property.Receiver);

        return new BoundChainedAssignment(statement, targets.MoveToImmutable(), value);
    }

    private BoundExpression BindAssignment(AssignmentExpression a)
    {
        var target = BindValue(a.Target, propertyTarget: true);
        var value = a.Value is AssignmentExpression nested ? BindNestedAssignment(nested) : BindValue(a.Value);
        return CompleteAssignment(a, target, value);
    }

    private BoundExpression CompleteAssignment(AssignmentExpression a, BoundExpression target, BoundExpression value)
    {
        if (target.Type.IsError) return new BoundError(a);
        if (a.IsAppend && target.Type is StringTypeSymbol && target is not BoundPropertyAccess)
            return BindAppend(a, target, value);
        if (a.BitwiseOperator is { } flags && target is not BoundPropertyAccess && target.Type is EnumTypeSymbol { IsFlags: true })
            return BindFlagAssignment(a, target, value, flags);
        if ((a.OtherCompoundOperator ?? a.BitwiseOperator ?? (a.IsAppend ? BinaryOperator.Add : null)) is { } op)
            return BindUpdateOperation(a, a.Target, a.Value, target, value, op, postfix: false);
        if (target is BoundPropertyAccess property)
        {
            var setter = property.Property.Setter;
            if (setter is null)
            {
                Error(PropertyUse, a.Target.Span, property.Property.Name, "is read-only");
                return new BoundError(a);
            }
            RecordEdge(setter, a, property.Receiver);
            return new BoundCall(a, B.Void, property.Receiver, setter,
                [new BoundArgument(Convert(value, property.Type, a.Value), RefKind.None, 0)]);
        }
        if (target is BoundBitSelection bits) return BindBitAssignment(a, bits, value);

        if (target.Type is ComponentTypeSymbol or IecFbTypeSymbol)
        {
            Error(ComponentCopy, a.Span, target.Type.DisplayName);
            return new BoundError(a);
        }

        if (target.Type is InterfaceSymbol)
        {
            Error(AssignReadOnly, a.Target.Span, DescribeExpr(a.Target), "references cannot be re-bound at run time (spec § 4)");
            return new BoundError(a);
        }

        if (target.Type is ArrayTypeSymbol)
        {
            Error(NotSupported, a.Span, "assignment of whole arrays");
            return new BoundError(a);
        }

        if (!CheckWritable(target, a.Target))
        {
            return new BoundError(a);
        }

        return new BoundAssignment(a, target, Convert(value, target.Type, a.Value));
    }

    private BoundExpression BindUpdate(UpdateExpression syntax)
    {
        var target = BindValue(syntax.Target, propertyTarget: true);
        if (target.Type.IsError) return new BoundError(syntax);
        if (target.Type.Representation is not { IsNumeric: true } || target.Type is EnumTypeSymbol)
        {
            Error(UnaryOperatorType, syntax.Span, syntax.Increment ? "++" : "--", target.Type.DisplayName);
            return new BoundError(syntax);
        }

        var one = new LiteralExpression(LiteralKind.Integer, 1L, "1", syntax.Span);
        var step = new BoundLiteral(one, target.Type, target.Type.Representation!.IsReal ? (object)1.0 : 1L);
        return BindUpdateOperation(syntax, syntax.Target, one, target, step,
            syntax.Increment ? BinaryOperator.Add : BinaryOperator.Subtract, syntax.Postfix);
    }

    private BoundExpression BindUpdateOperation(Node syntax, Expression targetSyntax, Expression valueSyntax,
        BoundExpression target, BoundExpression value, BinaryOperator op, bool postfix)
    {
        if (value.Type.IsError) return new BoundError(syntax);
        if (target is BoundPropertyAccess property)
        {
            if (property.Property.Getter is null || property.Property.Setter is null || property.Type is StringTypeSymbol)
            {
                Error(PropertyUse, targetSyntax.Span, property.Property.Name,
                    property.Property.Setter is null ? "is read-only" : "does not support this update");
                return new BoundError(syntax);
            }
        }
        else if (!CheckWritable(target, targetSyntax))
        {
            return new BoundError(syntax);
        }

        var input = new BoundUpdateInput(targetSyntax, target.Type);
        var operation = new BinaryExpression(op, targetSyntax, valueSyntax, syntax.Span);
        var result = BindBinary(operation, input, value);
        // Use the ordinary binary type rules, then allow an integral result to wrap at the target width.
        // Mixing real values into integer updates still requires a written conversion.
        result = target.Type is B { IsIntegral: true } && result.Type is B { IsIntegral: true }
            ? BindExplicitScalarConversion(syntax, result, target.Type)
            : Convert(result, target.Type, syntax);
        if (result.Type.IsError) return new BoundError(syntax);

        if (target is BoundPropertyAccess access)
        {
            RecordEdge(access.Property.Getter!, targetSyntax, access.Receiver);
            RecordEdge(access.Property.Setter!, syntax, access.Receiver);
        }
        return new BoundUpdate(syntax, target, input, result, postfix);
    }

    private BoundExpression BindFlagAssignment(AssignmentExpression syntax, BoundExpression target, BoundExpression value,
        BinaryOperator op)
    {
        if (value.Type.IsError) return new BoundError(syntax);
        if (target.Type is not EnumTypeSymbol { IsFlags: true })
        {
            Error(BinaryOperatorTypes, syntax.Span, TypeRules.OperatorText(op) + "=", target.Type.DisplayName, value.Type.DisplayName);
            return new BoundError(syntax);
        }

        var mask = Convert(value, target.Type, syntax.Value);
        return BindFlagUpdate(syntax, syntax.Target, target, op, mask);
    }

    private BoundExpression BindFlagUpdate(Node syntax, Expression targetSyntax, BoundExpression target, BinaryOperator op,
        BoundExpression mask) =>
        CheckWritable(target, targetSyntax) && !mask.Type.IsError
            ? new BoundFlagUpdate(syntax, target, op, mask)
            : new BoundError(syntax);

    private BoundExpression BindBitAssignment(AssignmentExpression syntax, BoundBitSelection target, BoundExpression value)
    {
        var receiver = syntax.Target switch
        {
            BitRangeExpression range => range.Target,
            IndexExpression bit => bit.Target,
            var aliased => aliased, // L38: an alias of a bit
        };
        if (!CheckWritable(target.Receiver, receiver) || value.Type.IsError) return new BoundError(syntax);
        if (target.Type == B.Bool)
        {
            return new BoundBitAssignment(syntax, target, Convert(value, B.Bool, syntax.Value));
        }

        if (value.Type is not B { IsIntegral: true }
            || value.ConstantValue is long constant && (constant < 0 || constant > target.Mask))
        {
            Error(BitRangeValue, syntax.Value.Span, target.Mask.ToString(CultureInfo.InvariantCulture));
            return new BoundError(syntax);
        }

        return new BoundBitAssignment(syntax, target, value);
    }

    private BoundExpression BindAppend(AssignmentExpression syntax, BoundExpression target, BoundExpression value)
    {
        if (value.Type.IsError) return new BoundError(syntax);
        if (target.Type is not StringTypeSymbol || value.Type is not StringTypeSymbol)
        {
            Error(BinaryOperatorTypes, syntax.Span, "+=", target.Type.DisplayName, value.Type.DisplayName);
            return new BoundError(syntax);
        }
        value = FitTemplate(value, (StringTypeSymbol)target.Type);
        if (value.Type.IsError) return new BoundError(syntax);
        if (target.Type is StringTypeSymbol { IsTracked: true }) value = TrackStringExpression(value);
        return CheckWritable(target, syntax.Target) ? new BoundStringAppend(syntax, target, value) : new BoundError(syntax);
    }

    /// <summary>Reports TK3014/TK3015 and returns false if <paramref name="target"/> cannot be written.</summary>
    private bool CheckWritable(BoundExpression target, Expression syntax)
    {
        var reason = WhyNotWritable(target);
        if (reason is null) return true;
        if (reason.Length == 0)
        {
            Error(NotAssignable, syntax.Span);
        }
        else
        {
            Error(AssignReadOnly, syntax.Span, DescribeExpr(syntax), reason);
        }

        return false;
    }

    /// <summary>null = writable; "" = not a variable at all; otherwise the reason.</summary>
    private static string? WhyNotWritable(BoundExpression target) => target switch
    {
        BoundError => null,
        BoundNativeTask => "'Enabled' is read-only",
        BoundVariableAccess { Variable: PortSymbol { RefKind: RefKind.In } p } => $"'{p.Name}' is an 'in' reference (read-only)",
        BoundVariableAccess { Variable: LocalSymbol { Signal: not null } s } => $"'{s.Name}' is a signal (read-only)",
        BoundVariableAccess { Variable: LocalSymbol { IsReadOnlyReference: true } l } => $"'{l.Name}' refers to a read-only array element",
        BoundVariableAccess { Variable: LocalSymbol { IsReadOnly: true, IsRef: false } l } => $"'{l.Name}' is a foreach iteration variable",
        BoundVariableAccess { Variable: FieldSymbol { IsWritable: false } f } => $"'{f.Name}' is a readonly data member",
        BoundVariableAccess { Variable: IecFbMemberSymbol { IsWritable: false } m } => $"'{m.Name}' is an output of the IEC function block",
        BoundVariableAccess { Variable: IecVariableSymbol { IsWritable: false } v } => $"'{v.Variable.Name}' is a read-only {v.KindName}",
        BoundVariableAccess { Variable: GlobalSymbol { IsWritable: false } g } => $"'{g.Name}' refers to a read-only IEC symbol",
        BoundVariableAccess { Variable: ParameterSymbol { Mode: ParameterMode.In } p } => $"'{p.Name}' is an 'in' parameter",
        // a field of a struct is writable when the struct is (D-049): not through an 'in' port, a foreach copy, a constant
        BoundVariableAccess { Variable: StructFieldSymbol, Receiver: { } owner } => WhyNotWritable(owner),
        BoundVariableAccess => null,
        BoundConstantArray c => $"'{c.Constant.Name}' is a constant array in code memory",
        BoundElementAccess e => e.Array switch
        {
            BoundVariableAccess { Variable: PortSymbol { RefKind: RefKind.In } p } => $"'{p.Name}' is an 'in' reference array (read-only)",
            _ => WhyNotWritable(e.Array),
        },
        _ => "",
    };

    internal static string DescribeExpr(Expression e) => e switch
    {
        NameExpression n => n.Name.Text,
        MemberAccessExpression m => $"{DescribeExpr(m.Target)}.{m.Member.Text}",
        IndexExpression i => $"{DescribeExpr(i.Target)}[…]",
        BitRangeExpression r => $"{DescribeExpr(r.Target)}[…]",
        ConditionalExpression => "the conditional expression",
        UnaryExpression { Operator: UnaryOperator.AddressOf } u => "&" + DescribeExpr(u.Operand),
        CallExpression c => DescribeExpr(c.Target) + "(…)",
        ReactiveExpression r => DescribeExpr(r.Operand) + " …",
        ThenExpression t => DescribeExpr(t.Operands[0]) + " then …",
        LiteralExpression l => l.Text,
        InterpolatedStringExpression i => i.Text,
        _ => "expression",
    };

    // --- Calls ------------------------------------------------------------------------------------

    private BoundExpression BindCall(CallExpression call, bool isStatement = false, List<BoundLocalDeclaration>? outLocals = null)
    {
        if (call.Target is MemberAccessExpression { Target: MemberAccessExpression task } operation && IsTasksNamespace(task.Target))
            return BindTaskCall(call, operation, task);

        if (_ctx.Projection is { } projection && call.Arguments.Any(a => a.Kind is ArgumentKind.Ref or ArgumentKind.Out))
        {
            Error(AggregateOperand, call.Span, projection.Name, "does not support projections with ref or out parameters");
            return new BoundError(call);
        }

        if (call.Target is NameExpression { Name.Text: "rising" or "falling" or "prev" or "changed" } sample
            && !IsLocalOrMember(sample.Name.Text) && LookupName(sample.Name.Text, _ctx.Lookup).Count == 0)
        {
            return BindSample(call, sample.Name.Text);
        }

        if (call.Target is NameExpression { Name.Text: "duration" or "after" or "every" } timing
            && !IsLocalOrMember(timing.Name.Text) && LookupName(timing.Name.Text, _ctx.Lookup).Count == 0)
        {
            if (isStatement)
            {
                Error(InvalidStatement, call.Span);
                return new BoundError(call);
            }
            return BindTiming(call, timing.Name.Text);
        }

        if (call.Target is NameExpression { Name.Text: "pulse" or "delay" or "blink" or "hold" or "repeat" } generator
            && !IsLocalOrMember(generator.Name.Text) && LookupName(generator.Name.Text, _ctx.Lookup).Count == 0)
        {
            if (isStatement)
            {
                Error(InvalidStatement, call.Span);
                return new BoundError(call);
            }
            return generator.Name.Text switch
            {
                "repeat" => BindRepeat(call),
                "hold" => BindHold(call),
                var other => BindGenerator(call, other),
            };
        }

        if (call.Target is NameExpression { Name.Text: "any" or "all" or "none" or "count" or "sum" or "min" or "max" or "avg" } aggregate
            && !IsLocalOrMember(aggregate.Name.Text) && LookupName(aggregate.Name.Text, _ctx.Lookup).Count == 0)
        {
            if (isStatement)
            {
                Error(InvalidStatement, call.Span);
                return new BoundError(call);
            }
            return BindArrayAggregate(call, aggregate.Name.Text);
        }

        if (call.Target is NameExpression { Name.Text: "clamp" or "saturatingAdd" or "saturatingSub" } limit
            && !IsLocalOrMember(limit.Name.Text) && LookupName(limit.Name.Text, _ctx.Lookup).Count == 0)
        {
            if (isStatement)
            {
                Error(InvalidStatement, call.Span);
                return new BoundError(call);
            }
            return BindIntegerLimit(call, limit.Name.Text);
        }

        if (call.Target is NameExpression { Name.Text: "sin" or "cos" or "tan" or "asin" or "acos" or "atan" or "sqrt" or "exp" or "ln" or "log" or "abs" or "pow" or "deg" or "rad" } math
            && (_ctx.Lookup.Runtime == RuntimeKind.Tangent || !IsLocalOrMember(math.Name.Text) && LookupName(math.Name.Text, _ctx.Lookup).Count == 0))
        {
            if (isStatement)
            {
                Error(InvalidStatement, call.Span);
                return new BoundError(call);
            }
            return BindMathFunction(call, math.Name.Text);
        }

        if (call.Target is NameExpression { Name.Text: "firstCycle" }
            && !IsLocalOrMember("firstCycle") && LookupName("firstCycle", _ctx.Lookup).Count == 0)
        {
            if (!call.Arguments.IsEmpty)
            {
                Error(FirstCycleArguments, call.Span);
                return new BoundError(call);
            }
            if (isStatement || _c.Program is null || _ctx.Callable is null || _ctx.InCompileTimeCondition)
            {
                Error(FirstCycleContext, call.Span);
                return new BoundError(call);
            }
            return new BoundFirstCycle(call);
        }

        if (call.Target is NameExpression { Name.Text: "elapsed" }
            && !IsLocalOrMember("elapsed") && LookupName("elapsed", _ctx.Lookup).Count == 0)
        {
            if (isStatement)
            {
                Error(InvalidStatement, call.Span);
                return new BoundError(call);
            }

            return BindElapsed(call);
        }

        if (call.Target is NameExpression { Name.Text: "nameof" or "countof" or "sizeof" or "implements" } name
            && !IsLocalOrMember(name.Name.Text) && LookupName(name.Name.Text, _ctx.Lookup).Count == 0)
        {
            if (isStatement)
            {
                Error(InvalidStatement, call.Span);
                return new BoundError(call);
            }
            return name.Name.Text == "implements" ? BindImplements(call) : BindIntrospection(call, name.Name.Text);
        }

        // A calendar constructor composes a value from parts; it is not a cast.
        if (call.Target is NameExpression { Name.Text: var typeName } && B.ByName.TryGetValue(typeName, out var builtin))
        {
            if (builtin.Kind is BuiltinKind.Date or BuiltinKind.TimeOfDay or BuiltinKind.DateAndTime && call.Arguments.Length != 1)
                return BindCalendarFromParts(call, builtin);
            Error(UseCastSyntax, call.Span, typeName);
            return new BoundError(call);
        }

        if (call.Target is MemberAccessExpression { Target: var qualifier } json && IsJsonNamespace(qualifier))
        {
            RecordJsonUse((MemberAccessExpression)call.Target);
            return BindJsonCall(call, json.Member.Text);
        }

        var target = call.Target is MemberAccessExpression member
            ? ResolveMember(member, allowArrayMethod: true)
            : Resolve(call.Target);
        switch (target)
        {
            case RType { Type: EnumTypeSymbol or NominalScalarTypeSymbol or StringTypeSymbol or B } type:
                Error(UseCastSyntax, call.Span, type.Type.DisplayName);
                return new BoundError(call);

            case RError:
                foreach (var a in call.Arguments) BindValue(a.Value);
                return new BoundError(call);

            case RArrayMethod group:
                return BindArrayCall(call, group, isStatement);

            case RArrayIntrinsic intrinsic:
                return BindArrayIntrinsic(call, intrinsic, isStatement);

            case RFlagTest flags:
                return BindFlagTest(call, flags);

            case RStringMethod method:
                return BindStringMethod(call, method, isStatement);

            case RFlagUpdate flags:
                return BindFlagUpdateCall(call, flags);

            case RProjectedMethod projected:
                return BindProjectedMethod(call, projected);

            case RCallable { Callee: CallableSymbol callee, Receiver: var receiver }:
            {
                if (callee.ConditionalSymbol is { } symbol && !IsConditionalSymbolDefined(symbol, call.Span.StartOffset))
                {
                    return BindOmittedCall(callee, call);
                }
                var args = BindArguments(callee, call, outLocals);
                RecordEdge(callee, call, receiver);
                return new BoundCall(call, callee.ReturnType, receiver, callee, args);
            }

            case RCallable { Callee: IecFunctionSymbol fn }:
            {
                var args = BindIecFunctionArguments(fn, call);
                RecordEdge(fn, call);
                if (fn.ReturnType.IsError)
                {
                    Error(IecTypeNotSupported, call.Target.Span, fn.Name, fn.Pou.ReturnType ?? "?");
                }

                return new BoundIecFunctionCall(call, fn.ReturnType, fn, args);
            }

            case RExpr { Expr: { Type: IecFbTypeSymbol fb } instance }:
                RecordEdge(fb, call, instance);
                return BindFbCall(call, instance, fb);

            case RExpr { Expr: { Type.IsError: true } }:
                return new BoundError(call);

            default:
                Error(NotCallable, call.Target.Span, DescribeExpr(call.Target));
                foreach (var a in call.Arguments) BindValue(a.Value);
                return new BoundError(call);
        }
    }

    /// <summary>
    /// D-072: sin, cos, tan, asin, acos, atan, sqrt, exp, ln, log, abs, deg, rad of one float or double (the result has its type)
    /// and pow of two. Small integer types and exactly representable integer constants convert to float as everywhere else;
    /// abs also takes a signed integer (short and sbyte become int). A constant argument is folded unless the result is not
    /// a finite number: then the instruction runs and the PLC decides (acos(2.0), sqrt(-1.0), ln(0.0)).
    /// </summary>
    private BoundExpression BindMathFunction(CallExpression call, string name)
    {
        var count = name == "pow" ? 2 : 1;
        if (call.Arguments.Length != count)
        {
            Error(ArgumentCount, call.Span, name, count, call.Arguments.Length);
            return new BoundError(call);
        }

        foreach (var argument in call.Arguments)
        {
            if (argument.Kind == ArgumentKind.Positional) continue;
            Error(ArgumentMode, argument.Span, "value", "as a positional value");
            return new BoundError(call);
        }

        var first = call.Arguments[0].Value;
        var value = BindValue(first);
        if (value.Type.IsError) return new BoundError(call);
        if (name == "abs" && value.Type is B { IsInteger: true, IsSigned: true })
        {
            if (value.Type != B.Int) value = Convert(value, B.Int, first);
            return new BoundMathFunction(call, MathFunction.Abs, value,
                value.ConstantValue is long n && n != int.MinValue ? Math.Abs(n) : null);
        }

        if (name == "abs" && value.Type is B { IsInteger: true })
        {
            Error(IntegerLimitType, first.Span, name, value.Type.DisplayName, "a float, double or signed integer");
            return new BoundError(call);
        }

        value = RealOperand(value, first, name);
        if (value.Type.IsError) return new BoundError(call);

        if (name == "pow")
        {
            var second = call.Arguments[1].Value;
            var exponent = BindValue(second);
            if (exponent.Type.IsError) return new BoundError(call);
            exponent = RealOperand(exponent, second, name);
            if (exponent.Type.IsError) return new BoundError(call);
            var type = value.Type == B.Double || exponent.Type == B.Double ? B.Double : B.Float;
            value = Convert(value, type, first);
            exponent = Convert(exponent, type, second);
            if (value.Type.IsError || exponent.Type.IsError) return new BoundError(call);
            object? folded = value.ConstantValue is double x && exponent.ConstantValue is double y
                ? FoldReal(Math.Pow(x, y), type == B.Float) : null;
            return new BoundPower(call, value, exponent, folded);
        }

        var function = name switch
        {
            "sin" => MathFunction.Sin, "cos" => MathFunction.Cos, "tan" => MathFunction.Tan,
            "asin" => MathFunction.Asin, "acos" => MathFunction.Acos, "atan" => MathFunction.Atan,
            "sqrt" => MathFunction.Sqrt, "exp" => MathFunction.Exp, "ln" => MathFunction.Ln, "log" => MathFunction.Log,
            "abs" => MathFunction.Abs, "deg" => MathFunction.Deg, _ => MathFunction.Rad,
        };
        if (function == MathFunction.Tan && _ctx.Lookup.Runtime != RuntimeKind.Tangent)
        {
            var single = value.Type == B.Float;
            if (value.ConstantValue is double angle)
            {
                var result = double.IsFinite(angle) ? Math.Tan(angle) : double.NaN;
                return new BoundLiteral(call, value.Type, single ? (double)(float)result : result);
            }

            var helper = _c.Functions.Single(f => f.Name == (single ? TangentRuntime.SingleFunction : TangentRuntime.DoubleFunction)
                && f.Context.Runtime == RuntimeKind.Tangent);
            RecordEdge(helper, call);
            return new BoundCall(call, value.Type, null, helper, [new BoundArgument(value, RefKind.None, 0)]);
        }
        return new BoundMathFunction(call, function, value, FoldMath(function, value.Type == B.Float, value.ConstantValue));
    }

    /// <summary>The operand as a float or double; the diagnostic TK2067 for an <c>int</c>, <c>uint</c> variable or another type.</summary>
    private BoundExpression RealOperand(BoundExpression value, Expression syntax, string name)
    {
        if (value.Type is B { Kind: BuiltinKind.Float or BuiltinKind.Double }) return value;
        var convertible = value.Type is B { IsInteger: true } integer
            && (value.ConstantValue is long || integer.Kind is not (BuiltinKind.Int or BuiltinKind.UInt));
        if (!convertible)
        {
            Error(IntegerLimitType, syntax.Span, name, value.Type.DisplayName, "a float or double");
            return new BoundError(syntax);
        }

        return Convert(value, B.Float, syntax);
    }

    private static object? FoldReal(double result, bool single)
    {
        if (single) result = (float)result;
        return double.IsFinite(result) ? result : null;
    }

    private static object? FoldMath(MathFunction function, bool single, object? constant)
    {
        if (constant is not double x || !double.IsFinite(x)) return null;
        double result;
        switch (function)
        {
            case MathFunction.Deg:
            case MathFunction.Rad:
                var factor = function == MathFunction.Deg ? 180.0 / Math.PI : Math.PI / 180.0;
                result = single ? (float)x * (float)factor : x * factor; // the PLC multiplies in the type of the operand
                break;
            case MathFunction.Sin: result = Math.Sin(x); break;
            case MathFunction.Cos: result = Math.Cos(x); break;
            case MathFunction.Tan: result = Math.Tan(x); break;
            case MathFunction.Asin: result = Math.Asin(x); break;
            case MathFunction.Acos: result = Math.Acos(x); break;
            case MathFunction.Atan: result = Math.Atan(x); break;
            case MathFunction.Exp: result = Math.Exp(x); break;
            case MathFunction.Ln: result = Math.Log(x); break;
            case MathFunction.Log: result = Math.Log10(x); break;
            case MathFunction.Abs: result = Math.Abs(x); break;
            default: result = Math.Sqrt(x); break;
        }

        return FoldReal(result, single);
    }

    private BoundExpression BindIntegerLimit(CallExpression call, string name)
    {
        var isClamp = name == "clamp";
        string[] parameters = isClamp ? ["value", "lower", "upper"] : ["left", "right"];
        if (call.Arguments.Length != parameters.Length)
        {
            Error(ArgumentCount, call.Span, name, parameters.Length, call.Arguments.Length);
            return new BoundError(call);
        }

        for (var i = 0; i < parameters.Length; i++)
        {
            var argument = call.Arguments[i];
            if (argument.Kind == ArgumentKind.Positional) continue;
            Error(ArgumentMode, argument.Span, parameters[i], "as a positional value");
            return new BoundError(call);
        }

        var value = BindValue(call.Arguments[0].Value);
        if (value.Type.IsError) return new BoundError(call);
        var real = isClamp && value.Type is B { Kind: BuiltinKind.Float or BuiltinKind.Double };
        // T04: time is limited only on request, by the saturating functions; its operators behave like those of int
        if (value.Type is not B type || !(type.IsInteger || real || !isClamp && type.Kind == BuiltinKind.Time))
        {
            Error(IntegerLimitType, call.Arguments[0].Value.Span, name, value.Type.DisplayName,
                isClamp ? "an integer, float or double" : "an integer or time");
            return new BoundError(call);
        }

        if (isClamp) return BindIntegerClamp(call, value, type);

        var right = Convert(BindValue(call.Arguments[1].Value), type, call.Arguments[1].Value);
        if (right.Type.IsError) return new BoundError(call);
        var op = name == "saturatingAdd" ? BinaryOperator.Add : BinaryOperator.Subtract;
        var (min, max) = type.IntegerRange;
        long? constant = value.ConstantValue is long leftNumber && right.ConstantValue is long rightNumber
            ? Math.Clamp(op == BinaryOperator.Add ? leftNumber + rightNumber : leftNumber - rightNumber, min, max)
            : null;
        return new BoundSaturatingArithmetic(call, value, right, op, constant);
    }

    private BoundExpression BindIntegerClamp(CallExpression call, BoundExpression value, B type)
    {
        var lo = call.Arguments[1].Value;
        var hi = call.Arguments[2].Value;
        var lower = Convert(BindValue(lo), type, lo);
        var upper = Convert(BindValue(hi), type, hi);
        if (lower.Type.IsError || upper.Type.IsError) return new BoundError(call);

        // Reversed constant bounds are a mistake; reversed run-time bounds give the upper one (like IEC LIMIT).
        if (lower.ConstantValue is { } min && upper.ConstantValue is { } max && IsBelow(max, min))
        {
            Error(ClampReversedBounds, SourceSpan.Cover(lo.Span, hi.Span));
            return new BoundError(call);
        }

        return new BoundClamp(call, value, lower, upper, FoldClamp(value.ConstantValue, lower.ConstantValue, upper.ConstantValue));
    }

    private static bool IsBelow(object left, object right) => (left, right) switch
    {
        (long a, long b) => a < b,
        (double a, double b) => a < b,
        _ => false,
    };

    /// <summary>A NaN value or bound gives NaN; otherwise the lower bound applies first, then the upper one.</summary>
    private static object? FoldClamp(object? value, object? lower, object? upper)
    {
        if (value is null || lower is null || upper is null) return null;
        foreach (var operand in (ReadOnlySpan<object>)[value, lower, upper])
        {
            if (operand is double d && double.IsNaN(d)) return operand;
        }

        var raised = IsBelow(value, lower) ? lower : value;
        return IsBelow(upper, raised) ? upper : raised;
    }

    private BoundExpression BindFlagTest(CallExpression call, RFlagTest test)
    {
        var name = test.All ? "HasAll" : "HasAny";
        if (BindFlagMask(call, test.Type, name) is not { } mask) return new BoundError(call);

        // All bits are present iff the mask has no bits outside the receiver. Both operands are used once.
        var receiver = test.All ? Complement(call, test.Receiver, test.Type.Underlying) : test.Receiver;
        var intersection = new BoundBinary(call, test.Type, BinaryOperator.BitwiseAnd, receiver, mask,
            FoldBinary(call, BinaryOperator.BitwiseAnd, receiver.ConstantValue, mask.ConstantValue, test.Type));
        var comparison = test.All ? BinaryOperator.Equal : BinaryOperator.NotEqual;
        return new BoundBinary(call, B.Bool, comparison, intersection, new BoundLiteral(call, test.Type, 0L),
            FoldBinary(call, comparison, intersection.ConstantValue, 0L, B.Bool));
    }

    private BoundExpression BindFlagUpdateCall(CallExpression call, RFlagUpdate update)
    {
        if (BindFlagMask(call, update.Type, update.Name) is not { } mask) return new BoundError(call);
        var op = update.Name switch
        {
            "Set" => BinaryOperator.BitwiseOr,
            "Clear" => BinaryOperator.BitwiseAnd,
            "Toggle" => BinaryOperator.BitwiseXor,
            _ => throw new InvalidOperationException(update.Name),
        };
        if (update.Name == "Clear") mask = Complement(call, mask, update.Type.Underlying);
        return BindFlagUpdate(call, ((MemberAccessExpression)call.Target).Target, update.Receiver, op, mask);
    }

    private BoundExpression? BindFlagMask(CallExpression call, EnumTypeSymbol type, string name)
    {
        if (call.Arguments.Length != 1)
        {
            Error(ArgumentCount, call.Span, name, 1, call.Arguments.Length);
            foreach (var argument in call.Arguments) BindValue(argument.Value);
            return null;
        }

        var argumentSyntax = call.Arguments[0];
        var mask = Convert(BindValue(argumentSyntax.Value), type, argumentSyntax.Value);
        if (argumentSyntax.Kind != ArgumentKind.Positional)
        {
            Error(ArgumentMode, argumentSyntax.Span, "mask", "as a positional value");
            return null;
        }
        return mask.Type.IsError ? null : mask;
    }

    private BoundExpression BindArrayCall(CallExpression call, RArrayMethod group, bool isStatement)
    {
        var method = group.Method;
        var reason = !method.ReturnsVoid ? "requires a void method"
            : !isStatement ? "can only be used as a statement"
            : group.Collection is not (BoundVariableAccess or BoundElementAccess) ? "requires an addressable array"
            : method.Parameters.Any(p => p.RefKind is RefKind.Ref or RefKind.Out) ? "does not support ref or out parameters"
            : null;
        if (reason is not null)
        {
            Error(ArrayCall, call.Target.Span, reason);
            return new BoundError(call);
        }

        if (method.ConditionalSymbol is { } symbol && !IsConditionalSymbolDefined(symbol, call.Span.StartOffset))
        {
            return BindOmittedCall(method, call);
        }

        var args = BindArguments(method, call);
        RecordEdge(method, call, group.Collection, elements: true);
        return new BoundArrayCall(call, group.Collection, method, args);
    }

    private BoundExpression BindArrayAggregate(CallExpression call, string name)
    {
        if (_ctx.Projection is not null)
        {
            Error(AggregateOperand, call.Span, name, "cannot be nested inside a per-element projection");
            return new BoundError(call);
        }
        if (_ctx.Callable is null || _ctx.InCompileTimeCondition)
        {
            Error(AggregateOperand, call.Span, name, "requires a run-time value expression");
            return new BoundError(call);
        }
        var allowsFallback = name is "min" or "max" or "avg";
        if (call.Arguments.Length is < 1 or > 2 || call.Arguments[0] is not { Kind: ArgumentKind.Positional, Value: var operand }
            || (call.Arguments.Length == 2 && (!allowsFallback || call.Arguments[1] is not { Kind: ArgumentKind.Named, Name.Text: "empty" })))
        {
            var expected = allowsFallback ? "requires one positional projection followed by an optional 'empty:' fallback"
                : "requires one positional projection";
            Error(AggregateOperand, call.Span, name, expected);
            return new BoundError(call);
        }

        var context = new AggregateProjection(name);
        BoundExpression projection;
        _ctx.Projection = context;
        try
        {
            projection = BindValue(operand);
        }
        finally
        {
            _ctx.Projection = null;
        }

        var type = projection.Type;
        if (type.IsError) return new BoundError(call);
        if (context.Collection is not { Type: ArrayTypeSymbol array } collection || context.Element is not { } element)
        {
            Error(AggregateOperand, call.Span, name, "requires a projection from one array");
            return new BoundError(call);
        }
        if (InputSource(collection) is { } input) RecordEdge(input, call, collection, elements: true);

        var operation = name switch
        {
            "any" => ArrayAggregate.Any,
            "all" => ArrayAggregate.All,
            "none" => ArrayAggregate.None,
            "count" => ArrayAggregate.Count,
            "sum" => ArrayAggregate.Sum,
            "min" => ArrayAggregate.Min,
            "max" => ArrayAggregate.Max,
            "avg" => ArrayAggregate.Average,
            _ => throw new InvalidOperationException(name),
        };
        var needsBool = operation is ArrayAggregate.Any or ArrayAggregate.All or ArrayAggregate.None or ArrayAggregate.Count;
        if (needsBool ? type != B.Bool : type is not B { IsNumeric: true })
        {
            var kind = needsBool ? "bool" : "numeric";
            var subject = operand switch
            {
                CallExpression { Target: MemberAccessExpression } when projection is BoundCall => "method",
                MemberAccessExpression => "member",
                _ => "expression",
            };
            Error(AggregateOperand, operand.Span, name, $"requires a {kind} {subject}");
            return new BoundError(call);
        }
        if (allowsFallback && array.Length is not > 0 && call.Arguments.Length == 1)
        {
            Error(AggregateOperand, operand.Span, name, "requires an 'empty:' fallback for an array without a fixed positive length");
            return new BoundError(call);
        }

        var result = operation switch
        {
            ArrayAggregate.Count => B.Int,
            ArrayAggregate.Average => B.Double,
            ArrayAggregate.Sum when type is B { IsInteger: true, Size: < 4 } => B.Int,
            _ => type,
        };
        BoundExpression? fallback = null;
        if (call.Arguments.Length == 2)
        {
            var syntax = call.Arguments[1].Value;
            fallback = Convert(BindValue(syntax), result, syntax);
        }
        return new BoundArrayAggregate(call, result, operation, collection, element, projection, [.. context.Calls], fallback);
    }

    private Resolved ResolveProjectedMember(MemberAccessExpression member, BoundExpression collection,
        ArrayTypeSymbol array, AggregateProjection projection, bool isCallTarget)
    {
        if (collection is not (BoundVariableAccess or BoundElementAccess))
        {
            Error(AggregateOperand, member.Span, projection.Name, "requires a projection on the elements of an addressable array");
            return new RError();
        }
        if (projection.Collection is null)
        {
            projection.Collection = collection;
            projection.Element = new LocalSymbol("<aggregate element>", member.Target.Span, isRef: false, isReadOnly: true)
                { Type = array.Element };
        }
        else if (!SameProjectionPlace(projection.Collection, collection))
        {
            Error(AggregateOperand, member.Span, projection.Name, "requires all projected members to use the same statically identifiable array");
            return new RError();
        }

        // The dependency graph resolves getters of the element to the elements of this array, like in foreach.
        _dependencyAliases[projection.Element!] = (projection.Collection!, true);
        var receiver = new BoundVariableAccess(member.Target, null, projection.Element!);
        var stringMethod = isCallTarget && BuiltinMembers.IsString(array.Element)
            && BuiltinMembers.Find(array.Element, member.Member.Text, isStatic: false) is { Kind: BuiltinMemberKind.Method };
        var target = ResolveMember(member, new RExpr(receiver), allowArrayMethod: stringMethod);
        switch (target)
        {
            case RStringMethod:
                return target;
            case RError:
            case RExpr when !isCallTarget:
                return target;
            case RCallable { Callee: MethodSymbol method } when isCallTarget:
                return new RProjectedMethod(method, receiver);
            default:
                Error(AggregateOperand, member.Span, projection.Name, "requires a readable member or a method call");
                return new RError();
        }
    }

    // Compare resolved storage and selectors, not source spelling or run-time values.
    private static bool SameProjectionPlace(BoundExpression? left, BoundExpression? right) => (left, right) switch
    {
        (null, null) => true,
        (BoundVariableAccess a, BoundVariableAccess b) =>
            ReferenceEquals(a.Variable, b.Variable) && SameProjectionPlace(a.Receiver, b.Receiver),
        (BoundElementAccess a, BoundElementAccess b) =>
            SameProjectionPlace(a.Array, b.Array) && SameProjectionIndex(a.Index, b.Index),
        _ => false,
    };

    private static bool SameProjectionIndex(BoundExpression left, BoundExpression right) =>
        left.ConstantValue is long ordinal && right.ConstantValue is long other
            ? ordinal == other
            : SameSelectorExpression(left, right);

    // Only expressions with known evaluation rules can establish identity. In particular, two calls may return different indices.
    private static bool SameSelectorExpression(BoundExpression left, BoundExpression right)
    {
        if (left.Type.IsError || right.Type.IsError || !left.Type.IsSameType(right.Type)) return false;

        return (left, right) switch
        {
            ({ ConstantValue: double a }, { ConstantValue: double b }) =>
                BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b),
            ({ ConstantValue: { } a }, { ConstantValue: { } b }) => Equals(a, b),
            (BoundVariableAccess, BoundVariableAccess) or (BoundElementAccess, BoundElementAccess) =>
                SameProjectionPlace(left, right),
            (BoundArrayIndex a, BoundArrayIndex b) => a.Dimensions.SequenceEqual(b.Dimensions)
                && a.Indices.Zip(b.Indices).All(pair => SameProjectionIndex(pair.First, pair.Second)),
            (BoundUnary a, BoundUnary b) => a.Operator == b.Operator && SameSelectorExpression(a.Operand, b.Operand),
            (BoundRealPredicate a, BoundRealPredicate b) => a.Predicate == b.Predicate
                && SameSelectorExpression(a.Receiver, b.Receiver),
            (BoundBinary a, BoundBinary b) => a.Operator == b.Operator
                && SameSelectorExpression(a.Left, b.Left) && SameSelectorExpression(a.Right, b.Right),
            (BoundBitSelection a, BoundBitSelection b) => a.Low == b.Low && a.Width == b.Width
                && SameSelectorExpression(a.Receiver, b.Receiver)
                && (a.DynamicIndex is null ? b.DynamicIndex is null
                    : b.DynamicIndex is not null && SameSelectorExpression(a.DynamicIndex, b.DynamicIndex)),
            (BoundComparisonSequence a, BoundComparisonSequence b) => a.Kind == b.Kind
                && a.Comparisons.Select(c => c.Operator).SequenceEqual(b.Comparisons.Select(c => c.Operator))
                && a.Operands.Zip(b.Operands).All(pair => SameSelectorExpression(pair.First, pair.Second)),
            (BoundConversion a, BoundConversion b) => a.IsExplicit == b.IsExplicit && SameSelectorExpression(a.Operand, b.Operand),
            (BoundConditional a, BoundConditional b) => SameSelectorExpression(a.Condition, b.Condition)
                && SameSelectorExpression(a.WhenTrue, b.WhenTrue) && SameSelectorExpression(a.WhenFalse, b.WhenFalse),
            _ => false,
        };
    }

    private BoundExpression BindProjectedMethod(CallExpression call, RProjectedMethod projected)
    {
        var projection = _ctx.Projection!;
        if (projected.Method.Parameters.Any(p => p.RefKind is RefKind.Ref or RefKind.Out))
        {
            Error(AggregateOperand, call.Span, projection.Name, "does not support projections with ref or out parameters");
            return new BoundError(call);
        }

        // Arguments are bound outside the projection, where there is no implicit element.
        _ctx.Projection = null;
        try
        {
            var arguments = BindArguments(projected.Method, call);
            RecordEdge(projected.Method, call, projection.Collection, elements: true);
            var bound = new BoundCall(call, projected.Method.ReturnType, projected.Receiver, projected.Method, arguments);
            if (!arguments.IsEmpty) projection.Calls.Add(bound);
            return bound;
        }
        finally
        {
            _ctx.Projection = projection;
        }
    }

    private BoundExpression BindOmittedCall(CallableSymbol callee, CallExpression call)
    {
        var wasOmitting = _ctx.OmittingCallArguments;
        _ctx.OmittingCallArguments = true;
        try
        {
            BindArguments(callee, call);
        }
        finally
        {
            _ctx.OmittingCallArguments = wasOmitting;
        }
        return new BoundOmittedCall(call, callee.ReturnType);
    }

    private ComponentTypeSymbol? StatefulOwner(string operation, Node syntax)
    {
        if (_ctx.This is { } owner && _ctx.Callable is MethodSymbol && !_ctx.InCompileTimeCondition
            && !HasAttribute(owner.Attributes, IecExportAttribute))
        {
            return owner;
        }
        Error(StateNeedsInstance, syntax.Span, operation);
        return null;
    }

    private BoundExpression BindTiming(CallExpression call, string name)
    {
        if (_ctx.Projection is { } projection)
        {
            Error(AggregateOperand, call.Span, projection.Name, "does not support stateful operators within a per-element projection");
            return new BoundError(call);
        }
        var owner = StatefulOwner(name, call);
        if (owner is null) return new BoundError(call);

        var operation = name switch
        {
            "duration" => TimingOperator.Duration,
            "after" => TimingOperator.After,
            "every" => TimingOperator.Every,
            _ => throw new InvalidOperationException(name),
        };
        var hasCondition = operation != TimingOperator.Every;
        var hasInterval = operation != TimingOperator.Duration;
        if (call.Arguments.Length != (operation == TimingOperator.After ? 2 : 1)
            || call.Arguments.Any(a => a.Kind != ArgumentKind.Positional))
        {
            var expected = operation switch
            {
                TimingOperator.Duration => "requires one positional bool condition",
                TimingOperator.After => "requires a bool condition and a positive constant time interval",
                _ => "requires one positive constant time interval",
            };
            Error(TimingOperand, call.Span, name, expected);
            return new BoundError(call);
        }

        var condition = hasCondition ? BindCondition(call.Arguments[0].Value) : null;
        if (condition is not null && condition.Type != B.Bool) return new BoundError(call);

        long interval = 0;
        if (hasInterval)
        {
            var argument = call.Arguments[^1].Value;
            var value = BindValue(argument);
            if (value.Type.IsError) return new BoundError(call);
            if (value.Type != B.Time || value.ConstantValue is not long milliseconds || milliseconds <= 0)
            {
                Error(TimingOperand, argument.Span, name, "requires a positive constant time interval");
                return new BoundError(call);
            }
            interval = milliseconds;
        }

        if (_ctx.OmittingCallArguments)
            return new BoundOmittedCall(call, operation == TimingOperator.Duration ? B.Time : B.Bool);

        var timing = new BoundTiming(call, operation, condition, interval,
            AllocateFlag(owner), owner.AllocateState(B.UInt), owner.AllocateState(B.UInt));
        if (operation == TimingOperator.Duration)
            owner.Timers.Add(new(false, timing.ActiveSlot, -1, timing.TimestampSlot, timing.ElapsedSlot));
        return timing;
    }

    private BoundExpression BindSample(CallExpression call, string name)
    {
        if (_ctx.Projection is { } projection)
        {
            Error(AggregateOperand, call.Span, projection.Name, "does not support stateful operators within a per-element projection");
            return new BoundError(call);
        }
        var owner = StatefulOwner(name, call);
        if (owner is null) return new BoundError(call);
        bool isEdge = name is "rising" or "falling";
        var diagnostic = isEdge ? EdgeOperand : SampleOperand;
        if (call.Arguments.Length != 1 || call.Arguments[0] is not { Kind: ArgumentKind.Positional } argument)
        {
            Error(diagnostic, call.Span, name);
            return new BoundError(call);
        }

        var operand = BindValue(argument.Value);
        if (operand.Type.IsError) return new BoundError(call);
        if (isEdge ? operand.Type != B.Bool : !operand.Type.IsValue)
        {
            Error(diagnostic, argument.Span, name);
            return new BoundError(call);
        }

        var operation = name switch
        {
            "rising" => SampleOperator.Rising,
            "falling" => SampleOperator.Falling,
            "prev" => SampleOperator.Previous,
            "changed" => SampleOperator.Changed,
            _ => throw new InvalidOperationException(name),
        };
        if (_ctx.OmittingCallArguments)
        {
            return new BoundOmittedCall(call, operation == SampleOperator.Previous ? operand.Type : B.Bool);
        }
        if (operation == SampleOperator.Rising)
        {
            // D-066: one bit, the previous value, which is true until the first sample, so that the first sample is no edge
            var previous = AllocateFlag(owner);
            owner.StateStartsTrue.Add(previous);
            return new BoundSample(call, operand, operation, -1, previous);
        }
        // R3-01: a narrow integer keeps its 32-bit intermediate in the slot (IrLowering.SampleStorage)
        var stored = operand.Type == B.Byte || operand.Type == B.SByte || operand.Type == B.Short || operand.Type == B.UShort
            ? B.Int : operand.Type;
        return new BoundSample(call, operand, operation, AllocateFlag(owner), owner.AllocateState(stored));
    }

    private BoundExpression BindIntrospection(CallExpression call, string operation)
    {
        bool isNameof = operation == "nameof";
        bool isSizeof = operation == "sizeof";
        if (call.Arguments.Length != 1 || call.Arguments[0] is not { Kind: ArgumentKind.Positional, Value: var path }
            || !IsSymbolPath(path))
        {
            var expected = operation switch
            {
                "nameof" => "one positional symbol name or member path",
                "sizeof" => "one positional type name or variable path",
                _ => "one positional fixed-size array name or member path",
            };
            Error(IntrospectionArgument, call.Span, operation, expected);
            return new BoundError(call);
        }

        Resolved resolved;
        var wasCompileTime = _ctx.InCompileTimeCondition;
        var wasIntrospection = _ctx.InIntrospection;
        _ctx.InCompileTimeCondition = true;
        _ctx.InIntrospection = true;
        try
        {
            resolved = isNameof || isSizeof ? ResolveTypedSymbolPath(path) : Resolve(path);
        }
        finally
        {
            _ctx.InCompileTimeCondition = wasCompileTime;
            _ctx.InIntrospection = wasIntrospection;
        }
        if (resolved is RError or RExpr { Expr.Type.IsError: true })
        {
            return new BoundError(call);
        }
        if (isNameof)
        {
            var name = path is MemberAccessExpression member ? member.Member.Text : ((NameExpression)path).Name.Text;
            if (name.Length > StringTypeSymbol.MaxCapacity)
            {
                Error(StringLiteralEncoding, path.Span, "is longer than 255 characters");
                return new BoundError(call);
            }
            return new BoundLiteral(call, new StringTypeSymbol(name.Length), name);
        }
        if (isSizeof)
        {
            var type = resolved switch
            {
                RType t => t.Type,
                RExpr { Expr: BoundVariableAccess { Variable.RefKind: RefKind.None } variable } => variable.Type,
                _ => null,
            };
            if (type is not null && ByteSize(type) is { } size)
            {
                return new BoundLiteral(call, B.Int, size);
            }

            if ((type is ArrayTypeSymbol sized ? sized.Element : type) is StructTypeSymbol data && _activeStructs.Contains(data))
            {
                Error(IntrospectionArgument, path.Span, operation, $"a type whose size does not depend on this expression, unlike struct '{data.FullName}'");
                return new BoundError(call);
            }

            Error(IntrospectionArgument, path.Span, operation,
                "a value type, a Takt struct or a fixed array of them with a known memory layout whose size fits in int "
                + "(not a type or program, a reference or an IEC struct; in a struct a bool array must start at an even byte)");
            return new BoundError(call);
        }
        if (resolved is RExpr { Expr.Type: ArrayTypeSymbol { Length: { } length } })
        {
            return new BoundLiteral(call, B.Int, (long)length);
        }

        Error(IntrospectionArgument, path.Span, operation, "an array whose length is known at compile time");
        return new BoundError(call);
    }

    private BoundExpression BindImplements(CallExpression call)
    {
        if (call.Arguments.Length != 2
            || call.Arguments[0] is not { Kind: ArgumentKind.Positional, Value: var subject } || !IsSymbolPath(subject)
            || call.Arguments[1] is not { Kind: ArgumentKind.Positional, Value: var contract } || !IsSymbolPath(contract))
        {
            Error(IntrospectionArgument, call.Span, "implements", "two positional arguments: a type or variable path and an interface name");
            return new BoundError(call);
        }

        var source = ResolveTypedSymbolPath(subject);
        var target = ResolveTypedSymbolPath(contract);
        if (source is RError || target is RError) return new BoundError(call);

        var type = source switch
        {
            RType t => t.Type,
            RExpr { Expr: BoundVariableAccess value } => value.Type,
            _ => null,
        };
        if (type is null)
        {
            Error(IntrospectionArgument, subject.Span, "implements", "a type name or variable path as its first argument");
            return new BoundError(call);
        }
        if (type.IsError) return new BoundError(call);

        if (target is not RType { Type: InterfaceSymbol iface })
        {
            Error(IntrospectionArgument, contract.Span, "implements", "an interface name as its second argument");
            return new BoundError(call);
        }

        return ImplementsResult(call, type, iface);
    }

    private BoundExpression BindImplements(ImplementsExpression test)
    {
        Resolved source;
        var wasCompileTime = _ctx.InCompileTimeCondition;
        _ctx.InCompileTimeCondition = true;
        try
        {
            source = ResolveTypedSymbolPath(test.Subject);
        }
        finally
        {
            _ctx.InCompileTimeCondition = wasCompileTime;
        }
        if (source is RError) return new BoundError(test);

        var type = source switch
        {
            RType t => t.Type,
            RExpr e => e.Expr.Type,
            RConstant c => c.Symbol.Type,
            _ => null,
        };
        if (type is null || type == B.Void)
        {
            Error(IntrospectionArgument, test.Subject.Span, "implements", "a type name or value expression as its left operand");
            return new BoundError(test);
        }
        if (type.IsError) return new BoundError(test);

        var name = test.InterfaceName;
        var target = ResolveType(new TypeReference(name, false, null, name.Span), _ctx.Lookup);
        if (target is InterfaceSymbol iface) return ImplementsResult(test, type, iface);
        if (!target.IsError)
        {
            Error(IntrospectionArgument, name.Span, "implements", "an interface name as its right operand");
        }
        return new BoundError(test);
    }

    // The declared interface itself is guaranteed. A reference does not reveal its concrete target type.
    private static BoundLiteral ImplementsResult(Node syntax, TypeSymbol type, InterfaceSymbol iface) =>
        new(syntax, B.Bool, type == iface || type is ComponentTypeSymbol component && component.Interfaces.Contains(iface));

    /// <summary>
    /// Bytes a value occupies on the target (L40), or null when the layout is not reliably known. A variable of bool
    /// type reports 1; a bool array is packed into bits, rounded up to whole bytes.
    /// </summary>
    private long? ByteSize(TypeSymbol type)
    {
        if (type is ArrayTypeSymbol array)
        {
            if (array.Length is null) return null;
            long count = 1;
            foreach (var dimension in array.Dimensions)
            {
                count *= dimension.Length; // in long: ArrayTypeSymbol.Length may have wrapped
                if (count > int.MaxValue) return null;
            }

            if (IsBoolType(array.Element)) return (count + 7) / 8;
            return ByteSize(array.Element) is { } each && each * count <= int.MaxValue ? each * count : null;
        }

        return type switch
        {
            B { Kind: BuiltinKind.String } => StringTypeSymbol.DefaultCapacity + 1,
            StringTypeSymbol text => text.Capacity + (text.IsTracked ? 2 : 1),
            StructTypeSymbol { IsIec: false } data => StructByteSize(data),
            _ when IsBoolType(type) => 1,
            _ when type.Representation is { Kind: not BuiltinKind.Void, Size: var size } => size,
            _ => null,
        };
    }

    private static bool IsBoolType(TypeSymbol type) => type.Representation is { Kind: BuiltinKind.Bool };

    private readonly HashSet<StructTypeSymbol> _sizingStructs = [];

    /// <summary>
    /// Layout of a <c>#struct</c> (maps of Mosaic builds, F2 and K): members follow each other without alignment,
    /// consecutive bool members share bytes bit by bit, any other member (also a nested struct) starts a new byte.
    /// A bool array is declared <c>aligned</c>; its place at an odd offset is not verified, so such a size is unknown.
    /// </summary>
    private long? StructByteSize(StructTypeSymbol data)
    {
        if (!EnsureStructFields(data) || !_sizingStructs.Add(data)) return null;
        try
        {
            if (data.Fields.Count == 0) return 1; // the backend adds one member to an empty layout
            long bytes = 0;
            var bits = 0;
            foreach (var field in data.Fields)
            {
                if (IsBoolType(field.Type))
                {
                    if (bits == 0) bytes++;
                    bits = (bits + 1) % 8;
                    continue;
                }

                bits = 0;
                if (field.Type is ArrayTypeSymbol flags && IsBoolType(flags.Element) && bytes % 2 != 0) return null;
                if (ByteSize(field.Type) is not { } size) return null;
                bytes += size;
                if (bytes > int.MaxValue) return null;
            }

            return bytes;
        }
        finally
        {
            _sizingStructs.Remove(data);
        }
    }

    private static bool IsSymbolPath(Expression path) => path switch
    {
        NameExpression => true,
        MemberAccessExpression member => IsSymbolPath(member.Target),
        _ => false,
    };

    private Resolved ResolveTypedSymbolPath(Expression path) =>
        path is NameExpression { Name.Text: var simple } && !IsLocalOrMember(simple)
            && B.ByName.TryGetValue(simple, out var builtin) ? new RType(builtin) : Resolve(path);

    /// <summary>
    /// D-053: value of a constant real expression in double precision, from the literal texts rather than from their
    /// REAL-rounded values (<c>double d = 0.1;</c> is the double 0.1, <c>1.0 / 3.0</c> is folded in double). Null when the
    /// expression is not built from literals, + - * / and implicit conversions only.
    /// </summary>
    private static double? ExactDouble(BoundExpression e)
    {
        switch (e)
        {
            case BoundLiteral { Syntax: LiteralExpression { Kind: LiteralKind.Real, Value: double exact } }:
                return exact;
            case BoundLiteral { Value: long v }:
                return v;
            case BoundLiteral { Value: double d }:
                return d;
            case BoundUnary { Operator: UnaryOperator.Minus } u:
                return -ExactDouble(u.Operand);
            case BoundUnary { Operator: UnaryOperator.Plus } u:
                return ExactDouble(u.Operand);
            case BoundConversion { IsExplicit: false } c:
                return ExactDouble(c.Operand);
            case BoundBinary { Operator: BinaryOperator.Add or BinaryOperator.Subtract or BinaryOperator.Multiply or BinaryOperator.Divide } b
                when b.Type is B { IsNumeric: true }:
            {
                if (ExactDouble(b.Left) is not { } x || ExactDouble(b.Right) is not { } y) return null;
                if (b.Type is B { IsInteger: true }) return b.ConstantValue is long iv ? iv : null;   // integer division stays integer
                var r = b.Operator switch
                {
                    BinaryOperator.Add => x + y,
                    BinaryOperator.Subtract => x - y,
                    BinaryOperator.Multiply => x * y,
                    _ => x / y,
                };
                // A failed LREAL fold must not fall back to a rounded, finite REAL.
                return double.IsFinite(r) ? r : double.NaN;
            }
            default:
                return e.ConstantValue switch { long l => l, double d => d, _ => null };
        }
    }

    private bool IsLocalOrMember(string name) =>
        _ctx.Scopes.Any(s => s.ContainsKey(name)) || _ctx.This?.LookupMember(name) is not null
        || _ctx.This?.Aliases.ContainsKey(name) == true
        || _ctx.EnumInitializer?.TryGetMemberOrdinal(name, out _) == true;

    // A non-finite result cannot become a constant. For a runtime assignment
    // rebuild the operation in LREAL so lowering cannot reuse the REAL fold.
    private static BoundExpression DoubleOperation(BoundExpression value)
    {
        if (ExactDouble(value) is double d && double.IsFinite(d))
            return new BoundLiteral(value.Syntax, B.Double, d);
        return value switch
        {
            BoundBinary b => new BoundBinary(b.Syntax, B.Double, b.Operator,
                DoubleOperation(b.Left), DoubleOperation(b.Right), null),
            BoundUnary u => new BoundUnary(u.Syntax, B.Double, u.Operator, DoubleOperation(u.Operand), null),
            BoundConversion { IsExplicit: false } c => DoubleOperation(c.Operand),
            _ => value,
        };
    }

    private static bool IsJsonTemplate(BoundExpression value) => value switch
    {
        BoundInterpolation template => template.IsJson,
        BoundConditional conditional => IsJsonTemplate(conditional.WhenTrue) || IsJsonTemplate(conditional.WhenFalse),
        BoundSwitchExpression selection => selection.Arms.Any(arm => IsJsonTemplate(arm.Value)),
        _ => false,
    };

    private BoundExpression BindCast(CastExpression cast)
    {
        var target = ResolveType(cast.TargetType, _ctx.Lookup);
        if (target.IsError) return new BoundError(cast);
        if (target is StringTypeSymbol { Capacity: StringTypeSymbol.DefaultCapacity, IsTracked: false })
            target = B.String;

        var value = BindValue(cast.Operand);
        if (value.Type.IsError) return new BoundError(cast);

        // D-050: text/scalar casts use SCNV
        if (target == B.String || value.Type is StringTypeSymbol)
        {
            var other = target == B.String ? value.Type : target;
            if (other is StringTypeSymbol text && target == B.String)
            {
                // The value stays whole and without the flag, unless its target is tracked; a JSON template stays whole or empty in its target (D-112).
                return text.IsTracked && !IsJsonTemplate(value)
                    ? new BoundConversion(cast, new StringTypeSymbol(text.Capacity), value, null, IsExplicit: true)
                    : value;
            }
            if (StringConversion.Code(other) is null)
            {
                Error(CannotConvertExplicit, cast.Span, value.Type.DisplayName, target == B.String ? "string" : target.DisplayName);
                return new BoundError(cast);
            }

            var type = target == B.String ? new StringTypeSymbol(StringTypeSymbol.DefaultCapacity) : target;
            return new BoundConversion(cast, type, value, null, IsExplicit: true);
        }
        // The private calendar helper has already validated the date and computed midnight in LREAL seconds.
        if (target == B.Date && value.Type == B.Double && _ctx.Lookup.Runtime == RuntimeKind.Calendar)
            return new BoundConversion(cast, target, value, value.ConstantValue);

        return BindExplicitScalarConversion(cast, value, target);
    }

    private BoundExpression BindExplicitScalarConversion(Node syntax, BoundExpression value, TypeSymbol target)
    {
        if (value.Type.IsError) return new BoundError(syntax);
        if (!TypeRules.CanConvertExplicit(value.Type, target))
        {
            Error(CannotConvertExplicit, syntax.Span, value.Type.DisplayName, target.DisplayName);
            return new BoundError(syntax);
        }

        object? constant = target.Representation == B.Double && value.Type is B { IsNumeric: true }
            ? ExactDouble(value) : null;
        if (constant is double exact && !double.IsFinite(exact)
            && (value.ConstantValue is not double original || double.IsFinite(original)))
            return new BoundConversion(syntax, target, DoubleOperation(value), null, IsExplicit: true);
        if (constant is null && value.ConstantValue is { } c)
        {
            constant = TypeRules.ConvertConstantExplicit(c, value.Type, target);
            if (constant is null)
            {
                Error(ConstantOutOfRange, syntax.Span, System.Convert.ToString(c, CultureInfo.InvariantCulture) ?? "?", target.DisplayName);
                return new BoundError(syntax);
            }
        }

        return new BoundConversion(syntax, target, value, constant, IsExplicit: true);
    }

    private readonly List<DependencySite> _dependencySites = [];
    private readonly Dictionary<LocalSymbol, (BoundExpression Target, bool Elements)> _dependencyAliases = [];

    private void RecordEdge(Symbol callee, Node site, BoundExpression? receiver = null, bool elements = false, string? kind = null)
    {
        if (!_ctx.InCompileTimeCondition && !_ctx.OmittingCallArguments && _ctx.Callable is { } caller)
        {
            _dependencySites.Add(new(caller, callee, receiver, site.Span, elements, _ctx.ConditionalExecution || elements,
                _ctx.UnreachableExecution, kind));
        }
    }

    private T BindBranch<T>(Func<T> bind, bool? reachable = null)
    {
        var conditional = _ctx.ConditionalExecution;
        var unreachable = _ctx.UnreachableExecution;
        _ctx.ConditionalExecution |= reachable is null;
        _ctx.UnreachableExecution |= reachable is false;
        try { return bind(); }
        finally
        {
            _ctx.ConditionalExecution = conditional;
            _ctx.UnreachableExecution = unreachable;
        }
    }

    private ImmutableArray<BoundArgument> BindArguments(CallableSymbol callee, CallExpression call, List<BoundLocalDeclaration>? outLocals = null)
    {
        var parameters = callee.Parameters;
        var assigned = new BoundArgument?[parameters.Count];
        var sawNamed = false;
        var position = 0;
        var sourceOrdinal = 0;
        var ok = true;

        foreach (var arg in call.Arguments)
        {
            var argSourceOrdinal = sourceOrdinal++;
            int index;
            if (arg.Kind == ArgumentKind.Named)
            {
                sawNamed = true;
                index = parameters.FindIndex(p => p.Name == arg.Name!.Text);
                if (index < 0)
                {
                    Error(NamedArgument, arg.Name!.Span, $"'{callee.Name}' has no parameter named '{arg.Name.Text}'");
                    BindValue(arg.Value);
                    ok = false;
                    continue;
                }
            }
            else
            {
                if (sawNamed)
                {
                    Error(NamedArgument, arg.Span, "positional arguments must precede named arguments");
                    BindValue(arg.Value);
                    ok = false;
                    continue;
                }

                index = position++;
                if (index >= parameters.Count)
                {
                    BindValue(arg.Value);
                    ok = false;
                    continue;
                }
            }

            if (assigned[index] is not null)
            {
                Error(NamedArgument, arg.Span, $"parameter '{parameters[index].Name}' is given more than once");
                ok = false;
                continue;
            }

            assigned[index] = new BoundArgument(BindArgument(parameters[index], arg, outLocals), parameters[index].RefKind, argSourceOrdinal);
        }

        var given = call.Arguments.Length;
        var allowsDefaults = callee is (FunctionSymbol or MethodSymbol) && parameters.Any(p => p.Declaration.Default is not null);
        if (given > parameters.Count || !allowsDefaults && (given != parameters.Count || assigned.Any(a => a is null)))
        {
            if (ok || given != parameters.Count)
            {
                Error(ArgumentCount, call.Span, callee.Name, parameters.Count, given);
            }

            return [];
        }

        if (!ok) return [];
        for (var i = 0; i < parameters.Count; i++)
        {
            if (assigned[i] is not null) continue;
            var parameter = parameters[i];
            if (parameter.Declaration.Default is not null && parameter.Mode == ParameterMode.Value)
            {
                assigned[i] = new BoundArgument(new BoundDefaultArgument(call, parameter), RefKind.None, sourceOrdinal++);
            }
            else
            {
                Error(MissingRequiredArgument, call.Span, callee.Name, parameter.Name);
                ok = false;
            }
        }

        if (!ok) return [];
        return [.. assigned.Select(a => a!)];
    }

    private BoundExpression BindArgument(ParameterSymbol parameter, Argument arg, List<BoundLocalDeclaration>? outLocals)
    {
        if (arg.Value is OutVariableDeclaration declaration)
        {
            if (outLocals is null) return RejectOutDeclaration(declaration);
            return BindOutDeclaration(parameter, declaration, outLocals);
        }

        if (arg.Kind == ArgumentKind.Out && parameter.Mode == ParameterMode.Out
            && arg.Value is NameExpression { Name.Text: "_" }
            && !IsLocalOrMember("_") && LookupName("_", _ctx.Lookup).Count == 0)
        {
            return new BoundDiscard(arg.Value, parameter.Type);
        }

        if (arg.IsRef)
        {
            BindValue(arg.Value);
            Error(ArgumentMode, arg.Span, parameter.Name, "positionally with 'ref' (a named 'ref' is only for an IEC VAR_IN_OUT)");
            return new BoundError(arg);
        }

        var value = BindValue(arg.Value);
        var expected = parameter.Mode switch
        {
            ParameterMode.Ref => ArgumentKind.Ref,
            ParameterMode.Out => ArgumentKind.Out,
            _ => (ArgumentKind?)null,
        };

        if (expected is null)
        {
            if (arg.Kind is ArgumentKind.Ref or ArgumentKind.Out)
            {
                Error(ArgumentMode, arg.Span, parameter.Name, "by value (without 'ref'/'out')");
                return value;
            }

            return Convert(value, parameter.Type, arg.Value);
        }

        if (arg.Kind != expected)
        {
            Error(ArgumentMode, arg.Span, parameter.Name, $"with '{expected.Value.ToString().ToLowerInvariant()}'");
            return value;
        }

        if (value is not (BoundVariableAccess or BoundElementAccess) || WhyNotWritable(value) is not null)
        {
            Error(RefArgumentNotVariable, arg.Value.Span, expected.Value.ToString().ToLowerInvariant());
            return value;
        }

        if (!value.Type.IsSameType(parameter.Type))
        {
            Error(CannotConvert, arg.Value.Span, value.Type.DisplayName, $"{expected.Value.ToString().ToLowerInvariant()} {parameter.Type.DisplayName}");
        }

        return value;
    }

    private BoundExpression RejectOutDeclaration(OutVariableDeclaration declaration)
    {
        Error(OutDeclarationContext, declaration.Span);
        return new BoundError(declaration);
    }

    private BoundExpression BindOutDeclaration(ParameterSymbol parameter, OutVariableDeclaration declaration, List<BoundLocalDeclaration> locals)
    {
        if (parameter.Mode != ParameterMode.Out)
        {
            Error(ArgumentMode, declaration.Span, parameter.Name, parameter.Mode == ParameterMode.Ref ? "with 'ref'" : "by value (without 'out')");
            return new BoundError(declaration);
        }

        var type = UsesInferredType(declaration.Type) ? parameter.Type : ResolveType(declaration.Type, _ctx.Lookup);
        if (type.IsError || parameter.Type.IsError) return new BoundError(declaration);
        if (!type.IsSameType(parameter.Type))
        {
            Error(CannotConvert, declaration.Type.Span, type.DisplayName, $"out {parameter.Type.DisplayName}");
            return new BoundError(declaration);
        }

        if (!IsLocalValueType(type))
        {
            Error(NotSupported, declaration.Type.Span, $"an 'out' declaration of type '{type.DisplayName}'");
            return new BoundError(declaration);
        }

        var local = new LocalSymbol(declaration.Name.Text, declaration.Name.Span, isRef: false, isReadOnly: false) { Type = type };
        locals.Add(new BoundLocalDeclaration(declaration, local, null));
        return new BoundVariableAccess(declaration, null, local);
    }

    /// <summary>
    /// IEC FUNCTION: all inputs positionally, or all named (case-insensitive). Every input must be given exactly once
    /// (TKT-08): Takt 0.2 knows no defaults of library inputs, and a second value for the same input would silently win.
    /// </summary>
    private ImmutableArray<BoundArgument> BindIecFunctionArguments(IecFunctionSymbol fn, CallExpression call)
    {
        var inputs = fn.Inputs;
        var values = new BoundArgument?[inputs.Count];
        var given = new bool[inputs.Count];
        var named = call.Arguments.Any(a => a.Kind == ArgumentKind.Named);

        if (named && call.Arguments.Any(a => a.Kind != ArgumentKind.Named))
        {
            Error(NamedArgument, call.Span, $"IEC function '{fn.Name}': use either positional or named arguments, not both");
        }
        else if (!named && call.Arguments.Length != inputs.Count)
        {
            Error(ArgumentCount, call.Span, fn.Name, inputs.Count, call.Arguments.Length);
        }

        for (var i = 0; i < call.Arguments.Length; i++)
        {
            var arg = call.Arguments[i];
            var index = arg.Kind == ArgumentKind.Named
                ? inputs.FindIndex(p => IecNameComparer.Instance.Equals(p.Parameter.Name, arg.Name!.Text))
                : i;
            var value = BindValue(arg.Value);
            if (index < 0 || index >= inputs.Count)
            {
                if (arg.Kind == ArgumentKind.Named)
                {
                    Error(NamedArgument, arg.Name!.Span, $"IEC function '{fn.Name}' has no input '{arg.Name.Text}'");
                }

                continue;
            }

            if (given[index])
            {
                Error(NamedArgument, arg.Name?.Span ?? arg.Span, $"IEC function '{fn.Name}': input '{inputs[index].Parameter.Name}' is given more than once");
                continue;
            }

            given[index] = true;
            var inOut = inputs[index].Parameter.Direction == IecParameterDirection.InOut;
            if (arg.Kind is ArgumentKind.Out || (arg.Kind is ArgumentKind.Ref || arg.IsRef) != inOut)
            {
                Error(ArgumentMode, arg.Span, inputs[index].Parameter.Name, inOut ? "with 'ref' (VAR_IN_OUT)" : "by value");
                continue;
            }

            if (inputs[index].Type is not { } type)
            {
                Error(IecTypeNotSupported, arg.Span, $"{fn.Name}.{inputs[index].Parameter.Name}", inputs[index].Parameter.Type);
                continue;
            }

            // D-050: VAR_IN_OUT takes the address of a writable variable of exactly the declared type (a string of the
            // declared capacity: the callee writes up to it)
            if (inOut)
            {
                if (value is not (BoundVariableAccess or BoundElementAccess) || WhyNotWritable(value) is not null)
                {
                    Error(RefArgumentNotVariable, arg.Value.Span, "ref");
                }
                else if (!value.Type.IsSameType(type) && !IsByteBufferArgument(value, type))
                {
                    Error(CannotConvert, arg.Value.Span, value.Type.DisplayName, $"ref {type.DisplayName}");
                }
                else
                {
                    values[index] = new BoundArgument(value, RefKind.Ref, i);
                }

                continue;
            }

            values[index] = new BoundArgument(Convert(value, type, arg.Value), RefKind.None, i);
        }

        // Named call: every input must be present (a positional call with too few arguments is TK4006 above).
        if (named && !call.Arguments.Any(a => a.Kind != ArgumentKind.Named))
        {
            var missing = inputs.Where((_, i) => !given[i]).Select(p => p.Parameter.Name).ToList();
            if (missing.Count > 0)
            {
                Error(NamedArgument, call.Span, $"IEC function '{fn.Name}': missing input {string.Join(", ", missing.Select(m => $"'{m}'"))} (library inputs have no default in Takt 0.2)");
            }
        }

        return [.. values.Select(v => v ?? new BoundArgument(new BoundError(call), RefKind.None, int.MaxValue))];
    }

    /// <summary>
    /// D-076: a <c>VAR_IN_OUT</c> of a byte array (a communication buffer such as ComLib <c>TUni_BUFF</c>, where the block
    /// is told the length separately) takes the address of its first byte: a byte array of at most that length, an element of
    /// a byte array (the buffer starts there) or a string variable (its characters; the terminating zero follows).
    /// </summary>
    private static bool IsByteBufferArgument(BoundExpression value, TypeSymbol parameter)
    {
        if (parameter is not ArrayTypeSymbol { IsPlain: true, Length: { } capacity } || !((ArrayTypeSymbol)parameter).Element.IsSameType(BuiltinTypeSymbol.Byte)) return false;
        return value switch
        {
            { Type: ArrayTypeSymbol { IsPlain: true, Length: { } n } a } => a.Element.IsSameType(BuiltinTypeSymbol.Byte) && n <= capacity,
            BoundElementAccess { Array.Type: ArrayTypeSymbol { IsPlain: true } a } => a.Element.IsSameType(BuiltinTypeSymbol.Byte) && value.Type.IsSameType(BuiltinTypeSymbol.Byte),
            { Type: StringTypeSymbol } => true,
            _ => false,
        };
    }

    /// <summary><c>fb(IN: x, PT: 500ms)</c>: named inputs only; outputs are read as members afterwards.</summary>
    private BoundExpression BindFbCall(CallExpression call, BoundExpression instance, IecFbTypeSymbol fb)
    {
        var inputs = ImmutableArray.CreateBuilder<(IecFbMemberSymbol, BoundExpression)>();
        var seen = new HashSet<string>(IecNameComparer.Instance);
        foreach (var arg in call.Arguments)
        {
            var value = BindValue(arg.Value);
            if (arg.Kind != ArgumentKind.Named)
            {
                Error(FbCallArguments, arg.Span, $"inputs of IEC function block '{fb.Name}' must be passed by name, e.g. {fb.Name.ToLowerInvariant()}(IN: x)");
                continue;
            }

            var member = fb.LookupMember(arg.Name!.Text);
            if (member is null || member.Parameter.Direction == Iec.IecParameterDirection.Output)
            {
                var what = member is null ? "no input" : "an output, not an input";
                Error(FbCallArguments, arg.Name.Span, $"'{fb.Name}' has {what} '{arg.Name.Text}'");
                continue;
            }

            var inOut = member.Parameter.Direction == Iec.IecParameterDirection.InOut;
            if (inOut != arg.IsRef)
            {
                Error(ArgumentMode, arg.Span, member.Name, inOut ? "with 'ref' (VAR_IN_OUT), e.g. name: ref variable" : "by value (without 'ref')");
                continue;
            }

            if (!seen.Add(member.Name))
            {
                Error(FbCallArguments, arg.Name.Span, $"input '{member.Name}' is given more than once");
                continue;
            }

            if (member.Type.IsError)
            {
                Error(IecTypeNotSupported, arg.Name.Span, $"{fb.Name}.{member.Name}", member.Parameter.Type);
                continue;
            }

            if (inOut)
            {
                // D-071: the address of a writable variable of exactly the declared structure type (or array of structures)
                if (value is not (BoundVariableAccess or BoundElementAccess) || WhyNotWritable(value) is not null)
                {
                    Error(RefArgumentNotVariable, arg.Value.Span, "ref");
                }
                else if (!value.Type.IsSameType(member.Type) && !IsByteBufferArgument(value, member.Type))
                {
                    Error(CannotConvert, arg.Value.Span, value.Type.DisplayName, $"ref {member.Type.DisplayName}");
                }
                else
                {
                    inputs.Add((member, value));
                }

                continue;
            }

            inputs.Add((member, Convert(value, member.Type, arg.Value)));
        }

        // every VAR_IN_OUT must be bound: the block would work on address 0 (D-071)
        var missing = fb.Parameters.Where(p => p.Parameter.Direction == Iec.IecParameterDirection.InOut && !seen.Contains(p.Name)).ToList();
        if (missing.Count > 0)
        {
            Error(FbCallArguments, call.Span, $"IEC function block '{fb.Name}': VAR_IN_OUT {string.Join(", ", missing.Select(m => $"'{m.Name}'"))} must be given as name: ref variable");
        }

        return new BoundIecFbCall(call, instance, inputs.ToImmutable());
    }
}
