using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Levee.Cli;

/// <summary>
/// The database <c>dotnet levee dev</c> provisions for the Hosts it runs in Development with no <c>Postgres:Host</c> of their
/// own: a Postgres in Docker of the checkout's own (<c>levee-&lt;app&gt;-dev-&lt;checkout&gt;</c>), on the image the app names
/// (<see cref="ImageProperty"/>), its data in a volume of that name, kept between runs on a port remembered as dev's others
/// are; set up as production's owner sets one up, by the steps Levee.Testing runs
/// (<see cref="OwnerSetup"/>), the app's migrations applied as the app applies them; and each Host given the Postgres settings
/// <c>LeveeDataSource.Create</c> reads, with the logins of the app's role and the jobs role (the roles the Hosts name),
/// never the owner's. A database a Host names is always its own.
/// </summary>
internal static partial class DevDatabase
{
    public const string DefaultImage = DevPostgresImage.Default;

    /// <summary>The MSBuild property an app names its development Postgres's image by (an extension's, pgvector's), as its Hosts evaluate it.</summary>
    public const string ImageProperty = DevPostgresImage.Property;

    /// <summary>The app's role where no Host names one.</summary>
    public const string AppRole = "app";

    public const string JobsRole = "jobs";

    /// <summary>The logins dev gives a Host, as the scaffold reads them: <c>Postgres:Logins:app</c>, <c>Postgres:Logins:jobs</c>.</summary>
    public const string AppLogin = "app";

    public const string JobsLogin = "jobs";

    /// <summary>A Host signing people in with Levee.Identity: its stores' own role, <c>Postgres:Logins:identity</c>.</summary>
    public const string IdentityLogin = "identity";

    public const string IdentityRole = "identity";

    /// <summary>An app that drains product events (it composes Levee.Events): its drains' own role, <c>Postgres:Logins:drain</c>.</summary>
    public const string DrainLogin = "drain";

    public const string DrainRole = "drain";

    /// <summary>Its Tool's: the owner's.</summary>
    public const string OwnerLogin = "owner";

    /// <summary>The container's owner, its password <see cref="OwnerSetup.Password"/>: what the Tool runs as under dev.</summary>
    internal const string Owner = "postgres";

    private const string Schema = "public";

    /// <summary>Where a port is looked for first: past a Postgres the machine runs itself.</summary>
    internal const int FirstPort = 5433;

    private const int LastPort = 5499;

    /// <summary>
    /// The checkout's container and its volume (one name), the database in it, the app and the checkout they're made for,
    /// and the app-wide container dev made before a checkout had its own.
    /// </summary>
    /// <param name="Machine">Whose checkout it is: a path names a checkout on one machine alone, and a daemon may serve several.</param>
    internal sealed record Names(string Container, string Database, string App, string Checkout, string Machine)
    {
        public string Volume => Container;

        public string Legacy => $"levee-{Slug(App, '-')}-dev";
    }

