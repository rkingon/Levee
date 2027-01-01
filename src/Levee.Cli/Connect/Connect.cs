using System.Text.Json;
using static Levee.Cli.CatalogCommand;

namespace Levee.Cli;

/// <summary>
/// <c>dotnet levee connect</c>: another Levee platform's operations as a typed provider client of the Adapter project's, written
/// from the catalog that platform serves the app's client there. Its calls are any provider's (the resilience, the keys, what
/// Development answers), and its types stay in the adapter that maps them, as a vendor's do.
/// </summary>
[Brief("Calling another Levee platform from this one (its operations, typed)",
    Shape = "`dotnet levee connect Billing --url https://billing.example.com/ops` writes a typed client of the operations its OAuth client was granted into the Adapter project; an adapter of the app's port takes `BillingApi` and maps its types. `dotnet levee connect Billing` again takes what changed, naming each change; `--check` in CI. Never the other platform's Contracts project, nor a hand-written HttpClient.",
    Doc = "docs/providers.md#Another Levee platform")]
internal static class Connect
{
    public const string Command = "connect";

    /// <param name="wire">What answers in place of the network, for a test.</param>
    /// <param name="environment">What reads the environment, for a test.</param>
    public static async Task<int> RunAsync(Args args, string workingDirectory, TextWriter output, CancellationToken ct, HttpMessageHandler? wire = null,
        Func<string, string?>? environment = null)
    {
        var name = args.Positional(0, "what to call the platform here (Billing)");
        if (!GenerateAdapter.TypeName().IsMatch(name))
        {
            throw new CliException($"'{name}' isn't what a platform is called here: PascalCase, like Billing.");
        }
        var root = Files.AppRoot(workingDirectory);
        var project = Project(root, workingDirectory, name, args.Option("project"));
        var folder = Path.Combine(Path.GetDirectoryName(project)!, name);
        string At(string kind) => Path.Combine(folder, $"{name}.{kind}");
        var before = Connection.Read(At("connection.json"));
        var first = before is null;
        var check = args.Flag("check");
        if (check && first)
        {
            throw new CliException($"{name} isn't connected: there's no {Path.GetRelativePath(root, At("connection.json"))}. Fix: dotnet levee connect {name} --url <where it serves its operations>.");
        }
        if (check && args.Named.Except(["check", "project"], StringComparer.Ordinal).FirstOrDefault() is { } changing)
        {
            throw new CliException($"--check holds the client to what it was connected with, and --{changing} would change that. Fix: run it with one or the other.");
        }
        if (!first && args.Flag("sandbox"))
        {
            throw new CliException($"--sandbox is said as {name} is first connected. Fix: in {name}.cs, [Provider(..., Dev = DevUses.Sandbox)].");
        }
        var connection = Asked(args, name, before, workingDirectory, folder);
        var text = connection.Catalog is { } file
            ? await FileAsync(Path.GetFullPath(file, folder), ct)
            : await FetchedAsync(name, connection, wire, environment ?? Environment.GetEnvironmentVariable, ct);
        var served = Parsed(text, connection);
        var (taken, left) = Taken(served, connection, name);
        if (first)
        {
            connection = connection with { LeftOut = ConnectedNames.Shared(taken.Operations.Select(o => o.Type)) };
        }
        var client = new ConnectedClient(name, $"{Files.RootNamespace(project)}.{name}", connection.LeftOut, $"dotnet levee connect {name}", taken.Operations).Write();
        var snapshot = CatalogFile.Serialize(taken);

        var written = File.Exists(At("catalog.json")) ? Files.Lf(await File.ReadAllTextAsync(At("catalog.json"), ct)) : null;
        var changes = written is null ? [] : CatalogDiff.Between(CatalogFile.Parse(written, At("catalog.json")), taken);
        await SayAsync(changes, name, served, connection, output);
        if (check)
        {
            var same = written == snapshot && File.Exists(At("g.cs")) && Files.Lf(await File.ReadAllTextAsync(At("g.cs"), ct)) == client;
            await output.WriteLineAsync(same
                ? $"{name}'s client is what the platform serves it: {Operations(taken.Operations.Count)}."
                : $"{name}'s client isn't what the platform serves it now. Fix: dotnet levee connect {name}, and commit what it writes.");
            return same ? 0 : 1;
        }

        var plan = new GenerateAdapter.Plan(root);
        void Rewrite(string path, string content)
        {
            if (File.Exists(path))
            {
                plan.Edit(path, _ => content);
            }
            else
            {
                plan.Create(path, content);
            }
        }
        Rewrite(At("connection.json"), connection.Serialize());
        Rewrite(At("catalog.json"), snapshot);
        Rewrite(At("g.cs"), client);
        // The app's from its first writing, to change, rename or fold into a file of its own.
        if (first)
        {
            plan.Create(At("cs"), Setup(name, $"{Files.RootNamespace(project)}.{name}", args.Flag("sandbox")));
            Reference(plan, project, root);
            Address(plan, root, name, connection);
        }
        plan.Write();
        foreach (var change in plan.Changes)
        {
            await output.WriteLineAsync($"  {(change.Before is null ? "create" : "update")}  {plan.Display(change.Path)}");
        }
        await output.WriteLineAsync($"{name}: {Operations(taken.Operations.Count)}.");
        foreach (var (operation, why) in left)
        {
            await output.WriteLineAsync($"  left out  {operation}: {why}");
        }
        var remaining = Remaining(root, name, before, connection, folder).ToList();
        if (remaining.Count > 0)
        {
            await output.WriteLineAsync("\nLeft for you:");
            foreach (var thing in remaining)
            {
                await output.WriteLineAsync($"  - {thing}");
            }
        }
        return 0;
    }

