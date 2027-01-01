using System.Text;

namespace Levee.Cli;

/// <summary>
/// What a connected platform's operations and types are called in the client. Each name is made of its own operation's or
/// type's published name alone, never of what else the catalog holds, so an operation added there renames nothing here.
/// </summary>
internal static class ConnectedNames
{
    /// <summary>An operation's or a code's identifier: <c>invoices.find_all</c> is <c>InvoicesFindAll</c>.</summary>
    public static string Of(string dotted) => string.Concat(dotted.Split('.', '_').Select(Capital));

    /// <summary>
    /// A type's: its full name with <paramref name="leftOut"/> taken off and every segment joined, so one nested and one in a
    /// namespace, which the catalog writes alike, need no telling apart. A type the app keeps beside its Contracts (its
    /// Kernel's ids) loses the app's name alone. A generic's arguments follow <c>Of</c>.
    /// </summary>
    public static string OfType(string label, string leftOut)
    {
        var at = 0;
        var name = Label(label, leftOut, ref at);
        return at == label.Length ? name : throw new CliException($"{label} isn't a type's name as a catalog writes one.");
    }

    /// <summary>
    /// The namespace every operation shares, left out of the types' names: up to its <c>Contracts</c>, which a Levee app's
    /// are in, or where they part. Levee's own modules' operations have no say in the app's.
    /// </summary>
    public static string Shared(IEnumerable<string> inputs)
    {
        var namespaces = inputs.Where(i => !i.StartsWith("Levee.", StringComparison.Ordinal) && !i.StartsWith("global::", StringComparison.Ordinal))
            .Select(i => i.Split('.')[..^1]).ToList();
        if (namespaces.Count == 0)
        {
            return "";
        }
        var shared = namespaces.Aggregate((a, b) => [.. a.Zip(b).TakeWhile(p => p.First == p.Second).Select(p => p.First)]);
        var contracts = Array.IndexOf(shared, "Contracts");
        return string.Join('.', contracts < 0 ? shared : shared[..(contracts + 1)]);
    }

    private static string Label(string text, string leftOut, ref int at)
    {
        var start = at;
        while (at < text.Length && text[at] is not ('<' or '>' or ',' or '?'))
        {
            at++;
        }
        var plain = text[start..at];
        if (plain.StartsWith("global::", StringComparison.Ordinal))
        {
            plain = plain["global::".Length..];
        }
        else if (leftOut.Length > 0 && plain.StartsWith(leftOut + ".", StringComparison.Ordinal))
        {
            plain = plain[(leftOut.Length + 1)..];
        }
        else if (leftOut.EndsWith(".Contracts", StringComparison.Ordinal) && leftOut[..^"Contracts".Length] is var app && plain.StartsWith(app, StringComparison.Ordinal))
        {
            plain = plain[app.Length..];
        }
        var name = new StringBuilder(string.Concat(plain.Split('.').Select(Capital)));
        if (at < text.Length && text[at] == '<')
        {
            List<string> arguments = [];
            do
            {
                at++;
                while (at < text.Length && text[at] == ' ')
                {
                    at++;
                }
                arguments.Add(Label(text, leftOut, ref at));
            }
            while (at < text.Length && text[at] == ',');
            at++;
            name.Append("Of").AppendJoin("And", arguments);
            // One nested in a generic type goes on after its holder's arguments.
            if (at < text.Length && text[at] == '.')
            {
                at++;
                name.Append(Label(text, "", ref at));
            }
        }
        if (at < text.Length && text[at] == '?')
        {
            at++;
            name.Insert(0, "Optional");
        }
        return name.ToString();
    }

    private static string Capital(string word) => word.Length == 0 ? word : char.ToUpperInvariant(word[0]) + word[1..];
}
