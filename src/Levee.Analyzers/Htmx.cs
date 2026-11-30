using System.Text.RegularExpressions;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE035's reading of a web's markup: the htmx attributes Levee.Web's components write (a request, its target, its
/// trigger, what it selects and how it swaps), each refused written by hand but for what stays the markup's own:
/// <c>hx-target="this"</c>; <c>hx-target="closest x-tag"</c>, an element of the web's (a stable anchor, never a selector that
/// drifts); and, beside <c>sse-swap</c>, an <c>hx-swap</c> that keeps the element the stream swaps into.
/// </summary>
internal static class Htmx
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        "hx-get", "hx-post", "hx-put", "hx-patch", "hx-delete", "hx-target", "hx-trigger", "hx-select", "hx-swap",
    };

    /// <summary>The swaps that leave the element in place, so a stream keeps swapping into it.</summary>
    private static readonly HashSet<string> Keeping = new(StringComparer.Ordinal)
    {
        "innerHTML", "beforeend", "afterbegin", "beforebegin", "afterend", "morph:innerHTML",
    };

    private static readonly Regex Closest = new(@"^closest\s+(?<tag>[a-z][a-z0-9]*(?:-[a-z0-9]+)+)$", RegexOptions.CultureInvariant);

    /// <summary>An attribute's name in a string (an attribute dictionary in @code): <c>["hx-get"] = url</c>.</summary>
    public static readonly Regex Quoted = new(@"([""'])\s*(?:data-)?hx-(?:get|post|put|patch|delete|target|trigger|select|swap)\s*\1",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>One of the attributes Levee.Web's components write, as htmx reads it (<c>data-hx-get</c> is <c>hx-get</c>).</summary>
    public static bool IsOwned(string name) => Names.Contains(Unprefixed(name));

    private static string Unprefixed(string name) => name.StartsWith("data-", StringComparison.OrdinalIgnoreCase) ? name.Substring(5) : name;

    /// <summary>Each htmx attribute written by hand in <paramref name="markup"/> (Razor, comments blanked), with the element it's on.</summary>
    public static IEnumerable<(string Element, Attribute Attribute)> ByHand(string markup, ISet<string> prefixes)
    {
        foreach (var element in Elements(markup))
        {
            var streams = element.Attributes.Any(a => string.Equals(Unprefixed(a.Name), "sse-swap", StringComparison.OrdinalIgnoreCase));
            foreach (var attribute in element.Attributes.Where(a => IsOwned(a.Name)))
            {
                var name = Unprefixed(attribute.Name).ToLowerInvariant();
                var value = attribute.Value?.Trim() ?? "";
                var own = name switch
                {
                    "hx-target" => value == "this" || (Closest.Match(value) is { Success: true } closest
                        && prefixes.Contains(closest.Groups["tag"].Value.Substring(0, closest.Groups["tag"].Value.IndexOf('-')))),
                    "hx-swap" => streams && Keeping.Contains(value.Split([' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? ""),
                    _ => false,
                };
                if (!own)
                {
                    yield return (element.Name, attribute);
                }
            }
        }
    }

    public sealed record Attribute(string Name, string? Value, int Start, int End);

    private sealed record Element(string Name, IReadOnlyList<Attribute> Attributes);

    /// <summary>
    /// Every start tag in Razor markup, with its attributes: a value quoted or not, a Razor expression in it
    /// (<c>aria-invalid="@(Error is null ? "false" : "true")"</c>) read whole. C# in an @code block that looks like a tag
    /// (<c>List&lt;Note&gt;</c>) reads as one without htmx's attributes, so it's never refused.
    /// </summary>
    private static IEnumerable<Element> Elements(string s)
    {
        for (var i = s.IndexOf('<'); i >= 0 && i < s.Length; i = s.IndexOf('<', i))
        {
            var j = i + 1;
            if (j >= s.Length || !char.IsLetter(s[j]))
            {
                i = j;
                continue;
            }
            var nameStart = j;
            while (j < s.Length && (char.IsLetterOrDigit(s[j]) || s[j] is '-' or ':' or '.' or '_'))
            {
                j++;
            }
            var name = s.Substring(nameStart, j - nameStart);
            var attributes = new List<Attribute>();
            while (j < s.Length)
            {
                while (j < s.Length && char.IsWhiteSpace(s[j]))
                {
                    j++;
                }
                if (j >= s.Length || s[j] == '>' || s[j] == '<' || (s[j] == '/' && j + 1 < s.Length && s[j + 1] == '>'))
                {
                    break;
                }
                var start = j;
                while (j < s.Length && !char.IsWhiteSpace(s[j]) && s[j] is not ('=' or '>' or '<' or '"' or '\'') && !(s[j] == '/' && j + 1 < s.Length && s[j + 1] == '>'))
                {
                    j++;
                }
                if (j == start)
                {
                    j++;
                    continue;
                }
                var attribute = s.Substring(start, j - start);
                var k = j;
                while (k < s.Length && char.IsWhiteSpace(s[k]))
                {
                    k++;
                }
                string? value = null;
                if (k < s.Length && s[k] == '=')
                {
                    k++;
                    while (k < s.Length && char.IsWhiteSpace(s[k]))
                    {
                        k++;
                    }
                    var valueStart = k;
                    if (k < s.Length && s[k] is '"' or '\'')
                    {
                        var quote = s[k++];
                        valueStart = k;
                        while (k < s.Length && s[k] != quote)
                        {
                            k = s[k] == '@' && k + 1 < s.Length && s[k + 1] == '(' ? Past(s, k + 1) : k + 1;
                        }
                        value = s.Substring(valueStart, Math.Min(k, s.Length) - valueStart);
                        k = Math.Min(k + 1, s.Length);
                    }
                    else
                    {
                        while (k < s.Length && !char.IsWhiteSpace(s[k]) && s[k] != '>')
                        {
                            k = s[k] == '@' && k + 1 < s.Length && s[k + 1] == '(' ? Past(s, k + 1) : k + 1;
                        }
                        value = s.Substring(valueStart, Math.Min(k, s.Length) - valueStart);
                    }
                    j = k;
                }
                attributes.Add(new Attribute(attribute, value, start, Math.Min(j, s.Length)));
            }
            yield return new Element(name, attributes);
            i = j;
        }
    }

    /// <summary>The index past the parenthesis that closes the one at <paramref name="open"/>, C#'s strings and characters skipped.</summary>
    private static int Past(string s, int open)
    {
        var depth = 0;
        for (var k = open; k < s.Length; k++)
        {
            switch (s[k])
            {
                case '(':
                    depth++;
                    break;
                case ')':
                    if (--depth == 0)
                    {
                        return k + 1;
                    }
                    break;
                case '"' or '\'':
                    var quote = s[k];
                    for (k++; k < s.Length && s[k] != quote; k++)
                    {
                        if (s[k] == '\\')
                        {
                            k++;
                        }
                    }
                    break;
            }
        }
        return s.Length;
    }
}
