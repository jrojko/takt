using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Takt.Compiler.Builtins;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using Takt.Syntax.Text;
using static Takt.Compiler.SemanticErrors;
using B = Takt.Compiler.Symbols.BuiltinTypeSymbol;

namespace Takt.Compiler.Binding;

internal sealed partial class SemanticAnalyzer
{
    private const string JsonNameAttribute = "JsonName";
    private const string JsonFormatAttribute = "JsonFormat";
    private const string JsonIgnoreAttribute = "JsonIgnore";

    private JsonRuntime? _jsonRuntime;

    /// <summary><c>json</c> is a name of the language only when the program declares nothing of that name.</summary>
    private bool IsJsonNamespace(Expression e) => e is NameExpression { Name.Text: "json" }
        && !IsLocalOrMember("json") && LookupName("json", _ctx.Lookup).Count == 0;

    private JsonRuntime? Runtime()
    {
        if (_jsonRuntime is not null) return _jsonRuntime;
        var functions = _c.Functions.Where(f => f.Name.StartsWith(JsonScanner.Prefix, StringComparison.Ordinal)
                && f.Context.Runtime == RuntimeKind.Json).ToDictionary(f => f.Name, StringComparer.Ordinal);
        var globals = _c.Globals.Where(g => g.Name.StartsWith(JsonScanner.Prefix, StringComparison.Ordinal)
                && g.Context.Runtime == RuntimeKind.Json).ToDictionary(g => g.Name, StringComparer.Ordinal);
        return functions.Count == 0 ? null : _jsonRuntime = new JsonRuntime(functions, globals);
    }

    // --- json.error ----------------------------------------------------------------------------------

    private BoundExpression? BindJsonStatus(MemberAccessExpression syntax)
    {
        var name = syntax.Member.Text switch
        {
            "error" => "taktJsonError",
            "errorPosition" => "taktJsonErrorAt",
            _ => null,
        };
        if (syntax.Member.Text == Compilation.EditorProbeName) RecordJsonUse(syntax);
        if (name is null || Runtime() is not { } runtime) return null;
        RecordJsonUse(syntax);
        var global = runtime.Globals[name];
        // a conversion to the same type is not a variable: the status cannot be assigned
        return new BoundConversion(syntax, global.Type, new BoundVariableAccess(syntax, null, global), null);
    }

    // --- editor support ------------------------------------------------------------------------------

    private void RecordJsonUse(MemberAccessExpression syntax)
    {
        if (syntax.Member.Text == Compilation.EditorProbeName)
        {
            _c.EditorProbeJson = true;
        }
        else if (BuiltinMembers.Json.FirstOrDefault(m => m.Name == syntax.Member.Text) is { } member)
        {
            _c.BuiltinMemberUses.Add(new BuiltinMemberUse(syntax.Member.Span, member, BuiltinMembers.JsonReceiver));
        }
    }

    // --- calls ---------------------------------------------------------------------------------------

