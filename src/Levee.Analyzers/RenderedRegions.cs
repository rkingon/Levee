using System.Text.RegularExpressions;

namespace Levee.Analyzers;

/// <summary>
/// LEVEE179's reading of a web's markup: an <c>&lt;HxRegion&gt;</c> written <c>Rendered="true"</c> with content between its
/// tags, which it would never show. Only what the markup proves is judged: a value other than a literal true, content given
/// as a <c>ChildContent</c> expression (which may be null), and a region C# makes (in an <c>@(...)</c> expression, an
/// <c>@code</c> block, a string) are left to the region's own refusal as it renders.
/// </summary>
internal static class RenderedRegions
{
    private static readonly Regex Tag = new(@"<(?<close>/)?(?:Levee\.Web\.)?HxRegion(?=[\s/>])", RegexOptions.Compiled);
    private static readonly Regex Code = new(@"\G@(?:code|functions)\s*\{", RegexOptions.Compiled);
    private static readonly Regex True = new(@"^(?:true|@true|@\(\s*true\s*\))$", RegexOptions.Compiled);

    /// <summary>Each such region in <paramref name="markup"/> (comments blanked): its <c>Rendered</c> attribute's span, and its <c>Get</c> as written.</summary>
    public static IEnumerable<(int Start, int Length, string? Get)> Find(string markup)
    {
        var s = Blanked(markup, expressions: true);
        // A body that's one expression (@(Tenant)) is still content; a directive (@code) isn't.
        var bodies = Blanked(markup, expressions: false);
        var tags = Tag.Matches(s).Cast<Match>().Where(m => !InString(s, m.Index)).ToList();
        for (var t = 0; t < tags.Count; t++)
        {
            if (tags[t].Groups["close"].Success)
            {
                continue;
            }
            var (end, closed, attributes) = StartTag(s, markup, tags[t].Index + tags[t].Length);
            var rendered = attributes.FirstOrDefault(a => string.Equals(a.Name, "Rendered", StringComparison.OrdinalIgnoreCase));
            if (closed || rendered.Name is null || (rendered.Value is { } value && !True.IsMatch(markup.Substring(value.Start, value.Length).Trim())))
            {
                continue;
            }
            if (Body(s, markup, tags, t, end) is { } body && bodies.Substring(end, body - end).Trim().Length > 0)
            {
                var get = attributes.FirstOrDefault(a => a.Name == "Get").Value;
                yield return (rendered.Start, rendered.Length, get is { } g ? markup.Substring(g.Start, g.Length).Trim() : null);
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="at"/> is inside a C# string (<c>var example = "&lt;HxRegion ..."</c>): an odd count of quotes
    /// before it on its line, where markup's attribute values come in pairs and a C# string never spans a line.
    /// </summary>
    private static bool InString(string s, int at)
    {
        var quotes = 0;
        for (var k = at - 1; k >= 0 && s[k] != '\n'; k--)
        {
            if (s[k] == '"')
            {
                quotes++;
            }
        }
        return quotes % 2 == 1;
    }

    /// <summary>Where the region opened by <paramref name="tags"/>[<paramref name="at"/>] closes, the regions nested in it counted; null if it never does.</summary>
    private static int? Body(string s, string markup, List<Match> tags, int at, int end)
    {
        var depth = 1;
        for (var t = at + 1; t < tags.Count; t++)
        {
            if (tags[t].Index < end)
            {
                continue;
            }
            if (tags[t].Groups["close"].Success)
            {
                if (--depth == 0)
                {
                    return tags[t].Index;
                }
            }
            else if (!StartTag(s, markup, tags[t].Index + tags[t].Length).Closed)
            {
                depth++;
            }
        }
        return null;
    }

    private readonly record struct Span(int Start, int Length);

    private readonly record struct Attribute(string? Name, int Start, int Length, Span? Value);

    /// <summary>A start tag's attributes from <paramref name="i"/>, where it ends, and whether it closes itself.</summary>
    private static (int End, bool Closed, List<Attribute> Attributes) StartTag(string s, string markup, int i)
    {
        var attributes = new List<Attribute>();
        while (i < s.Length)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i]))
            {
                i++;
            }
            if (i >= s.Length || s[i] == '>')
            {
                return (Math.Min(i + 1, s.Length), false, attributes);
            }
            if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '>')
            {
                return (i + 2, true, attributes);
            }
            var start = i;
            while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] is not ('=' or '>' or '"' or '\'') && !(s[i] == '/' && i + 1 < s.Length && s[i + 1] == '>'))
            {
                i++;
            }
            if (i == start)
            {
                i++;
                continue;
            }
            var name = s.Substring(start, i - start);
            var k = i;
            while (k < s.Length && char.IsWhiteSpace(s[k]))
            {
                k++;
            }
            Span? value = null;
            if (k < s.Length && s[k] == '=')
            {
                k++;
                // Skipped in the markup itself: an unquoted expression (Rendered=@(true)) is blanked in s.
                while (k < markup.Length && char.IsWhiteSpace(markup[k]))
                {
                    k++;
                }
                if (k + 1 < markup.Length && markup[k] == '@' && markup[k + 1] == '(')
                {
                    var from = k;
                    k = Past(markup, k + 1);
                    value = new Span(from, k - from);
                }
                else if (k < s.Length && s[k] is '"' or '\'')
                {
                    var quote = s[k++];
                    var from = k;
                    while (k < s.Length && s[k] != quote)
                    {
                        // An implicit expression's arguments hold quotes of their own: Get="@NoteList.For("acme")".
                        k = s[k] == '@' && k + 1 < s.Length && (char.IsLetter(s[k + 1]) || s[k + 1] == '_') ? Implicit(s, k + 1) : k + 1;
                    }
                    value = new Span(from, k - from);
                    k = Math.Min(k + 1, s.Length);
                }
                else
                {
                    var from = k;
                    while (k < s.Length && !char.IsWhiteSpace(s[k]) && s[k] != '>' && !(s[k] == '/' && k + 1 < s.Length && s[k + 1] == '>'))
                    {
                        k++;
                    }
                    value = new Span(from, k - from);
                }
                i = k;
            }
            attributes.Add(new Attribute(name, start, i - start, value));
        }
        return (s.Length, false, attributes);
    }

    /// <summary>
    /// <paramref name="markup"/> with what C# makes blanked to the same length: each <c>@code</c> or <c>@functions</c>
    /// block, and each <c>@(...)</c> expression with <paramref name="expressions"/>, so tag-shaped text in their strings is
    /// never read as markup.
    /// </summary>
    private static string Blanked(string markup, bool expressions)
    {
        var s = markup.ToCharArray();
        for (var i = 0; i < s.Length - 1; i++)
        {
            int open;
            bool blank;
            // An expression kept is still passed whole, so a directive's shape in its strings is never read as one.
            if (s[i] == '@' && s[i + 1] == '(')
            {
                open = i + 1;
                blank = expressions;
            }
            else if (s[i] == '@' && Code.Match(markup, i) is { Success: true } code && code.Index == i)
            {
                open = i + code.Length - 1;
                blank = true;
            }
            else
            {
                continue;
            }
            var past = Past(markup, open);
            for (var k = i; blank && k < past; k++)
            {
                if (s[k] != '\n')
                {
                    s[k] = ' ';
                }
            }
            i = past - 1;
        }
        return new string(s);
    }

    /// <summary>The index past an implicit expression starting at <paramref name="i"/>: names, dots, and the calls and indexes between them.</summary>
    private static int Implicit(string s, int i)
    {
        while (i < s.Length)
        {
            if (char.IsLetterOrDigit(s[i]) || s[i] is '_' or '.')
            {
                i++;
            }
            else if (s[i] is '(' or '[')
            {
                i = Past(s, i);
            }
            else
            {
                break;
            }
        }
        return i;
    }

    /// <summary>The index past the bracket that closes the one at <paramref name="open"/>, C#'s strings, characters and comments skipped.</summary>
    private static int Past(string s, int open)
    {
        var (opens, closes) = s[open] switch
        {
            '(' => ('(', ')'),
            '[' => ('[', ']'),
            _ => ('{', '}'),
        };
        var depth = 0;
        for (var k = open; k < s.Length; k++)
        {
            if (s[k] == opens)
            {
                depth++;
            }
            else if (s[k] == closes)
            {
                if (--depth == 0)
                {
                    return k + 1;
                }
            }
            else if (s[k] == '/' && k + 1 < s.Length && s[k + 1] is '/' or '*')
            {
                var end = s[k + 1] == '/' ? s.IndexOf('\n', k) : s.IndexOf("*/", k + 2, StringComparison.Ordinal) + 1;
                k = end <= 0 ? s.Length : end;
            }
            else if (s[k] is '"' or '\'')
            {
                var quote = s[k];
                for (k++; k < s.Length && s[k] != quote; k++)
                {
                    if (s[k] == '\\')
                    {
                        k++;
                    }
                }
            }
        }
        return s.Length;
    }
}
