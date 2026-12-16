using System.Globalization;
using System.Text;

namespace Levee.Cli;

/// <summary>
/// A model drawn as Mermaid: a view of it as a flowchart, or its containers as C4. Only what the model proves is drawn,
/// each edge named for what proves it; what it doesn't know is said, never drawn as if it were. Ids follow the model's own
/// order, so the same model draws the same text.
/// </summary>
internal static class ArchMermaid
{
    public static readonly string[] Views = ["modules", "roles", "operations", "data"];

    // The roles, from what runs to what's shared, as the reference page lists them; any other after, by name.
    private static readonly string[] RoleOrder =
        ["Host", "HostPart", "Composition", "Projection", "Application", "Adapter", "Infrastructure", "Domain", "Contracts", "Kernel", "Client", "Web", "Tool"];

    public static string Render(ArchModel model, string view) => view switch
    {
        "modules" => Modules(model),
        "roles" => Roles(model),
        "operations" => Operations(model),
        "data" => Data(model),
        _ => throw new CliException($"There's no view {view}. Fix: one of {string.Join(", ", Views)}."),
    };

    /// <summary>Each assembly's id, by the model's order of them.</summary>
    private sealed class Ids
    {
        private readonly Dictionary<string, string> _assemblies;
        private readonly Dictionary<string, string> _vendors;

        public Ids(ArchModel model)
        {
            _assemblies = model.Roles.Select((r, i) => (r.Assembly, Id: $"a{i}")).ToDictionary(x => x.Assembly, x => x.Id, StringComparer.Ordinal);
            _vendors = model.Roles.SelectMany(r => r.Vendors).Select(v => v.Provider).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .Select((p, i) => (p, Id: $"v{i}")).ToDictionary(x => x.p, x => x.Id, StringComparer.Ordinal);
        }

        public string? Assembly(string name) => _assemblies.GetValueOrDefault(name);

        public string Vendor(string provider) => _vendors[provider];

        public IEnumerable<KeyValuePair<string, string>> AllVendors => _vendors.OrderBy(v => v.Key, StringComparer.Ordinal);
    }

