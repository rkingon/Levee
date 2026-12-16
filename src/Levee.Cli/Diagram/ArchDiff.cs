using System.Globalization;
using System.Text;

namespace Levee.Cli;

/// <summary>
/// What changed between two architecture models, as markdown a reviewer reads before the files: each operation,
/// subscription, table, port, vendor, project, module and client added, removed or changed, and only the facts that changed.
/// A fact the model doesn't know stays unknown, its reason a footnote. Known facts compare by value alone: their sources
/// name the migration that last touched them, which moves without the fact changing. Two unknowns are no change, whatever
/// each says why.
/// </summary>
internal sealed class ArchDiff
{
    /// <summary>The first line, so a CI step finds the comment it posted before and replaces it.</summary>
    public const string Marker = "<!-- levee:diagram-diff -->";

    private readonly Dictionary<string, int> _notes = new(StringComparer.Ordinal);
    private int _added;
    private int _removed;
    private int _changed;

    private ArchDiff()
    {
    }

    public static string Markdown(ArchModel @base, ArchModel head, string baseLabel, string headLabel)
    {
        var diff = new ArchDiff();
        var sections = new (string Title, List<string> Lines)[]
        {
            ("Host", diff.Host(@base, head)),
            ("Operations", diff.Operations(@base, head)),
            ("Subscriptions", diff.Subscriptions(@base, head)),
            ("Tables", [.. diff.Inventories(@base, head), .. diff.Tables(@base, head)]),
            ("Ports", diff.Ports(@base, head)),
            ("Vendors", diff.Vendors(@base, head)),
            ("Projects and references", diff.Projects(@base, head)),
            ("Modules", diff.Modules(@base, head)),
            ("Clients", diff.Clients(@base, head)),
            ("Sign-in methods", diff.SignIn(@base, head)),
        };
        var text = new StringBuilder(Marker).Append('\n');
        text.Append(CultureInfo.InvariantCulture, $"### Architecture: {Code(head.Host.Assembly)}\n\n{Code(baseLabel)} → {Code(headLabel)}");
        var changed = sections.Any(s => s.Lines.Count > 0);
        text.Append(changed ? FormattableString.Invariant($": {diff._added} added, {diff._removed} removed, {diff._changed} changed.\n") : "\n");
        if (@base.Host.Solution is null != head.Host.Solution is null)
        {
            text.Append("\nOnly ").Append(Code(@base.Host.Solution is null ? headLabel : baseLabel)).Append(" was read with its solution: ")
                .Append("the clients and Tool found only there, and their tables, are compared as one side alone saw them.\n");
        }
        if (!changed)
        {
            return text.Append("\nNo structural change.\n").ToString();
        }
        foreach (var (title, lines) in sections.Where(s => s.Lines.Count > 0))
        {
            text.Append(CultureInfo.InvariantCulture, $"\n#### {title}\n\n");
            foreach (var line in lines)
            {
                text.Append("- ").Append(line).Append('\n');
            }
        }
        if (diff._notes.Count > 0)
        {
            text.Append('\n');
            foreach (var (why, n) in diff._notes.OrderBy(n => n.Value))
            {
                text.Append(CultureInfo.InvariantCulture, $"[^{n}]: Unknown: {Escape(why.TrimEnd('.'))}.\n");
            }
        }
        return text.ToString();
    }

    // --- Sections. ---

    private List<string> Host(ArchModel @base, ArchModel head)
    {
        var changes = new List<string>();
        Field(changes, "assembly", @base.Host.Assembly, head.Host.Assembly);
        if (@base.Host.Solution is { } was && head.Host.Solution is { } @is)
        {
            Field(changes, "solution", was, @is);
        }
        return changes.Count == 0 ? [] : [Changed("the Host", changes)];
    }