    /// <summary>What's the app's to do once it's written: on its first connection, and where a rerun moved or reads what it can't follow.</summary>
    private static IEnumerable<string> Remaining(string root, string name, Connection? before, Connection connection, string folder)
    {
        if (before is null)
        {
            yield return $"Its client's credentials, where the app's other secrets are: {name}:ClientId and {name}:ClientSecret, never in a committed file.";
        }
        if (before is null || before.Url != connection.Url || before.TokenUrl != connection.TokenUrl)
        {
            foreach (var setting in Unaddressed(root, name, connection))
            {
                yield return setting;
            }
        }
        if (before is null)
        {
            yield return $"An adapter of the app's own port that takes {name}Api and maps its types and its refusals into the app's (docs/providers.md#Another Levee platform).";
        }
        if (connection.Catalog is { } file && Path.GetFullPath(file, folder) is var kept && Outside(root, kept))
        {
            yield return $"The catalog it's written from is outside this repository ({kept}), where neither --check in CI nor another checkout finds it. "
                + $"Fix: keep a copy in the repository, --catalog <its path here>; or ask the platform itself, --url {connection.Url}.";
        }
    }

    /// <summary>Each Host's setting its calls would go elsewhere by, or nowhere: what it says now, and what it was connected at.</summary>
    private static IEnumerable<string> Unaddressed(string root, string name, Connection connection)
    {
        var hosts = Files.ProjectsOf(root, "Host").Select(h => Path.Combine(Path.GetDirectoryName(h)!, "appsettings.json")).ToList();
        if (hosts.Count == 0)
        {
            yield return $"Its addresses in its Host's configuration: {name}:Url, {connection.Url}, and {name}:TokenUrl, {connection.TokenUrl}.";
        }
        foreach (var settings in hosts)
        {
            foreach (var (key, needed) in new[] { ("Url", connection.Url), ("TokenUrl", connection.TokenUrl) })
            {
                var says = File.Exists(settings) ? GenerateAdapter.Setting(settings, $"{name}:{key}") : null;
                var at = Uri.TryCreate(says, UriKind.Absolute, out var said) ? key == "Url" ? PlatformAddress.Operations(said) : said : null;
                if (at != needed)
                {
                    yield return $"{name}:{key} in {Path.GetRelativePath(root, settings)} is {(says is null ? "unset" : says)}, and {name} was connected at {needed}: set it to that, unless another of the Host's settings does.";
                }
            }
        }
    }

