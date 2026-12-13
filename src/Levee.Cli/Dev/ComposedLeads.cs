using System.Text;

namespace Levee.Cli;

/// <summary>
/// The credential leads an app's composition declares, read from its Composition and Host projects' source:
/// <c>o.CredentialLeads(new CredentialLeads { RegisteredClients = new("acme_"), ... })</c>, or passed by the name of a property or
/// field initialized so, each lead a plain literal, declared there or in a project they reference (<c>AcmeCredentials.Leads</c>
/// in the Contracts project, as <c>levee new</c> writes it, which its Tool and tests read too). Only a call on the options is the composition's:
/// <c>LeveeSchema.CredentialLeads(...)</c> is a migration's or a Tool's, which may be one the app has since moved off. Null where
/// the composition declares none, two that differ, or one dev can't read whole (a lead that isn't a plain literal, a name no one
/// initializer declares, anything besides the kinds), whose leads it would write wrong; and conditional where one is declared
/// under a condition (<c>#if</c>, a branch, a loop, <c>?</c>, <c>&amp;&amp;</c>, a <c>try</c> with a <c>catch</c>, an earlier
/// <c>return</c>), whose leads depend on how the Host runs. A method registering them that's called under one is past what it
/// reads.
/// </summary>
internal static class ComposedLeads
{
    private static readonly string[] Kinds =
        [nameof(CredentialLeads.RegisteredClients), nameof(CredentialLeads.ThirdPartyClients), nameof(CredentialLeads.ApiKeys)];

    /// <summary>A Composition or Host project's own sources, and those of the projects it references, directly or through another.</summary>
    internal sealed record Composer(IReadOnlyList<string> Own, IReadOnlyList<string> Referenced);

    /// <summary>The leads of <paramref name="sources"/>, one project's referencing none.</summary>
    public static (CredentialLeads? Leads, bool Conditional) Read(IEnumerable<string> sources) => Read([new Composer([.. sources], [])]);

    /// <summary>
    /// The leads each of <paramref name="composers"/> declares, a name its call passes found where that project's own compile
    /// would: in its sources or a project it references, the type's namespace its file's, one it imports, or the one it names.
    /// </summary>
    public static (CredentialLeads? Leads, bool Conditional) Read(IEnumerable<Composer> composers)
    {
        var declared = new List<Dictionary<string, List<string>>>();
        foreach (var composer in composers)
        {
            if (Declared(composer, declared) is { Read: false } refused)
            {
                return (null, refused.Conditional);
            }
        }
        if (declared.DistinctBy(Canonical, StringComparer.Ordinal).ToList() is not [var only])
        {
            return (null, false);
        }
        CredentialLead? Of(string kind) => only.GetValueOrDefault(kind) is [var current, .. var retired] ? new CredentialLead(current, retired) : null;
        return (new CredentialLeads
        {
            RegisteredClients = Of(nameof(CredentialLeads.RegisteredClients)),
            ThirdPartyClients = Of(nameof(CredentialLeads.ThirdPartyClients)),
            ApiKeys = Of(nameof(CredentialLeads.ApiKeys)),
        }, false);
    }

