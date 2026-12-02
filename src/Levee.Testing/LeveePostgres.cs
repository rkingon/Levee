using Levee.EntityFrameworkCore;
using Testcontainers.PostgreSql;

namespace Levee.Testing;

/// <summary>What <see cref="LeveePostgres.StartAsync"/> sets up, beyond Levee's own schema and grants.</summary>
public sealed record LeveePostgresOptions
{
    /// <summary>The image, as production runs it.</summary>
    public string Image { get; init; } = "postgres:17-alpine";

    /// <summary>The role the app connects as: no superuser, no bypassing row-level security, owning nothing.</summary>
    public string Role { get; init; } = "app";

    /// <summary>The database, by the name the app's own owner SQL uses for it (<c>grant connect on database app</c>).</summary>
    public string Database { get; init; } = "postgres";

    /// <summary>
    /// Whether Levee's schema is run before <see cref="Migrate"/>, as <c>dotnet levee db schema</c> prints it. Off when the
    /// app's own migrations add it (<c>migrationBuilder.AddLeveeSchema()</c>), as they do in production; on, they still may,
    /// since it's made again harmlessly.
    /// </summary>
    public bool LeveeSchema { get; init; } = true;

    /// <summary>
    /// For an app that registers <c>AddLeveeOxbow</c>: Oxbow's tables unless <see cref="JobsSchema"/> is off, and the grants
    /// <c>dotnet levee db grants &lt;role&gt; --jobs-role &lt;jobs_role&gt;</c> prints: the app's role enqueues, and
    /// <see cref="JobsRole"/>, a login of its own (<see cref="LeveePostgres.Jobs"/>), works the queue.
    /// </summary>
    public bool Jobs { get; init; }

    /// <summary>With <see cref="Jobs"/>, the role Oxbow's worker connects as: no superuser, owning nothing, reaching none of the app's tables.</summary>
    public string JobsRole { get; init; } = "jobs";

    /// <summary>
    /// With <see cref="Jobs"/>, whether Oxbow's tables are run before <see cref="Migrate"/>, as
    /// <c>dotnet levee db schema --jobs</c> prints them. Off when the app's own migrations or Tool install them, whichever
    /// installs Levee's.
    /// </summary>
    public bool JobsSchema { get; init; } = true;

    /// <summary>The schema Levee's objects are in, as production has them (<c>LeveeSchema.Create(schema)</c>): its grants follow.</summary>
    public string Schema { get; init; } = "public";

    /// <summary>The app's schema, run as the owner after Levee's: its migrations (<c>Database.MigrateAsync</c>), given the owner's connection string.</summary>
    public Func<string, CancellationToken, Task>? Migrate { get; init; }

    /// <summary>SQL the owner runs after <see cref="Migrate"/>: each table's isolation policy, seed rows.</summary>
    public string? Sql { get; init; }

    /// <summary>SQL the owner runs after Levee's grants: another package's (Oxbow's), or the app's own narrowing.</summary>
    public string? Grants { get; init; }

    /// <summary>
    /// For an app that drains product events (<c>AddLeveeEvents</c>): a role of its own for the drains, granted
    /// <c>LeveeSchema.DrainGrants</c>, whose connection string is <see cref="LeveePostgres.Drain"/>.
    /// </summary>
    public string? DrainRole { get; init; }
}

/// <summary>
/// Postgres for pipeline tests as production has it. The dispatcher's guarantees (row-level security, the guard on the
/// context, the audit) live in the database, so a test of the pipeline runs against one, not a fake.
/// </summary>
[Brief("A test of the pipeline as production runs it",
    Shape = "The scaffold's PipelineFixture: the Host's own composition (WebApplicationFactory<Entry>) on LeveePostgres.StartAsync, migrated as the owner and connected as the app's role, held to row-level security. Each test sends operations through the Dispatcher as a principal in a tenant of its own; an adapter is tested over a fake of its vendor's wire. The Host's logs go to the test's output (TestOutputLogs), so an internal failure shows what threw. A vendor a job or process calls is faked in the fixture's own Host, the one that works the queue, and a process's test interrupts it on purpose (a vendor answering with a wait for one step) and asserts it resumed there.",
    Index = "`LeveePostgres.StartAsync` (Levee.Testing)",
    Doc = "docs/testing.md")]
public sealed class LeveePostgres : IAsyncDisposable
{
    private readonly PostgreSqlContainer _container;

    private readonly PostgresTls _tls;

    private LeveePostgres(PostgreSqlContainer container, PostgresTls tls, string app, string? jobs, string? drain, IReadOnlyDictionary<string, string?> settings)
    {
        _container = container;
        _tls = tls;
        App = app;
        Jobs = jobs;
        Drain = drain;
        Settings = settings;
    }

    /// <summary>
    /// The owner's connection string: schema, seeds, and reading past row-level security. Every connection string here is
    /// verified TLS, as production's is: the container serves a certificate its own CA (<see cref="RootCertificate"/>) signed.
    /// </summary>
    public string Owner => _tls.Verified(_container.GetConnectionString());

    /// <summary>The path of the CA the container's certificate is signed by: each connection string's Root Certificate.</summary>
    public string RootCertificate => _tls.RootCertificate;

