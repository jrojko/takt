using System.Collections.Immutable;
using Takt.Compiler.Builtins;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using static Takt.Compiler.SemanticErrors;
using B = Takt.Compiler.Symbols.BuiltinTypeSymbol;

namespace Takt.Compiler.Binding;

internal sealed partial class SemanticAnalyzer
{
    /// <summary>
    /// Resolves a built-in member of a value through <see cref="BuiltinMembers"/>; null when the type has no such member
    /// here (user members and the projection of an array element are resolved by the caller).
    /// </summary>
    private Resolved? BindBuiltinMember(MemberAccessExpression syntax, BoundExpression receiver, bool isCallTarget)
    {
        if (receiver.Type is ArrayTypeSymbol && _ctx.Projection is not null) return null;
        if (BuiltinMembers.Find(receiver.Type, syntax.Member.Text, isStatic: false) is not { } member
            || !member.IsAvailable(receiver.Type))
        {
            return null;
        }

        Resolved? result;
        if (BuiltinMembers.IsString(receiver.Type))
        {
            if (member.Kind != BuiltinMemberKind.Method)
            {
                result = AsResolved(BindStringProperty(syntax, receiver, member.Id));
            }
            else if (isCallTarget)
            {
                result = new RStringMethod(receiver, member);
            }
            else
            {
                Error(WrongSymbolKind, syntax.Member.Span, member.Name, "built-in method", "value");
                result = new RError();
            }
        }
        else
        {
            result = receiver.Type switch
            {
                ArrayTypeSymbol array => BindArrayMember(syntax, receiver, array, member.Id, isCallTarget),
                EnumTypeSymbol flags when isCallTarget => member.Id switch
                {
                    BuiltinMemberId.HasAny => new RFlagTest(flags, receiver, All: false),
                    BuiltinMemberId.HasAll => new RFlagTest(flags, receiver, All: true),
                    _ => new RFlagUpdate(flags, receiver, member.Name),
                },
                _ when member.Id is BuiltinMemberId.IsNaN or BuiltinMemberId.IsFinite or BuiltinMemberId.IsInfinity =>
                    new RExpr(BindRealProperty(syntax, receiver, member.Id)),
                B builtin => AsResolved(BindTimeProperty(syntax, receiver, builtin, member.Id)),
                _ => null,
            };
        }

        if (result is not (null or RError)) RecordBuiltinUse(syntax, member, receiver.Type);
        return result;

        static Resolved? AsResolved(BoundExpression? expression) => expression is null ? null : new RExpr(expression);
    }

    private void RecordBuiltinUse(MemberAccessExpression syntax, BuiltinMember member, TypeSymbol receiver) =>
        _c.BuiltinMemberUses.Add(new BuiltinMemberUse(syntax.Member.Span, member, receiver.DisplayName));

    private void RecordEditorProbe(Resolved target)
    {
        _c.EditorProbe = target switch
        {
            RExpr { Expr.Type: ArrayTypeSymbol array } when _ctx.Projection is not null => (array.Element, false),
            RExpr { Expr: var expression } => (expression.Type, false),
            RType type => (type.Type, true),
            _ => _c.EditorProbe,
        };
    }

