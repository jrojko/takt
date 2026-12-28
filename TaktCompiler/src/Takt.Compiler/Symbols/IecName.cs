namespace Takt.Compiler.Symbols;

/// <summary>
/// Comparison of IEC/ST and PLC symbol names (spec § 2.1): ASCII case-fold of a–z only,
/// independent of the current culture and of Unicode case mapping. Non-ASCII characters
/// are compared ordinally (their behaviour in Mosaic is open, [O]).
/// Experiment X1 confirmed that the xPRO assembler compares names case-insensitively.
/// </summary>
public sealed class IecNameComparer : IEqualityComparer<string>, IComparer<string>
{
    public static IecNameComparer Instance { get; } = new();

    private IecNameComparer() { }

    public static char Fold(char c) => c is >= 'a' and <= 'z' ? (char)(c - 32) : c;

    public static string Fold(string s) => string.Create(s.Length, s, static (span, src) =>
    {
        for (var i = 0; i < src.Length; i++)
        {
            span[i] = Fold(src[i]);
        }
    });

    public bool Equals(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return true;
        if (x is null || y is null || x.Length != y.Length) return false;
        for (var i = 0; i < x.Length; i++)
        {
            if (Fold(x[i]) != Fold(y[i])) return false;
        }

        return true;
    }

    public int GetHashCode(string obj)
    {
        var hash = new HashCode();
        foreach (var c in obj)
        {
            hash.Add(Fold(c));
        }

        return hash.ToHashCode();
    }

    public int Compare(string? x, string? y) => string.CompareOrdinal(x is null ? null : Fold(x), y is null ? null : Fold(y));
}
