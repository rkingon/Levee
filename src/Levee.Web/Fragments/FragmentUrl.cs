using System.ComponentModel;
using System.Globalization;
using System.Text;

namespace Levee.Web;

/// <summary>
/// Where a fragment is, and how it's asked for: what the build writes for each component marked [Fragment]
/// (<c>ProductList.For(team)</c>), and what <see cref="HxRegion"/>, <see cref="HxForm"/> and <see cref="HxButton"/> take, so
/// a URL in a page is always one a fragment answers. Its text is its path (<c>data-url="@ProductList.For(Team)"</c>).
/// </summary>
public readonly struct FragmentUrl : IEquatable<FragmentUrl>
{
    private FragmentUrl(string path, FragmentMethod method)
    {
        Path = path;
        Method = method;
    }

    /// <summary>The path, its route's values in it, escaped (<c>/acme/products/list</c>); null when it was never made.</summary>
    public string? Path { get; }

    public FragmentMethod Method { get; }

    /// <summary>
    /// The URL the build writes for a fragment, its <paramref name="route"/>'s <c>{name}</c> segments filled in order from
    /// <paramref name="values"/>. Written by hand, it's refused (LEVEE035): call the fragment's own <c>For</c>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static FragmentUrl FromRoute(string route, FragmentMethod method, params object?[] values)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(values);
        var path = new StringBuilder();
        var next = 0;
        foreach (var segment in FragmentRoute.Segments(route))
        {
            path.Append('/');
            if (segment.Parameter is null)
            {
                path.Append(segment.Text);
                continue;
            }
            if (next == values.Length)
            {
                throw new ArgumentException($"{route} has more route values than the {values.Length} given.", nameof(values));
            }
            path.Append(Uri.EscapeDataString(Text(values[next++], segment.Parameter, route)));
        }
        if (next != values.Length)
        {
            throw new ArgumentException($"{route} has {next} route values, not the {values.Length} given.", nameof(values));
        }
        return new FragmentUrl(path.Length == 0 ? "/" : path.ToString(), method);
    }

    /// <summary>A route's value as its parameter reads it back (<see cref="IParsable{TSelf}"/>, invariant): dates and times round-trip.</summary>
    private static string Text(object? value, string parameter, string route)
    {
        var text = value switch
        {
            null => "",
            string s => s,
            DateOnly day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTime at => at.ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset at => at.ToString("O", CultureInfo.InvariantCulture),
            TimeOnly at => at.ToString("O", CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "",
        };
        return text.Length > 0 ? text : throw new ArgumentException($"{route}'s {{{parameter}}} is empty: a route's value is never empty, or the URL names another route.", nameof(value));
    }

    public override string ToString() => Path ?? "";

    public bool Equals(FragmentUrl other) => string.Equals(Path, other.Path, StringComparison.Ordinal) && Method == other.Method;

    public override bool Equals(object? obj) => obj is FragmentUrl other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Path, Method);

    public static bool operator ==(FragmentUrl left, FragmentUrl right) => left.Equals(right);

    public static bool operator !=(FragmentUrl left, FragmentUrl right) => !left.Equals(right);
}

/// <summary>A fragment's route template, read the way the analyzer holds it: literal segments and <c>{name}</c> or <c>{name:constraint}</c> ones.</summary>
internal static class FragmentRoute
{
    public readonly record struct Segment(string Text, string? Parameter);

    public static IEnumerable<Segment> Segments(string route)
    {
        foreach (var part in route.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith('{') && part.EndsWith('}'))
            {
                var name = part[1..^1];
                var colon = name.IndexOf(':', StringComparison.Ordinal);
                yield return new Segment(part, colon < 0 ? name : name[..colon]);
            }
            else
            {
                yield return new Segment(part, null);
            }
        }
    }

    public static IEnumerable<string> Parameters(string route) => Segments(route).Where(s => s.Parameter is not null).Select(s => s.Parameter!);
}
