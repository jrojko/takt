using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Takt.Syntax.Ast;

namespace Takt.Compiler.Iec;

/// <summary>
/// IEC array type text <c>ARRAY[1..5] OF INT</c>, <c>ARRAY [0..2, 0..3] OF REAL</c> (D-054, experiment X15): the
/// dimensions and the element type text.
/// </summary>
public sealed record IecArray(ImmutableArray<ArrayDimension> Dimensions, string Element)
{
    private static readonly Regex Shape = new(@"^\s*ARRAY\s*\[(?<dims>[^\]]+)\]\s*OF\s+(?<element>.+?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    private static readonly Regex Range = new(@"^\s*(?<lo>[+-]?\d+)\s*\.\.\s*(?<hi>[+-]?\d+)\s*$", RegexOptions.CultureInvariant);

    /// <summary>The parsed array, or null for any other text (also for bounds reversed or out of range).</summary>
    public static IecArray? Parse(string text)
    {
        var m = Shape.Match(text);
        if (!m.Success) return null;
        var dims = ImmutableArray.CreateBuilder<ArrayDimension>();
        foreach (var part in m.Groups["dims"].Value.Split(','))
        {
            var r = Range.Match(part);
            if (!r.Success
                || !int.TryParse(r.Groups["lo"].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var lo)
                || !int.TryParse(r.Groups["hi"].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var hi)
                || hi < lo || (long)hi - lo + 1 > int.MaxValue)
            {
                return null;
            }

            dims.Add(new ArrayDimension(lo, hi - lo + 1));
        }

        return new IecArray(dims.ToImmutable(), m.Groups["element"].Value.Trim());
    }

    public override string ToString() =>
        $"ARRAY[{string.Join(",", Dimensions.Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.Lower}..{d.Upper}")))}] OF {Element}";
}