    private List<string> Operations(ArchModel @base, ArchModel head) => Keyed(@base.Operations, head.Operations, o => o.Name,
        o => $"{Code(o.Name)} in {Code(o.Assembly)}: {Code(o.Access)} · {Code(o.Effects)} · idempotency {Code(o.Idempotency)} · scope {Code(o.Scope)}"
            + (o.Internal ? " · internal" : "") + (o.Versioned ? " · versioned" : "") + (o.Handled ? "" : " · no handler")
            + (o.Event is null ? "" : $" · events {Code(o.Event)}")
            + (o.Errors.Count == 0 ? "" : $" · errors {Codes(o.Errors)}")
            + $" · policy {Fact(o.Policy, Codes)} · enqueues {Fact(o.Enqueues, Codes)} · writes {Fact(o.Writes, Codes)}",
        o => $"{Code(o.Name)} in {Code(o.Assembly)}",
        (a, b) =>
        {
            var changes = new List<string>();
            Field(changes, "assembly", a.Assembly, b.Assembly);
            Field(changes, "access", a.Access, b.Access);
            Field(changes, "effects", a.Effects, b.Effects);
            Field(changes, "idempotency", a.Idempotency, b.Idempotency);
            Field(changes, "scope", a.Scope, b.Scope);
            Flag(changes, "internal", a.Internal, b.Internal);
            Flag(changes, "handled", a.Handled, b.Handled);
            Flag(changes, "versioned", a.Versioned, b.Versioned);
            Field(changes, "events", a.Event ?? "its name", b.Event ?? "its name");
            Set(changes, "errors", a.Errors, b.Errors);
            Facts(changes, "policy", a.Policy, b.Policy);
            Facts(changes, "enqueues", a.Enqueues, b.Enqueues);
            Facts(changes, "writes", a.Writes, b.Writes);
            return changes;
        });

    private List<string> Subscriptions(ArchModel @base, ArchModel head) => Keyed(@base.Subscriptions, head.Subscriptions, s => s.Name,
        s => $"{Code(s.Name)} in {Code(s.Assembly)}: {Code(s.Access)} · scope {Code(s.Scope)} · streams {Code(s.Item)} · policy {Fact(s.Policy, Codes)}",
        s => $"{Code(s.Name)} in {Code(s.Assembly)}",
        (a, b) =>
        {
            var changes = new List<string>();
            Field(changes, "assembly", a.Assembly, b.Assembly);
            Field(changes, "access", a.Access, b.Access);
            Field(changes, "scope", a.Scope, b.Scope);
            Field(changes, "streams", a.Item, b.Item);
            Facts(changes, "policy", a.Policy, b.Policy);
            return changes;
        });

    /// <summary>Each context's count of its tables: a list no longer proved (its tables left out of the model) is said, not read as tables dropped.</summary>
    private List<string> Inventories(ArchModel @base, ArchModel head) => Keyed(@base.Inventories, head.Inventories, i => $"{i.Context}\n{i.Assembly}",
        i => $"{Inventory(i)}: {Fact(i.Tables, Count)} tables",
        Inventory,
        (a, b) =>
        {
            var changes = new List<string>();
            Fact(changes, "tables", a.Tables, b.Tables, Count);
            return changes;
        });

    private static string Inventory(TableInventory inventory) =>
        $"context {Code(inventory.Context.Length == 0 ? "(unnamed)" : inventory.Context)} (migrations in {Code(inventory.Assembly)})";

    private static string Count(int count) => count.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The tables of each context whose list is proved on both sides: one unknown on either says so in <see cref="Inventories"/>
    /// alone, so a table it left out is never read as added or removed, nor counted.
    /// </summary>
    private List<string> Tables(ArchModel @base, ArchModel head)
    {
        var unproved = @base.Inventories.Concat(head.Inventories).Where(i => !i.Tables.Known).Select(i => (i.Context, i.Assembly)).ToHashSet();
        return Compared(@base.Tables.Where(t => !unproved.Contains((t.Context, t.Assembly))), head.Tables.Where(t => !unproved.Contains((t.Context, t.Assembly))));
    }

    private List<string> Compared(IEnumerable<TableNode> before, IEnumerable<TableNode> after) => Keyed(before, after, t => $"{t.Context}\n{t.Name}\n{t.Assembly}",
        t => $"{Table(t)}: isolation {Isolation(t)}"
            + (t.Child is { Known: true, Value: null } ? "" : $" · child {Fact(t.Child, Child)}")
            + (t.Parents is { Known: true, Value: null } ? "" : $" · parents {Fact(t.Parents, Parents)}")
            + (t.Feed is { Known: true, Value: false } ? "" : $" · feed {Fact(t.Feed, YesNo)}")
            + (t.AppendOnly is { Known: true, Value: false } ? "" : $" · append-only {Fact(t.AppendOnly, YesNo)}")
            + $" · writers {Fact(t.Writers, Codes)} (as of {Code(t.Migration)})",
        Table,
        (a, b) =>
        {
            var changes = new List<string>();
            Fact(changes, "isolation", a.Isolation, b.Isolation, Isolation);
            if (!Equals(a.Declared, b.Declared))
            {
                changes.Add($"declared {(a.Declared is null ? "none" : Isolation(a.Declared))} → {(b.Declared is null ? "none" : Isolation(b.Declared))}");
            }
            Fact(changes, "child", a.Child, b.Child, Child);
            Fact(changes, "parents", a.Parents, b.Parents, Parents);
            Fact(changes, "feed", a.Feed, b.Feed, YesNo);
            Fact(changes, "append-only", a.AppendOnly, b.AppendOnly, YesNo);
            Facts(changes, "writers", a.Writers, b.Writers);
            if (changes.Count > 0)
            {
                changes[^1] += $" (as of {Code(b.Migration)})";
            }
            return changes;
        });