    /// <summary>A built-in string method. Constant operands are evaluated here with the run-time semantics.</summary>
    private BoundExpression BindStringMethod(CallExpression call, RStringMethod method, bool isStatement)
    {
        var member = method.Member;
        if (call.Arguments.Length != member.Parameters.Length || call.Arguments.Any(a => a.Kind != ArgumentKind.Positional))
        {
            Error(ArgumentCount, call.Span, member.Name, member.Parameters.Length, call.Arguments.Length);
            foreach (var extra in call.Arguments) BindValue(extra.Value);
            return new BoundError(call);
        }

        var arguments = ImmutableArray.CreateBuilder<BoundExpression>();
        var ok = !method.Receiver.Type.IsError;
        for (var i = 0; i < member.Parameters.Length; i++)
        {
            var parameter = member.Parameters[i];
            var syntax = call.Arguments[i].Value;
            var value = BindValue(syntax);
            if (value.Type.IsError)
            {
                ok = false;
                continue;
            }

            var isText = parameter.Type == "string";
            if (isText ? !BuiltinMembers.IsString(value.Type) : value.Type is not B { IsInteger: true })
            {
                Error(CannotConvert, syntax.Span, value.Type.DisplayName, isText ? "string" : "an integer");
                ok = false;
                continue;
            }

            if (!isText && value.ConstantValue is long constant && constant < 0)
            {
                Error(NegativeStringArgument, syntax.Span, parameter.Name, member.Name);
                ok = false;
                continue;
            }

            arguments.Add(value);
        }

        if (!ok) return new BoundError(call);
        if (isStatement)
        {
            // the methods do not modify the receiver: a discarded result is a mistake
            Error(InvalidStatement, call.Span);
            return new BoundError(call);
        }

        TypeSymbol type = member.ResultType switch
        {
            "int" => B.Int,
            "bool" => B.Bool,
            _ => StringTypeSymbol.Expression,
        };
        if (FoldStringMethod(member.Id, method.Receiver, arguments) is { } folded)
        {
            return new BoundLiteral(call, type, folded);
        }

        var bound = new BoundStringMethod(call, type, member.Id, method.Receiver, arguments.ToImmutable());
        var tracked = method.Receiver.Type is StringTypeSymbol { IsTracked: true }
            || arguments.Any(a => a.Type is StringTypeSymbol { IsTracked: true });
        return type is StringTypeSymbol && tracked ? TrackStringExpression(bound) : bound;
    }

    /// <summary>Value of a string method with constant operands, using the same byte offsets as the runtime.</summary>
    private static object? FoldStringMethod(BuiltinMemberId method, BoundExpression receiver, IReadOnlyList<BoundExpression> arguments)
    {
        if (ByteString.AsBytes(receiver.ConstantValue) is not { } source
            || arguments.Any(a => a.ConstantValue is null))
        {
            return null;
        }

        var preserveBytes = receiver.ConstantValue is ByteString || arguments.Any(a => a.ConstantValue is ByteString);
        if (!preserveBytes) source = (string)receiver.ConstantValue!;
        string Text(int i) => preserveBytes ? ByteString.AsBytes(arguments[i].ConstantValue)!
            : (string)arguments[i].ConstantValue!;
        object Result(string text) => preserveBytes ? new ByteString(text) : text;
        int Limit(int i, int maximum) => (int)Math.Min((long)arguments[i].ConstantValue!, maximum);

        // a result longer than any string is left to the run time, which cuts it to the destination
        object? Edit(int index, int count, string insertion)
        {
            var result = source[..index] + insertion + source[(index + count)..];
            return result.Length <= StringTypeSymbol.MaxCapacity ? Result(result) : null;
        }

        switch (method)
        {
            case BuiltinMemberId.StringIndexOf:
                return (long)source.IndexOf(Text(0), StringComparison.Ordinal);
            case BuiltinMemberId.StringContains:
                return source.Contains(Text(0), StringComparison.Ordinal);
            case BuiltinMemberId.StringStartsWith:
                return source.StartsWith(Text(0), StringComparison.Ordinal);
            case BuiltinMemberId.StringEndsWith:
                return source.EndsWith(Text(0), StringComparison.Ordinal);
            case BuiltinMemberId.StringLeft:
                return Result(source[..Limit(0, source.Length)]);
            case BuiltinMemberId.StringRight:
                return Result(source[(source.Length - Limit(0, source.Length))..]);
            case BuiltinMemberId.StringSubstring:
            {
                var start = Limit(0, source.Length);
                return Result(source.Substring(start, Limit(1, source.Length - start)));
            }
            case BuiltinMemberId.StringInsert:
                return Edit(Limit(0, source.Length), 0, Text(1));
            case BuiltinMemberId.StringRemove:
            {
                var index = Limit(0, source.Length);
                return Edit(index, Limit(1, source.Length - index), "");
            }
            case BuiltinMemberId.StringReplace:
            {
                var index = Limit(0, source.Length);
                return Edit(index, Limit(1, source.Length - index), Text(2));
            }
            default:
                return null;
        }
    }
}