    private BoundExpression BindJsonCall(CallExpression call, string operation)
    {
        if (operation == "serialize") return BindJsonSerialize(call);

        var expected = operation switch
        {
            "parse" => "(message, { \"key\": out target, … })",
            "tryGet" => "(message, \"path\", out target)",
            "deserialize" => "(message, out target)",
            _ => null,
        };
        if (expected is null)
        {
            Error(JsonUsage, call.Target.Span, $"'json' has no operation '{operation}'");
            return new BoundError(call);
        }

        var arguments = call.Arguments;
        var utf8 = false;
        if (arguments.Length > 0 && arguments[^1] is { Kind: ArgumentKind.Named, Name.Text: "encoding" } option)
        {
            var codePage = option is { IsRef: false, Value: LiteralExpression { Kind: LiteralKind.String, Value: string name } }
                ? LiteralEncoding.Resolve(name)?.CodePage : null;
            if (codePage is not (65001 or 1250))
            {
                Error(JsonUsage, option.Value.Span, "encoding must be a literal naming UTF-8 or Windows-1250");
                return new BoundError(call);
            }
            utf8 = codePage == 65001;
            arguments = arguments.RemoveAt(arguments.Length - 1);
        }
        var shaped = operation switch
        {
            "tryGet" => arguments is [{ Kind: ArgumentKind.Positional }, { Kind: ArgumentKind.Positional }, { Kind: ArgumentKind.Out }],
            "deserialize" => arguments is [{ Kind: ArgumentKind.Positional }, { Kind: ArgumentKind.Out }],
            _ => arguments is [{ Kind: ArgumentKind.Positional }, { Kind: ArgumentKind.Positional, Value: JsonMappingExpression }],
        };
        if (!shaped || arguments.Any(a => a.Value is OutVariableDeclaration))
        {
            Error(JsonUsage, call.Span, $"json.{operation} expects {expected}; 'out' targets must be declared before the call");
            return new BoundError(call);
        }

        if (_ctx.Callable is null || _ctx.InCompileTimeCondition || _ctx.Projection is not null)
        {
            Error(JsonUsage, call.Span, $"json.{operation} is allowed only in executable code");
            return new BoundError(call);
        }

        var input = BindValue(arguments[0].Value);
        if (!input.Type.IsError && !BuiltinMembers.IsString(input.Type))
        {
            Error(JsonUsage, arguments[0].Value.Span, $"the message of json.{operation} must be a string, not '{input.Type.DisplayName}'");
            return new BoundError(call);
        }

        var targets = new List<(List<object> Path, SourceSpan Span)>();
        var shape = operation switch
        {
            "tryGet" => BindJsonPath(arguments[1].Value, arguments[2].Value, targets, utf8),
            "deserialize" => BindJsonDocumentTarget(arguments[1].Value, targets, utf8),
            _ => BindJsonMapping((JsonMappingExpression)arguments[1].Value, targets, utf8),
        };
        if (input.Type.IsError || shape is null) return new BoundError(call);
        if (Runtime() is not { } runtime)
        {
            Error(JsonUsage, call.Span, "the JSON scanner is not a part of this compilation");
            return new BoundError(call);
        }

        // the scanner functions count in the call depth of the caller
        foreach (var function in JsonScanner.EntryPoints)
        {
            RecordEdge(runtime.Functions[function], call);
        }

        // D-112: a message cut while it is composed is an incomplete document, as a tracked string which lost its end
        return new BoundJsonRead(call, B.Bool, TrackStringExpression(input), shape, runtime, utf8);
    }

    private JsonShape? BindJsonMapping(JsonMappingExpression mapping, List<(List<object>, SourceSpan)> targets, bool utf8)
    {
        if (mapping.Entries.IsEmpty)
        {
            Error(JsonMapping, mapping.Span, "an object needs at least one key");
            return null;
        }

        var members = ImmutableArray.CreateBuilder<JsonMemberShape>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var ok = true;
        foreach (var entry in mapping.Entries)
        {
            ok &= CheckJsonKey(entry.Key, entry.KeySpan, utf8);
            if (!keys.Add(entry.Key))
            {
                Error(JsonMapping, entry.KeySpan, $"the key \"{entry.Key}\" is mapped twice");
                ok = false;
            }

            var shape = entry.Target is JsonMappingExpression nested
                ? BindJsonMapping(nested, targets, utf8)
                : BindJsonEntryTarget(entry, targets, utf8);
            if (shape is null) ok = false;
            else members.Add(new JsonMemberShape(entry.Key, entry.IsOptional, shape));
        }

        return ok ? new JsonObjectShape(members.ToImmutable()) : null;
    }

    private static readonly Encoding JsonUtf8 = new UTF8Encoding(false, true);

    private bool CheckJsonKey(string key, SourceSpan span, bool utf8)
    {
        try
        {
            var length = utf8 ? JsonUtf8.GetByteCount(key) : Cp1250.Encode(key)?.Length;
            if (length is <= StringTypeSymbol.MaxCapacity && !key.Contains('\0')) return true;
        }
        catch (EncoderFallbackException) { }
        Error(JsonMapping, span, $"a key must fit in 255 bytes of {(utf8 ? "UTF-8" : "Windows-1250")}, without the zero character");
        return false;
    }

    private static string? DecodeJsonPathBytes(ByteString bytes, bool utf8)
    {
        var encoded = ByteString.Encode(bytes);
        try { return utf8 ? JsonUtf8.GetString(encoded) : Cp1250.Decode(encoded); }
        catch (DecoderFallbackException) { return null; }
    }