    private List<string> Ports(ArchModel @base, ArchModel head) => Keyed(@base.Ports, head.Ports, p => $"{p.Port}\n{p.Assembly}",
        p => $"{Code(p.Port)} in {Code(p.Assembly)}: adapters {(p.Adapters.Count == 0 ? "none" : string.Join(", ", p.Adapters.Select(Adapter)))}"
            + (p.SelectedBy is null ? "" : $" · selected by {Code(p.SelectedBy)}") + $" · chosen {Fact(p.Chosen, Code)}",
        p => $"{Code(p.Port)} in {Code(p.Assembly)}",
        (a, b) =>
        {
            var changes = new List<string>();
            Field(changes, "selected by", a.SelectedBy ?? "none", b.SelectedBy ?? "none");
            Set(changes, "adapters", a.Adapters.Select(Adapter), b.Adapters.Select(Adapter), raw: true);
            Fact(changes, "chosen", a.Chosen, b.Chosen, Code);
            return changes;
        });

    private List<string> Vendors(ArchModel @base, ArchModel head)
    {
        static IEnumerable<(string Assembly, VendorView Vendor)> Of(ArchModel model) => model.Roles.SelectMany(r => r.Vendors.Select(v => (r.Assembly, v)));
        return Keyed(Of(@base), Of(head), v => $"{v.Vendor.Provider}\n{v.Assembly}",
            v => $"{Vendor(v)}: actions {(v.Vendor.Actions.Count == 0 ? "none" : string.Join(", ", v.Vendor.Actions.Select(Action)))} · in development {Fact(v.Vendor.DevChoice, DevChoice)}",
            Vendor,
            (a, b) =>
            {
                var changes = new List<string>();
                Set(changes, "actions", a.Vendor.Actions.Select(Action), b.Vendor.Actions.Select(Action), raw: true);
                Fact(changes, "in development", a.Vendor.DevChoice, b.Vendor.DevChoice, DevChoice);
                return changes;
            });
    }

    private List<string> Projects(ArchModel @base, ArchModel head) => Keyed(@base.Roles, head.Roles, r => r.Assembly,
        r => $"{Code(r.Assembly)}: {Code(r.Role)}{(r.Reached == "host" ? "" : " (in the solution, not referenced by the Host)")}"
            + $" · references {(r.References.Count == 0 ? "none" : Codes(r.References))}",
        r => $"{Code(r.Assembly)} ({Code(r.Role)})",
        (a, b) =>
        {
            var changes = new List<string>();
            Field(changes, "role", a.Role, b.Role);
            Field(changes, "reached by", a.Reached, b.Reached);
            Set(changes, "references", a.References, b.References);
            return changes;
        });

    private List<string> Modules(ArchModel @base, ArchModel head) => Keyed(@base.Modules, head.Modules, m => m.Name,
        m => $"{Code(m.Name)}: {Codes(m.Assemblies)}" + (m.MappedBy.Count == 0 ? "" : $" · mapped by {Codes(m.MappedBy)}"),
        m => Code(m.Name),
        (a, b) =>
        {
            var changes = new List<string>();
            Set(changes, "assemblies", a.Assemblies, b.Assemblies);
            Set(changes, "mapped by", a.MappedBy, b.MappedBy);
            return changes;
        });

