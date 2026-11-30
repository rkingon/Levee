using System.Text.RegularExpressions;

namespace Levee.Analyzers;

/// <summary>
/// A fragment's route as Levee holds it: literal segments and <c>{name}</c> segments, a constraint allowed after the name
/// (<c>{id:guid}</c>), so the URL the build writes fills each in order and the route reads each back as its parameter.
/// Levee.Web's <c>FragmentUrl.FromRoute</c> reads it the same way.
/// </summary>
internal static class FragmentRoute
{
    private static readonly Regex Parameter = new(@"^\{(?<name>[A-Za-z_][A-Za-z0-9_]*)(?::[A-Za-z0-9_:()=,.\-]+)?\}$", RegexOptions.CultureInvariant);

    /// <summary>The route's parameters in order, or why it isn't a route the build can write a URL for.</summary>
    public static (IReadOnlyList<string> Parameters, string? Problem) Read(string? route)
    {
        if (route is null || !route.StartsWith("/", StringComparison.Ordinal))
        {
            return ([], "its route doesn't start with /");
        }
        var names = new List<string>();
        foreach (var segment in route.Substring(1).Split('/'))
        {
            if (segment.Length == 0)
            {
                if (route.Length == 1)
                {
                    break;
                }
                return ([], "its route has an empty segment (//, or a / at its end)");
            }
            if (segment.IndexOf('{') < 0 && segment.IndexOf('}') < 0)
            {
                continue;
            }
            var match = Parameter.Match(segment);
            if (!match.Success)
            {
                return ([], $"its segment {segment} isn't a literal or a {{name}} segment (an optional, a catch-all, a default or a value beside text isn't a URL the build can write)");
            }
            var name = match.Groups["name"].Value;
            if (names.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
            {
                return ([], $"its route names {{{name}}} twice");
            }
            names.Add(name);
        }
        return (names, null);
    }
}
