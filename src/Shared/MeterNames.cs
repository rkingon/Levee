namespace Levee;

/// <summary>
/// What a meter's name and unit may be: one definition, compiled into the analyzer (LEVEE145) and the runtime's declaration,
/// so what the build accepts is what a Host starts with.
/// </summary>
internal static class MeterNames
{
    /// <summary>Long enough for a vendor's own dotted names; bounded, as a metric's dimension and a column's value.</summary>
    public const int MaxName = 128;

    /// <summary>Long enough for any unit a vendor bills in (<c>{token}</c>, <c>s</c>, <c>USD</c>, <c>By</c>).</summary>
    public const int MaxUnit = 32;

    /// <summary>Lowercase dot-separated words of letters, digits and underscores, each beginning with a letter, as an operation's name is.</summary>
    public static bool IsName(string? name)
    {
        if (string.IsNullOrEmpty(name) || name!.Length > MaxName)
        {
            return false;
        }
        var start = true;
        foreach (var c in name)
        {
            if (c == '.')
            {
                if (start)
                {
                    return false;
                }
                start = true;
                continue;
            }
            if (start ? c is not (>= 'a' and <= 'z') : c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '_'))
            {
                return false;
            }
            start = false;
        }
        return !start;
    }

    /// <summary>Printable ASCII without whitespace, as OpenTelemetry's units and UCUM's are.</summary>
    public static bool IsUnit(string? unit)
    {
        if (string.IsNullOrEmpty(unit) || unit!.Length > MaxUnit)
        {
            return false;
        }
        foreach (var c in unit)
        {
            if (c is <= ' ' or > '~')
            {
                return false;
            }
        }
        return true;
    }
}