    private JsonShape? BindJsonEntryTarget(JsonEntry entry, List<(List<object>, SourceSpan)> targets, bool utf8)
    {
        var (target, type) = BindJsonTarget(entry.Target, targets, utf8);
        if (target is null || type is null) return null;

        BoundExpression? fallback = null;
        if (entry.Default is { } syntax)
        {
            if (!entry.IsOptional)
            {
                Error(JsonMapping, syntax.Span, "a default needs an optional key: \"key\"?: out target = value");
                return null;
            }

            if (type is not JsonScalarType)
            {
                Error(JsonMapping, syntax.Span, "only a single value can have a default");
                return null;
            }

            fallback = Convert(BindValue(syntax), target.Type, syntax);
            if (fallback.Type.IsError) return null;
            if (fallback.ConstantValue is null)
            {
                Error(JsonMapping, syntax.Span, "the default must be a constant expression");
                return null;
            }

            if (ByteString.LengthOf(fallback.ConstantValue) is int byteLength && target.Type is StringTypeSymbol capacity
                && byteLength > capacity.Capacity)
            {
                Error(JsonMapping, syntax.Span, $"the default has {byteLength} bytes but the target holds {capacity.Capacity}");
                return null;
            }
        }

        BoundExpression? count = null;
        if (entry.Count is { } counted)
        {
            if (type is not JsonArrayValueType array)
            {
                Error(JsonMapping, counted.Span, "'count' follows only an array target");
                return null;
            }

            count = BindJsonVariable(counted, targets);
            if (count is null) return null;
            if (count.Type is not B { IsInteger: true } integer || integer.IntegerRange.Max < array.Type.Length)
            {
                Error(JsonTarget, counted.Span, DescribeExpr(counted), $"the count needs an integer which can hold {array.Type.Length}");
                return null;
            }
        }

        return new JsonTargetShape(target, type, fallback, count);
    }

    private (BoundExpression? Target, JsonValueType? Type) BindJsonTarget(Expression syntax, List<(List<object>, SourceSpan)> targets, bool utf8)
    {
        var target = BindJsonVariable(syntax, targets);
        if (target is null) return (null, null);
        var type = JsonTypeOf(target.Type, syntax.Span, utf8);
        return type is null ? (null, null) : (target, type);
    }

    /// <summary>J10: ordinary writable data variables; no properties, IEC variables or I/O symbols, no overlapping targets.</summary>
    private BoundExpression? BindJsonVariable(Expression syntax, List<(List<object> Path, SourceSpan Span)> targets)
    {
        var value = BindValue(syntax);
        if (value.Type.IsError) return null;
        var path = new List<object>();
        if (WhyNotWritable(value) is { } reason && reason.Length > 0)
        {
            Error(JsonTarget, syntax.Span, DescribeExpr(syntax), reason);
            return null;
        }

        if (WhyNotWritable(value) is not null || !JsonStorage(value, path))
        {
            Error(JsonTarget, syntax.Span, DescribeExpr(syntax),
                "a target must be a writable data variable, member or element (not a property, an IEC variable or an I/O symbol)");
            return null;
        }

        // two targets overlap when one path is the beginning of the other; run-time indices are not compared
        foreach (var (other, _) in targets)
        {
            var common = Math.Min(path.Count, other.Count);
            if (path.Take(common).SequenceEqual(other.Take(common)) && !path.Take(common).Contains(RuntimeIndex))
            {
                Error(JsonTarget, syntax.Span, DescribeExpr(syntax), "it overlaps another target of the same call");
                return null;
            }
        }

        targets.Add((path, syntax.Span));
        return value;
    }

    private static readonly object RuntimeIndex = new();

    private static bool JsonStorage(BoundExpression value, List<object> path)
    {
        switch (value)
        {
            case BoundVariableAccess { Variable: IecVariableSymbol or IecFbMemberSymbol or GlobalSymbol { IsExtern: true } }:
                return false;
            case BoundVariableAccess { Receiver: { } receiver } member:
                if (!JsonStorage(receiver, path)) return false;
                path.Add(member.Variable);
                return true;
            case BoundVariableAccess variable:
                path.Add(variable.Variable);
                return true;
            case BoundElementAccess element:
                if (!JsonStorage(element.Array, path)) return false;
                path.Add(element.Index.ConstantValue ?? RuntimeIndex);
                return true;
            default:
                return false;
        }
    }

    private JsonShape? BindJsonDocumentTarget(Expression syntax, List<(List<object>, SourceSpan)> targets, bool utf8)
    {
        var (target, type) = BindJsonTarget(syntax, targets, utf8);
        if (target is null || type is null) return null;
        if (type is JsonScalarType)
        {
            Error(JsonUsage, syntax.Span, "json.deserialize needs a struct or an array; use json.tryGet or json.parse for single values");
            return null;
        }

        return new JsonTargetShape(target, type, null, null);
    }

    // --- J02: constant paths -------------------------------------------------------------------------

