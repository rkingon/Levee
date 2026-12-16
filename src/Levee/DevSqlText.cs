using System.Text;

namespace Levee;

/// <summary>
/// A command's text as a dev trace keeps it: every literal a <c>?</c>, every comment gone, so what a call wrote (an email, a
/// token, a note's text inlined by hand) never reaches the collector, only the statement's shape. A Postgres lexer, not a
/// parser, held to what it can read safely: every statement in the command a kind whose words are all syntax, names or
/// literals (<see cref="Shapes"/>); anything else (a <c>SET</c>, whose value may be a bare word; DDL; a type modifier that
/// isn't a number), or a quote it can't be sure ends where Postgres would end it, and the whole text is left out.
/// </summary>
internal static class DevSqlText
{
    /// <summary>What's kept of one command at most: past it the shape is cut, never a literal.</summary>
    public const int Cap = 4000;

    /// <summary>A command longer than this isn't read at all.</summary>
    public const int Budget = 64 * 1024;

    /// <summary>The statements whose text is kept: queries, writes, transaction control and notifications.</summary>
    internal static readonly HashSet<string> Shapes = new(StringComparer.OrdinalIgnoreCase)
    {
        "select", "insert", "update", "delete", "with", "merge", "values", "table", "call", "begin", "start", "commit", "end", "rollback",
        "abort", "savepoint", "release", "lock", "listen", "unlisten", "notify",
    };

    // Cast: opened by CAST, whose AS names a type. Open: where it opened, after a word (a call's, or a type's modifier).
    private readonly record struct Paren(bool Cast, int? Open);