    private static string Modules(ArchModel model)
    {
        var ids = new Ids(model);
        var text = Head("Modules: each one's projects, its ports and their adapters, and the vendors it declares");
        var placed = new HashSet<string>(StringComparer.Ordinal);
        var moduleOf = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < model.Modules.Count; i++)
        {
            var module = model.Modules[i];
            text.Append(CultureInfo.InvariantCulture, $"  subgraph m{i}[\"{Label(module.Name)}\"]\n");
            foreach (var assembly in module.Assemblies.Where(a => ids.Assembly(a) is not null))
            {
                text.Append(CultureInfo.InvariantCulture, $"    {ids.Assembly(assembly)}[\"{Label(assembly)}\"]\n");
                placed.Add(assembly);
                moduleOf[assembly] = $"m{i}";
            }
            text.Append("  end\n");
        }
        foreach (var role in model.Roles.Where(r => !placed.Contains(r.Assembly)))
        {
            text.Append(CultureInfo.InvariantCulture, $"  {ids.Assembly(role.Assembly)}[\"{Label(role.Assembly)}\"]\n");
        }
        Ports(model, ids, text);
        Vendors(model, ids, text);
        // A module reaching another: some assembly of it references one of the other's.
        var crossings = new SortedSet<(string, string)>();
        foreach (var role in model.Roles)
        {
            foreach (var reference in role.References)
            {
                if (moduleOf.TryGetValue(role.Assembly, out var from) && moduleOf.TryGetValue(reference, out var to) && from != to)
                {
                    crossings.Add((from, to));
                }
            }
        }
        foreach (var (from, to) in crossings)
        {
            text.Append(CultureInfo.InvariantCulture, $"  {from} -->|references| {to}\n");
        }
        for (var i = 0; i < model.Modules.Count; i++)
        {
            foreach (var mapper in model.Modules[i].MappedBy.Where(m => ids.Assembly(m) is not null))
            {
                text.Append(CultureInfo.InvariantCulture, $"  {ids.Assembly(mapper)} -.->|maps its model| m{i}\n");
            }
        }
        return Solution(model, ids, text);
    }

    private static string Roles(ArchModel model)
    {
        var ids = new Ids(model);
        var text = Head("Roles: each project in its role, each arrow a reference");
        foreach (var group in model.Roles.GroupBy(r => r.Role, StringComparer.Ordinal)
            .OrderBy(g => Array.IndexOf(RoleOrder, g.Key) is var i and >= 0 ? i : RoleOrder.Length).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            var known = Array.IndexOf(RoleOrder, group.Key);
            var id = known >= 0 ? known.ToString(CultureInfo.InvariantCulture) : "x" + group.Key;
            text.Append(CultureInfo.InvariantCulture, $"  subgraph role_{id}[\"{Label(group.Key)}\"]\n");
            foreach (var role in group)
            {
                text.Append(CultureInfo.InvariantCulture, $"    {ids.Assembly(role.Assembly)}[\"{Label(role.Assembly)}\"]\n");
            }
            text.Append("  end\n");
        }
        foreach (var role in model.Roles)
        {
            foreach (var reference in role.References.Where(r => ids.Assembly(r) is not null))
            {
                text.Append(CultureInfo.InvariantCulture, $"  {ids.Assembly(role.Assembly)} --> {ids.Assembly(reference)}\n");
            }
        }
        return Solution(model, ids, text);
    }

    private static string Operations(ArchModel model)
    {
        var ids = new Ids(model);
        var text = Head("Operations: what the Host serves, by the assembly declaring each, and the clients referencing them");
        var index = 0;
        foreach (var group in model.Operations.Select(o => (o.Assembly, Node: Node(ref index, "o", o.Name, $"{o.Access} · {o.Effects} · {o.Scope}", "[\"", "\"]")))
            .Concat(model.Subscriptions.Select(s => (s.Assembly, Node: Node(ref index, "s", s.Name, $"{s.Access} · streams {s.Item} · {s.Scope}", "([\"", "\"])"))))
            .GroupBy(x => x.Assembly, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            text.Append(CultureInfo.InvariantCulture, $"  subgraph {ids.Assembly(group.Key) ?? "x" + index.ToString(CultureInfo.InvariantCulture)}[\"{Label(group.Key)}\"]\n");
            foreach (var (_, node) in group)
            {
                text.Append(CultureInfo.InvariantCulture, $"    {node}\n");
            }
            text.Append("  end\n");
        }
        foreach (var client in model.Clients)
        {
            text.Append(CultureInfo.InvariantCulture, $"  {ids.Assembly(client.Assembly)}[\"{Label(client.Assembly)}<br/>{Label(client.Role)}\"]\n");
            foreach (var contracts in client.Contracts.Where(c => ids.Assembly(c) is not null))
            {
                text.Append(CultureInfo.InvariantCulture, $"  {ids.Assembly(client.Assembly)} -->|references| {ids.Assembly(contracts)}\n");
            }
        }
        text.Append("  %% Who may call each: the access policy decides at run time, so it isn't drawn.\n");
        return text.ToString();
    }

    private static string Node(ref int index, string prefix, string name, string detail, string open, string close) =>
        $"{prefix}{index++}{open}{Label(name)}<br/>{Label(detail)}{close}";

    private static string Data(ArchModel model)
    {
        var text = Head("Data: each table its migrations make, the isolation they install, and the root each child is held to");
        var ids = model.Tables.Select((t, i) => (t, Id: $"t{i}")).ToDictionary(x => (x.t.Context, x.t.Name), x => x.Id);
        var unknown = new List<string>();
        foreach (var context in model.Tables.GroupBy(t => (t.Context, t.Assembly)).OrderBy(g => g.Key.Context, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Assembly, StringComparer.Ordinal).Select((g, i) => (g, i)))
        {
            var (name, assembly) = context.g.Key;
            text.Append(CultureInfo.InvariantCulture, $"  subgraph c{context.i}[\"{Label(name.Length == 0 ? assembly : $"{name} · {assembly}")}\"]\n");
            foreach (var table in context.g)
            {
                var id = ids[(table.Context, table.Name)];
                var isolation = table.Isolation.Known ? Isolation(table.Isolation.Value!)
                    : table.Declared is { } declared ? $"declared {Isolation(declared)}, not proved" : "isolation unknown";
                var marks = (table.Feed is { Known: true, Value: true } ? " · feed" : "") + (table.AppendOnly is { Known: true, Value: true } ? " · append-only" : "");
                text.Append(CultureInfo.InvariantCulture, $"    {id}[(\"{Label(table.Name)}<br/>{Label(isolation + marks)}\")]\n");
                if (!table.Isolation.Known)
                {
                    unknown.Add(id);
                }
            }
            text.Append("  end\n");
        }
        // A context whose tables aren't proved is drawn as that, never as having none.
        foreach (var (inventory, i) in model.Inventories.Where(i => !i.Tables.Known).Select((x, i) => (x, i)))
        {
            var id = $"u{i}";
            text.Append(CultureInfo.InvariantCulture,
                $"  {id}[\"{Label(inventory.Context.Length == 0 ? inventory.Assembly : $"{inventory.Context} · {inventory.Assembly}")}<br/>{Label($"tables unknown: {inventory.Tables.Source}")}\"]\n");
            unknown.Add(id);
        }
        foreach (var table in model.Tables)
        {
            var id = ids[(table.Context, table.Name)];
            if (table.Child is { Known: true, Value: { } child } && ids.TryGetValue((table.Context, child.Root), out var root))
            {
                text.Append(CultureInfo.InvariantCulture, $"  {id} -->|child of, by {Label(child.Key)}| {root}\n");
            }
        }
        if (unknown.Count > 0)
        {
            text.Append("  classDef unknown stroke-dasharray: 4 4\n");
            text.Append(CultureInfo.InvariantCulture, $"  class {string.Join(",", unknown)} unknown\n");
        }
        return text.ToString();
    }

    private static string Isolation(IsolationView view) => view.Column is null ? view.Kind : $"{view.Kind}({view.Column})";

    /// <summary>The containers: the Host, its Tool and each client that runs, the database, and each vendor a container's build declares.</summary>
    public static string C4(ArchModel model)
    {
        var ids = new Ids(model);
        var text = new StringBuilder("C4Container\n");
        text.Append(CultureInfo.InvariantCulture, $"  title {Quoted(model.Host.Assembly)}\n");
        var host = ids.Assembly(model.Host.Assembly) ?? "host";
        text.Append(CultureInfo.InvariantCulture, $"  Container({host}, {Quoted(model.Host.Assembly)}, \"Host\", {Quoted($"{Count(model.Operations.Count, "operation")}, {Count(model.Subscriptions.Count, "subscription")}")})\n");
        var tools = model.Roles.Where(r => r.Role == "Tool").ToList();
        foreach (var tool in tools)
        {
            text.Append(CultureInfo.InvariantCulture, $"  Container({ids.Assembly(tool.Assembly)}, {Quoted(tool.Assembly)}, \"Tool\", \"run as the database's owner\")\n");
        }
        var running = model.Clients.Where(c => c.Process).ToList();
        foreach (var client in running)
        {
            text.Append(CultureInfo.InvariantCulture, $"  Container({ids.Assembly(client.Assembly)}, {Quoted(client.Assembly)}, {Quoted(client.Role)}, \"\")\n");
        }
        var unproved = model.Inventories.Count(i => !i.Tables.Known);
        if (model.Tables.Count > 0 || unproved > 0)
        {
            var made = $"{model.Tables.Count} tables its migrations make" + (unproved > 0 ? $", and those of {unproved} context(s) not proved" : "");
            text.Append(CultureInfo.InvariantCulture, $"  ContainerDb(db, \"PostgreSQL\", \"\", {Quoted(made)})\n");
        }
        foreach (var vendor in ids.AllVendors)
        {
            text.Append(CultureInfo.InvariantCulture, $"  System_Ext({vendor.Value}, {Quoted(vendor.Key)}, \"a vendor\")\n");
        }
        var hostGraph = model.Roles.Where(r => r.Reached == "host").Select(r => r.Assembly).ToHashSet(StringComparer.Ordinal);
        // Where its migrations make tables, or tables not proved: an assembly whose list is unknown still migrates.
        var migrated = model.Inventories.Where(i => !i.Tables.Known || i.Tables.Value > 0).Select(i => i.Assembly).ToHashSet(StringComparer.Ordinal);
        if (migrated.Where(hostGraph.Contains).Order(StringComparer.Ordinal).ToList()
            is { Count: > 0 } migrating)
        {
            text.Append(CultureInfo.InvariantCulture, $"  Rel({host}, db, {Quoted($"migrations in {string.Join(", ", migrating)}")})\n");
        }
        foreach (var tool in tools.Where(t => migrated.Contains(t.Assembly)))
        {
            text.Append(CultureInfo.InvariantCulture, $"  Rel({ids.Assembly(tool.Assembly)}, db, \"its own migrations\")\n");
        }
        foreach (var client in running.Where(c => c.Contracts.Count > 0))
        {
            text.Append(CultureInfo.InvariantCulture, $"  Rel({ids.Assembly(client.Assembly)}, {host}, {Quoted($"references {string.Join(", ", client.Contracts)}")})\n");
        }
        foreach (var provider in model.Roles.Where(r => r.Reached == "host").SelectMany(r => r.Vendors).Select(v => v.Provider).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            text.Append(CultureInfo.InvariantCulture, $"  Rel({host}, {ids.Vendor(provider)}, \"declares provider\")\n");
        }
        return text.ToString();
    }

    private static string Count(int count, string what) => $"{count.ToString(CultureInfo.InvariantCulture)} {what}{(count == 1 ? "" : "s")}";

    private static void Ports(ArchModel model, Ids ids, StringBuilder text)
    {
        for (var i = 0; i < model.Ports.Count; i++)
        {
            var port = model.Ports[i];
            text.Append(CultureInfo.InvariantCulture, $"  p{i}{{{{\"{Label(port.Port)}\"}}}}\n");
            if (ids.Assembly(port.Assembly) is { } declaring)
            {
                text.Append(CultureInfo.InvariantCulture, $"  {declaring} -->|declares port| p{i}\n");
            }
            foreach (var adapter in port.Adapters.Where(a => ids.Assembly(a.Assembly) is not null))
            {
                text.Append(CultureInfo.InvariantCulture, $"  {ids.Assembly(adapter.Assembly)} -->|{(adapter.Name is null ? "implements" : $"implements as {Label(adapter.Name)}")}| p{i}\n");
            }
        }
    }

    private static void Vendors(ArchModel model, Ids ids, StringBuilder text)
    {
        foreach (var vendor in ids.AllVendors)
        {
            text.Append(CultureInfo.InvariantCulture, $"  {vendor.Value}[/\"{Label(vendor.Key)}\"/]\n");
        }
        foreach (var role in model.Roles)
        {
            foreach (var vendor in role.Vendors)
            {
                text.Append(CultureInfo.InvariantCulture, $"  {ids.Assembly(role.Assembly)} -->|declares provider| {ids.Vendor(vendor.Provider)}\n");
            }
        }
    }

    // Projects the Host doesn't reference, found in its solution, drawn dashed.
    private static string Solution(ArchModel model, Ids ids, StringBuilder text)
    {
        if (model.Roles.Where(r => r.Reached == "solution").Select(r => ids.Assembly(r.Assembly)).ToList() is { Count: > 0 } found)
        {
            text.Append("  classDef solution stroke-dasharray: 4 4\n");
            text.Append(CultureInfo.InvariantCulture, $"  class {string.Join(",", found)} solution\n");
        }
        return text.ToString();
    }

    private static StringBuilder Head(string title) => new($"---\ntitle: \"{title}\"\n---\nflowchart LR\n");

    /// <summary>Text as Mermaid shows it, never read as its syntax: <c>#</c> first, as every entity begins with it.</summary>
    internal static string Label(string text) => text
        .Replace("#", "#35;", StringComparison.Ordinal)
        .Replace("\"", "#quot;", StringComparison.Ordinal)
        .Replace("<", "#lt;", StringComparison.Ordinal)
        .Replace(">", "#gt;", StringComparison.Ordinal)
        .Replace("\n", " ", StringComparison.Ordinal);

    // C4's arguments are quoted strings: a quote inside one has no escape, so it's dropped.
    private static string Quoted(string text) => $"\"{text.Replace("\"", "", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal)}\"";
}