    private JsonShape? BindJsonPath(Expression pathSyntax, Expression targetSyntax, List<(List<object>, SourceSpan)> targets, bool utf8)
    {
        var bound = pathSyntax is LiteralExpression { Kind: LiteralKind.String, EncodingPrefix: null } keyPath
            ? BindLiteral(keyPath with { EncodingPrefix = utf8 ? "utf8" : "cp1250" }) : BindValue(pathSyntax);
        var (target, type) = BindJsonTarget(targetSyntax, targets, utf8);
        if (bound.Type.IsError) return null;
        var path = bound.ConstantValue switch
        {
            string legacy => legacy,
            ByteString bytes => DecodeJsonPathBytes(bytes, utf8),
            _ => null,
        };
        if (path is null)
        {
            Error(JsonUsage, pathSyntax.Span, "the path of json.tryGet must be a constant string in the selected JSON encoding");
            return null;
        }

        if (ParseJsonPath(path, out var steps) is { } problem)
        {
            Error(JsonPath, pathSyntax.Span, path, problem);
            return null;
        }

        if (target is null || type is null || steps.Any(step => step is string key && !CheckJsonKey(key, pathSyntax.Span, utf8))) return null;
        JsonShape shape = new JsonTargetShape(target, type, null, null);
        for (var i = steps.Count - 1; i >= 0; i--)
        {
            shape = steps[i] is int index
                ? new JsonIndexShape(index, shape)
                : new JsonObjectShape([new JsonMemberShape((string)steps[i], false, shape)]);
        }

        return shape;
    }