    /// <summary>Whether <paramref name="path"/> is in no checkout of the app's: outside its git repository, or its solution's folder where it's in none.</summary>
    private static bool Outside(string root, string path)
    {
        var repository = new DirectoryInfo(root);
        while (repository is not null && !Path.Exists(Path.Combine(repository.FullName, ".git")))
        {
            repository = repository.Parent;
        }
        return Path.GetRelativePath(repository?.FullName ?? root, path) is var relative
            && (Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar)[0] == "..");
    }

    private static string Operations(int count) => count == 1 ? "1 operation" : $"{count} operations";

    /// <summary>The Adapter project it's in: the one named, else the one it was connected in, else the app's one.</summary>
    private static string Project(string root, string workingDirectory, string name, string? named)
    {
        if (named is null && Files.ProjectsOf(root, "Adapter").Where(p => File.Exists(Path.Combine(Path.GetDirectoryName(p)!, name, $"{name}.connection.json"))).ToList() is [var connected])
        {
            return connected;
        }
        return GenerateAdapter.Destination(root, workingDirectory, "Adapter", named, "--project", "the Adapter project its client is written in");
    }

    /// <summary>
    /// What to ask: what it was connected with, each part a flag names in its place. An address given with no catalog file asks
    /// the platform there, whatever was read before.
    /// </summary>
    private static Connection Asked(Args args, string name, Connection? before, string workingDirectory, string folder)
    {
        var url = args.Option("url") is { } given ? PlatformAddress.Operations(Address(given, "--url")) : before?.Url;
        if (url is null)
        {
            throw new CliException($"--url is required to connect {name}: where it serves its operations, https://<its address>/ops.");
        }
        var token = args.Option("token-url") is { } endpoint ? Address(endpoint, "--token-url")
            : before is not null && url == before.Url ? before.TokenUrl
            : new Uri(url, "../connect/token");
        // Relative to the file that says it, and written one way on every machine.
        var catalog = args.Option("catalog") is { } file ? Path.GetRelativePath(folder, Path.GetFullPath(file, workingDirectory)).Replace(Path.DirectorySeparatorChar, '/')
            : args.Option("url") is null ? before?.Catalog : null;
        IReadOnlyList<string> Chosen(string option, IReadOnlyList<string>? held) =>
            args.Options(option) is { Count: > 0 } chosen ? [.. chosen.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)] : held ?? [];
        return new(url, token, catalog, Chosen("access", before?.Access), Chosen("operation", before?.Operations), before?.LeftOut ?? "");
    }

    private static Uri Address(string given, string option) =>
        Uri.TryCreate(given, UriKind.Absolute, out var url) && Connection.Https(url) && url.Query.Length == 0 && url.Fragment.Length == 0
            ? url
            : throw new CliException($"{option} is an https address with no user, query or fragment in it, which a client's secret and its tokens go to (localhost included): {option} https://<its address>.");

    private static async Task<string> FileAsync(string path, CancellationToken ct) =>
        File.Exists(path) ? await File.ReadAllTextAsync(path, ct)
        : throw new CliException($"There's no catalog at {path}. Fix: name the platform's committed catalog.json, --catalog <its path>; or ask the platform for it, --url <where it serves its operations>.");

    private static async Task<string> FetchedAsync(string name, Connection connection, HttpMessageHandler? wire, Func<string, string?> environment, CancellationToken ct)
    {
        string Credential(string part) => environment($"{name}__{part}") is { Length: > 0 } value ? value
            : throw new CliException($"{name}__{part} isn't set, so {connection.Url} can't be asked as the app's client there. "
                + $"Fix: set {name}__ClientId and {name}__ClientSecret in the environment to the client the platform issued this app; or connect from its committed catalog, --catalog <its catalog.json>.");
        return await PlatformCatalog.FetchAsync(name, connection, Credential("ClientId"), Credential("ClientSecret"), wire, ct);
    }

    private static CatalogView Parsed(string text, Connection connection)
    {
        var source = connection.Catalog ?? new Uri(connection.Url, "catalog").AbsoluteUri;
        try
        {
            return CatalogFile.Parse(text, source);
        }
        catch (CliException) when (connection.Catalog is null)
        {
            throw new CliException($"{source} answered a catalog this version of Levee ({Cli.Version}) doesn't read. Fix: update this app's Levee and its tool to the platform's version.");
        }
    }

    /// <summary>The operations its client holds one of: those served and asked for, less what no client calls unattended.</summary>
    private static (CatalogView Taken, IReadOnlyList<(string Operation, string Why)> Left) Taken(CatalogView served, Connection connection, string name)
    {
        var seen = served.Operations.Where(o => !o.Internal).ToList();
        if (connection.Operations.FirstOrDefault(asked => !seen.Any(o => o.Name == asked)) is { } unseen)
        {
            throw new CliException($"{name} has no operation {unseen} its client may call. Fix: name one it has with --operation, or have the platform grant the client its access word.");
        }
        var asked = seen.Where(o => (connection.Access.Count == 0 || connection.Access.Contains(o.Access, StringComparer.Ordinal))
            && (connection.Operations.Count == 0 || connection.Operations.Contains(o.Name, StringComparer.Ordinal))).ToList();
        var left = (from o in asked let why = Unattended(o) where why is not null select (Operation: o.Name, Why: why)).ToList();
        var taken = asked.Where(o => Unattended(o) is null).ToList();
        if (taken.Count > 0)
        {
            return (new CatalogView(taken), left);
        }
        var none = $"{name} has no operation to connect to{(connection.Access.Count + connection.Operations.Count > 0 ? " among those asked for" : "")}";
        throw new CliException(left.Count == 0
            ? $"{none}: it shows this client {Operations(seen.Count)}; nothing was written. Fix: have the platform grant the client the access words it needs, or name others with --access."
            : $"{none}: {string.Join("; ", left.Select(l => $"{l.Operation} is left out ({l.Why})"))}. Nothing was written. Fix: "
                + (seen.Any(o => Unattended(o) is null) ? "name others with --operation or --access." : "none needed here: each is left out for what it is, whatever the client may call, so there's no client of these to write."));
    }

    /// <summary>Why no client holds <paramref name="o"/>, whoever asked for it, or null where one does.</summary>
    private static string? Unattended(OperationView o) =>
        o.Destructive ? "destructive, so a person approves each call of it"
        : o.Types.GetValueOrDefault(o.Type) is not RecordShape ? "its input is one value, and a provider's request is a record"
        : null;

    /// <summary>What changed since it was last written, as whoever calls it reads it: each change's Fix is the platform's, not theirs.</summary>
    private static async Task SayAsync(IReadOnlyList<CatalogChange> changes, string name, CatalogView served, Connection connection, TextWriter output)
    {
        string Gone(string operation) => served.Operations.FirstOrDefault(o => o.Name == operation && !o.Internal) switch
        {
            null => "no longer among this client's: the platform removed it, or no longer grants it.",
            var still when Unattended(still) is { } why => $"left out now: {why}.",
            var still => $"left out by what this asks for ({string.Join(' ', connection.Access.Select(a => $"--access {a}").Concat(connection.Operations.Select(o => $"--operation {o}")))}); "
                + $"the platform still has it, granted by {still.Access}.",
        };
        foreach (var group in changes.GroupBy(c => c.Breaking).OrderByDescending(g => g.Key))
        {
            await output.WriteLineAsync(group.Key ? $"Changed in {name}'s client, and may break what calls it:" : $"Changed in {name}'s client:");
            foreach (var change in group)
            {
                var said = change.Operation is { } operation && change.Message.StartsWith("removed.", StringComparison.Ordinal)
                    ? Gone(operation)
                    : change.Message.Split(" Fix: ")[0];
                await output.WriteLineAsync($"  {Diff.Line(change with { Message = said })}");
            }
        }
    }

    private static void Reference(GenerateAdapter.Plan plan, string project, string root)
    {
        if (GenerateAdapter.ReferencesHttp(File.ReadAllText(project)))
        {
            return;
        }
        var packages = GenerateAdapter.Central(project, root);
        plan.Edit(project, text => GenerateAdapter.AddItem(text, "PackageReference", packages is null
            ? $"""<PackageReference Include="Levee.Http" Version="{GenerateAdapter.LeveeVersion(text)}" />"""
            : """<PackageReference Include="Levee.Http" />"""));
        if (packages is not null)
        {
            plan.Edit(packages, text => GenerateAdapter.AddPackageVersion(text, "Levee.Http"));
        }
    }

    private static void Address(GenerateAdapter.Plan plan, string root, string name, Connection connection)
    {
        foreach (var settings in Files.ProjectsOf(root, "Host").Select(h => Path.Combine(Path.GetDirectoryName(h)!, "appsettings.json")).Where(File.Exists))
        {
            if (GenerateAdapter.Address(settings, name, ("Url", connection.Url.AbsoluteUri), ("TokenUrl", connection.TokenUrl.AbsoluteUri)) is { } edit)
            {
                plan.Edit(settings, edit);
            }
        }
    }

    private static string Setup(string name, string @namespace, bool sandbox) => $$"""
        using Levee;
        using Levee.Http;
        using Microsoft.Extensions.Configuration;
        using Microsoft.Extensions.DependencyInjection;

        namespace {{@namespace}};

        {{(sandbox
            ? "// Development sends to the platform's own test environment, which its settings there name."
            : "// Development sends nothing, each call failing as the platform down would: DevUses.Sandbox once Development's settings name\n// a test environment of the platform's, or a client it issued for one; dotnet levee dev --real " + Provider(name) + " for one run.")}}
        [Provider("{{Provider(name)}}", Platform = true, Dev = DevUses.{{(sandbox ? "Sandbox" : "Off")}})]
        internal sealed partial class {{name}}Api(ProviderClient<{{name}}Api> platform);

        [Settings("{{name}}")]
        internal sealed partial record {{name}}Settings(Uri Url, Uri TokenUrl);

        [Settings("{{name}}", KeyOf = typeof({{name}}Api))]
        internal sealed partial record {{name}}Key(string ClientId, [property: Secret] string ClientSecret);

        internal static class {{name}}Setup
        {
            [AdapterSetup]
            internal static void Add{{name}}(IServiceCollection services, IConfiguration configuration) =>
                services.AddLeveeProvider<{{name}}Api, {{name}}Settings>(settings => settings.Url)
                    .AddLeveeClientCredentials<{{name}}Settings, {{name}}Key>(settings => settings.TokenUrl, key => key.ClientId, key => key.ClientSecret);
        }

        """;

    /// <summary>What its calls are logged and traced under: the name, snake cased.</summary>
    private static string Provider(string name) => JsonNamingPolicy.SnakeCaseLower.ConvertName(name);
}
