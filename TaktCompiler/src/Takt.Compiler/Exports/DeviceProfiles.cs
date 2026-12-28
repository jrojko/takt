using System.Collections.Immutable;
using Takt.Compiler.Symbols;

namespace Takt.Compiler.Exports;

/// <summary>Values a property or a command parameter of a profile accepts.</summary>
public enum ExportValueKind
{
    /// <summary><c>bool</c>.</summary>
    Bool,

    /// <summary>An integer type (byte … udint, or a nominal type over one).</summary>
    Integer,

    /// <summary>An integer or a real type.</summary>
    Numeric,
}

/// <summary>A state property of a profile: <c>[Status]</c> (read) or <c>[Control]</c> (read and write) property.</summary>
public sealed record ProfileProperty(string Name, ExportValueKind Value, bool Required, bool AllowStatus, bool AllowControl);

/// <summary>A parameter of a profile command, in the order of the method parameters.</summary>
public sealed record ProfileParameter(string Name, ExportValueKind Value, bool Required);

/// <summary>A command of a profile: <c>[Command]</c> method without a stored state value.</summary>
public sealed record ProfileCommand(string Name, bool Required, ImmutableArray<ProfileParameter> Parameters);

/// <summary>
/// Kind of a component for the web and Home Assistant (D-088): its properties and commands and the HA platform it maps to.
/// <see cref="HaAttribute"/> is the instance attribute that binds an instance of the profile to an HA entity.
/// </summary>
public sealed record DeviceProfile(string Name, HaPlatform? HaPlatform, string? HaAttribute,
    ImmutableArray<ProfileProperty> Properties, ImmutableArray<ProfileCommand> Commands)
{
    public ProfileProperty? Property(string name) => Properties.FirstOrDefault(r => r.Name == name);

    public ProfileCommand? Command(string name) => Commands.FirstOrDefault(c => c.Name == name);
}

/// <summary>
/// Table of device profiles (D-088). A new profile is a new entry here; the rest of the compiler reads only the table.
/// </summary>
public static class DeviceProfiles
{
    public const string Light = "light";
    public const string Cover = "cover";

    /// <summary>
    /// <c>light</c>: <c>on</c> (bool, control); with <c>brightness</c> a dimmable light. <c>cover</c>: <c>position</c>, optionally
    /// <c>tilt</c> (status or control), commands <c>open</c>, <c>close</c>, <c>stop</c> and <c>set_position(position[, tilt])</c>.
    /// </summary>
    public static ImmutableDictionary<string, DeviceProfile> All { get; } = new[]
    {
        new DeviceProfile(Light, Exports.HaPlatform.Light, "HaLight",
            [
                new ProfileProperty("on", ExportValueKind.Bool, Required: true, AllowStatus: false, AllowControl: true),
                new ProfileProperty("brightness", ExportValueKind.Integer, Required: false, AllowStatus: false, AllowControl: true),
            ],
            []),
        new DeviceProfile(Cover, Exports.HaPlatform.Cover, "HaCover",
            [
                new ProfileProperty("position", ExportValueKind.Numeric, Required: true, AllowStatus: true, AllowControl: true),
                new ProfileProperty("tilt", ExportValueKind.Numeric, Required: false, AllowStatus: true, AllowControl: true),
            ],
            [
                new ProfileCommand("open", false, []),
                new ProfileCommand("close", false, []),
                new ProfileCommand("stop", false, []),
                new ProfileCommand("set_position", false,
                [
                    new ProfileParameter("position", ExportValueKind.Numeric, Required: true),
                    new ProfileParameter("tilt", ExportValueKind.Numeric, Required: false),
                ]),
            ]),
    }.ToImmutableDictionary(p => p.Name, StringComparer.Ordinal);

    public static DeviceProfile? Find(string name) => All.GetValueOrDefault(name);

    /// <summary>The profile whose HA attribute is <paramref name="attribute"/> (<c>HaLight</c> → <c>light</c>), or null.</summary>
    public static DeviceProfile? ForHaAttribute(string attribute) => All.Values.FirstOrDefault(p => p.HaAttribute == attribute);

    /// <summary>Is <paramref name="type"/> a value of <paramref name="kind"/>?</summary>
    public static bool Accepts(ExportValueKind kind, TypeSymbol type)
    {
        var builtin = type switch
        {
            BuiltinTypeSymbol b => b,
            NominalScalarTypeSymbol { Underlying: BuiltinTypeSymbol u } => u,
            _ => null,
        };
        return kind switch
        {
            ExportValueKind.Bool => builtin is { Kind: BuiltinKind.Bool },
            ExportValueKind.Integer => builtin is { IsInteger: true },
            _ => builtin is { IsNumeric: true },
        };
    }

    public static string Describe(ExportValueKind kind) => kind switch
    {
        ExportValueKind.Bool => "bool",
        ExportValueKind.Integer => "an integer type",
        _ => "a numeric type",
    };
}