    /// <summary><c>a.b[2]["c.d"]</c> → "a", "b", 2, "c.d". Returns the reason when the path is invalid.</summary>
    private static string? ParseJsonPath(string path, out List<object> steps)
    {
        steps = [];
        var i = 0;
        while (i < path.Length)
        {
            if (path[i] == '[')
            {
                i++;
                if (i < path.Length && path[i] == '"')
                {
                    var key = new StringBuilder();
                    for (i++; i < path.Length && path[i] != '"'; i++)
                    {
                        if (path[i] == '\\')
                        {
                            if (++i >= path.Length || path[i] is not ('"' or '\\')) return "only \\\" and \\\\ are escapes in a quoted key";
                        }
                        key.Append(path[i]);
                    }

                    if (i + 1 >= path.Length || path[i + 1] != ']') return "a quoted key ends with \"]";
                    i += 2;
                    steps.Add(key.ToString());
                    continue;
                }

                var start = i;
                while (i < path.Length && char.IsAsciiDigit(path[i])) i++;
                if (i == start || i >= path.Length || path[i] != ']'
                    || !int.TryParse(path.AsSpan(start, i - start), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                    return "an index is a non-negative integer in brackets (no wildcards or filters)";
                i++;
                steps.Add(index);
                continue;
            }

            if (steps.Count > 0)
            {
                if (path[i] != '.') return "'.' or '[' is expected";
                i++;
            }

            var from = i;
            // D-112: $ would be the root of JSONPath, here it is an ordinary character of a key
            if (steps.Count == 0 && path[i] == '$' && (i + 1 == path.Length || path[i + 1] is '.' or '['))
                return "a path starts below the root, without '$' (write a key named $ as [\"$\"])";
            while (i < path.Length && path[i] is not ('.' or '[' or ']' or '"' or '*' or '?')) i++;
            if (i == from) return "a key is expected (write special keys as [\"a.b\"])";
            steps.Add(path[from..i]);
        }

        return steps.Count == 0 ? "the path is empty" : null;
    }

    // --- JSON representation of types (J05-J08) -------------------------------------------------------

    private JsonValueType? JsonTypeOf(TypeSymbol type, SourceSpan span, bool utf8 = false)
    {
        switch (type)
        {
            case ArrayTypeSymbol { Length: not null, Rank: 1 } array:
                return JsonTypeOf(array.Element, span, utf8) is { } element ? new JsonArrayValueType(array, element) : null;
            case ArrayTypeSymbol:
                Error(JsonTypeInvalid, span, type.DisplayName, "only arrays with one dimension and a fixed length");
                return null;
            case StructTypeSymbol { IsIec: false } structure:
            {
                var fields = ImmutableArray.CreateBuilder<JsonFieldType>();
                var ok = true;
                foreach (var field in structure.Fields)
                {
                    if (JsonFieldInfo(field) is not var (key, digits, ignored)) continue;
                    if (ignored) continue;
                    if (CheckJsonKey(key, span, utf8) && JsonTypeOf(field.Type, span, utf8) is { } fieldType) fields.Add(new JsonFieldType(field, key, digits, fieldType));
                    else ok = false;
                }

                if (ok && fields.Count == 0)
                {
                    Error(JsonTypeInvalid, span, type.DisplayName, "the struct has no member for JSON");
                    return null;
                }

                return ok ? new JsonStructValueType(structure, fields.ToImmutable()) : null;
            }
            case EnumTypeSymbol:
            case NominalScalarTypeSymbol { Underlying: var underlying } when IsJsonScalar(underlying):
            case B builtin when IsJsonScalar(builtin):
                return new JsonScalarType(type);
            default:
                if (BuiltinMembers.IsString(type)) return new JsonScalarType(type);
                if (!type.IsError) Error(JsonTypeInvalid, span, type.DisplayName, "use bool, an integer, float, double, enum, string, a Takt struct or an array of them");
                return null;
        }
    }

    private static bool IsJsonScalar(B type) => type == B.Bool || type.IsNumeric && (type.IsInteger || type.IsReal);

    /// <summary>The JSON key, format and exclusion of a struct field from its attributes (J08).</summary>
    private static (string Key, int? Digits, bool Ignored)? JsonFieldInfo(StructFieldSymbol field)
    {
        var key = field.Name;
        int? digits = null;
        var ignored = false;
        foreach (var attribute in field.Declaration?.Attributes ?? [])
        {
            var argument = attribute.Arguments is [{ Name: null, Value: LiteralExpression { Value: string text } }] ? text : null;
            switch (attribute.Name.FullName)
            {
                case JsonNameAttribute when argument is not null:
                    key = argument;
                    break;
                case JsonFormatAttribute when argument is ['F', >= '0' and <= '9']:
                    digits = argument[1] - '0';
                    break;
                case JsonIgnoreAttribute:
                    ignored = true;
                    break;
            }
        }

        return (key, digits, ignored);
    }

    /// <summary>Checks the attributes of the fields of a struct (J08): arguments, types of formats and unique keys.</summary>
    private void CheckJsonAttributes(StructTypeSymbol structure)
    {
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        var annotated = false;
        foreach (var field in structure.Fields)
        {
            var attributes = field.Declaration?.Attributes ?? [];
            CheckAttributeList(attributes, "struct field");
            annotated |= attributes.Length > 0;
            var ignore = attributes.FirstOrDefault(a => a.Name.FullName == JsonIgnoreAttribute);
            foreach (var attribute in attributes)
            {
                var name = attribute.Name.FullName;
                if (name is not (JsonNameAttribute or JsonFormatAttribute)) continue;
                if (ignore is not null)
                {
                    Error(JsonAttribute, attribute.Name.Span, name, "has no effect on a member with [JsonIgnore]");
                    continue;
                }

                if (attribute.Arguments is not [{ Name: null, Value: LiteralExpression { Value: string text } }])
                {
                    Error(JsonAttribute, attribute.Span, name, "takes one string literal");
                }
                else if (name == JsonNameAttribute)
                {
                    CheckJsonKey(text, attribute.Arguments[0].Span, utf8: true);
                }
                else if (text is not ['F', >= '0' and <= '9'])
                {
                    Error(JsonAttribute, attribute.Arguments[0].Span, name, "takes a format \"F0\" to \"F9\"");
                }
                else
                {
                    var element = field.Type is ArrayTypeSymbol array ? array.Element : field.Type;
                    var scalar = element is NominalScalarTypeSymbol nominal ? nominal.Underlying : element as B;
                    if (!element.IsError && scalar is not { IsReal: true })
                        Error(JsonAttribute, attribute.Name.Span, name, "formats only a float or double member");
                }
            }
        }

        if (!annotated) return;
        foreach (var field in structure.Fields)
        {
            var (key, _, ignored) = JsonFieldInfo(field)!.Value;
            if (ignored) continue;
            if (!keys.TryAdd(key, field.Name))
                Error(JsonAttribute, field.Location, JsonNameAttribute, $"gives the members '{keys[key]}' and '{field.Name}' the same key \"{key}\"");
        }
    }

    // --- J06: serialization ---------------------------------------------------------------------------

    /// <summary>
    /// <c>json.serialize(value)</c> is the JSON template which the type describes: it is written, bounded and tracked like
    /// <c>json $$"""…"""</c> (X08-X13, X30).
    /// </summary>
    private BoundExpression BindJsonSerialize(CallExpression call)
    {
        if (call.Arguments is not [{ Kind: ArgumentKind.Positional } argument] || argument.Value is JsonMappingExpression)
        {
            Error(JsonUsage, call.Span, "json.serialize expects (value)");
            return new BoundError(call);
        }

        var value = BindValue(argument.Value);
        if (value.Type.IsError || JsonTypeOf(value.Type, argument.Value.Span) is not { } type) return new BoundError(call);
        if (type is JsonScalarType)
        {
            Error(JsonUsage, argument.Value.Span, "json.serialize needs a struct or an array; use json $$\"\"\"{{value}}\"\"\" for a single value");
            return new BoundError(call);
        }

        // every member reads the value again
        if (!CanRepeat(value))
        {
            Error(JsonUsage, argument.Value.Span, "json.serialize needs a variable, member or element with a simple index; assign the value to a variable first");
            return new BoundError(call);
        }

        var parts = ImmutableArray.CreateBuilder<BoundInterpolationPart>();
        var text = new StringBuilder();
        var tracked = false;
        if (!Write(value, type, null)) return new BoundError(call);
        Flush();
        if (parts.Count(part => part.Value is not null) == 0)
        {
            var constant = string.Concat(parts.Select(part => part.Text));
            return new BoundLiteral(call, StringTypeSymbol.Expression, constant);
        }

        var resultType = tracked ? new StringTypeSymbol(StringTypeSymbol.MaxCapacity, tracked: true) : StringTypeSymbol.Expression;
        var result = new BoundInterpolation(call, resultType, parts.ToImmutable(), true, StringTypeSymbol.MaxCapacity);
        return tracked ? TrackStringExpression(result) : result;

        void Flush()
        {
            // a long constant stretch is split into texts of at most 255 bytes
            var pending = text.ToString();
            for (var i = 0; i < pending.Length; i += StringTypeSymbol.MaxCapacity)
                parts.Add(new BoundInterpolationPart(pending.Substring(i, Math.Min(StringTypeSymbol.MaxCapacity, pending.Length - i)),
                    null, InterpolationFormat.Default, 0));
            text.Clear();
        }

        bool Write(BoundExpression source, JsonValueType shape, int? digits)
        {
            // more parts than any message of 255 bytes could hold
            if (parts.Count > 256)
            {
                Error(JsonUsage, call.Span, "the value has too many members and elements for one message of 255 bytes");
                return false;
            }

            switch (shape)
            {
                case JsonStructValueType structure:
                    text.Append('{');
                    for (var i = 0; i < structure.Fields.Length; i++)
                    {
                        var field = structure.Fields[i];
                        if (i > 0) text.Append(',');
                        text.Append(JsonText.Quote(field.Key)).Append(':');
                        if (!Write(new BoundVariableAccess(call, source, field.Field), field.Type, field.Digits)) return false;
                    }
                    text.Append('}');
                    return true;
                case JsonArrayValueType array:
                    text.Append('[');
                    for (var i = 0; i < array.Type.Length; i++)
                    {
                        if (i > 0) text.Append(',');
                        var element = new BoundElementAccess(call, array.Type.Element, source, new BoundLiteral(call, B.Int, (long)i));
                        if (!Write(element, array.Element, digits)) return false;
                    }
                    text.Append(']');
                    return true;
                default:
                {
                    var written = source;
                    if (source.Type is NominalScalarTypeSymbol nominal)
                        written = new BoundConversion(call, nominal.Underlying, source, null, IsExplicit: true);
                    var real = written.Type is B { IsReal: true };
                    if (real && digits is null)
                    {
                        Error(JsonTypeInvalid, argument.Value.Span, written.Type.DisplayName,
                            "a serialized float or double needs [JsonFormat(\"F0\"…\"F9\")] on its struct member");
                        return false;
                    }

                    tracked |= written.Type is StringTypeSymbol { IsTracked: true };
                    Flush();
                    parts.Add(new BoundInterpolationPart(null, written,
                        real ? InterpolationFormat.Fixed : InterpolationFormat.Default, real ? digits!.Value : 0));
                    return true;
                }
            }
        }
    }

    private static bool CanRepeat(BoundExpression value) => value switch
    {
        BoundVariableAccess { Receiver: null } => true,
        BoundVariableAccess { Receiver: { } receiver } => CanRepeat(receiver),
        BoundElementAccess element => CanRepeat(element.Array)
            && (element.Index.ConstantValue is not null || CanRepeat(element.Index)),
        BoundConversion conversion => CanRepeat(conversion.Operand),
        _ => false,
    };
}
