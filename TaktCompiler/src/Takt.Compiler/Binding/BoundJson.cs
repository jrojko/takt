using System.Collections.Immutable;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;

namespace Takt.Compiler.Binding;

/// <summary>
/// <c>json.parse</c>, <c>json.tryGet</c> and <c>json.deserialize</c> (J01-J05, J07, J10): reads <see cref="Input"/> with
/// the scanner of the program and, only when the whole document fits <see cref="Root"/>, assigns the targets.
/// </summary>
internal sealed record BoundJsonRead(Node Syntax, TypeSymbol Type, BoundExpression Input, JsonShape Root, JsonRuntime Runtime, bool Utf8)
    : BoundExpression(Syntax, Type)
{
    /// <summary>The input, then the targets and counts in the order of the source (defaults are constants).</summary>
    public IEnumerable<BoundExpression> Operands => [Input, .. Targets(Root)];

    private static IEnumerable<BoundExpression> Targets(JsonShape shape) => shape switch
    {
        JsonObjectShape o => o.Members.SelectMany(member => Targets(member.Value)),
        JsonIndexShape i => Targets(i.Value),
        JsonTargetShape t => t.Count is null ? [t.Target] : [t.Target, t.Count],
        _ => [],
    };
}

/// <summary>What the document must look like at one place.</summary>
internal abstract record JsonShape;

internal sealed record JsonObjectShape(ImmutableArray<JsonMemberShape> Members) : JsonShape;

internal sealed record JsonMemberShape(string Key, bool IsOptional, JsonShape Value);

/// <summary>One element of an array, a step of a constant path (J02).</summary>
internal sealed record JsonIndexShape(int Index, JsonShape Value) : JsonShape;

/// <summary>A value which is assigned to <see cref="Target"/>.</summary>
internal sealed record JsonTargetShape(BoundExpression Target, JsonValueType Type, BoundExpression? Default,
    BoundExpression? Count) : JsonShape;

/// <summary>The JSON representation of a Takt type; used for reading and writing.</summary>
internal abstract record JsonValueType;

/// <summary>bool, integer, float, double, string or enum.</summary>
internal sealed record JsonScalarType(TypeSymbol Type) : JsonValueType;

internal sealed record JsonArrayValueType(ArrayTypeSymbol Type, JsonValueType Element) : JsonValueType;

internal sealed record JsonStructValueType(StructTypeSymbol Type, ImmutableArray<JsonFieldType> Fields) : JsonValueType;

/// <summary>A member of a struct which is not ignored, with its JSON key and the format of [JsonFormat] (J08).</summary>
internal sealed record JsonFieldType(StructFieldSymbol Field, string Key, int? Digits, JsonValueType Type);

/// <summary>The functions and globals of <c>JsonRuntime.takt</c>.</summary>
internal sealed record JsonRuntime(
    IReadOnlyDictionary<string, FunctionSymbol> Functions,
    IReadOnlyDictionary<string, GlobalSymbol> Globals);