    // Postgres's reserved words, and those reserved but for a function's or a type's name: none can name a column, so two
    // names in a row before a parenthesis where neither is one of these are a column's name and its type (a function's
    // column list, `as w(a app_type(10))`), its modifier held to numbers. A word that could name a column is never here: a
    // column named for one (ordinality) would hide its type. What this reads as a modifier wrongly only costs a command its text.
    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "all", "analyse", "analyze", "and", "any", "array", "as", "asc", "asymmetric", "both", "case", "cast", "check", "collate", "column",
        "constraint", "create", "current_catalog", "current_date", "current_role", "current_time", "current_timestamp", "current_user",
        "default", "deferrable", "desc", "distinct", "do", "else", "end", "except", "false", "fetch", "for", "foreign", "from", "grant",
        "group", "having", "in", "initially", "intersect", "into", "lateral", "leading", "limit", "localtime", "localtimestamp", "not", "null",
        "offset", "on", "only", "or", "order", "placing", "primary", "references", "returning", "select", "session_user", "some",
        "symmetric", "system_user", "table", "then", "to", "trailing", "true", "union", "unique", "user", "using", "variadic", "when",
        "where", "window", "with", "authorization", "binary", "collation", "concurrently", "cross", "current_schema", "freeze", "full",
        "ilike", "inner", "is", "isnull", "join", "left", "like", "natural", "notnull", "outer", "overlaps", "right", "similar",
        "tablesample", "verbose",
    };

    // What follows the first word of a type SQL names in several: double precision, character varying, timestamp with time zone.
    private static readonly HashSet<string> TypeWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "precision", "varying", "with", "without", "time", "zone", "day", "hour", "minute", "second", "to", "month", "year",
    };

    public static string? Strip(string? sql)
    {
        if (string.IsNullOrEmpty(sql) || sql.Length > Budget)
        {
            return null;
        }
        var kept = new StringBuilder(Math.Min(sql.Length, Cap + 1));
        var parens = new Stack<Paren>();
        var statementStarts = true;
        // A type is being named (after ::, or AS inside CAST): a modifier it takes is held to numbers.
        var typing = false;
        string? lastWord = null;
        // The word before lastWord, with nothing but space between them.
        string? wordBefore = null;
        // After a name's '.': what follows is the same name, qualified (public.app_type), not another word.
        var qualifying = false;
        (int Open, int Close)? closedAfterWord = null;
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            var next = i + 1 < sql.Length ? sql[i + 1] : '\0';
            if (char.IsWhiteSpace(c))
            {
                kept.Append(' ');
                i++;
                continue;
            }
            if (c == '-' && next == '-')
            {
                // Postgres ends it at a carriage return as at a newline.
                i = sql.IndexOfAny(['\n', '\r'], i) is var end and >= 0 ? end : sql.Length;
                continue;
            }
            if (c == '/' && next == '*')
            {
                if (BlockCommentEnd(sql, i) is not { } after)
                {
                    return null;
                }
                i = after;
                kept.Append(' ');
                continue;
            }
            if (statementStarts && c is not ('(' or ';') && !IdentifierStart(c))
            {
                return null;
            }
            // A parenthesis after a word, closed just before this: a string here makes it a typed literal's type, app_type(x) 'v',
            // whose modifier is held to numbers as any type's is.
            var typedBy = closedAfterWord;
            closedAfterWord = null;
            if (typedBy is var (opened, closed) && StartsString(sql, i) && TypeModifierEnd(sql, opened) != closed + 1)
            {
                return null;
            }
            if (c == '\'')
            {
                // A backslash in a plain string means one thing with standard_conforming_strings on and another off: which
                // quote ends it can't be told from the text alone.
                if (!QuotedEnd(sql, i, backslashes: false, out var plainEnd))
                {
                    return null;
                }
                (i, typing, wordBefore, lastWord, qualifying) = (plainEnd, false, null, null, false);
                kept.Append('?');
                continue;
            }
            if (c == '"')
            {
                if (QuotedIdentifierEnd(sql, i) is not { } after)
                {
                    return null;
                }
                kept.Append(sql, i, after - i);
                // A name all the same: a type named in quotes takes a modifier as one named bare does.
                (i, wordBefore, lastWord, qualifying) = (after, qualifying ? wordBefore : lastWord, sql[i..after], false);
                continue;
            }
            if (c == '$')
            {
                if (char.IsAsciiDigit(next))
                {
                    var end = i + 1;
                    while (end < sql.Length && char.IsAsciiDigit(sql[end]))
                    {
                        end++;
                    }
                    kept.Append(sql, i, end - i);
                    (i, typing, wordBefore, lastWord, qualifying) = (end, false, null, null, false);
                    continue;
                }
                if (DollarTag(sql, i) is not { } tag)
                {
                    return null;
                }
                var close = sql.IndexOf(tag, i + tag.Length, StringComparison.Ordinal);
                if (close < 0)
                {
                    return null;
                }
                (i, typing, wordBefore, lastWord, qualifying) = (close + tag.Length, false, null, null, false);
                kept.Append('?');
                continue;
            }
            if (char.IsAsciiDigit(c) || (c == '.' && char.IsAsciiDigit(next)))
            {
                (i, typing, wordBefore, lastWord, qualifying) = (NumberEnd(sql, i), false, null, null, false);
                kept.Append('?');
                continue;
            }
            if (IdentifierStart(c))
            {
                var end = i + 1;
                while (end < sql.Length && IdentifierPart(sql[end]))
                {
                    end++;
                }
                var word = sql[i..end];
                // A prefixed string: E'…' takes backslash escapes; B'…', X'…', N'…' are plain; U&'…' is plain with its own escapes.
                if (end < sql.Length && sql[end] == '\'' && word.Length == 1 && "eEbBxXnN".Contains(word[0], StringComparison.Ordinal))
                {
                    if (!QuotedEnd(sql, end, backslashes: word[0] is 'e' or 'E', out var prefixedEnd))
                    {
                        return null;
                    }
                    (i, typing, wordBefore, lastWord, qualifying) = (prefixedEnd, false, null, null, false);
                    kept.Append('?');
                    continue;
                }
                if (word is "u" or "U" && end + 1 < sql.Length && sql[end] == '&' && sql[end + 1] == '"')
                {
                    if (QuotedIdentifierEnd(sql, end + 1) is not { } quotedEnd)
                    {
                        return null;
                    }
                    var after = UescapeEnd(sql, quotedEnd);
                    kept.Append(sql, i, quotedEnd - i);
                    // Its escape character is a literal too.
                    if (after != quotedEnd)
                    {
                        kept.Append(" UESCAPE ?");
                    }
                    (i, wordBefore, lastWord, qualifying) = (after, qualifying ? wordBefore : lastWord, sql[i..quotedEnd], false);
                    continue;
                }
                if (word is "u" or "U" && end + 1 < sql.Length && sql[end] == '&' && sql[end + 1] == '\'')
                {
                    if (!QuotedEnd(sql, end + 1, backslashes: false, out var unicodeEnd, unicode: true))
                    {
                        return null;
                    }
                    (i, typing, wordBefore, lastWord, qualifying) = (UescapeEnd(sql, unicodeEnd), false, null, null, false);
                    kept.Append('?');
                    continue;
                }
                // Taken with its string above, where it directly follows one: anywhere else (a comment between), what it
                // escapes can't be told.
                if (word.Equals("uescape", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
                if (statementStarts)
                {
                    if (!Shapes.Contains(word))
                    {
                        return null;
                    }
                    statementStarts = false;
                }
                if (word.Equals("true", StringComparison.OrdinalIgnoreCase) || word.Equals("false", StringComparison.OrdinalIgnoreCase))
                {
                    kept.Append('?');
                    (typing, wordBefore, lastWord, qualifying) = (false, null, null, false);
                }
                else
                {
                    kept.Append(word);
                    // A type's name is one word, a schema's before it, or several of the words SQL's own types are named in.
                    if (typing && lastWord is not null && !qualifying && !TypeWords.Contains(word))
                    {
                        typing = false;
                    }
                    if (word.Equals("as", StringComparison.OrdinalIgnoreCase) && parens.TryPeek(out var inside) && inside.Cast)
                    {
                        typing = true;
                        word = "";
                    }
                    (wordBefore, lastWord) = word.Length == 0 ? (null, null) : (qualifying ? wordBefore : lastWord, word);
                    qualifying = false;
                }
                i = end;
                continue;
            }
            switch (c)
            {
                case ':' when next == ':':
                    kept.Append("::");
                    (i, typing, wordBefore, lastWord, qualifying) = (i + 2, true, null, null, false);
                    continue;
                case '(' when lastWord is not null && (typing || (wordBefore is not null && !Keywords.Contains(lastWord) && !Keywords.Contains(wordBefore))):
                    // A type's modifier passes its words to the type, an app's own type included: numbers alone are kept.
                    if (TypeModifierEnd(sql, i) is not { } modifierEnd)
                    {
                        return null;
                    }
                    // Its numbers masked as any literal is: what reads as a modifier may be a list of values (insert into t values (1, 2)).
                    kept.Append('(').AppendJoin(", ", sql[(i + 1)..(modifierEnd - 1)].Split(',').Select(n => n.Trim().Length == 0 ? "" : "?")).Append(')');
                    (i, typing, wordBefore, lastWord, qualifying) = (modifierEnd, false, null, null, false);
                    continue;
                case '(':
                    parens.Push(new Paren(Cast: lastWord is not null && lastWord.Equals("cast", StringComparison.OrdinalIgnoreCase), lastWord is null ? null : i));
                    typing = false;
                    break;
                case ')':
                    typing = false;
                    if (parens.TryPop(out var closing) && closing.Open is { } open)
                    {
                        kept.Append(c);
                        (wordBefore, lastWord, qualifying, closedAfterWord) = (null, null, false, (open, i));
                        i++;
                        continue;
                    }
                    break;
                case ';':
                    statementStarts = true;
                    typing = false;
                    break;
                case '.' when lastWord is not null:
                    // Within a name (schema.type): the words either side are one.
                    kept.Append(c);
                    qualifying = true;
                    i++;
                    continue;
                case '[' or ']':
                    // Within a type's name (type[]), still naming it.
                    break;
                default:
                    typing = false;
                    break;
            }
            kept.Append(c);
            (wordBefore, lastWord, qualifying) = (null, null, false);
            i++;
        }
        var text = Collapse(kept).Trim();
        if (text.Length == 0)
        {
            return null;
        }
        return text.Length <= Cap ? text : string.Concat(text.AsSpan(0, Cap), "…");
    }

    private static string Collapse(StringBuilder kept)
    {
        var collapsed = new StringBuilder(kept.Length);
        foreach (var chunk in kept.GetChunks())
        {
            foreach (var c in chunk.Span)
            {
                if (c != ' ' || collapsed.Length == 0 || collapsed[^1] != ' ')
                {
                    collapsed.Append(c);
                }
            }
        }
        return collapsed.ToString();
    }

    /// <summary>Whether a string constant starts at <paramref name="at"/>: quoted, prefixed (E, B, X, N, U&amp;) or dollar-quoted.</summary>
    private static bool StartsString(string sql, int at)
    {
        var c = sql[at];
        var next = at + 1 < sql.Length ? sql[at + 1] : '\0';
        return c == '\''
            || (c is 'e' or 'E' or 'b' or 'B' or 'x' or 'X' or 'n' or 'N' && next == '\'')
            || (c is 'u' or 'U' && next == '&' && at + 2 < sql.Length && sql[at + 2] == '\'')
            || (c == '$' && DollarTag(sql, at) is not null);
    }

    /// <summary>Past a type modifier's closing parenthesis, where it holds only numbers, commas and spaces; null otherwise.</summary>
    private static int? TypeModifierEnd(string sql, int open)
    {
        for (var i = open + 1; i < sql.Length; i++)
        {
            var c = sql[i];
            if (c == ')')
            {
                return i + 1;
            }
            if (!(char.IsAsciiDigit(c) || c == ',' || char.IsWhiteSpace(c)))
            {
                return null;
            }
        }
        return null;
    }

    // Postgres nests block comments.
    private static int? BlockCommentEnd(string sql, int start)
    {
        var depth = 0;
        for (var i = start; i < sql.Length - 1; i++)
        {
            if (sql[i] == '/' && sql[i + 1] == '*')
            {
                depth++;
                i++;
            }
            else if (sql[i] == '*' && sql[i + 1] == '/')
            {
                depth--;
                i++;
                if (depth == 0)
                {
                    return i + 1;
                }
            }
        }
        return null;
    }

    /// <summary>Where a single-quoted literal that opens at <paramref name="open"/> ends, past its closing quote. False where that can't be told.</summary>
    private static bool QuotedEnd(string sql, int open, bool backslashes, out int end, bool unicode = false)
    {
        end = open;
        var i = open + 1;
        while (i < sql.Length)
        {
            var c = sql[i];
            if (c == '\\')
            {
                if (backslashes)
                {
                    i += 2;
                    continue;
                }
                if (!unicode)
                {
                    return false;
                }
            }
            if (c == '\'')
            {
                if (i + 1 < sql.Length && sql[i + 1] == '\'')
                {
                    i += 2;
                    continue;
                }
                end = i + 1;
                return true;
            }
            i++;
        }
        return false;
    }

    private static int UescapeEnd(string sql, int after)
    {
        var i = after;
        while (i < sql.Length && char.IsWhiteSpace(sql[i]))
        {
            i++;
        }
        if (i + 7 <= sql.Length && sql.AsSpan(i, 7).Equals("UESCAPE", StringComparison.OrdinalIgnoreCase))
        {
            var j = i + 7;
            while (j < sql.Length && char.IsWhiteSpace(sql[j]))
            {
                j++;
            }
            if (j + 2 < sql.Length && sql[j] == '\'' && sql[j + 2] == '\'')
            {
                return j + 3;
            }
        }
        return after;
    }

    private static int? QuotedIdentifierEnd(string sql, int open)
    {
        for (var i = open + 1; i < sql.Length; i++)
        {
            if (sql[i] != '"')
            {
                continue;
            }
            if (i + 1 < sql.Length && sql[i + 1] == '"')
            {
                i++;
                continue;
            }
            return i + 1;
        }
        return null;
    }

    /// <summary><c>$$</c> or <c>$tag$</c> at <paramref name="start"/>, a tag being an identifier that doesn't start with a digit.</summary>
    private static string? DollarTag(string sql, int start)
    {
        var i = start + 1;
        if (i < sql.Length && sql[i] == '$')
        {
            return "$$";
        }
        if (i >= sql.Length || !IdentifierStart(sql[i]))
        {
            return null;
        }
        while (i < sql.Length && (char.IsAsciiLetterOrDigit(sql[i]) || sql[i] == '_' || sql[i] > 127))
        {
            i++;
        }
        return i < sql.Length && sql[i] == '$' ? sql[start..(i + 1)] : null;
    }

    // Digits, a point, an exponent with its sign, a radix prefix and underscores: whatever follows a digit up to a
    // character no number holds. An identifier written right after one (5x) is taken with it, as a literal.
    private static int NumberEnd(string sql, int start)
    {
        var i = start;
        while (i < sql.Length)
        {
            var c = sql[i];
            if (char.IsAsciiLetterOrDigit(c) || c is '_' or '.')
            {
                if (c == '.' && i + 1 < sql.Length && sql[i + 1] == '.')
                {
                    break;
                }
                i++;
                continue;
            }
            if (c is '+' or '-' && i > start && sql[i - 1] is 'e' or 'E' && !IsRadix(sql, start))
            {
                i++;
                continue;
            }
            break;
        }
        return i;
    }

    private static bool IsRadix(string sql, int start) =>
        start + 1 < sql.Length && sql[start] == '0' && sql[start + 1] is 'x' or 'X' or 'o' or 'O' or 'b' or 'B';

    private static bool IdentifierStart(char c) => char.IsAsciiLetter(c) || c == '_' || c > 127;

    private static bool IdentifierPart(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '$' || c > 127;
}