    /// <summary>
    /// The settings <c>LeveeDataSource.Create</c> reads, for every login here: <c>Postgres:Host</c>, <c>Postgres:Port</c>,
    /// <c>Postgres:Database</c>, <c>Postgres:RootCertificate</c> and <c>Postgres:SslMode</c> (VerifyFull, in Development too), and
    /// <c>Postgres:Logins:&lt;login&gt;</c> for <c>owner</c>,
    /// <c>app</c>, and <c>jobs</c> and <c>drain</c> where there are those roles. A test sets them where its Host reads its
    /// configuration (<c>UseSetting</c>, an in-memory source), as a deployment's environment does.
    /// </summary>
    public IReadOnlyDictionary<string, string?> Settings { get; }

    /// <summary>The app's connection string, as the role it runs as.</summary>
    public string App { get; }

    /// <summary>
    /// With <see cref="LeveePostgresOptions.Jobs"/>, the jobs role's connection string, the login <c>AddLeveeOxbow</c>'s data
    /// source connects as (<c>Postgres:Logins:jobs</c> in <see cref="Settings"/>); otherwise null.
    /// </summary>
    public string? Jobs { get; }

    /// <summary>The drains' connection string, as <see cref="LeveePostgresOptions.DrainRole"/>; null without one.</summary>
    public string? Drain { get; }

    public static async Task<LeveePostgres> StartAsync(LeveePostgresOptions? options = null, CancellationToken ct = default)
    {
        options ??= new LeveePostgresOptions();
        var tls = PostgresTls.Make();
        var container = tls.Serve(new PostgreSqlBuilder(options.Image).WithDatabase(options.Database)).Build();
        try
        {
            await container.StartAsync(ct).ConfigureAwait(false);
            var owner = tls.Verified(container.GetConnectionString());
            var role = options.Role;
            var jobsRole = options.Jobs ? options.JobsRole : null;
            // Its roles' password is the test's alone: the container lives as long as the run.
            await ExecuteAsync(owner, $"""
                {OwnerSetup.Roles([role, .. jobsRole is null ? Array.Empty<string>() : [jobsRole]])}
                {(options.LeveeSchema ? OwnerSetup.LeveeSchema(options.Schema) : "")}
                {(options.Jobs && options.JobsSchema ? OwnerSetup.JobsSchema() : "")}
                """, ct).ConfigureAwait(false);
            if (options.Migrate is { } migrate)
            {
                await migrate(owner, ct).ConfigureAwait(false);
            }
            await ExecuteAsync(owner, options.Sql ?? "", ct).ConfigureAwait(false);
            // Named before Oxbow's grants would fail on a table they can't find.
            if (options.Jobs && await OwnerSetup.StateAsync(owner, options.Schema, ct).ConfigureAwait(false) is { } migrated
                && !(migrated.JobsVersion > 0 && migrated.JobsGuard))
            {
                throw new InvalidOperationException(migrated.JobsVersion > 0 ? TestingChecks.JobsWithoutGuard.Format() : TestingChecks.JobsWithoutTables.Format());
            }
            await ExecuteAsync(owner, $"{OwnerSetup.Grants(options.Schema, role, jobsRole)}\n{options.Grants}", ct).ConfigureAwait(false);
            string? drain = null;
            if (options.DrainRole is { } drainRole)
            {
                await ExecuteAsync(owner, $"""
                    {OwnerSetup.Roles(drainRole)}
                    {EntityFrameworkCore.LeveeSchema.DrainGrants(drainRole, options.Schema)}
                    """, ct).ConfigureAwait(false);
                drain = OwnerSetup.As(owner, drainRole);
            }
            return new LeveePostgres(container, tls, OwnerSetup.As(owner, role), jobsRole is null ? null : OwnerSetup.As(owner, jobsRole), drain,
                Configured(owner, tls.RootCertificate, ("app", role), ("jobs", jobsRole), ("drain", options.DrainRole)));
        }
        catch
        {
            await container.DisposeAsync().ConfigureAwait(false);
            tls.Dispose();
            throw;
        }
    }

    private static Dictionary<string, string?> Configured(string owner, string root, params (string Login, string? Role)[] logins)
    {
        var settings = new Npgsql.NpgsqlConnectionStringBuilder(owner);
        var configured = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Postgres:Host"] = settings.Host,
            ["Postgres:Port"] = settings.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Postgres:Database"] = settings.Database,
            ["Postgres:RootCertificate"] = root,
            // Verified even where the Host runs in Development, as a test's WebApplicationFactory does: what production connects with.
            ["Postgres:SslMode"] = "VerifyFull",
            ["Postgres:Logins:owner:Username"] = settings.Username,
            ["Postgres:Logins:owner:Password"] = settings.Password,
        };
        foreach (var (login, role) in logins.Where(l => l.Role is not null))
        {
            configured[$"Postgres:Logins:{login}:Username"] = role;
            configured[$"Postgres:Logins:{login}:Password"] = OwnerSetup.Password;
        }
        return configured;
    }

    /// <summary>Runs <paramref name="sql"/> as the owner.</summary>
    public Task ExecuteAsync(string sql, CancellationToken ct = default) => ExecuteAsync(Owner, sql, ct);

    public async ValueTask DisposeAsync()
    {
        await _container.DisposeAsync().ConfigureAwait(false);
        _tls.Dispose();
    }

    private static Task ExecuteAsync(string connectionString, string sql, CancellationToken ct) => OwnerSetup.ExecuteAsync(connectionString, sql, ct);
}