    private List<string> Clients(ArchModel @base, ArchModel head) => Keyed(@base.Clients, head.Clients, c => c.Assembly,
        c => $"{Code(c.Assembly)}: {Code(c.Role)}{(c.Process ? "" : " (a library)")} · contracts {(c.Contracts.Count == 0 ? "none" : Codes(c.Contracts))}"
            + $" · through packages {Fact(c.PackageContracts, Codes)} · calls {Fact(c.Calls, Codes)}",
        c => Code(c.Assembly),
        (a, b) =>
        {
            var changes = new List<string>();
            Field(changes, "role", a.Role, b.Role);
            Flag(changes, "runs", a.Process, b.Process);
            Set(changes, "contracts", a.Contracts, b.Contracts);
            Facts(changes, "through packages", a.PackageContracts, b.PackageContracts);
            Facts(changes, "calls", a.Calls, b.Calls);
            return changes;
        });

    private List<string> SignIn(ArchModel @base, ArchModel head)
    {
        var changes = new List<string>();
        Facts(changes, "methods", @base.SignInMethods, head.SignInMethods);
        return changes.Count == 0 ? [] : [Changed("sign-in", changes)];
    }

    // --- Comparing. ---

    /// <summary>
    /// Each entry by its key, in key order: added, removed, or changed where a fact of it did. Where a model holds several
    /// of one key (two types in an assembly declaring one provider), each is said by its place among them; those the two
    /// models hold alike are matched first, so one added or removed beside them leaves the rest unchanged.
    /// </summary>
    private List<string> Keyed<T>(IEnumerable<T> before, IEnumerable<T> after, Func<T, string> key,
        Func<T, string> added, Func<T, string> named, Func<T, T, List<string>> changed)
    {
        var a = before.GroupBy(key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var b = after.GroupBy(key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var lines = new List<string>();
        foreach (var k in a.Keys.Union(b.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var (was, @is) = (a.GetValueOrDefault(k) ?? [], b.GetValueOrDefault(k) ?? []);
            var wasLeft = Enumerable.Range(0, was.Count).ToList();
            var isLeft = Enumerable.Range(0, @is.Count).ToList();
            if (was.Count > 1 || @is.Count > 1)
            {
                foreach (var w in wasLeft.ToList())
                {
                    var alike = isLeft.FindIndex(i => Alike(was[w], @is[i], changed));
                    if (alike >= 0)
                    {
                        wasLeft.Remove(w);
                        isLeft.RemoveAt(alike);
                    }
                }
            }
            for (var j = 0; j < Math.Min(wasLeft.Count, isLeft.Count); j++)
            {
                var changes = changed(was[wasLeft[j]], @is[isLeft[j]]);
                if (changes.Count > 0)
                {
                    lines.Add(Changed(named(@is[isLeft[j]]) + Nth(isLeft[j], @is.Count), changes));
                }
            }
            foreach (var w in wasLeft.Skip(isLeft.Count))
            {
                _removed++;
                lines.Add($"removed {named(was[w])}{Nth(w, was.Count)}");
            }
            foreach (var i in isLeft.Skip(wasLeft.Count))
            {
                _added++;
                lines.Add($"added {added(@is[i])}{Nth(i, @is.Count)}");
            }
        }
        return lines;
    }

    private static string Nth(int index, int count) => count == 1 ? "" : FormattableString.Invariant($" (declaration {index + 1} of {count})");

    /// <summary>Whether nothing of the two differs: asked without keeping a footnote for an unknown nothing will show.</summary>
    private bool Alike<T>(T a, T b, Func<T, T, List<string>> changed)
    {
        var kept = _notes.ToList();
        var alike = changed(a, b).Count == 0;
        _notes.Clear();
        foreach (var (why, n) in kept)
        {
            _notes[why] = n;
        }
        return alike;
    }

    private string Changed(string what, List<string> changes)
    {
        _changed++;
        return $"changed {what}: {string.Join("; ", changes)}";
    }

    private static void Field(List<string> changes, string what, string a, string b)
    {
        if (!string.Equals(a, b, StringComparison.Ordinal))
        {
            changes.Add($"{what} {Code(a)} → {Code(b)}");
        }
    }

    private static void Flag(List<string> changes, string what, bool a, bool b)
    {
        if (a != b)
        {
            changes.Add(b ? $"now {what}" : $"no longer {what}");
        }
    }

    /// <param name="raw">Each item is already markdown.</param>
    private static void Set(List<string> changes, string what, IEnumerable<string> a, IEnumerable<string> b, bool raw = false)
    {
        var (was, @is) = (a.ToList(), b.ToList());
        var shown = (string s) => raw ? s : Code(s);
        var plus = @is.Except(was, StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(s => $"+{shown(s)}");
        var minus = was.Except(@is, StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(s => $"−{shown(s)}");
        var all = plus.Concat(minus).ToList();
        if (all.Count > 0)
        {
            changes.Add($"{what} {string.Join(", ", all)}");
        }
    }

    /// <summary>A fact changed: from known to unknown or back, or to another known value (a record of strings, compared by its fields).</summary>
    private void Fact<T>(List<string> changes, string what, Evidence<T> a, Evidence<T> b, Func<T, string> show)
    {
        if (a.Known != b.Known || (a.Known && !EqualityComparer<T>.Default.Equals(a.Value, b.Value)))
        {
            changes.Add($"{what} {Fact(a, show)} → {Fact(b, show)}");
        }
    }

    /// <summary>A list known on both sides changes by its items; otherwise as any fact does.</summary>
    private void Facts(List<string> changes, string what, Evidence<IReadOnlyList<string>> a, Evidence<IReadOnlyList<string>> b)
    {
        if (a.Known && b.Known)
        {
            Set(changes, what, a.Value ?? [], b.Value ?? []);
            return;
        }
        Fact(changes, what, a, b, Codes);
    }

    // --- Writing. ---

    private string Fact<T>(Evidence<T> fact, Func<T, string> show) => fact.Known ? show(fact.Value!) : Unknown(fact.Source);

    private string Unknown(string why)
    {
        if (!_notes.TryGetValue(why, out var n))
        {
            _notes[why] = n = _notes.Count + 1;
        }
        return $"unknown[^{n.ToString(CultureInfo.InvariantCulture)}]";
    }

    private string Isolation(TableNode table) =>
        table.Isolation.Known || table.Declared is null ? Fact(table.Isolation, Isolation) : $"{Fact(table.Isolation, Isolation)}, declared {Isolation(table.Declared)}";

    private static string Isolation(IsolationView view) => Code(view.Column is null ? view.Kind : $"{view.Kind}({view.Column})");

    private static string Table(TableNode table) => $"{Code(table.Name)} ({Code(table.Context)}, migrations in {Code(table.Assembly)})";

    private static string Child(ChildView? child) =>
        child is null ? "none" : $"of {Code(child.Root)}, its {Code(child.Key)} the root's {Code(child.RootKey)}, held by {Code(child.Column)}";

    private static string Parents(ParentsView? parents) => parents is null ? "none" : $"{Code(parents.PartitionColumn)} → {Code(parents.ParentColumn)}";

    private static string YesNo(bool value) => value ? "yes" : "no";

    private static string Adapter(AdapterNode adapter) =>
        (adapter.Name is null ? Code(adapter.Assembly) : $"{Code(adapter.Name)} in {Code(adapter.Assembly)}") + $" ({Code(adapter.Lifetime)})";

    private static string Vendor((string Assembly, VendorView Vendor) v) => $"{Code(v.Vendor.Provider)} in {Code(v.Assembly)}";

    private static string Action(ActionView action) => $"{Code(action.Name)} ({Code(action.Acts)})";

    private static string DevChoice(DevChoice choice) => choice.Because is null ? Code(DevUseJson.Name(choice.Uses)) : $"{Code(DevUseJson.Name(choice.Uses))}, because {Escape(choice.Because)}";

    private static string Codes(IReadOnlyList<string> items) => items.Count == 0 ? "none" : string.Join(", ", items.Select(Code));

    /// <summary>
    /// A code span holding <paramref name="text"/> as written: fenced by more backticks than any run in it, so nothing in it
    /// (a pipe, an angle bracket, a backtick) is read as markdown or HTML.
    /// </summary>
    internal static string Code(string text)
    {
        text = text.ReplaceLineEndings(" ");
        if (text.Trim().Length == 0)
        {
            return "(empty)";
        }
        var longest = 0;
        for (var (i, run) = (0, 0); i < text.Length; i++)
        {
            run = text[i] == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }
        var fence = new string('`', longest + 1);
        var pad = text.StartsWith('`') || text.EndsWith('`') ? " " : "";
        return $"{fence}{pad}{text}{pad}{fence}";
    }

    /// <summary>Prose read as written: every character markdown or HTML would read otherwise escaped.</summary>
    internal static string Escape(string text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (var c in text.ReplaceLineEndings(" "))
        {
            if (c is '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>' or '|' or '~' or '#' or '&' or '!')
            {
                escaped.Append('\\');
            }
            escaped.Append(c);
        }
        return escaped.ToString();
    }
}
