using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// A policy's predicate as Postgres stores it (<c>pg_policy.polqual::text</c>), compared by what it does rather than how it
/// prints: a column is its number in the table, never its name, so a column named as a type, a keyword or a function reads as
/// any other. Two tables' policies are the same where their trees are, once one table's columns are numbered as the other's.
/// </summary>
internal static partial class PolicyTree
{
    /// <summary>
    /// <paramref name="tree"/> with where its text was written left out (PostgreSQL 16 stores it, 17 doesn't), each column of
    /// the policy's own table renumbered by <paramref name="numbers"/> (one it doesn't name, a system column's or the whole
    /// row's among them, made one no table has; null keeps the table's own), its collation and modifier left out (what reads
    /// either records its own: an operator its input collation, a length coercion its length), and, cast to text or asked
    /// whether it's null, read alike whatever width or kind of integer, or length of <c>varchar</c>, it is, as Levee's key and
    /// holder read it.
    /// </summary>
    public static string? Renumbered(string? tree, IReadOnlyDictionary<int, int>? numbers = null)
    {
        if (tree is null)
        {
            return null;
        }
        var text = new StringBuilder(tree.Length);
        // The nodes the scan is inside, each whether it's a subquery: a column of the policy's table is one whose level up
        // reaches out of every subquery around it.
        var nodes = new Stack<bool>();
        for (var i = 0; i < tree.Length; i++)
        {
            switch (tree[i])
            {
                // An escaped character is a name's or a string's, never the tree's.
                case '\\' when i + 1 < tree.Length:
                    text.Append(tree, i, 2);
                    i++;
                    break;
                case '{':
                    var (depth, label) = (nodes.Count(query => query), Label().Match(tree, i + 1).Value);
                    if (Read(tree, i) is { } read && Own(read.Groups["var"].Value, depth))
                    {
                        text.Append('{').Append(read.Groups["label"].Value).Append(" :arg ").Append(Var(read.Groups["var"].Value, numbers, Family(read.Groups["var"].Value)))
                            .Append(ResultCollation().Replace(read.Groups["rest"].Value, ""));
                        nodes.Push(false);
                        i += read.Length - 1;
                        break;
                    }
                    if (label == "VAR")
                    {
                        var end = tree.IndexOf('}', i);
                        var node = tree[i..(end + 1)];
                        text.Append(Own(node, depth) ? Var(node, numbers, family: null) : node);
                        i = end;
                        break;
                    }
                    nodes.Push(label == "QUERY");
                    text.Append('{');
                    break;
                case '}':
                    nodes.TryPop(out _);
                    text.Append('}');
                    break;
                default:
                    text.Append(tree[i]);
                    break;
            }
        }
        return Location().Replace(text.ToString(), "");
    }

    /// <summary>
    /// <paramref name="tree"/>, renumbered already, with no column's type or collation in it and each operator by its name in
    /// <paramref name="operators"/> (<c>&gt;</c> whether it compares integers or bigints): what two policies that differ only in
    /// the types they read read alike. Only to say why two differ, never to hold them the same.
    /// </summary>
    public static string? TypeBlind(string? tree, IReadOnlyDictionary<long, string> operators) => tree is null ? null
        : Typed().Replace(Operator().Replace(tree, m => $":opno {(operators.TryGetValue(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), out var name) ? name : m.Groups[1].Value)}"),
            ":$1 _");

    /// <summary>Each operator a tree compares with, by its oid.</summary>
    public static IEnumerable<long> Operators(string? tree) =>
        tree is null ? [] : Operator().Matches(tree).Select(m => long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));

    [GeneratedRegex(@":opno (\d+)")]
    private static partial Regex Operator();

    [GeneratedRegex(@":(vartype|vartypmod|varcollid|opfuncid|opcollid|inputcollid) -?\d+")]
    private static partial Regex Typed();

    /// <summary>A column read alone where its text or its nullness is all that's read of it.</summary>
    private static Match? Read(string tree, int at) =>
        TextCast().Match(tree, at) is { Success: true } cast ? cast : NullTest().Match(tree, at) is { Success: true } test ? test : null;

    // The policy's table is the one range entry of its own level; a subquery's first entry is varno 1 too, one level in.
    private static bool Own(string node, int depth) =>
        Field(node, "varno") == "1" && Field(node, "varlevelsup") == depth.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// A type whose text is one spelling of each value across its kind, so a key from a column of one to a column of another
    /// holds the same text: the integers, and character varying of any length. Null for any other, read as its own type.
    /// </summary>
    private static string? Family(string node) => Field(node, "vartype") switch
    {
        "21" or "23" or "20" => "integer",
        "1043" => "varchar",
        _ => null,
    };

    private static string Var(string node, IReadOnlyDictionary<int, int>? numbers, string? family)
    {
        var own = Field(node, "varattno");
        string? number = numbers is null ? own
            : int.TryParse(own, CultureInfo.InvariantCulture, out var n) && numbers.TryGetValue(n, out var to) ? to.ToString(CultureInfo.InvariantCulture) : null;
        if (number is null)
        {
            return Fields().Replace(node, m => $":{m.Groups[1].Value} unkeyed");
        }
        return Fields().Replace(node, m => $":{m.Groups[1].Value} " + m.Groups[1].Value switch
        {
            "varattno" or "varattnosyn" => number,
            "vartype" => family ?? m.Groups[2].Value,
            _ => "",
        });
    }

    private static string? Field(string node, string name) =>
        Regex.Match(node, $@":{name} (-?\d+)") is { Success: true } m ? m.Groups[1].Value : null;

    [GeneratedRegex(@"\G[A-Z_]+")]
    private static partial Regex Label();

    /// <summary>A cast to text of a column alone: a conversion through its type's text, or a relabelling of character varying.</summary>
    [GeneratedRegex(@"\G\{(?<label>COERCEVIAIO|RELABELTYPE) :arg (?<var>\{VAR [^{}]*\})(?<rest> :resulttype 25( :resulttypmod -?\d+)? :resultcollid \d+)")]
    private static partial Regex TextCast();

    /// <summary>Whether a column alone, not a row, is null.</summary>
    [GeneratedRegex(@"\G\{(?<label>NULLTEST) :arg (?<var>\{VAR [^{}]*\})(?<rest> :nulltesttype \d+ :argisrow false)")]
    private static partial Regex NullTest();

    // The cast's own collation is its input's: what compares its text records the collation it compares under.
    [GeneratedRegex(@" :resultcollid \d+")]
    private static partial Regex ResultCollation();

    [GeneratedRegex(@":(varattno|varattnosyn|vartype|vartypmod|varcollid) (-?\d+)")]
    private static partial Regex Fields();

    [GeneratedRegex(@" :(location|stmt_location|stmt_len) -?\d+")]
    private static partial Regex Location();
}