    /// <summary>
    /// The names of the checkout at <paramref name="root"/> (its real path, as <see cref="Root"/> reads it): the app's, and a
    /// hash of the path, so two checkouts of one app never share a database and the same checkout always finds its own.
    /// </summary>
    internal static Names For(string app, string root, string? machine = null)
    {
        var words = Slug(app, '_');
        var checkout = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(root)))[..12];
        return new($"levee-{Slug(app, '-')}-dev-{checkout}", words.Length > 0 && char.IsAsciiLetter(words[0]) ? words : $"app_{words}", app, root, machine ?? Machine());
    }

    /// <summary>
    /// This machine's id for dev's labels, made once per user: its host name isn't one, since two machines on one Docker
    /// daemon can share it.
    /// </summary>
    internal static string Machine()
    {
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "levee", "dev-machine");
        if (File.Exists(file) && File.ReadAllText(file).Trim() is { Length: > 0 } kept)
        {
            return kept;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var made = Path.Combine(Path.GetDirectoryName(file)!, $"dev-machine.{Guid.NewGuid():N}");
        File.WriteAllText(made, Guid.NewGuid().ToString("N") + "\n");
        try
        {
            // Never over one another run published first: what it labeled must stay this machine's.
            File.Move(made, file, overwrite: false);
        }
        catch (IOException) when (File.Exists(file))
        {
            File.Delete(made);
        }
        return File.ReadAllText(file).Trim();
    }

    private static string Slug(string app, char separator) =>
        string.Join(separator, Regex.Split(app.ToLowerInvariant(), "[^a-z0-9]+").Where(w => w.Length > 0));

    /// <summary>The checkout a command runs in: its app root's real path, the one identity dev, dev tool, down and prune share.</summary>
    internal static string Root(string workingDirectory) => Check.RealPath(Files.AppRoot(workingDirectory));

    /// <summary>The names of the checkout at <paramref name="root"/>, for the app its solution names.</summary>
    internal static Names For(string root) => For(Path.GetFileNameWithoutExtension(Files.Solution(root)), root);

    /// <summary>A migration of the app's: its id, the project it's in, and whether it makes what dev otherwise makes before it.</summary>
    internal sealed record Migration(string Id, string Project, bool AddsLeveeSchema, bool InstallsJobs);

    /// <summary>
    /// What provisioning reads of the app: whether it runs jobs, its Tools (one, to be run), its migrations, whether dotnet ef
    /// is its tool, and what of dev's own steps its Tool's owner work does itself (LeveeSchema.Create, LeveeJobsSchema.Create).
    /// </summary>
    internal sealed record App(string Name, bool Jobs, IReadOnlyList<string> Tools, IReadOnlyList<Migration> Migrations, bool DotnetEf,
        bool ToolMakesLeveeSchema = false, bool ToolInstallsJobs = false, bool ToolGrants = false, bool ToolSetsUpIdentity = false,
        bool ToolGrantsIdentity = false, bool Drains = false, bool OwnerWritesLeads = false, Levee.CredentialLeads? Leads = null,
        bool LeadsConditional = false, IReadOnlyList<ComposedModule>? Modules = null, bool LeadsDeclared = false)
    {
        /// <summary>
        /// Whether the Hosts compose API access, whose database keeps the leads: a module providing <see cref="IApiKeys"/>, as the
        /// Host's start asks; unknown (null) until the modules are read from the build.
        /// </summary>
        public bool? ComposesApiAccess => Modules?.Any(m => m.Provides.Contains(typeof(IApiKeys).FullName!, StringComparer.Ordinal));

        /// <summary>The Tool dev runs as the owner, or null; several are refused, since which is the owner's work isn't dev's to guess.</summary>
        public string? Tool => Tools.Count > 1 ? throw new CliException(SeveralTools(Tools)) : Tools.Count == 1 ? Tools[0] : null;
    }

    /// <summary>
    /// A module of Levee's own the app's Hosts compose, by name, at its schema's version (0 for one with no tables), and the ports
    /// of Levee's core it provides, by their full names.
    /// </summary>
    internal sealed record ComposedModule(string Name, int Schema, IReadOnlyList<string> Provides);

    internal const string LeadsUncomposed = "The app's Hosts declare credential leads (o.CredentialLeads) and compose no API access, whose database keeps them, "
        + "so they wouldn't start. Fix: reference Levee.ApiAccess from the Adapter project that declares the app's context, "
        + "<PackageReference Include=\"Levee.ApiAccess\" />, or take o.CredentialLeads(...) out of AddLeveeOperations.";

    [GeneratedRegex(@"(?<!LeveeSchema)\.CredentialLeads\(")]
    private static partial Regex Declares();

    internal static string SeveralTools(IReadOnlyList<string> tools) =>
        $"The app's solution lists {tools.Count} Tool projects ({string.Join(", ", tools.Select(Path.GetFileName))}), and dev runs one as the database's owner. "
        + "Fix: keep the owner's work in one Tool, listed in the solution; a project outside it isn't the app's.";

    /// <summary>
    /// The app as its solution lists it: a project it doesn't list (a vendored sample, docs' examples, a submodule) is no part
    /// of it, nor are its sources, wherever they sit.
    /// </summary>
    internal static App Read(string root)
    {
        var solution = Files.Solution(root);
        var projects = Files.SolutionProjects(solution);
        var tools = Files.ProjectsOf(root, "Tool");
        var manifest = new[] { Path.Combine(root, ".config", "dotnet-tools.json"), Path.Combine(root, "dotnet-tools.json") }.FirstOrDefault(File.Exists) ?? "";
        var owned = string.Concat(tools.SelectMany(Owned).Select(File.ReadAllText));
        var sources = projects.SelectMany(p => Owned(p).Select(f => (Project: p, Text: File.ReadAllText(f)))).ToList();
        var composing = Files.ProjectsOf(root, "Composition").Concat(Files.ProjectsOf(root, "Host")).ToHashSet(StringComparer.Ordinal);
        // The composition's alone: a test project composing a Host of its own, or a migration's leads, are no part of it; what
        // it names may be declared in a project it references.
        var leads = composing.Any(p => Referenced([p]).Any(r => CompilesOtherwise(r, root))) ? (Leads: (Levee.CredentialLeads?)null, Conditional: false)
            : ComposedLeads.Read(composing.Order(StringComparer.Ordinal).Select(p =>
            {
                var reached = Referenced([p]);
                return new ComposedLeads.Composer([.. sources.Where(f => f.Project == p).Select(f => f.Text)],
                    [.. sources.Where(f => f.Project != p && reached.Contains(f.Project)).Select(f => f.Text)]);
            }));
        return new(Path.GetFileNameWithoutExtension(solution),
            Jobs: projects.Any(p => File.ReadAllText(p).Contains("Include=\"Levee.Oxbow\"", StringComparison.Ordinal)),
            tools,
            [.. sources
                .Select(f => (f.Project, f.Text, Id: MigrationId().Match(f.Text)))
                .Where(f => f.Id.Success)
                .Select(f => new Migration(f.Id.Groups[1].Value, f.Project, f.Text.Contains("AddLeveeSchema(", StringComparison.Ordinal), InstallsJobs(f.Text)))
                .OrderBy(m => m.Id, StringComparer.Ordinal)],
            DotnetEf: File.Exists(manifest) && File.ReadAllText(manifest).Contains("\"dotnet-ef\"", StringComparison.OrdinalIgnoreCase),
            ToolMakesLeveeSchema: owned.Contains("LeveeSchema.Create(", StringComparison.Ordinal),
            ToolInstallsJobs: InstallsJobs(owned),
            ToolGrants: owned.Contains("LeveeSchema.Grants(", StringComparison.Ordinal),
            ToolSetsUpIdentity: owned.Contains("LeveeIdentitySetup.MigrateAsync(", StringComparison.Ordinal),
            ToolGrantsIdentity: owned.Contains("LeveeIdentitySetup.Grants(", StringComparison.Ordinal),
            // A migration's Up is often apart from its [Migration], in the partial its designer file isn't.
            OwnerWritesLeads: owned.Contains("LeveeSchema.CredentialLeads(", StringComparison.Ordinal)
                || sources.Any(f => f.Text.Contains("LeveeSchema.CredentialLeads(", StringComparison.Ordinal)
                    && (MigrationId().IsMatch(f.Text) || f.Text.Contains("void Up(MigrationBuilder", StringComparison.Ordinal))),
            Leads: leads.Leads,
            LeadsConditional: leads.Conditional,
            // Apart from whether they could be read: a declaration dev can't read is still one.
            LeadsDeclared: sources.Any(f => composing.Contains(f.Project) && Declares().IsMatch(f.Text)));
    }

    private static readonly string[] BuildFiles = ["Directory.Build.props", "Directory.Build.targets"];

    /// <summary>
    /// Whether <paramref name="project"/> compiles anything but the sources under it (a <c>Compile</c> item removed, linked or
    /// added, or the defaults turned off), in its file or a <c>Directory.Build</c> file above it up to <paramref name="root"/>: dev
    /// reads its directory, so it reads no leads through such a project rather than the wrong ones.
    /// </summary>
    private static bool CompilesOtherwise(string project, string root)
    {
        var top = Path.GetFullPath(root);
        IEnumerable<string> Files()
        {
            yield return project;
            for (var dir = Path.GetDirectoryName(project); dir is not null && dir.StartsWith(top, StringComparison.Ordinal); dir = Path.GetDirectoryName(dir))
            {
                foreach (var build in BuildFiles.Select(f => Path.Combine(dir, f)).Where(File.Exists))
                {
                    yield return build;
                }
            }
        }
        return File.Exists(project) && Files().Select(File.ReadAllText)
            .Any(text => text.Contains("<Compile ", StringComparison.Ordinal) || text.Contains("EnableDefaultCompileItems", StringComparison.Ordinal));
    }

    /// <summary>The credential leads the app's composition declares (<see cref="ComposedLeads"/>), or null.</summary>
    internal static Levee.CredentialLeads? DeclaredLeads(IEnumerable<string> sources) => ComposedLeads.Read(sources).Leads;

    /// <summary>
    /// The projects <paramref name="project"/> compiles against: a reference that's built only (<c>ReferenceOutputAssembly</c>
    /// false) is none, and one under a condition, which may be off, is left out rather than guessed.
    /// </summary>
    private static IEnumerable<string> Compiled(string project) =>
        System.Xml.Linq.XDocument.Load(project).Descendants()
            .Where(e => e.Name.LocalName == "ProjectReference" && e.AncestorsAndSelf().All(a => a.Attribute("Condition") is null)
                && !string.Equals((string?)e.Attribute("ReferenceOutputAssembly") ?? e.Elements().FirstOrDefault(c => c.Name.LocalName == "ReferenceOutputAssembly")?.Value,
                    "false", StringComparison.OrdinalIgnoreCase))
            .Select(e => (string?)e.Attribute("Include"))
            .OfType<string>()
            .Select(include => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project)!, include.Replace('\\', Path.DirectorySeparatorChar))));

    /// <summary><paramref name="projects"/> and every project they reference, directly or through another, by full path.</summary>
    private static HashSet<string> Referenced(IEnumerable<string> projects)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var next = new Queue<string>(projects);
        while (next.TryDequeue(out var project))
        {
            if (reached.Add(project) && File.Exists(project))
            {
                foreach (var reference in Compiled(project))
                {
                    next.Enqueue(reference);
                }
            }
        }
        return reached;
    }

    private static bool InstallsJobs(string code) =>
        code.Contains("OxbowSchema.GetMigrations", StringComparison.Ordinal) || code.Contains("LeveeJobsSchema.Create(", StringComparison.Ordinal);

    /// <summary>
    /// A project's own sources: each .cs under its directory whose nearest project is it, so a project nested in it (listed
    /// or not) keeps its own, and build output and packages are skipped.
    /// </summary>
    private static IEnumerable<string> Owned(string project)
    {
        var dir = Path.GetDirectoryName(project)!;
        return Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(dir, f).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj" or "node_modules" or ".git"))
            .Where(f => string.Equals(Nearest(f, dir), project, StringComparison.Ordinal));
    }

    private static string? Nearest(string file, string top)
    {
        for (var dir = Path.GetDirectoryName(file); dir is not null && dir.Length >= top.Length; dir = Path.GetDirectoryName(dir))
        {
            if (Directory.GetFiles(dir, "*.csproj").Order(StringComparer.Ordinal).FirstOrDefault() is { } project)
            {
                return Path.GetFullPath(project);
            }
        }
        return null;
    }

    [GeneratedRegex(@"\[Migration\(""([^""]+)""\)\]")]
    private static partial Regex MigrationId();

    /// <summary>
    /// The logins dev gives each Host it runs in Development naming no server of its own (<see cref="Own"/>), with the server
    /// they're on: <see cref="AppLogin"/> and, for an app with jobs, <see cref="JobsLogin"/>; sign-in's and the drains' where
    /// they're used. A Host with its own is left out.
    /// </summary>
    /// <param name="inherited">The names of the variables the Hosts inherit, which <paramref name="environment"/> reads: the process's, unless named.</param>
    internal static IReadOnlyDictionary<Dev.Runnable, IReadOnlyList<string>> Unset(IReadOnlyList<Dev.Runnable> chosen, bool jobs, Func<string, string?> environment,
        bool drains = false, IEnumerable<string>? inherited = null) =>
        chosen.Where(r => !r.Web && Dev.EnvironmentOf(r, environment, inherited).Development && Own(r, environment, inherited: inherited) is null)
            .ToDictionary(r => r, r => (IReadOnlyList<string>)[AppLogin, .. jobs ? [JobsLogin] : Array.Empty<string>(), .. r.SignsIn ? [IdentityLogin] : Array.Empty<string>(),
                .. drains ? [DrainLogin] : Array.Empty<string>()]);

    /// <summary>
    /// Each Host as signing people in with Levee.Identity's Host side or not (<see cref="Dev.Runnable.SignsIn"/>), and as composing Levee's
    /// events module or not (<see cref="Dev.Runnable.Drains"/>), from the references MSBuild evaluates for it, wherever they're
    /// declared (its project, the app's Directory.Build.props, an import): never its text, where a comment or a property names
    /// the package as well. The module's is read through the projects it references too, since the project that declares the
    /// app's context references it (LEVEE210).
    /// </summary>
    /// <summary>Sign-in's Host side, the package a Host that signs people in references.</summary>
    internal const string IdentityHostSide = "Levee.Identity.Host";

    internal static async Task<IReadOnlyList<Dev.Runnable>> SigningAsync(IReadOnlyList<Dev.Runnable> found, CancellationToken ct)
    {
        var evaluated = new System.Collections.Concurrent.ConcurrentDictionary<string, Task<Evaluated>>(StringComparer.Ordinal);
        Task<Evaluated> Evaluate(string project) => evaluated.GetOrAdd(project, p => EvaluateAsync(p, ct));
        async Task<bool> ReachesAsync(string host, string package)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var next = new Queue<string>([host]);
            while (next.TryDequeue(out var project))
            {
                if (!seen.Add(project) || !File.Exists(project))
                {
                    continue;
                }
                var references = await Evaluate(project);
                if (references.Names(package))
                {
                    return true;
                }
                foreach (var referenced in references.Projects)
                {
                    next.Enqueue(referenced);
                }
            }
            return false;
        }
        return await Task.WhenAll(found.Select(async r => r.Web ? r : r with
        {
            // The Host side's, which a Host serving sign-in references and maps: the module alone is every root's that composes
            // the app, a worker's too.
            SignsIn = (await Evaluate(r.Project)).Names(IdentityHostSide),
            Drains = await ReachesAsync(r.Project, "Levee.Events"),
        }));
    }

    /// <summary>A project's references as MSBuild evaluates them: the packages' ids, and the projects' files, by full path.</summary>
    private sealed record Evaluated(IReadOnlyList<string> Packages, IReadOnlyList<string> Projects)
    {
        /// <summary>
        /// Whether it references <paramref name="package"/>: a package's id compared as NuGet compares it; a project by its file's
        /// name, as Levee's own repository references it.
        /// </summary>
        public bool Names(string package) =>
            Packages.Any(p => string.Equals(p, package, StringComparison.OrdinalIgnoreCase))
            || Projects.Any(p => Path.GetFileNameWithoutExtension(p) == package);
    }

    /// <summary>
    /// Each Host and web with what its build names, as MSBuild evaluates it (its project, the app's Directory.Build.props, an import):
    /// its user secrets (<see cref="Dev.Runnable.UserSecretsId"/>), the id the SDK compiles into its <c>UserSecretsIdAttribute</c>,
    /// and its assembly's name (<see cref="Dev.Runnable.AssemblyName"/>), which a model is asked for by; a web's secrets, where its client may be.
    /// </summary>
    internal static async Task<IReadOnlyList<Dev.Runnable>> EvaluatedAsync(IReadOnlyList<Dev.Runnable> found, CancellationToken ct) =>
        await Task.WhenAll(found.Select(r => EvaluatedAsync(r, ct)));

    private static async Task<Dev.Runnable> EvaluatedAsync(Dev.Runnable host, CancellationToken ct)
    {
        var ran = await Child.RunAsync(Child.Dotnet(["msbuild", host.Project, .. Child.NoNodeReuse, "-getProperty:UserSecretsId", "-getProperty:AssemblyName", "-nologo"]),
            Child.Evaluate, ct);
        if (ran.Code != 0)
        {
            throw new CliException($"Reading {host.Name}'s user secrets id and assembly name (dotnet msbuild -getProperty) failed:{Environment.NewLine}{ran.Said.TrimEnd()}"
                + $"{Environment.NewLine}Fix: correct what it says in {Path.GetFileName(host.Project)} or what it imports, then run it again.");
        }
        // Two properties asked for are answered as JSON: { "Properties": { ... } }.
        using var json = JsonDocument.Parse(ran.Output[Math.Max(0, ran.Output.IndexOf('{', StringComparison.Ordinal))..]);
        string? Of(string name) =>
            json.RootElement.TryGetProperty("Properties", out var properties) && properties.TryGetProperty(name, out var value) && value.GetString() is { Length: > 0 } text
                ? text : null;
        return host with { UserSecretsId = Of("UserSecretsId"), AssemblyName = Of("AssemblyName") };
    }

    private static async Task<Evaluated> EvaluateAsync(string project, CancellationToken ct)
    {
        var ran = await Child.RunAsync(Child.Dotnet(["msbuild", project, .. Child.NoNodeReuse, "-getItem:PackageReference", "-getItem:ProjectReference", "-nologo"]),
            Child.Evaluate, ct);
        if (ran.Code != 0)
        {
            throw new CliException($"Reading {Path.GetFileNameWithoutExtension(project)}'s references (dotnet msbuild -getItem) failed:{Environment.NewLine}{ran.Said.TrimEnd()}"
                + $"{Environment.NewLine}Fix: correct what it says in {Path.GetFileName(project)} or what it imports, then run it again.");
        }
        using var json = JsonDocument.Parse(ran.Output[Math.Max(0, ran.Output.IndexOf('{', StringComparison.Ordinal))..]);
        var items = json.RootElement.TryGetProperty("Items", out var all) ? all : default;
        IEnumerable<JsonElement> Items(string kind) =>
            items.ValueKind == JsonValueKind.Object && items.TryGetProperty(kind, out var list) ? list.EnumerateArray() : [];
        return new(
            [.. Items("PackageReference").Select(p => p.GetProperty("Identity").GetString()).OfType<string>()],
            [.. Items("ProjectReference").Select(p => p.TryGetProperty("FullPath", out var full) ? full.GetString()
                : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project)!, (p.GetProperty("Identity").GetString() ?? "").Replace('\\', Path.DirectorySeparatorChar))))
                .OfType<string>()]);
    }

    /// <summary>The roles dev makes, grants and gives each Host: the app's, and the jobs role for an app with jobs.</summary>
    internal sealed record Roles(string App, string? Jobs, string? Identity = null, string? Drain = null)
    {
        public string[] All => [App, .. Jobs is null ? [] : new[] { Jobs }, .. Identity is null ? [] : new[] { Identity }, .. Drain is null ? [] : new[] { Drain }];

        public string Of(string login) => login switch
        {
            JobsLogin => Jobs ?? JobsRole,
            IdentityLogin => Identity ?? IdentityRole,
            DrainLogin => Drain ?? DrainRole,
            _ => App,
        };
    }

    /// <summary>
    /// The roles the Hosts name, <c>Postgres:Logins:app:Username</c> and <c>Postgres:Logins:jobs:Username</c>, wherever dev
    /// reads a Host's settings: one of each for the database, which a Host naming none inherits, <see cref="AppRole"/> and
    /// <see cref="JobsRole"/> where none does. Read from every Host dev would give its database, not only those this run
    /// starts, so a run of one can't make roles another wouldn't connect as.
    /// </summary>
    internal static Roles Named(IEnumerable<Dev.Runnable> hosts, bool jobs, Func<string, string?> environment, bool drains = false)
    {
        var all = hosts.ToList();
        var app = Name(all, AppLogin, AppRole, environment);
        var worker = jobs ? Name(all, JobsLogin, JobsRole, environment) : null;
        var signing = all.Where(h => h.SignsIn).ToList();
        var identity = signing.Count > 0 ? Name(signing, IdentityLogin, IdentityRole, environment) : null;
        var drain = drains ? Name(all, DrainLogin, DrainRole, environment) : null;
        if (app == worker)
        {
            throw new CliException($"The Hosts name {app} as both the app's role and the jobs role (Postgres:Logins:{AppLogin}:Username and Postgres:Logins:{JobsLogin}:Username), "
                + "and the app's role only enqueues while the jobs role works the queue. Fix: a role of its own for each, as their Username in the Hosts' settings.");
        }
        if (identity is not null && (identity == app || identity == worker))
        {
            throw new CliException($"The Hosts name {identity} as both sign-in's role (Postgres:Logins:{IdentityLogin}:Username) and the {(identity == app ? "app's role" : "jobs role")}, "
                + "and no connection of the app's reads a password's hash. Fix: a role of its own for sign-in's store, as its Username in the Hosts' settings.");
        }
        if (drain is not null && (drain == app || drain == worker || drain == identity))
        {
            throw new CliException($"The Hosts name {drain} as both the drains' role (Postgres:Logins:{DrainLogin}:Username) and "
                + $"{(drain == app ? "the app's role" : drain == worker ? "the jobs role" : "sign-in's role")}, and a drain reads every scope's audit, "
                + "which no other connection of the app's may. Fix: a role of its own for the drains, as its Username in the Hosts' settings.");
        }
        return new(app, worker, identity, drain);
    }

    private static string Name(IReadOnlyList<Dev.Runnable> hosts, string login, string fallback, Func<string, string?> environment)
    {
        var key = $"Postgres:Logins:{login}:Username";
        var named = hosts.Select(h => (Host: h, Set: Setting(h, key, environment))).Where(n => n.Set is not null)
            .Select(n => (n.Host, n.Set!.Value.Value, n.Set.Value.Where)).ToList();
        var names = named.Select(n => n.Value).Distinct(StringComparer.Ordinal).ToList();
        if (names.Count > 1)
        {
            throw new CliException($"The Hosts dotnet levee dev gives its database name different roles as {key}: "
                + $"{string.Join(", ", named.Select(n => $"{n.Host.Name} {n.Value} ({n.Where})"))}, and the database has one. "
                + "Fix: the same Username in each Host's settings, or in one and none in the others, which take it.");
        }
        var name = names.Count == 1 ? names[0] : fallback;
        if (Unmakeable(name) is { } why)
        {
            var where = named.First(n => n.Value == name);
            throw new CliException($"{where.Host.Name}'s {key} is {name} ({where.Where}), which dev can't make the app's {login switch { JobsLogin => "jobs role", DrainLogin => "drains' role", _ => "role" }}: "
                + $"{why}. Fix: name a role of the app's own there, such as {fallback}.");
        }
        return name;
    }

    private static string? Unmakeable(string name) =>
        name == Owner ? "it's the database's owner, which the app never connects as"
        : !RoleName().IsMatch(name) ? "Levee's roles are lowercase letters, digits and underscores"
        : name.StartsWith("pg_", StringComparison.Ordinal) || OxbowSql.Specifications.Contains(name, StringComparer.Ordinal)
            ? "Postgres reads that name as something else, a role specification or a reserved role"
        : Reserved.Contains(name, StringComparer.Ordinal) ? "it's a word Postgres reserves, which Levee's SQL can't name a role by" : null;

    // Postgres's reserved keywords, which its grammar takes nowhere a role is named unquoted, as Levee's SQL names them.
    private static readonly string[] Reserved =
    [
        "all", "analyse", "analyze", "and", "any", "array", "as", "asc", "asymmetric", "both", "case", "cast", "check", "collate",
        "column", "constraint", "create", "current_catalog", "current_date", "current_role", "current_time", "current_timestamp",
        "current_user", "default", "deferrable", "desc", "distinct", "do", "else", "end", "except", "false", "fetch", "for",
        "foreign", "from", "grant", "group", "having", "in", "initially", "intersect", "into", "lateral", "leading", "limit",
        "localtime", "localtimestamp", "not", "null", "offset", "on", "only", "or", "order", "placing", "primary", "references",
        "returning", "select", "session_user", "some", "symmetric", "system_user", "table", "then", "to", "trailing", "true",
        "union", "unique", "user", "using", "variadic", "when", "where", "window", "with",
    ];

    [GeneratedRegex("^[a-z_][a-z0-9_]{0,62}$")]
    private static partial Regex RoleName();

    /// <summary>
    /// Why the run would put the app's Hosts on different databases, or null: some given the one dev provisions, others
    /// naming a server of their own (<see cref="Own"/>), as each one's environment reads it.
    /// </summary>
    internal static string? Split(IReadOnlyList<Dev.Runnable> chosen, IReadOnlyCollection<Dev.Runnable> provisioned, Func<string, string?> environment,
        IEnumerable<string>? inherited = null)
    {
        if (provisioned.Count == 0)
        {
            return null;
        }
        var own = chosen.Where(r => !r.Web && !provisioned.Contains(r))
            .Select(r => (Host: r, Where: Own(r, environment, inherited)))
            .Where(o => o.Where is not null).ToList();
        if (own.Count == 0)
        {
            return null;
        }
        var given = string.Join(" and ", provisioned.Select(h => h.Name));
        var one = provisioned.Count == 1;
        return $"dotnet levee dev would give {given} the database it provisions, while {string.Join(" and ", own.Select(o => $"{o.Host.Name} ({o.Where})"))} "
            + $"name{(own.Count == 1 ? "s" : "")} a server of {(own.Count == 1 ? "its" : "their")} own: the app's Hosts on different databases. "
            + $"Fix: give {given} the same Postgres settings in {(one ? "its" : "their")} project directory ({(one ? "its" : "their")} appsettings.json, "
            + $"appsettings.Development.json or user secrets), where dotnet watch reads them: a file linked only into bin/ isn't read; or run dotnet levee dev --no-database.";
    }

    /// <summary>
    /// Logins the Host's appsettings.json names, unset, that dev doesn't make (a separate context's own role's, a drain's in an
    /// app that registers none): for the developer to set.
    /// </summary>
    internal static IReadOnlyList<string> Others(Dev.Runnable host, Func<string, string?> environment, bool drains = false)
    {
        var settings = HostSettings.Of(host, environment);
        var file = HostSettings.File(Path.Combine(Path.GetDirectoryName(host.Project)!, "appsettings.json"));
        return [.. file.GetSection("Postgres:Logins").GetChildren().Select(s => s.Key)
            .Where(n => n is not AppLogin and not JobsLogin and not OwnerLogin && !(n == IdentityLogin && host.SignsIn) && !(n == DrainLogin && drains)
                && HostSettings.Set(settings, $"Postgres:Logins:{n}:Username") is null)];
    }

    /// <summary>
    /// Where a Host names a server of its own, or null: <c>Postgres:Host</c>, or any login's own Host or Port, read from the
    /// Host's configuration by the rule <c>LeveeDataSource</c> reads them by, which the server's that dev gives the Host
    /// doesn't override. Every login its configuration names is read, and the ones dev gives.
    /// </summary>
    internal static string? Own(Dev.Runnable host, Func<string, string?> environment, IEnumerable<string>? inherited = null)
    {
        var settings = HostSettings.Of(host, environment, inherited);
        if (HostSettings.Set(settings, "Postgres:Host") is { } server)
        {
            return $"Postgres:Host in {server.Where}";
        }
        foreach (var login in settings.GetSection("Postgres:Logins").GetChildren().Select(c => c.Key).Concat(Given).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var name in Levee.EntityFrameworkCore.LeveeDataSource.Endpoint)
            {
                if (Levee.EntityFrameworkCore.LeveeDataSource.Reached(settings, login, name) != name)
                {
                    var key = Levee.EntityFrameworkCore.LeveeDataSource.LoginKey(login, name);
                    return $"{key} in {HostSettings.Where(settings, key)}";
                }
            }
        }
        return null;
    }

    private static readonly string[] Given = [AppLogin, JobsLogin, IdentityLogin, DrainLogin];

    /// <summary>
    /// The client id a web runs with, read in the one environment it runs in (its files and, in Development, its user
    /// secrets); null where that environment can't be said, so a sign-in armed for it names its client.
    /// </summary>
    internal static string? ClientId(Dev.Runnable web, Func<string, string?> environment) =>
        Dev.EnvironmentOf(web, environment).Effective is { } effective
            ? HostSettings.Set(HostSettings.Of(web, environment, environments: [effective]), "Identity:ClientId")?.Value
            : null;

    /// <summary>A Host's <paramref name="key"/> as its run reads it, set and not blank, and where that's set.</summary>
    internal static (string Value, string Where)? Setting(Dev.Runnable host, string key, Func<string, string?> environment) =>
        HostSettings.Set(HostSettings.Of(host, environment), key);

    /// <summary>
    /// A Host's configuration as its default builder composes it, from its project directory, as dev's run starts it in the
    /// environment it runs in, spelled as it's given (<c>appsettings.development.json</c> on a file system whose names have a case), each
    /// source over the one before: the host's own, the variables prefixed <c>ASPNETCORE_</c> (a Host on the Web SDK's) and
    /// <c>DOTNET_</c>; then <c>appsettings.json</c>, <c>appsettings.&lt;environment&gt;.json</c>, the user secrets its build names
    /// (in Development), and every variable. Its variables are those it inherits with its launch profile's set over them, as
    /// dotnet watch starts it. Read by the configuration's own providers, so a key's case, a scalar's text and which source
    /// wins are the Host's.
    /// </summary>
    internal static class HostSettings
    {
        /// <param name="inherited">The names of the variables the Host inherits, which <paramref name="environment"/> reads: the process's, unless named.</param>
        /// <param name="environments">The environments its files are read for: those its environment values name, unless named.</param>
        public static IConfigurationRoot Of(Dev.Runnable host, Func<string, string?> environment, IEnumerable<string>? inherited = null,
            IReadOnlyList<string>? environments = null)
        {
            var names = (inherited ?? Dev.InheritedNames()).ToList();
            environments ??= Dev.EnvironmentOf(host, environment, names).Names;
            var dir = Path.GetDirectoryName(host.Project)!;
            // Expanded from what the process is started with: what it inherits, under what dev sets.
            var started = Dev.Variables(host, environment, names);
            // Of two spellings of one name, which the host reads isn't dev's to say: the last stands.
            var launched = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, value) in LaunchVariables(host.Project, n => started.GetValueOrDefault(n) ?? environment(n)))
            {
                launched[name] = value;
            }
            var builder = new ConfigurationBuilder();
            if (host.Listens)
            {
                builder.Add(new Variables(environment, names, launched, "ASPNETCORE_"));
            }
            builder.Add(new Variables(environment, names, launched, "DOTNET_"));
            // The first environment named wins where several are, as it's added last.
            foreach (var file in environments.Reverse().Select(e => $"appsettings.{e}.json").Prepend("appsettings.json"))
            {
                Json(builder, Path.Combine(dir, file));
            }
            if (environments.Contains(Dev.Development, StringComparer.OrdinalIgnoreCase) && host.UserSecretsId is { } id)
            {
                Json(builder, Microsoft.Extensions.Configuration.UserSecrets.PathHelper.GetSecretsPathFromSecretsId(id));
            }
            builder.Add(new Variables(environment, names, launched, ""));
            return builder.Build();
        }

        /// <summary>One settings file alone, as the Host's configuration reads it; empty where it's missing or isn't JSON.</summary>
        public static IConfigurationRoot File(string file) => Json(new ConfigurationBuilder(), file).Build();

        /// <summary>A key's value where it's set and not blank, as the Host takes it, and where: the source whose value wins.</summary>
        public static (string Value, string Where)? Set(IConfigurationRoot settings, string key) =>
            settings[key] is { } value && !string.IsNullOrWhiteSpace(value) ? (value.Trim(), Where(settings, key)) : null;

        public static string Where(IConfigurationRoot settings, string key) =>
            settings.Providers.Reverse().First(p => p.TryGet(key, out _)) switch
            {
                Variables variables => variables.Where(key),
                Microsoft.Extensions.Configuration.Json.JsonConfigurationProvider { Source.Path: { } path } => path == "secrets.json" ? "its user secrets" : path,
                var other => other.ToString() ?? key,
            };

        // A file the Host would refuse to start on (it isn't JSON) is the Host's to say so; dev reads past it.
        private static IConfigurationBuilder Json(IConfigurationBuilder builder, string file)
        {
            if (DevDatabase.Json(file) is not null)
            {
                builder.AddJsonFile(source =>
                {
                    source.FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(Path.GetDirectoryName(file)!);
                    source.Path = Path.GetFileName(file);
                    source.Optional = true;
                });
            }
            return builder;
        }

        /// <summary>
        /// The Host's variables under <paramref name="prefix"/>, as its environment-variables provider reads them: each it
        /// inherits, read through the reader dev was handed, with its launch profile's over them; any case, the prefix taken
        /// off and <c>__</c> for <c>:</c>. A key the reader alone answers is asked for by its own name.
        /// </summary>
        private sealed class Variables(Func<string, string?> environment, IReadOnlyList<string> names, IReadOnlyDictionary<string, string> launched, string prefix)
            : ConfigurationProvider, IConfigurationSource
        {
            public IConfigurationProvider Build(IConfigurationBuilder builder) => this;

            public override void Load()
            {
                foreach (var name in names.Concat(launched.Keys).Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                {
                    if (Value(name) is { } value)
                    {
                        Data[name[prefix.Length..].Replace("__", ":", StringComparison.Ordinal)] = value;
                    }
                }
            }

            public override bool TryGet(string key, out string? value) => base.TryGet(key, out value) || (value = Value(Variable(key))) is not null;

            public string Where(string key) =>
                launched.ContainsKey(Variable(key)) ? $"launchSettings.json's {Variable(key)}" : $"the environment's {Variable(key)}";

            private string? Value(string name) => launched.TryGetValue(name, out var set) ? set : environment(name);

            private string Variable(string key) => prefix + key.Replace(":", "__", StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The first launch profile's environment, which dotnet watch runs the Host with: with <paramref name="inherited"/>, each
    /// value as the process is given it, each <c>%NAME%</c> in it expanded from the variables it reads.
    /// </summary>
    internal static Dictionary<string, string> LaunchVariables(string project, Func<string, string?>? inherited = null)
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Json(Path.Combine(Path.GetDirectoryName(project)!, "Properties", "launchSettings.json")) is { } json
            && json.RootElement.TryGetProperty("profiles", out var profiles) && profiles.ValueKind == JsonValueKind.Object
            && profiles.EnumerateObject().FirstOrDefault(p => p.Value.TryGetProperty("commandName", out var c) && c.GetString() == "Project") is { Value.ValueKind: JsonValueKind.Object } profile
            && profile.Value.TryGetProperty("environmentVariables", out var set) && set.ValueKind == JsonValueKind.Object)
        {
            foreach (var each in set.EnumerateObject().Where(v => v.Value.ValueKind == JsonValueKind.String))
            {
                variables[each.Name] = inherited is null ? each.Value.GetString()! : Expanded(each.Value.GetString()!, inherited);
            }
        }
        return variables;
    }

    /// <summary>
    /// <paramref name="value"/> as <c>dotnet run</c> and <c>dotnet watch</c> set a launch profile's variable, by
    /// <see cref="Environment.ExpandEnvironmentVariables"/>: each <c>%NAME%</c> of a variable set replaced by its value, one
    /// unset left as written, and a <c>$NAME</c> never read.
    /// </summary>
    internal static string Expanded(string value, Func<string, string?> inherited)
    {
        var expanded = new StringBuilder(value.Length);
        int last = 0, at;
        while (last < value.Length && (at = value.IndexOf('%', last + 1)) >= 0)
        {
            if (value[last] == '%' && at > last + 1 && inherited(value[(last + 1)..at]) is { } set)
            {
                expanded.Append(set);
                last = at + 1;
                continue;
            }
            expanded.Append(value, last, at - last);
            last = at;
        }
        return expanded.Append(value, last, value.Length - last).ToString();
    }

    private static JsonDocument? Json(string file)
    {
        if (!File.Exists(file))
        {
            return null;
        }
        try
        {
            return JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // --- The container. ---

    /// <summary>The <c>docker</c> CLI: its exit code and everything it said.</summary>
    internal interface IDocker
    {
        Task<(int Code, string Said)> RunAsync(IReadOnlyList<string> args, CancellationToken ct);
    }

    /// <summary>What says a container or volume is dev's, and whose: the app's, the checkout's and the machine's it was made on.</summary>
    internal const string Label = "levee.dev";

    internal const string AppLabel = "levee.dev.app";

    internal const string CheckoutLabel = "levee.dev.checkout";

    internal const string MachineLabel = "levee.dev.machine";

    /// <summary>On the volume alone: the image whose Postgres wrote its data, which another image's isn't held to read.</summary>
    internal const string ImageLabel = "levee.dev.image";

    private const string Data = "/var/lib/postgresql/data";

    /// <summary>A container as <c>docker inspect</c> says it is: running or not, the host port its Postgres is published on, its labels, and the volume at its data.</summary>
    internal sealed record Container(bool Running, int? Port, IReadOnlyDictionary<string, string> Labels, string? Volume = null, string? Name = null);

    internal sealed record Volume(IReadOnlyDictionary<string, string> Labels);

    internal static Container? Inspected(int code, string said)
    {
        if (code != 0)
        {
            return null;
        }
        using var json = JsonDocument.Parse(said);
        var container = json.RootElement[0];
        var running = container.GetProperty("State").GetProperty("Running").GetBoolean();
        int? port = container.GetProperty("HostConfig").TryGetProperty("PortBindings", out var bindings) && bindings.ValueKind == JsonValueKind.Object
            && bindings.TryGetProperty("5432/tcp", out var postgres) && postgres.ValueKind == JsonValueKind.Array && postgres.GetArrayLength() > 0
            && int.TryParse(postgres[0].GetProperty("HostPort").GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var p) ? p : null;
        var volume = container.TryGetProperty("Mounts", out var mounts) && mounts.ValueKind == JsonValueKind.Array
            ? mounts.EnumerateArray().Where(m => m.TryGetProperty("Type", out var t) && t.GetString() == "volume" && m.TryGetProperty("Destination", out var d) && d.GetString() == Data)
                .Select(m => m.GetProperty("Name").GetString()).FirstOrDefault()
            : null;
        var labels = container.TryGetProperty("Config", out var config) ? Labels(config) : new Dictionary<string, string>();
        return new(running, port, labels, volume, container.TryGetProperty("Name", out var name) ? name.GetString()?.TrimStart('/') : null);
    }

    private static Dictionary<string, string> Labels(JsonElement owner) =>
        owner.TryGetProperty("Labels", out var labels) && labels.ValueKind == JsonValueKind.Object
            ? labels.EnumerateObject().Where(l => l.Value.ValueKind == JsonValueKind.String).ToDictionary(l => l.Name, l => l.Value.GetString()!, StringComparer.Ordinal)
            : new(StringComparer.Ordinal);

    /// <summary>A container, by name or id: null when there's none; refused when docker couldn't say.</summary>
    private static async Task<Container?> ContainerAsync(IDocker docker, string container, CancellationToken ct)
    {
        var (code, said) = await docker.RunAsync(["container", "inspect", container], ct);
        return code == 0 ? Inspected(code, said) : said.Contains($"No such container: {container}", StringComparison.Ordinal) || said.Contains($"No such object: {container}", StringComparison.Ordinal) ? null
            : throw new CliException($"docker couldn't say what {container} is (exit {code.ToString(CultureInfo.InvariantCulture)}): {said.Trim()}\nFix: correct what it says, then run it again.");
    }

    private static async Task<Volume?> VolumeAsync(IDocker docker, string volume, CancellationToken ct)
    {
        var (code, said) = await docker.RunAsync(["volume", "inspect", volume], ct);
        if (code != 0)
        {
            // Its own words for a volume that isn't there, by name: a socket that went away says "no such file" too.
            return said.Contains($"No such volume: {volume}", StringComparison.Ordinal) || said.Contains($"get {volume}: no such volume", StringComparison.Ordinal) ? null
                : throw new CliException($"docker couldn't say what the volume {volume} is (exit {code.ToString(CultureInfo.InvariantCulture)}): {said.Trim()}\nFix: correct what it says, then run it again.");
        }
        using var json = JsonDocument.Parse(said);
        return new(Labels(json.RootElement[0]));
    }

    /// <summary>Whether its labels say dev made it on this machine for this checkout of this app.</summary>
    private static bool Ours(IReadOnlyDictionary<string, string> labels, Names names) =>
        labels.GetValueOrDefault(Label) == "postgres" && labels.GetValueOrDefault(AppLabel) == names.App && labels.GetValueOrDefault(CheckoutLabel) == names.Checkout
        && labels.GetValueOrDefault(MachineLabel) == names.Machine;

    /// <summary>This checkout's container, or null; one of its name that dev didn't make for it is refused, never used or removed.</summary>
    private static async Task<Container?> OursAsync(IDocker docker, Names names, CancellationToken ct)
    {
        var container = await ContainerAsync(docker, names.Container, ct);
        return container is null || (Ours(container.Labels, names) && container.Volume == names.Volume) ? container
            : throw new CliException(NotOurs($"A container named {names.Container}", names));
    }

    /// <summary>The port this checkout's container is published on now, where it's running; refused where it isn't dev's for the checkout.</summary>
    internal static async Task<int?> RunningPortAsync(IDocker docker, Names names, CancellationToken ct) =>
        await OursAsync(docker, names, ct) is { Running: true, Port: { } port } ? port : null;

    private static async Task<Volume?> OursAsync(IDocker docker, Names names, string volume, CancellationToken ct)
    {
        var found = await VolumeAsync(docker, volume, ct);
        return found is null || Ours(found.Labels, names) ? found : throw new CliException(NotOurs($"A volume named {volume}", names));
    }

    private static string NotOurs(string what, Names names) =>
        $"{what} is there, and dev didn't make it for this checkout ({names.Checkout}), so it neither uses nor removes it. "
        + "Fix: rename or remove it yourself (docker rename, docker rm, docker volume rm), then run dotnet levee dev again.";

    /// <summary>Runs a docker command that must succeed: what dev does next depends on it.</summary>
    private static async Task MustAsync(IDocker docker, IReadOnlyList<string> args, CancellationToken ct)
    {
        var (code, said) = await docker.RunAsync(args, ct);
        if (code != 0)
        {
            throw new CliException($"docker {string.Join(' ', args)} failed (exit {code.ToString(CultureInfo.InvariantCulture)}): {said.Trim()}\nFix: correct what it says, then run it again.");
        }
    }

    private static async Task RunningAsync(IDocker docker, Func<string, string> down, CancellationToken ct)
    {
        var (info, said) = await docker.RunAsync(["info", "--format", "{{.ServerVersion}}"], ct);
        if (info != 0)
        {
            throw new CliException(down(said));
        }
    }

    /// <summary>The port a new container is published on: the one remembered while it's free, else the first free one from <see cref="FirstPort"/>.</summary>
    internal static int Port(int? remembered, IReadOnlyCollection<int> taken, Func<int, bool> free) =>
        remembered is { } last && !taken.Contains(last) && free(last) ? last
            : Enumerable.Range(FirstPort, LastPort - FirstPort + 1).FirstOrDefault(p => !taken.Contains(p) && p != remembered && free(p)) is var found and > 0 ? found
            : throw new CliException($"No port from {FirstPort} to {LastPort} is free for the app's Postgres. Fix: stop what holds them, or set Postgres:Host (with Postgres:Database and Postgres:Logins:app) for the Host.");

    /// <summary>What the container did as dev started it, and the port it's on.</summary>
    internal sealed record Started(int Port, string Did);

    /// <summary>How many ports dev tries when another checkout's run takes each between its look and docker's bind.</summary>
    private const int Tries = 5;

    /// <summary>
    /// The checkout's container, running on <paramref name="image"/>: made (its volume with it) when there's none, started
    /// when it's stopped, made again on another port, its volume kept, when the port it was published on is taken. With
    /// <paramref name="reset"/>, the container and its volume are removed first, so it starts empty. Each is checked to be
    /// this checkout's before it's used or removed, and a volume another image wrote is refused, not opened.
    /// </summary>
    internal static async Task<Started> StartAsync(IDocker docker, Names names, string image, bool reset, Func<IReadOnlyCollection<int>, int> port, CancellationToken ct)
    {
        await RunningAsync(docker, DockerDown, ct);
        var container = await OursAsync(docker, names, ct);
        var volume = await OursAsync(docker, names, names.Volume, ct);
        if (reset)
        {
            if (container is not null)
            {
                await MustAsync(docker, ["rm", "--force", "--volumes", names.Container], ct);
            }
            if (volume is not null)
            {
                await MustAsync(docker, ["volume", "rm", names.Volume], ct);
            }
            (container, volume) = (null, null);
        }
        if (volume is not null)
        {
            Wrote(volume, names, image);
        }
        if (container is { Running: true, Port: { } running })
        {
            return new(running, "running");
        }
        if (container is { Port: { } stopped })
        {
            var (code, said) = await docker.RunAsync(["start", names.Container], ct);
            if (code == 0)
            {
                return new(stopped, "started");
            }
            if (!PortTaken(said))
            {
                throw new CliException($"docker couldn't start {names.Container} (exit {code.ToString(CultureInfo.InvariantCulture)}): {said.Trim()}\nFix: correct what it says, then run dotnet levee dev again.");
            }
            // A container's port is fixed when it's made, and its volume outlives it.
            await MustAsync(docker, ["rm", "--force", "--volumes", names.Container], ct);
            var moved = await RunAsync(docker, names, image, port, [stopped], ct);
            return new(moved, $"made again on {moved.ToString(CultureInfo.InvariantCulture)}, its data kept, since {stopped.ToString(CultureInfo.InvariantCulture)} was taken");
        }
        if (container is not null)
        {
            throw new CliException($"{names.Container} is there, but its Postgres isn't published on a port. Fix: dotnet levee dev --reset-database "
                + "removes it and its volume and starts this checkout's afresh.");
        }
        if (volume is null)
        {
            await MustAsync(docker, CreateVolume(names, image), ct);
            // docker volume create answers with one that's there, made meanwhile by another run, whoever's it is.
            Wrote(await OursAsync(docker, names, names.Volume, ct) ?? throw new CliException($"docker volume create {names.Volume} made nothing. Fix: run dotnet levee dev again."), names, image);
        }
        var chosen = await RunAsync(docker, names, image, port, [], ct);
        return new(chosen, reset ? "made afresh" : "made");
    }

    private static void Wrote(Volume volume, Names names, string image)
    {
        if (volume.Labels.GetValueOrDefault(ImageLabel) is var made && made != image)
        {
            throw new CliException($"{names.Volume} holds data {made ?? "an image dev didn't record"} wrote, and the app's Hosts now name {image} ({ImageProperty}): "
                + $"one image's Postgres isn't held to read another's. Fix: dotnet levee dev --reset-database, which makes it afresh on {image}; or name {made ?? DefaultImage} again.");
        }
    }

    /// <summary>
    /// The checkout's container as dev left it, running: started when it's stopped (made again on another port, its volume
    /// kept, when its own is taken), and never made, since a database dev hasn't made has nothing for the Tool to run against.
    /// </summary>
    internal static async Task<Started> StartKeptAsync(IDocker docker, Names names, string image, Func<IReadOnlyCollection<int>, int> port, CancellationToken ct)
    {
        await RunningAsync(docker, DockerDown, ct);
        return await OursAsync(docker, names, ct) is null
            ? throw new CliException($"There's no {names.Container}: dotnet levee dev hasn't made this checkout's database yet. Fix: run dotnet levee dev first, which makes it and runs the Tool's owner setup.")
            : await StartAsync(docker, names, image, reset: false, port, ct);
    }

    /// <summary>
    /// Refuses a kept database the Tool can't be run against as dev runs it: one dev hasn't set up (Levee's schema missing,
    /// as --reset-database leaves it), or whose app and jobs roles aren't the ones the Hosts name, granted.
    /// </summary>
    internal static async Task KeptAsync(IOwner owner, Roles roles, Names names, CancellationToken ct)
    {
        await owner.ReadyAsync(ct);
        var state = await owner.StateAsync(ct);
        if (GrantedElsewhere(state, roles) is { } elsewhere)
        {
            throw new CliException(elsewhere);
        }
        if (!state.LeveeSchema || Ungranted(state, roles) is not null)
        {
            throw new CliException($"{names.Container} isn't set up for the roles the Hosts name ({string.Join(", ", new[] { roles.App, roles.Jobs }.OfType<string>())}): "
                + (state.LeveeSchema ? "they aren't granted it" : "Levee's schema isn't there") + ". Fix: run dotnet levee dev first, which sets it up as the owner and grants them.");
        }
    }

    /// <summary>
    /// Makes the container on a free port. Two checkouts started together can both find a port free before either binds
    /// it: the one docker refuses goes on to the next, its half-made container removed and its volume kept. <paramref name="port"/>
    /// is given every port refused so far, since the host's probe can call free a port docker still holds.
    /// </summary>
    private static async Task<int> RunAsync(IDocker docker, Names names, string image, Func<IReadOnlyCollection<int>, int> port, List<int> refused, CancellationToken ct)
    {
        for (var tried = 1; ; tried++)
        {
            var chosen = port(refused);
            var (code, said) = await docker.RunAsync(Create(names, image, chosen), ct);
            if (code == 0)
            {
                return chosen;
            }
            if (!PortTaken(said) || tried == Tries)
            {
                throw new CliException($"docker couldn't start {names.Container} (exit {code.ToString(CultureInfo.InvariantCulture)}): {said.Trim()}\n"
                    + "Fix: correct what it says (a port another container holds, an image it couldn't pull), then run dotnet levee dev again; or set Postgres:Host (with Postgres:Database and Postgres:Logins:app) for the Host.");
            }
            // docker run makes the container before it publishes the port, and that's what refused.
            await MustAsync(docker, ["rm", "--force", "--volumes", names.Container], ct);
            refused.Add(chosen);
        }
    }

    private static bool PortTaken(string said) =>
        said.Contains("port is already allocated", StringComparison.OrdinalIgnoreCase) || said.Contains("address already in use", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> Labeled(Names names) =>
    [
        "--label", $"{Label}=postgres", "--label", $"{AppLabel}={names.App}", "--label", $"{CheckoutLabel}={names.Checkout}",
        "--label", $"{MachineLabel}={names.Machine}",
    ];

    /// <summary>The checkout's volume, made before its container so it carries whose it is and the image that writes it.</summary>
    internal static IReadOnlyList<string> CreateVolume(Names names, string image) =>
        ["volume", "create", .. Labeled(names), "--label", $"{ImageLabel}={image}", names.Volume];

    /// <summary>
    /// The container's <c>docker run</c>: published on the loopback alone, its data in the checkout's volume (PGDATA there,
    /// where Postgres 18's images keep it elsewhere by default), the owner's password the development one, since nothing
    /// off the machine reaches it.
    /// </summary>
    internal static IReadOnlyList<string> Create(Names names, string image, int port) =>
    [
        "run", "--detach", "--name", names.Container,
        "--publish", $"127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}:5432",
        "--volume", $"{names.Volume}:{Data}",
        "--env", $"POSTGRES_PASSWORD={OwnerSetup.Password}", "--env", $"POSTGRES_DB={names.Database}", "--env", $"PGDATA={Data}",
        .. Labeled(names),
        image,
    ];

    /// <summary>
    /// The image the app names for its Hosts' database, from each Host's evaluated <see cref="ImageProperty"/>: one for the
    /// database, which a Host naming none takes, <see cref="DefaultImage"/> where none does.
    /// </summary>
    internal static string Image(IReadOnlyList<(Dev.Runnable Host, string? Image)> evaluated)
    {
        var named = evaluated.Where(e => !string.IsNullOrWhiteSpace(e.Image)).Select(e => (e.Host, Image: e.Image!.Trim())).ToList();
        var images = named.Select(n => n.Image).Distinct(StringComparer.Ordinal).ToList();
        if (images.Count > 1)
        {
            throw new CliException($"The Hosts dotnet levee dev gives its database name different images as {ImageProperty}: "
                + $"{string.Join(", ", named.Select(n => $"{n.Host.Name} {n.Image}"))}, and the database runs on one. "
                + $"Fix: name it once, in the app's Directory.Build.props: <{ImageProperty}>{images[0]}</{ImageProperty}>.");
        }
        var image = images.Count == 1 ? images[0] : DefaultImage;
        return ImageReference().IsMatch(image) ? image
            : throw new CliException($"{ImageProperty} is {image}, which isn't an image docker pulls by name. Fix: name one as docker run takes it, such as pgvector/pgvector:pg17.");
    }

    [GeneratedRegex(@"^[a-z0-9][a-zA-Z0-9._/:@-]*$")]
    private static partial Regex ImageReference();

    /// <summary>Each Host's <see cref="ImageProperty"/>, as MSBuild evaluates it: from the app's Directory.Build.props, an import, or the Host's own project.</summary>
    internal static async Task<string> ImageAsync(IEnumerable<Dev.Runnable> hosts, CancellationToken ct) =>
        Image(await Task.WhenAll(hosts.Select(async h =>
        {
            var ran = await Child.RunAsync(Child.Dotnet(["msbuild", h.Project, .. Child.NoNodeReuse, $"-getProperty:{ImageProperty}", "-nologo"]), Child.Evaluate, ct);
            return ran.Code == 0 ? (h, (string?)ran.Output.Trim())
                : throw new CliException($"Reading {h.Name}'s {ImageProperty} (dotnet msbuild -getProperty) failed:{Environment.NewLine}{ran.Said.TrimEnd()}"
                    + $"{Environment.NewLine}Fix: correct what it says in {Path.GetFileName(h.Project)} or what it imports, then run it again.");
        })));

    /// <summary>
    /// <c>dotnet levee dev down</c>: stops the checkout's container, its data kept, and says what it did. Nothing else's: a
    /// container of its name dev didn't make for the checkout is refused.
    /// </summary>
    internal static async Task<string> DownAsync(IDocker docker, Names names, CancellationToken ct)
    {
        await RunningAsync(docker, said => Unreachable("down", said), ct);
        var container = await OursAsync(docker, names, ct);
        if (container is null)
        {
            return $"There's no {names.Container}: dotnet levee dev hasn't made this checkout's database, so there's nothing to stop.";
        }
        if (!container.Running)
        {
            return $"{names.Container} isn't running: nothing to stop.";
        }
        await MustAsync(docker, ["stop", names.Container], ct);
        return $"{names.Container} stopped, its data kept: dotnet levee dev starts it again.";
    }

    /// <summary>
    /// <c>dotnet levee dev prune</c>: removes the app's containers and volumes dev made for a checkout that's gone, its
    /// directory deleted (a worktree removed), on this machine. Each is read whole (<c>inspect</c>) just before it's removed,
    /// never judged by its name; a checkout that's still there keeps its own, stopped or not, and so does this one.
    /// The app-wide one from before a checkout had its own is named, never removed: an earlier Levee's checkouts still use it.
    /// </summary>
    /// <returns>A line for each removed, and one for the app-wide one if it's there.</returns>
    /// <param name="gone">Whether a checkout's directory is confirmed not there: one that can't be read is kept.</param>
    internal static async Task<IReadOnlyList<string>> PruneAsync(IDocker docker, Names names, Func<string, bool> gone, CancellationToken ct)
    {
        await RunningAsync(docker, said => Unreachable("prune", said), ct);
        bool Gone(IReadOnlyDictionary<string, string> labels) =>
            labels.GetValueOrDefault(Label) == "postgres" && labels.GetValueOrDefault(AppLabel) == names.App && labels.GetValueOrDefault(MachineLabel) == names.Machine
            && labels.GetValueOrDefault(CheckoutLabel) is { Length: > 0 } checkout && checkout != names.Checkout && gone(checkout);
        var filters = new[] { "--filter", $"label={Label}=postgres", "--filter", $"label={AppLabel}={names.App}" };
        List<string> said = [];
        foreach (var id in await ListAsync(docker, ["container", "ls", "--all", "--quiet", "--no-trunc", .. filters], ct))
        {
            // Its data its own volume, as dev makes it: --volumes takes whatever else it mounts anonymously.
            if (await ContainerAsync(docker, id, ct) is { } container && Gone(container.Labels) && container.Volume is { } data && data == container.Name)
            {
                await MustAsync(docker, ["rm", "--force", "--volumes", id], ct);
                said.Add($"Removed {container.Name ?? id}, the container of {container.Labels[CheckoutLabel]}, which is gone.");
            }
        }
        foreach (var volume in await ListAsync(docker, ["volume", "ls", "--quiet", .. filters], ct))
        {
            if (await VolumeAsync(docker, volume, ct) is { } found && Gone(found.Labels))
            {
                await MustAsync(docker, ["volume", "rm", volume], ct);
                said.Add($"Removed {volume}, the data of {found.Labels[CheckoutLabel]}, which is gone.");
            }
        }
        if (said.Count == 0)
        {
            said.Add($"Nothing to prune: every database dev made for {names.App} on this machine is a checkout's that's still there.");
        }
        if (await LegacyAsync(docker, names, ct) is { } legacy)
        {
            said.Add(legacy);
        }
        return said;
    }

    /// <summary>Whether nothing is at <paramref name="path"/>, as the file system says so: a path it can't read (access, I/O) isn't gone.</summary>
    internal static bool Gone(string path)
    {
        try
        {
            File.GetAttributes(path);
            return false;
        }
        catch (Exception e) when (e is DirectoryNotFoundException or FileNotFoundException)
        {
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task<IReadOnlyList<string>> ListAsync(IDocker docker, IReadOnlyList<string> args, CancellationToken ct)
    {
        var (code, said) = await docker.RunAsync(args, ct);
        return code == 0 ? said.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : throw new CliException($"docker {string.Join(' ', args)} failed (exit {code.ToString(CultureInfo.InvariantCulture)}): {said.Trim()}\nFix: correct what it says, then run it again.");
    }

    /// <summary>
    /// The app-wide container dev made before a checkout had its own, with how to retire it, or null: it's that only when
    /// its name is the app's and dev's label is on it with no checkout's. Its volume is named for removal only when the
    /// container's data is that volume, as dev made it; a volume left alone carries nothing that says it's dev's.
    /// </summary>
    internal static async Task<string?> LegacyAsync(IDocker docker, Names names, CancellationToken ct) =>
        await ContainerAsync(docker, names.Legacy, ct) is { } legacy && legacy.Labels.GetValueOrDefault(Label) == "postgres" && !legacy.Labels.ContainsKey(CheckoutLabel)
            ? $"{names.Legacy}, the one database every checkout of {names.App} shared before each had its own, is kept: a checkout on an earlier Levee still uses it. "
                + (legacy.Volume == names.Legacy
                    ? $"Once none does: docker rm --force --volumes {names.Legacy} && docker volume rm {names.Legacy}"
                    // Without --volumes: an anonymous volume it mounts could be where its data is.
                    : $"Its data isn't in the volume {names.Legacy}, as dev made it, so dev names none to remove. Once no checkout uses it: docker rm --force {names.Legacy}")
            : null;

    private static string Unreachable(string verb, string said) =>
        $"dotnet levee dev {verb} reads what dev made in Docker, and Docker isn't running ({said.Trim()}). Fix: start Docker (Docker Desktop, or colima start) and run it again.";

    internal const string DockerFix = "Fix: start Docker (Docker Desktop, or colima start) and run dotnet levee dev again; or set the Postgres settings "
        + "(Postgres:Host, Postgres:Database, Postgres:Logins:app and, with jobs, Postgres:Logins:jobs) for the Host, as the app's role (dotnet levee db schema, the app's migrations, dotnet levee db grants), "
        + "which dev then uses; or dotnet levee dev --no-database, and the Host refuses to start until it's set.";

    internal static string DockerMissing() =>
        "dotnet levee dev starts a Postgres for the app in Docker, since a Host it runs has no Postgres:Host, and docker isn't on the PATH. " + DockerFix;

    internal static string DockerDown(string said) =>
        $"dotnet levee dev starts a Postgres for the app in Docker, since a Host it runs has no Postgres:Host, and Docker isn't running ({said.Trim()}). " + DockerFix;

    /// <summary>The docker CLI, refused with <see cref="DockerMissing"/> when it isn't on the PATH.</summary>
    internal sealed class Cli : IDocker
    {
        public async Task<(int Code, string Said)> RunAsync(IReadOnlyList<string> args, CancellationToken ct)
        {
            var start = Child.Unhanded(new ProcessStartInfo("docker"));
            foreach (var arg in args)
            {
                start.ArgumentList.Add(arg);
            }
            if (!Available())
            {
                throw new CliException(DockerMissing());
            }
            // An image pulled for the first time is the slow one.
            var ran = await Child.RunAsync(start, Child.Build, ct);
            // What's read back is stdout alone, which a warning on stderr would break; a failure is told by what it said.
            return (ran.Code, ran.Code == 0 && args is ["container" or "volume", "inspect" or "ls", ..] ? ran.Output : ran.Said);
        }

        private static bool? _available;

        private static bool Available()
        {
            if (_available is { } known)
            {
                return known;
            }
            try
            {
                using var docker = Process.Start(Child.Unhanded(new ProcessStartInfo("docker", "--version") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false }))!;
                docker.WaitForExit(TimeSpan.FromSeconds(30));
                return (_available = true).Value;
            }
            catch (Win32Exception)
            {
                return (_available = false).Value;
            }
        }
    }

    // --- The database, as its owner. ---

    /// <summary>The database as its owner reaches it.</summary>
    internal interface IOwner
    {
        /// <summary>Waits until the database answers: a container just made takes a few seconds to initialize.</summary>
        Task ReadyAsync(CancellationToken ct);

        Task<OwnerState> StateAsync(CancellationToken ct);

        Task ExecuteAsync(string sql, CancellationToken ct);

        /// <summary>LeveeSchema.FillSearch, alone and for as long as it takes: it commits a batch at a time.</summary>
        Task FillSearchAsync(CancellationToken ct);

        /// <summary>The tables no policy of Levee's holds (isolated, shared), Levee's, Oxbow's and EF's own aside, by schema-qualified name.</summary>
        Task<IReadOnlyList<string>> UnheldAsync(CancellationToken ct);
    }

    internal sealed class Npgsql(string owner) : IOwner
    {
        public async Task ReadyAsync(CancellationToken ct)
        {
            var until = DateTime.UtcNow + TimeSpan.FromSeconds(90);
            while (true)
            {
                try
                {
                    await using var connection = new NpgsqlConnection(owner);
                    await connection.OpenAsync(ct);
                    await using var command = new NpgsqlCommand("select 1", connection);
                    await command.ExecuteScalarAsync(ct);
                    return;
                }
                catch (Exception e) when (e is NpgsqlException or System.IO.IOException && DateTime.UtcNow < until)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
                }
            }
        }

        public Task<OwnerState> StateAsync(CancellationToken ct) => OwnerSetup.StateAsync(owner, Schema, ct);

        public Task ExecuteAsync(string sql, CancellationToken ct) => OwnerSetup.ExecuteAsync(owner, sql, ct);

        public async Task FillSearchAsync(CancellationToken ct)
        {
            await using var connection = new NpgsqlConnection(owner);
            await connection.OpenAsync(ct);
            await using var fill = new NpgsqlCommand(Levee.EntityFrameworkCore.LeveeSchema.FillSearch(Schema), connection) { CommandTimeout = 0 };
            await fill.ExecuteNonQueryAsync(ct);
        }

        public async Task<IReadOnlyList<string>> UnheldAsync(CancellationToken ct)
        {
            await using var connection = new NpgsqlConnection(owner);
            await connection.OpenAsync(ct);
            await using var command = new NpgsqlCommand("""
                select case when n.nspname = 'public' then c.relname else n.nspname || '.' || c.relname end
                from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
                where c.relkind in ('r', 'p') and n.nspname not in ('pg_catalog', 'information_schema') and n.nspname not like 'pg\_%'
                  and c.relname not like 'levee\_%' and c.relname not like 'oxbow\_%' and c.relname <> '__EFMigrationsHistory'
                  and n.nspname <> 'identity'
                  and not exists (select from pg_catalog.pg_policy p where p.polrelid = c.oid and p.polname in ('levee_scope', 'levee_shared_read', 'levee_parent_read', 'levee_platform_only', 'levee_partition_read'))
                order by 1
                """, connection);
            var unheld = new List<string>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                unheld.Add(reader.GetString(0));
            }
            return unheld;
        }
    }

    /// <summary>Runs a process to its end: its exit code, and what it said.</summary>
    /// <param name="said">Each line it writes, as it writes it, where it's shown.</param>
    internal delegate Task<(int Code, string Said)> Runs(ProcessStartInfo start, Action<string>? said, CancellationToken ct);

    /// <summary>
    /// The Tool's run as the database's owner, in Development: the owner's login and the Hosts' (so a Tool that makes or grants
    /// the roles names the ones the Hosts connect as), from its own directory, its content root, so its appsettings and
    /// appsettings.Development.json are read as a Host's are under dotnet watch.
    /// </summary>
    /// <param name="args">What it's run with, after its own: none for its owner setup.</param>
    /// <param name="urls">Each web's and listening Host's URL (<see cref="Dev.Urls"/>): a web's is where a Tool registers its sign-in redirects.</param>
    /// <param name="inherits">What it inherits, where that isn't this process's own environment.</param>
    internal static ProcessStartInfo ToolStart(string tool, string connection, Roles roles, IReadOnlyList<string> args, bool build, IReadOnlyDictionary<string, string>? urls = null,
        IReadOnlyDictionary<string, string>? inherits = null)
    {
        var given = new Dictionary<string, string>(Settings(OwnerLogin, connection)) { ["DOTNET_ENVIRONMENT"] = "Development" };
        foreach (var (name, url) in urls ?? new Dictionary<string, string>())
        {
            given[name] = url;
        }
        foreach (var login in new[] { AppLogin, roles.Jobs is null ? null : JobsLogin, roles.Identity is null ? null : IdentityLogin, roles.Drain is null ? null : DrainLogin }.OfType<string>())
        {
            foreach (var (key, value) in Settings(login, OwnerSetup.As(connection, roles.Of(login))))
            {
                given.TryAdd(key, value);
            }
        }
        var start = Child.Dotnet(["run", "--project", tool, .. build ? Array.Empty<string>() : ["--no-build"], "--no-launch-profile", .. args.Count > 0 ? ["--", .. args] : Array.Empty<string>()],
            Path.GetDirectoryName(tool), given, inherits);
        // The Tool isn't a Host the collector hears from: a token the shell holds isn't passed on to it.
        Dev.Hand(start, null, Environment.GetEnvironmentVariable, null);
        return start;
    }

    /// <summary>What provisioning did, for the one line dev says, and the tables it found no policy on.</summary>
    internal sealed record Provisioned(IReadOnlyList<string> Did, IReadOnlyList<string> Unheld);

    /// <summary>
    /// As the owner, in the order production's owner runs it: the app's role and the jobs role, Levee's schema and Oxbow's
    /// tables (unless the app's migrations make them), the app's migrations (its Tool where it has one, else dotnet ef, then
    /// the searches they left filling filled), then the job table named and the roles granted (unless its Tool grants them).
    /// Each step is safe to run again, so every run brings the database up to the app's code: what's made is kept, what's
    /// missing is made, a pending migration is applied. A kept database granted to other roles is refused: granting these too would leave those reaching it.
    /// </summary>
    /// <param name="toolSaid">Each line the Tool writes, shown as it runs: what it registered, or why it failed.</param>
    /// <param name="urls">Each web's and listening Host's URL, given to the Tool (<see cref="ToolStart"/>).</param>
    internal static async Task<Provisioned> ProvisionAsync(App app, Roles roles, IOwner owner, string connection, string root, Runs run, CancellationToken ct,
        Action<string>? toolSaid = null, IReadOnlyDictionary<string, string>? urls = null)
    {
        await owner.ReadyAsync(ct);
        var state = await owner.StateAsync(ct);
        if (GrantedElsewhere(state, roles) is { } elsewhere)
        {
            throw new CliException(elsewhere);
        }
        // The leads are kept in the database API access installs: a Host declaring them without it wouldn't start, so nothing is made.
        if (app.ComposesApiAccess == false && app.LeadsDeclared)
        {
            throw new CliException(LeadsUncomposed);
        }
        var pending = app.Migrations.Where(m => !state.Applied.Contains(m.Id)).ToList();
        var leveeByMigration = app.ToolMakesLeveeSchema || app.Migrations.Any(m => m.AddsLeveeSchema);
        var jobsByMigration = app.ToolInstallsJobs || app.Migrations.Any(m => m.InstallsJobs);
        List<string> did = [];
        await owner.ExecuteAsync(string.Join("\n",
            OwnerSetup.Roles(roles.All),
            leveeByMigration ? "" : OwnerSetup.LeveeSchema(Schema),
            app.Jobs && !jobsByMigration ? OwnerSetup.JobsSchema() : ""), ct);
        if (!leveeByMigration)
        {
            did.Add(state.LeveeSchema ? "Levee's schema up to date" : "Levee's schema made");
        }
        if (app.Jobs && !jobsByMigration)
        {
            did.Add(state.JobsVersion == 0 ? "Oxbow's tables installed" : "Oxbow's tables up to date");
        }

        if (roles.Identity is not null && !app.ToolSetsUpIdentity)
        {
            throw new CliException("A Host signs people in with Levee.Identity's Host side, and "
                + (app.Tool is null ? "the app has no Tool" : $"{Path.GetFileNameWithoutExtension(app.Tool)} doesn't set up its store")
                + ", so sign-in's tables would never be made. Fix: in the Tool's owner work, every run, await LeveeIdentitySetup.MigrateAsync(<yourOwnerDataSource>, ct), "
                + "then LeveeIdentitySetup.Grants(<yourIdentityRole>) and each client (LeveeIdentitySetup.WebClientAsync for a web)"
                + (app.Tool is null ? "; dotnet levee new --tool writes a Tool" : "") + ".");
        }
        // Levee's modules with tables are installed by the owner's Tool alone: dev can't run what the app composes. Whether a Tool
        // installs them is what the database says once it has run, however its source spells the call.
        var installs = (app.Modules ?? []).Where(m => m.Schema > 0).ToList();
        if (installs.Count > 0 && app.Tool is null)
        {
            throw new CliException(ModulesUninstalled(installs));
        }
        if (app.Tool is { } tool)
        {
            var ran = await run(ToolStart(tool, connection, roles, [], build: false, urls), toolSaid, ct);
            if (ran.Code != 0)
            {
                throw new CliException($"{Path.GetFileNameWithoutExtension(tool)}, run as the database's owner to migrate it, failed (exit {ran.Code.ToString(CultureInfo.InvariantCulture)})"
                    + (toolSaid is null ? $":\n{ran.Said.TrimEnd()}\n" : ": what it said is above.\n") + $"{Missing(ran.Said, roles)}Fix: correct what it says, then run dotnet levee dev again.");
            }
        }
        else if (pending.Count > 0)
        {
            if (!app.DotnetEf)
            {
                throw new CliException($"The app has {Count(pending.Count, "migration")} to apply ({string.Join(", ", pending.Select(m => m.Id))}), and no Tool to apply them "
                    + "or dotnet ef in its tool manifest. Fix: dotnet tool install dotnet-ef --version \"10.*\", which dev runs as the database's owner "
                    + "(dotnet ef database update), or a Tool project that migrates (dotnet levee new --tool writes one).");
            }
            foreach (var project in pending.Select(m => m.Project).Distinct(StringComparer.Ordinal))
            {
                var ran = await run(Child.Dotnet(["ef", "database", "update", "--project", project, "--startup-project", project, "--connection", connection, "--no-build"], root), null, ct);
                if (ran.Code != 0)
                {
                    throw new CliException($"dotnet ef database update, run as the database's owner for {Path.GetFileNameWithoutExtension(project)}, failed "
                        + $"(exit {ran.Code.ToString(CultureInfo.InvariantCulture)}):\n{ran.Said.TrimEnd()}\n{Missing(ran.Said, roles)}Fix: correct what it says, then run dotnet levee dev again.");
                }
            }
        }
        // A Tool fills what its migrations leave filling; without one, dev is the owner's work, before any Host reads a search.
        if (app.Tool is null)
        {
            await owner.FillSearchAsync(ct);
        }
        var migrated = await owner.StateAsync(ct);
        var applied = migrated.Applied.Count - state.Applied.Count;
        did.Add(app.Migrations.Count == 0 && migrated.Applied.Count == 0 ? "no migrations yet"
            : applied > 0 ? $"{Count(applied, "migration")} applied" : "its migrations applied before");
        if (installs.Count > 0)
        {
            var behind = installs.Where(m => !(migrated.Modules?.TryGetValue(m.Name, out var version) == true && version >= m.Schema)).ToList();
            if (behind.Count > 0)
            {
                throw new CliException($"{Path.GetFileNameWithoutExtension(app.Tool)} ran, and Levee's {Modules(behind)} {(behind.Count == 1 ? "isn't" : "aren't")} installed "
                    + $"at this release's version: {string.Join(", ", behind.Select(m => $"{m.Name} {(migrated.Modules?.TryGetValue(m.Name, out var v) == true ? $"at {v}" : "missing")}, {m.Schema} composed"))}. "
                    + "Fix: run LeveeSchema.Modules(LeveeComposition.Modules) as the owner in the Tool's owner work, after the migrations, every run.");
            }
            did.Add($"Levee's {Modules(installs)} installed by its Tool");
        }
        if (app.Jobs && !(migrated.JobsVersion > 0 && migrated.JobsGuard))
        {
            throw new CliException(migrated.JobsVersion > 0
                ? "The app's migrations install Oxbow's tables but don't hold its queue to who enqueues. Fix: after OxbowSchema.GetMigrations, in the same migration, what dotnet levee db jobs-guard prints."
                : "The app runs jobs (Levee.Oxbow), and its migrations name OxbowSchema.GetMigrations but didn't install Oxbow's tables. Fix: apply them in a migration (migrationBuilder.Sql of each), then what dotnet levee db jobs-guard prints.");
        }
        // Where the app's migrations install Oxbow's tables, one from before Levee called Oxbow's functions leaves them behind.
        if (app.Jobs && migrated.JobsVersion < OxbowSql.Version)
        {
            throw new CliException(string.Format(CultureInfo.InvariantCulture, OxbowSql.Behind + " " + OxbowSql.BehindFix, "oxbow_", migrated.JobsVersion));
        }
        // The leads the app declares, where neither its migrations nor its Tool write them (the scaffold's, until it has either).
        if (app.ComposesApiAccess != false && !app.OwnerWritesLeads && app.Leads is { } leads)
        {
            try
            {
                await owner.ExecuteAsync(Levee.EntityFrameworkCore.LeveeSchema.CredentialLeads(leads, Schema), ct);
            }
            catch (ArgumentException refused)
            {
                throw new CliException(refused.Message);
            }
            did.Add("its credential leads written");
        }
        if (app.ToolGrants)
        {
            // Its Tool's grants are the app's production ones, run as the owner above: dev's would be a second definition.
            if (Ungranted(migrated, roles) is { } ungranted)
            {
                throw new CliException(ungranted);
            }
            await owner.ExecuteAsync(roles.Jobs is null ? "" : OwnerSetup.JobTable(Schema), ct);
            did.Add("granted by its Tool");
        }
        else
        {
            await owner.ExecuteAsync(OwnerSetup.Grants(Schema, roles.App, roles.Jobs), ct);
            did.Add($"{string.Join(" and ", new[] { roles.App, roles.Jobs }.OfType<string>())} granted");
        }
        if (roles.Identity is { } identity)
        {
            // After Levee's grants, which record the app's role the store's grants refuse.
            if (!app.ToolGrantsIdentity)
            {
                await owner.ExecuteAsync(Levee.EntityFrameworkCore.IdentitySchema.Grants(identity, Schema), ct);
            }
            did.Add(app.ToolGrantsIdentity ? "sign-in's store granted by its Tool" : $"{identity} granted sign-in's store");
        }
        // Which drains the app declares is read by running its registration, the Tool's to do: dev grants none and takes none back,
        // and says what the Tool left, as the database records it.
        var drained = await owner.StateAsync(ct);
        if (DrainedElsewhere(drained, roles) is { } reading)
        {
            throw new CliException(reading);
        }
        if (drained.Drains?.Count > 0)
        {
            did.Add(drained.DrainsDeclared is { } declared && drained.Drains.All(declared.Contains)
                ? $"{Listed(drained.Drains)} granted by its Tool as the drains it declares"
                : $"{Listed(drained.Drains)} granted as {(drained.Drains.Count == 1 ? "a drain" : "drains")}, which dev leaves as {(drained.Drains.Count == 1 ? "it is" : "they are")}");
        }
        return new(did, await owner.UnheldAsync(ct));
    }

    private static string Listed(IEnumerable<string> roles) => string.Join(" and ", roles.Order(StringComparer.Ordinal));

    /// <summary>Why the app's Levee modules with tables would never be installed: it has no Tool to install them.</summary>
    internal static string ModulesUninstalled(IReadOnlyList<ComposedModule> modules) =>
        $"The app's Hosts compose Levee's {Modules(modules)}, which keep{(modules.Count == 1 ? "s" : "")} tables in its database, and the app has no Tool to install them, "
        + "so the Hosts wouldn't start. Fix: in the Tool's owner work, every run after the migrations, run LeveeSchema.Modules(LeveeComposition.Modules) as the owner; "
        + "dotnet levee new --tool writes a Tool that does.";

    private static string Modules(IReadOnlyList<ComposedModule> modules) =>
        $"{(modules.Count == 1 ? "module" : "modules")} {string.Join(", ", modules.Select(m => m.Name))}";

    /// <summary>
    /// What a Tool that grants left ungranted, or null. Levee's grants reset the app's role, Oxbow's among what they take
    /// back, so a Tool with jobs that runs Levee's alone has revoked the queue's whatever an earlier run's policy still names.
    /// </summary>
    internal static string? Ungranted(OwnerState state, Roles roles)
    {
        var missing = new List<string>();
        if (state.Runtime != roles.App)
        {
            missing.Add($"{roles.App} by LeveeSchema.Grants({roles.App})");
        }
        if (roles.Jobs is { } jobs && (state.Worker != jobs || !state.Enqueues))
        {
            missing.Add($"{jobs} by LeveeJobsSchema.Grants({roles.App}, {jobs}), after it in the same transaction");
        }
        return missing.Count == 0 ? null
            : $"The app's Tool grants (it calls LeveeSchema.Grants), so dev doesn't, but once it ran the database wasn't granted to {string.Join(", or ", missing)}. "
                + $"Fix: grant the roles the Tool is given (Postgres:Logins:{AppLogin}:Username{(roles.Jobs is null ? "" : $", Postgres:Logins:{JobsLogin}:Username")}) on every run of it.";
    }

    /// <summary>
    /// Why a kept database can't be given <paramref name="roles"/>, or null: its app's or jobs role is another. Read before the
    /// Tool runs, since dev grants those roles itself where the Tool doesn't; a drain's role is the Tool's to reconcile, read
    /// once it has run (<see cref="DrainedElsewhere"/>).
    /// </summary>
    internal static string? GrantedElsewhere(OwnerState state, Roles roles)
    {
        var others = new[] { (Role: state.Runtime, Named: roles.App, Login: AppLogin), (Role: state.Worker, Named: roles.Jobs, Login: JobsLogin) }
            .Where(o => o.Role is not null && o.Named is not null && o.Role != o.Named).ToList();
        return others.Count == 0 ? null
            : $"The database dev keeps is granted to {string.Join(" and ", others.Select(o => $"{o.Role} as the {(o.Login == JobsLogin ? "jobs role" : "app's role")}"))}, "
                + $"while the Hosts name {string.Join(" and ", others.Select(o => $"{o.Named} (Postgres:Logins:{o.Login}:Username)"))}: granting "
                + $"{(others.Count == 1 ? "that" : "those")} too would leave {string.Join(" and ", others.Select(o => o.Role))} reaching it. "
                + "Fix: dotnet levee dev --reset-database, which starts it empty and makes the roles the Hosts name; or name "
                + $"{string.Join(" and ", others.Select(o => o.Role))} again in the Hosts' settings.";
    }

    /// <summary>
    /// Why a database, once its owner setup ran, still has another role reading every scope's audit as a drain's, or null. Read
    /// after the Tool, whose <c>LeveeSchema.Drains</c> takes back a role no drain names any longer (on its first run, every role
    /// an earlier release's drain policies name): a role it recorded is its own, and any other is held to the one the Hosts name.
    /// </summary>
    internal static string? DrainedElsewhere(OwnerState state, Roles roles)
    {
        if (roles.Drain is not { } named)
        {
            return null;
        }
        var others = (state.DrainReaders ?? new HashSet<string>()).Where(d => d != named && state.DrainsDeclared?.Contains(d) != true).ToList();
        return others.Count == 0 ? null
            : $"Once the owner's setup ran, the database dev keeps still lets {Listed(others)} read every scope's audit as a drain's role, while the Hosts name {named} "
                + $"(Postgres:Logins:{DrainLogin}:Username): {Listed(others)} would go on reading it. Fix: grant the drains the app declares in the Tool, "
                + "LeveeSchema.Drains(<YourDrainRoles>), the roles of LeveeOwnerPlan.Of(<YourRegisteredServices>).DrainLogins, which takes back a role no drain names; "
                + $"or name {Listed(others)} again in the Hosts' settings; or dotnet levee dev --reset-database, which starts it empty.";
    }

    /// <summary>
    /// What a migration naming a role dev didn't make is told, or nothing: the roles dev makes are the ones the Hosts name,
    /// so it says which and where.
    /// </summary>
    private static string Missing(string said, Roles roles) =>
        MissingRole().Match(said) is { Success: true } missing
            ? $"{missing.Groups[1].Value} isn't a role dev makes: it makes {string.Join(" and ", roles.All)} alone, the roles the Hosts name as "
                + $"Postgres:Logins:{AppLogin}:Username{(roles.Jobs is null ? "" : $" and Postgres:Logins:{JobsLogin}:Username")} ({AppRole}{(roles.Jobs is null ? "" : $" and {JobsRole}")} where none does). "
                + "Name it there, in the Hosts' appsettings.Development.json, and dev makes it.\n"
            : "";

    [GeneratedRegex(@"role ""([^""]+)"" does not exist")]
    private static partial Regex MissingRole();

    private static string Count(int count, string what) => $"{count.ToString(CultureInfo.InvariantCulture)} {what}{(count == 1 ? "" : "s")}";

    /// <summary>The database's connection string as <paramref name="role"/>: the owner's, or a role's dev made.</summary>
    internal static string Connection(Names names, int port, string role = Owner) => new NpgsqlConnectionStringBuilder
    {
        Host = "127.0.0.1",
        Port = port,
        Database = names.Database,
        Username = role,
        Password = OwnerSetup.Password,
    }.ConnectionString;

    /// <summary>What each Host is given: the server, and the logins it has none of, as the environment variables its run reads.</summary>
    internal static IReadOnlyDictionary<string, string> Variables(IReadOnlyList<string> logins, Roles roles, Names names, int port) =>
        logins.Select(l => Settings(l, Connection(names, port, roles.Of(l))))
            .SelectMany(s => s).DistinctBy(s => s.Key, StringComparer.Ordinal).ToDictionary(StringComparer.Ordinal);

    /// <summary>
    /// The Postgres settings <c>LeveeDataSource.Create</c> reads for <paramref name="login"/>, from <paramref name="connection"/>:
    /// the server, unencrypted, since dev's container speaks no TLS and its processes run in Development alone.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> Settings(string login, string connection)
    {
        var settings = new NpgsqlConnectionStringBuilder(connection);
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Postgres__Host"] = settings.Host!,
            ["Postgres__Port"] = settings.Port.ToString(CultureInfo.InvariantCulture),
            ["Postgres__Database"] = settings.Database!,
            ["Postgres__SslMode"] = "Disable",
            [$"Postgres__Logins__{login}__Username"] = settings.Username!,
            [$"Postgres__Logins__{login}__Password"] = settings.Password!,
        };
    }

    /// <summary>The one line dev says of the database, and what it found no policy on.</summary>
    /// <param name="tool">The Tool dev ran as the owner, if the app has one: <c>dev tool</c> runs it the same way.</param>
    internal static string Said(Names names, Started started, Provisioned provisioned, IReadOnlyCollection<Dev.Runnable> hosts, Roles roles, string? tool = null)
    {
        var line = $"Postgres: {names.Container} on 127.0.0.1:{started.Port.ToString(CultureInfo.InvariantCulture)}, database {names.Database}, {started.Did}, migrated ({string.Join(", ", provisioned.Did)}); "
            + $"{string.Join(" and ", hosts.Select(h => h.Name))} connect{(hosts.Count == 1 ? "s" : "")} as {roles.App}{(roles.Jobs is { } jobs ? $", {(hosts.Count == 1 ? "its" : "their")} jobs as {jobs}" : "")}{(roles.Identity is { } signs ? $", sign-in's store as {signs}" : "")}{(roles.Drain is { } drains ? $", the drains as {drains}" : "")}. "
            + $"Its owner is {Owner}, password {OwnerSetup.Password}{(tool is null ? "" : $"; dotnet levee dev tool -- <args> runs {Path.GetFileNameWithoutExtension(tool)} as it")}. "
            + "dotnet levee dev --reset-database starts it empty; dotnet levee dev down stops it.";
        if (provisioned.Unheld.Count == 0)
        {
            return line;
        }
        var width = provisioned.Unheld.Max(t => t.Length);
        return line + $"\n  {Count(provisioned.Unheld.Count, "table")} {(provisioned.Unheld.Count == 1 ? "has" : "have")} no policy, so the app's role reaches "
            + $"{(provisioned.Unheld.Count == 1 ? "it" : "none of them")}, and the Host refuses to start on one its context maps. Levee can't know which rows are one scope's: "
            + "the app declares it, in the migration that creates the table (EnableScopeIsolation for a tenant's rows, ShareAcrossScopes for rows every scope "
            + "reads, EnableScopeParentIsolation for a parent's rows its partitions read). Fix: write the one each needs there; these print its SQL:"
            + string.Concat(provisioned.Unheld.Select(t => $"\n    {t.PadRight(width)}  dotnet levee db isolate {t} <scope column>   or   dotnet levee db share {t}"));
    }
}