    /// <summary>
    /// What <paramref name="composer"/> declares, added to <paramref name="declared"/>; not read where dev can't read it whole, and
    /// conditional where it's declared on a condition.
    /// </summary>
    private static (bool Read, bool Conditional) Declared(Composer composer, List<Dictionary<string, List<string>>> declared)
    {
        var named = new List<(string? Namespace, string? Type, string Name, bool Qualified, HashSet<string> Visible)>();
        // Each property or field of type CredentialLeads, by its namespace, its type's name and its own: what it's initialized
        // with, or null where dev can't read that whole.
        var members = new List<(string? Namespace, string? Type, string Name, Dictionary<string, List<string>>? Kinds)>();
        // Names a local or a lambda's parameter takes somewhere, which may be what a call passes rather than a member.
        var shadowed = new HashSet<string>(StringComparer.Ordinal);
        // Names given a value besides their declaration's, by the type or instance they're written on (the enclosing type's where
        // none is named), which may be what a call passes by then.
        var assigned = new HashSet<(string? Type, string Name)>();
        // The namespaces every file of the project imports (global using), and the names an alias takes, which dev doesn't follow.
        var global = new HashSet<string>(StringComparer.Ordinal);
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (source, composes) in composer.Own.Select(s => (s, true)).Concat(composer.Referenced.Select(s => (s, false))))
        {
            var tokens = Tokens(source).ToList();
            var conditional = Conditional(tokens);
            var pairs = Pairs(tokens);
            // The types the token is inside, innermost last, each with the brace depth its body opened at.
            var types = new Stack<(string Name, int Depth)>();
            string? declaring = null;
            string? space = null;
            var imported = new HashSet<string>(StringComparer.Ordinal);
            var depth = 0;
            for (var i = 0; i < tokens.Count; i++)
            {
                if (tokens[i] is (Token.Name, "namespace") && Dotted(tokens, i + 1) is { } declaredSpace)
                {
                    space = declaredSpace.Name;
                }
                // A namespace block's imports and aliases are its file's, as near enough: an alias anywhere makes its name one dev
                // doesn't follow.
                else if (composes && tokens[i] is (Token.Name, "using") && Dotted(tokens, i + 1) is { } usingSpace && usingSpace.End < tokens.Count)
                {
                    // An import under #if may never be compiled: what it would bring is left unread, so nothing is read through it.
                    if (tokens[usingSpace.End].Text == "=")
                    {
                        aliases.Add(usingSpace.Name);
                    }
                    else if (tokens[usingSpace.End].Text == ";" && !conditional[i])
                    {
                        (i > 0 && tokens[i - 1] is (Token.Name, "global") ? global : imported).Add(usingSpace.Name);
                    }
                }
                if (tokens[i] is (Token.Name, "class" or "record" or "struct" or "interface") && i + 1 < tokens.Count && tokens[i + 1].Kind == Token.Name)
                {
                    declaring = tokens[i + 1].Text;
                }
                else if (tokens[i].Text == ";" && tokens[i].Kind == Token.Punctuation)
                {
                    // A record of a primary constructor alone has no body.
                    declaring = null;
                }
                else if (tokens[i] is (Token.Punctuation, "{"))
                {
                    depth++;
                    if (declaring is not null)
                    {
                        types.Push((declaring, depth));
                        declaring = null;
                    }
                }
                else if (tokens[i] is (Token.Punctuation, "}"))
                {
                    if (types.TryPeek(out var inner) && inner.Depth == depth)
                    {
                        types.Pop();
                    }
                    depth--;
                }
                var type = types.TryPeek(out var enclosing) ? enclosing.Name : null;
                if (tokens[i].Kind == Token.Name && i > 0 && (tokens[i - 1] is (Token.Name, "var")
                    || (tokens[i - 1].Text is "(" or "," && i + 2 < tokens.Count && tokens[i + 1].Text == "=" && tokens[i + 2].Text == ">")))
                {
                    shadowed.Add(tokens[i].Text);
                }
                if (Assigned(tokens, pairs, i))
                {
                    assigned.Add((i >= 2 && tokens[i - 1].Text == "." && tokens[i - 2] is (Token.Name, var on and not "this") ? on : type, tokens[i].Text));
                }
                if (Member(tokens, i) is { } member)
                {
                    members.Add((space, type, member.Name, conditional[i] ? null : member.Kinds));
                }
                if (!composes || tokens[i] is not (Token.Name, nameof(CredentialLeads)) || i < 2 || i + 1 >= tokens.Count || tokens[i - 1].Text != "."
                    || tokens[i + 1].Text != "(" || tokens[i - 2] is (Token.Name, "LeveeSchema"))
                {
                    continue;
                }
                switch (conditional[i] ? Reached.Conditional : Reach(tokens, pairs, i))
                {
                    case Reached.Conditional:
                        return (false, true);
                    case Reached.Elsewhere:
                        return (false, false);
                }
                if (Initializer(tokens, i + 2) is ({ } inline, var end) && end < tokens.Count && tokens[end].Text == ")")
                {
                    declared.Add(inline);
                }
                else if (Reference(tokens, i + 2) is { } reference)
                {
                    // The file's namespace and each that encloses it, then what it imports.
                    var visible = new HashSet<string>(imported, StringComparer.Ordinal);
                    for (var at = space; at is not null; at = at.LastIndexOf('.') is > 0 and var dot ? at[..dot] : null)
                    {
                        visible.Add(at);
                    }
                    named.Add(reference.Type is null ? (space, type, reference.Name, false, visible) : (reference.Namespace, reference.Type, reference.Name, true, visible));
                }
                else
                {
                    return (false, false);
                }
            }
        }
        // A write on another type declaring a member of the name is that member's; one on an instance, or a type dev doesn't see
        // declare it, may be this one's.
        bool Reassigned(string? type, string name) =>
            assigned.Any(a => a.Name == name && (a.Type == type || !members.Any(m => m.Type == a.Type && m.Name == name)));
        foreach (var (space, type, name, qualified, visible) in named)
        {
            bool Seen(string? declaredIn) => qualified && space is { } written
                ? declaredIn == written || (declaredIn?.EndsWith("." + written, StringComparison.Ordinal) == true && visible.Contains(declaredIn[..^(written.Length + 1)]))
                : qualified ? declaredIn is null || visible.Contains(declaredIn) || global.Contains(declaredIn) : declaredIn == space;
            var unread = qualified ? aliases.Contains((space ?? type)!.Split('.')[0]) : shadowed.Contains(name);
            if (unread || Reassigned(type, name) || members.Where(m => m.Name == name && m.Type == type && Seen(m.Namespace)).ToList() is not [{ Kinds: { } kinds }])
            {
                return (false, false);
            }
            declared.Add(kinds);
        }
        return (true, false);
    }

    /// <summary><c>Acme.Billing</c> at <paramref name="at"/>: the dotted name, and the token past it; or null.</summary>
    private static (string Name, int End)? Dotted(List<(Token Kind, string Text)> tokens, int at)
    {
        if (at >= tokens.Count || tokens[at].Kind != Token.Name)
        {
            return null;
        }
        var parts = new List<string> { tokens[at].Text };
        var i = at + 1;
        while (i + 1 < tokens.Count && tokens[i].Text == "." && tokens[i + 1].Kind == Token.Name)
        {
            parts.Add(tokens[i + 1].Text);
            i += 2;
        }
        return (string.Join('.', parts), i);
    }

    private static string Canonical(Dictionary<string, List<string>> kinds) =>
        string.Join(";", kinds.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key}={string.Join("\u0001", k.Value)}"));

    /// <summary>Whether each token is inside a preprocessor <c>#if</c>, whose code may never be compiled.</summary>
    private static bool[] Conditional(List<(Token Kind, string Text)> tokens)
    {
        var inside = new bool[tokens.Count];
        var depth = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            depth += tokens[i] switch { (Token.Directive, "#if") => 1, (Token.Directive, "#endif") => -1, _ => 0 };
            inside[i] = depth > 0;
        }
        return inside;
    }

    private static readonly HashSet<string> Branches = new(StringComparer.Ordinal) { "if", "else", "while", "for", "foreach", "do", "switch", "case", "catch", "when" };

    private enum Reached
    {
        /// <summary>Run whenever the app composes: an argument of its <c>AddLeveeOperations</c>, reached on no condition.</summary>
        Composed,
        /// <summary>Run on a condition at runtime, so the leads depend on how the Host runs.</summary>
        Conditional,
        /// <summary>Not in the registration's own arguments (a callback kept apart, a helper), whose use dev can't follow.</summary>
        Elsewhere,
    }

    /// <summary>
    /// How the call at <paramref name="at"/> is reached, read back from it to the body it's in through what carries it (the call
    /// it's an argument of, the lambda it's in, the statement those are in, the block that's in): conditional on a branch on the
    /// way, <c>?</c>, <c>&amp;&amp;</c> or <c>||</c>, or an earlier statement's <c>return</c> in that body; elsewhere unless it's in
    /// the lambda <c>AddLeveeOperations</c> is passed itself, not one of its own, which runs when something else calls it. A
    /// sibling argument, an earlier statement and a finished group aren't on the way.
    /// </summary>
    private static Reached Reach(List<(Token Kind, string Text)> tokens, int[] pairs, int at)
    {
        var body = -1;
        var registered = false;
        var lambdas = 0;
        bool Registers(int open) => tokens[open].Text == "(" && open > 0 && tokens[open - 1] is (Token.Name, "AddLeveeOperations");
        for (var i = at - 1; i >= 0; i--)
        {
            var (kind, text) = tokens[i];
            if (kind == Token.Name && (Branches.Contains(text) || (text == "default" && i + 1 < tokens.Count && tokens[i + 1].Text == ":")))
            {
                return Reached.Conditional;
            }
            if (kind != Token.Punctuation)
            {
                continue;
            }
            if (text == "?" || (text is "&" or "|" && i > 0 && tokens[i - 1].Text == text))
            {
                return Reached.Conditional;
            }
            if (text == ">" && i > 0 && tokens[i - 1].Text == "=" && !registered && ++lambdas > 1)
            {
                return Reached.Elsewhere;
            }
            // A generic method's type arguments, whose commas separate no arguments of a call around it.
            if (text == ">" && i + 1 < tokens.Count && tokens[i + 1].Text == "(" && TypeArguments(tokens, i) is var opened and >= 0)
            {
                i = opened;
                continue;
            }
            if (text is ")" or "]" || (text == "}" && pairs[i] >= 0 && Opens(tokens, pairs, pairs[i]) == Block.Expression))
            {
                if (pairs[i] < 0)
                {
                    return Reached.Elsewhere;
                }
                i = pairs[i];
                continue;
            }
            if (text is not ("{" or "(" or ";" or "," or "}"))
            {
                continue;
            }
            var open = text switch
            {
                ";" or "," => Enclosing(pairs, i),
                "}" => Enclosing(pairs, pairs[i]),
                _ => i,
            };
            if (open < 0)
            {
                break;
            }
            if (tokens[open].Text == "(" && !registered)
            {
                // The lambda is the registration's own argument, not one a call of the app's hands on (or doesn't).
                if (!Registers(open))
                {
                    return Reached.Elsewhere;
                }
                registered = true;
            }
            if (tokens[open].Text == "{")
            {
                var block = Opens(tokens, pairs, open);
                if (block == Block.Branch)
                {
                    return Reached.Conditional;
                }
                if (block == Block.Body)
                {
                    body = open;
                    break;
                }
            }
            i = open;
        }
        // An exit from a statement before the call's, in the same body, a lambda's or a local function's own skipped.
        for (var i = body + 1; i < at; i++)
        {
            if (tokens[i] is (Token.Punctuation, "{") && pairs[i] > i && pairs[i] < at && Opens(tokens, pairs, i) is Block.Expression or Block.Body)
            {
                i = pairs[i];
            }
            else if (tokens[i] is (Token.Name, "return" or "goto") && StatementEnd(tokens, pairs, i) < at)
            {
                return Reached.Conditional;
            }
        }
        return registered ? Reached.Composed : Reached.Elsewhere;
    }

    /// <summary>The <c>&lt;</c> opening the type arguments whose <c>&gt;</c> is at <paramref name="at"/>, or -1 where it isn't one.</summary>
    private static int TypeArguments(List<(Token Kind, string Text)> tokens, int at)
    {
        var depth = 0;
        for (var i = at; i >= 0; i--)
        {
            switch (tokens[i])
            {
                case (Token.Punctuation, ">"):
                    depth++;
                    break;
                case (Token.Punctuation, "<"):
                    if (--depth == 0)
                    {
                        return i > 0 && tokens[i - 1].Kind == Token.Name ? i : -1;
                    }
                    break;
                case (Token.Name, _):
                case (Token.Punctuation, "," or "." or "::" or "?" or "[" or "]"):
                    break;
                default:
                    return -1;
            }
        }
        return -1;
    }

    private static int StatementEnd(List<(Token Kind, string Text)> tokens, int[] pairs, int at)
    {
        for (var i = at + 1; i < tokens.Count; i++)
        {
            if (pairs[i] > i)
            {
                i = pairs[i];
            }
            else if (tokens[i] is (Token.Punctuation, ";"))
            {
                return i;
            }
        }
        return tokens.Count;
    }

    /// <summary>
    /// Whether the name at <paramref name="at"/> is given a value (<c>=</c>, <c>??=</c>, a deconstruction, <c>ref</c> or <c>out</c>)
    /// other than in its own declaration, whose type is written before it.
    /// </summary>
    private static bool Assigned(List<(Token Kind, string Text)> tokens, int[] pairs, int at)
    {
        if (tokens[at].Kind != Token.Name || (at > 0 && tokens[at - 1].Text is nameof(CredentialLeads) or "?"))
        {
            return false;
        }
        var start = at;
        while (start >= 2 && tokens[start - 1].Text == "." && tokens[start - 2].Kind == Token.Name)
        {
            start -= 2;
        }
        if (start > 0 && tokens[start - 1] is (Token.Name, "ref" or "out"))
        {
            return true;
        }
        bool Assigns(int i) => i + 1 < tokens.Count && tokens[i] is (Token.Punctuation, "=") && tokens[i + 1].Text is not ("=" or ">");
        var next = at + 1;
        if (next + 1 < tokens.Count && tokens[next].Text == "?" && tokens[next + 1].Text == "?")
        {
            next += 2;
        }
        if (Assigns(next))
        {
            return true;
        }
        // (Leads, mode) = ...
        var open = Enclosing(pairs, at);
        return next < tokens.Count && tokens[next].Text is "," or ")" && open >= 0 && tokens[open].Text == "(" && Assigns(pairs[open] + 1);
    }

    private enum Block
    {
        /// <summary>A type's, a namespace's, a method's, a local function's or an accessor's: where the reading back stops.</summary>
        Body,
        /// <summary>A branch's, a loop's, a case's, a catch's, a switch expression's.</summary>
        Branch,
        /// <summary>A block run whenever its statement is: a try's, a finally's, a using's, a bare one.</summary>
        Statement,
        /// <summary>Part of an expression: a lambda's body, an initializer.</summary>
        Expression,
    }

    /// <summary>What the <c>{</c> at <paramref name="at"/> opens, read from what's before it.</summary>
    private static Block Opens(List<(Token Kind, string Text)> tokens, int[] pairs, int at)
    {
        // A type or a namespace is named between the statement before it and its brace.
        for (var i = at - 1; i >= 0 && tokens[i].Text is not (";" or "{" or "}"); i--)
        {
            if (tokens[i] is (Token.Name, "class" or "record" or "struct" or "interface" or "enum" or "namespace"))
            {
                return Block.Body;
            }
            if (tokens[i].Text is ")" or "]" && pairs[i] >= 0)
            {
                i = pairs[i];
            }
        }
        if (at == 0)
        {
            return Block.Statement;
        }
        if (tokens[at - 1] is (Token.Punctuation, ")") && pairs[at - 1] > 0)
        {
            var head = pairs[at - 1] - 1;
            return tokens[head] switch
            {
                (Token.Name, var name) when Branches.Contains(name) => Block.Branch,
                (Token.Name, "using" or "lock" or "fixed") => Block.Statement,
                (Token.Name, "delegate") => Block.Expression,
                _ when Constructed(tokens, head) => Block.Expression,
                _ => Block.Body,
            };
        }
        return tokens[at - 1] switch
        {
            (Token.Punctuation, ">") when at >= 2 && tokens[at - 2].Text == "=" => Block.Expression,
            (Token.Name, var name) when Branches.Contains(name) => Block.Branch,
            // An exception skips the rest of a try with a catch, and composing goes on.
            (Token.Name, "try") => pairs[at] > 0 && pairs[at] + 1 < tokens.Count && tokens[pairs[at] + 1] is (Token.Name, "catch") ? Block.Branch : Block.Statement,
            (Token.Name, "finally" or "unsafe" or "checked" or "unchecked") => Block.Statement,
            (Token.Name, "get" or "set" or "init" or "add" or "remove") => Block.Body,
            (Token.Name, _) => Constructed(tokens, at - 1) ? Block.Expression : Block.Body,
            (Token.Punctuation, ";" or "{" or "}") => Block.Statement,
            (Token.Punctuation, ":") => Block.Branch,
            _ => Block.Expression,
        };
    }

    /// <summary>Whether the type named up to <paramref name="at"/> follows <c>new</c>, so a brace after it is an initializer.</summary>
    private static bool Constructed(List<(Token Kind, string Text)> tokens, int at)
    {
        for (var i = at; i >= 0 && (tokens[i].Kind == Token.Name || tokens[i].Text is "." or "::" or "<" or ">" or ","); i--)
        {
            if (tokens[i] is (Token.Name, "new"))
            {
                return true;
            }
        }
        return false;
    }

    private static int[] Pairs(List<(Token Kind, string Text)> tokens)
    {
        var pairs = Enumerable.Repeat(-1, tokens.Count).ToArray();
        var open = new Stack<int>();
        for (var i = 0; i < tokens.Count; i++)
        {
            if (tokens[i] is (Token.Punctuation, "(" or "[" or "{"))
            {
                open.Push(i);
            }
            else if (tokens[i] is (Token.Punctuation, ")" or "]" or "}") && open.TryPop(out var opened))
            {
                (pairs[opened], pairs[i]) = (i, opened);
            }
        }
        return pairs;
    }

    private static int Enclosing(int[] pairs, int at)
    {
        for (var i = at - 1; i >= 0; i--)
        {
            if (pairs[i] > at)
            {
                return i;
            }
            if (pairs[i] >= 0 && pairs[i] < i)
            {
                i = pairs[i];
            }
        }
        return -1;
    }

    /// <summary>
    /// <c>Leads)</c>, <c>SampleCredentials.Leads)</c> or <c>Sample.Adapters.SampleCredentials.Leads)</c> at <paramref name="at"/>:
    /// the member it passes, the type it names it on (null for the call's own) and the namespace it names that in, or null.
    /// </summary>
    private static (string? Namespace, string? Type, string Name)? Reference(List<(Token Kind, string Text)> tokens, int at)
    {
        var i = at;
        var qualifiers = new List<string>();
        while (i + 1 < tokens.Count && tokens[i].Kind == Token.Name && tokens[i + 1].Text == ".")
        {
            qualifiers.Add(tokens[i].Text);
            i += 2;
        }
        return i + 1 < tokens.Count && tokens[i].Kind == Token.Name && tokens[i + 1].Text == ")"
            ? (qualifiers.Count > 1 ? string.Join('.', qualifiers[..^1]) : null, qualifiers.Count > 0 ? qualifiers[^1] : null, tokens[i].Text)
            : null;
    }

    /// <summary>
    /// A property or field of type CredentialLeads declared at <paramref name="at"/> (<c>CredentialLeads Leads { get; } = new ...;</c>,
    /// <c>CredentialLeads Leads = new ...;</c>, <c>CredentialLeads Leads => new ...;</c>): its name, and its declaration, or null kinds
    /// where it's anything else.
    /// </summary>
    private static (string Name, Dictionary<string, List<string>>? Kinds)? Member(List<(Token Kind, string Text)> tokens, int at)
    {
        if (tokens[at] is not (Token.Name, nameof(CredentialLeads)) || (at > 0 && tokens[at - 1].Text is "." or "new"))
        {
            return null;
        }
        var i = at + 1;
        if (i < tokens.Count && tokens[i].Text == "?")
        {
            i++;
        }
        if (i >= tokens.Count || tokens[i].Kind != Token.Name)
        {
            return null;
        }
        var name = tokens[i++].Text;
        // A property's accessors sit between its name and its initializer.
        if (i < tokens.Count && tokens[i].Text == "{")
        {
            while (i < tokens.Count && tokens[i].Text != "}")
            {
                i++;
            }
            i++;
        }
        var assigned = i < tokens.Count && tokens[i].Text == "=";
        if (assigned && i + 1 < tokens.Count && tokens[i + 1].Text == ">")
        {
            i++;
        }
        if (!assigned)
        {
            // A method is no member of leads; a parameter, or a member or local with no value, is one by that name dev can't read.
            return i < tokens.Count && tokens[i].Text is "(" ? null : (name, null);
        }
        return Initializer(tokens, i + 1) is ({ } kinds, var end) && end < tokens.Count && tokens[end].Text == ";" ? (name, kinds) : (name, null);
    }

    /// <summary><c>new CredentialLeads { Kind = new("lead", ...), ... }</c> at <paramref name="at"/>, and the token past it; or null.</summary>
    private static (Dictionary<string, List<string>>? Kinds, int End) Initializer(List<(Token Kind, string Text)> tokens, int at)
    {
        var i = at;
        bool Take(string text)
        {
            if (i >= tokens.Count || tokens[i].Text != text || tokens[i].Kind == Token.Literal)
            {
                return false;
            }
            i++;
            return true;
        }
        bool Type(string name) => Take("global") ? Take("::") && Take("Levee") && Take(".") && Take(name) : Take("Levee") ? Take(".") && Take(name) : Take(name);
        if (!Take("new") || !Type(nameof(CredentialLeads)) || (Take("(") && !Take(")")) || !Take("{"))
        {
            return (null, i);
        }
        var kinds = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        while (!Take("}"))
        {
            if (i >= tokens.Count || tokens[i] is not (Token.Name, var kind) || !Kinds.Contains(kind) || kinds.ContainsKey(kind))
            {
                return (null, i);
            }
            i++;
            if (!Take("=") || !Take("new") || (!Take("(") && !(Type(nameof(CredentialLead)) && Take("("))))
            {
                return (null, i);
            }
            var leads = new List<string>();
            do
            {
                if (i >= tokens.Count || tokens[i].Kind != Token.Literal)
                {
                    return (null, i);
                }
                leads.Add(tokens[i++].Text);
            }
            while (Take(","));
            if (!Take(")"))
            {
                return (null, i);
            }
            kinds[kind] = leads;
            if (!Take(",") && !(i < tokens.Count && tokens[i].Text == "}"))
            {
                return (null, i);
            }
        }
        return (kinds, i);
    }

    private enum Token
    {
        Name,
        Punctuation,
        /// <summary>A plain string literal, its text as written between its quotes.</summary>
        Literal,
        /// <summary>A literal dev doesn't read: escaped, verbatim, interpolated, raw, a character, a number.</summary>
        Other,
        /// <summary>A preprocessor directive, <c>#if</c> or <c>#endif</c>.</summary>
        Directive,
    }

    /// <summary>
    /// The source's tokens, comments skipped: only enough of C# to find a declaration and never read one out of a comment or a
    /// string, nor run a literal's text together.
    /// </summary>
    private static IEnumerable<(Token Kind, string Text)> Tokens(string source)
    {
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                while (i < source.Length && source[i] != '\n')
                {
                    i++;
                }
            }
            else if (c == '#')
            {
                for (i++; i < source.Length && source[i] is ' ' or '\t'; i++)
                {
                }
                var start = i;
                while (i < source.Length && char.IsLetter(source[i]))
                {
                    i++;
                }
                var directive = source[start..i];
                while (i < source.Length && source[i] != '\n')
                {
                    i++;
                }
                if (directive is "if" or "endif")
                {
                    yield return (Token.Directive, "#" + directive);
                }
            }
            else if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                var end = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? source.Length : end + 2;
            }
            else if (c == '"' || ((c is '@' or '$') && i + 1 < source.Length && source[i + 1] is '"' or '@' or '$'))
            {
                yield return String(source, ref i);
            }
            else if (c == '\'')
            {
                for (i++; i < source.Length && source[i] != '\'' && source[i] != '\n'; i++)
                {
                    if (source[i] == '\\')
                    {
                        i++;
                    }
                }
                i++;
                yield return (Token.Other, "");
            }
            else if (char.IsLetter(c) || c is '_' or '@')
            {
                var start = i++;
                while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] == '_'))
                {
                    i++;
                }
                yield return (Token.Name, source[start..i].TrimStart('@'));
            }
            else if (char.IsDigit(c))
            {
                while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] is '_' or '.'))
                {
                    i++;
                }
                yield return (Token.Other, "");
            }
            else if (c == ':' && i + 1 < source.Length && source[i + 1] == ':')
            {
                i += 2;
                yield return (Token.Punctuation, "::");
            }
            else
            {
                i++;
                yield return (Token.Punctuation, c.ToString());
            }
        }
    }

    private static (Token Kind, string Text) String(string source, ref int i)
    {
        var prefix = i;
        while (source[i] is '@' or '$')
        {
            i++;
        }
        var verbatim = source[prefix..i].Contains('@', StringComparison.Ordinal);
        var prefixed = i > prefix;
        var quotes = 0;
        while (i + quotes < source.Length && source[i + quotes] == '"')
        {
            quotes++;
        }
        if (quotes >= 3)
        {
            // A raw literal ends at the same run of quotes it opened with.
            var close = source.IndexOf(new string('"', quotes), i + quotes, StringComparison.Ordinal);
            i = close < 0 ? source.Length : close + quotes;
            return (Token.Other, "");
        }
        i++;
        var text = new StringBuilder();
        var plain = !prefixed;
        while (i < source.Length)
        {
            var c = source[i];
            if (c == '"' && verbatim && i + 1 < source.Length && source[i + 1] == '"')
            {
                i += 2;
                plain = false;
                continue;
            }
            if (c == '"')
            {
                i++;
                break;
            }
            if (c == '\\' && !verbatim)
            {
                i += 2;
                plain = false;
                continue;
            }
            if (c == '\n' && !verbatim)
            {
                plain = false;
                break;
            }
            text.Append(c);
            i++;
        }
        return plain ? (Token.Literal, text.ToString()) : (Token.Other, "");
    }
}
