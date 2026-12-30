using Levee.EntityFrameworkCore;

namespace Levee.Testing;

/// <summary>What <see cref="LeveePostgres.StartAsync"/> sets up, beyond Levee's own schema and grants.</summary>
public sealed record LeveePostgresOptions
{
    /// <summary>
    /// The image: the one <c>dotnet levee dev</c> runs, the app's <c>&lt;LeveeDevPostgresImage&gt;</c> as its Test project
    /// evaluates it (an extension's, <c>pgvector/pgvector:pg17</c>), else <c>postgres:17-alpine</c>. Postgres 16 or later.
    /// </summary>
    public string Image { get; init; } = LeveeDevPostgresImage;

    private static string LeveeDevPostgresImage => DevPostgresImage.Of(AppContext.GetData(DevPostgresImage.Switch));

    /// <summary>The role the app connects as: no superuser, no bypassing row-level security, owning nothing.</summary>
    public string Role { get; init; } = "app";

    /// <summary>The database, by the name the app's own owner SQL uses for it (<c>grant connect on database app</c>).</summary>
    public string Database { get; init; } = "postgres";

    /// <summary>
    /// Whether the database is one of its own, named by Levee.Testing, on a server the run's other shared starts of the same
    /// <see cref="Image"/> share, rather than on a container of the fixture's own: a container started once, not once a
    /// fixture. Roles are the server's, so what a start does to one (made, granted a role, its settings, and Levee's grants
    /// taking back what it held on any database but connecting) every database on that server sees: a fixture whose roles
    /// must be its own leaves it off. The database is made from <c>template1</c>, so an image that installs what the app
    /// needs only into its own database (<c>POSTGRES_DB</c>) leaves it off too. Owner SQL names the database as
    /// <c>current_database()</c>, and <see cref="Database"/> is left as it is.
    /// </summary>
    public bool Shared { get; init; }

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

    /// <summary>
    /// The modules of Levee's own the app composes (<c>LeveeComposition.Modules</c>), installed after <see cref="Sql"/> and before
    /// the grants, as the owner's deploy step installs them (<c>LeveeSchema.Modules</c>).
    /// </summary>
    public IReadOnlyList<LeveeModule> Modules { get; init; } = [];

    /// <summary>
    /// The app's credential leads, the declaration its Host composes with (<c>o.CredentialLeads(...)</c>), written after
    /// <see cref="Modules"/> installs API access (<c>Levee.ApiAccess</c>) and before the grants, as the owner's Tool writes them.
    /// Null writes none: a Host that declares none composes no API access.
    /// </summary>
    public CredentialLeads? CredentialLeads { get; init; }

    /// <summary>SQL the owner runs after Levee's grants: another package's (Oxbow's), or the app's own narrowing.</summary>
    public string? Grants { get; init; }

    /// <summary>
    /// A drain's role granted by hand (<c>LeveeSchema.DrainGrants</c>), for a drain kept on a connection string of its own:
    /// its connection string is <see cref="LeveePostgres.Drain"/> and its login (<c>Postgres:Logins:drain</c>) is in
    /// <see cref="LeveePostgres.Settings"/>. Made with the other roles before <see cref="Migrate"/>, so a migration may name it;
    /// granted after Levee's grants. Unset, there is none: a drain the app declares is made and granted from <see cref="Plan"/>,
    /// never from the modules it composes. Ignored with <see cref="Plan"/>.
    /// </summary>
    public string? DrainRole { get; init; }

    /// <summary>
    /// What the app's owner grants, read from the registration its Hosts compose with (<c>LeveeOwnerPlan.Of(services)</c> after
    /// the Composition's <c>services.Add&lt;YourApp&gt;(configuration, environment)</c>): each drain's login made a role of that name and granted as the Tool grants it
    /// (<c>LeveeSchema.Drains</c>), in place of <see cref="DrainRole"/>'s, its login in <see cref="LeveePostgres.Settings"/>; none
    /// where the app declares no drain.
    /// </summary>
    public LeveeOwnerPlan? Plan { get; init; }
}

/// <summary>
/// Postgres for pipeline tests as production has it. The dispatcher's guarantees (row-level security, the guard on the
/// context, the audit) live in the database, so a test of the pipeline runs against one, not a fake.
/// </summary>
[Brief("A test of the pipeline as production runs it, or of a vendor's webhook",
    Shape = "The scaffold's PipelineFixture, in <App>.PipelineTests (<LeveeRole>PipelineTest</LeveeRole>): WebApplicationFactory<Entry> on LeveePostgres.StartAsync, connected as the app's role under row-level security, one for the run (an assembly fixture); test classes take it by constructor and run in parallel, each sending through the Dispatcher as a principal in a tenant of its own. An adapter's test fakes the vendor's wire. A store that doesn't answer: using var _ = pipeline.GrantStore.Fail(tenant); a job mid-flight: using var hold = pipeline.Jobs.Hold<YourOperation>(tenant), await hold.ReachedAsync(ct), hold.Release(); Levee's own failures in a fake: LeveeRefusals.Of(LeveeErrors.<YourCode>). Never a timed wait for a job.",
    Index = "`LeveePostgres.StartAsync` (Levee.Testing)",
    Doc = "docs/testing.md#You write")]
public sealed class LeveePostgres : IAsyncDisposable
{
    private readonly PostgresServer _server;

    private readonly SharedServers.Claim? _claim;

    private readonly string _schema;

    private int _disposed;

    private LeveePostgres(PostgresServer server, SharedServers.Claim? claim, string schema, string owner, string app, string? jobs, string? drain,
        IReadOnlyDictionary<string, string?> settings)
    {
        _server = server;
        _claim = claim;
        _schema = schema;
        Owner = owner;
        App = app;
        Jobs = jobs;
        Drain = drain;
        Settings = settings;
    }

    /// <summary>
    /// The owner's connection string: schema, seeds, and reading past row-level security. Every connection string here is
    /// verified TLS, as production's is: the container serves a certificate its own CA (<see cref="RootCertificate"/>) signed.
    /// </summary>
    public string Owner { get; }

    /// <summary>The path of the CA the container's certificate is signed by: each connection string's Root Certificate.</summary>
    public string RootCertificate => _server.Tls.RootCertificate;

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

    /// <summary>
    /// The drains' connection string, as <see cref="LeveePostgresOptions.DrainRole"/> or the first drain's role of
    /// <see cref="LeveePostgresOptions.Plan"/>; null without either.
    /// </summary>
    public string? Drain { get; }

    public static async Task<LeveePostgres> StartAsync(LeveePostgresOptions? options = null, CancellationToken ct = default)
    {
        options ??= new LeveePostgresOptions();
        if (options.Shared && options.Database != new LeveePostgresOptions().Database)
        {
            throw new InvalidOperationException(TestingChecks.SharedNamedDatabase.Format(options.Database, options.Role));
        }
        var planned = options.Plan?.DrainLogins ?? [];
        var drainRole = options.Plan is not null ? (planned.Count > 0 ? planned[0] : null)
            : options.DrainRole;
        if (drainRole is not null && (drainRole == options.Role || (options.Jobs && drainRole == options.JobsRole)))
        {
            throw new InvalidOperationException(TestingChecks.DrainRoleTaken.Format(drainRole, drainRole == options.Role ? nameof(options.Role) : nameof(options.JobsRole)));
        }
        var claim = options.Shared ? await SharedServers.ClaimAsync(options.Image, ct).ConfigureAwait(false) : null;
        var server = claim?.Server ?? await PostgresServer.StartAsync(options.Image, options.Database, ct).ConfigureAwait(false);
        var owner = claim?.Owner ?? server.Owner;
        try
        {
            var role = options.Role;
            var jobsRole = options.Jobs ? options.JobsRole : null;
            // Its roles' password is the test's alone: the container lives as long as the run.
            await ExecuteAsync(owner, $"""
                {OwnerSetup.Roles([role, .. new[] { jobsRole }.OfType<string>(), .. options.Plan is null ? new[] { drainRole }.OfType<string>() : planned])}
                {(options.LeveeSchema ? OwnerSetup.LeveeSchema(options.Schema) : "")}
                {(options.Jobs && options.JobsSchema ? OwnerSetup.JobsSchema() : "")}
                """, ct).ConfigureAwait(false);
            if (options.Migrate is { } migrate)
            {
                await migrate(owner, ct).ConfigureAwait(false);
            }
            await ExecuteAsync(owner, options.Sql ?? "", ct).ConfigureAwait(false);
            // A searched table too large to fill in its migration, filled as the Tool fills it, before anything reads it.
            await ExecuteAsync(owner, EntityFrameworkCore.LeveeSchema.FillSearch(options.Schema), ct).ConfigureAwait(false);
            // Before the modules, whose install would refuse it in Postgres's words.
            if (options.Jobs && await OwnerSetup.StateAsync(owner, options.Schema, ct).ConfigureAwait(false) is { JobsVersion: > 0 and < OxbowSql.Version } behind)
            {
                throw new InvalidOperationException(TestingChecks.JobsBehind.Format("oxbow_", behind.JobsVersion));
            }
            await ExecuteAsync(owner, EntityFrameworkCore.LeveeSchema.Modules(options.Modules, options.Schema), ct).ConfigureAwait(false);
            if (options.CredentialLeads is { } leads)
            {
                await ExecuteAsync(owner, EntityFrameworkCore.LeveeSchema.CredentialLeads(leads, options.Schema), ct).ConfigureAwait(false);
            }
            // Named before Oxbow's grants would fail on a table they can't find.
            if (options.Jobs && await OwnerSetup.StateAsync(owner, options.Schema, ct).ConfigureAwait(false) is { } migrated
                && !(migrated.JobsVersion > 0 && migrated.JobsGuard))
            {
                throw new InvalidOperationException(migrated.JobsVersion > 0 ? TestingChecks.JobsWithoutGuard.Format() : TestingChecks.JobsWithoutTables.Format());
            }
            await ExecuteAsync(owner, $"{OwnerSetup.Grants(options.Schema, role, jobsRole)}\n{options.Grants}", ct).ConfigureAwait(false);
            string? drain = null;
            // After Levee's grants, which name the runtime role the drains' grants refuse to be.
            if (options.Plan is not null)
            {
                await ExecuteAsync(owner, EntityFrameworkCore.LeveeSchema.Drains(planned, options.Schema), ct).ConfigureAwait(false);
                drain = drainRole is null ? null : OwnerSetup.As(owner, drainRole);
            }
            else if (drainRole is not null)
            {
                await ExecuteAsync(owner, EntityFrameworkCore.LeveeSchema.DrainGrants(drainRole, options.Schema), ct).ConfigureAwait(false);
                drain = OwnerSetup.As(owner, drainRole);
            }
            claim?.Set();
            return new LeveePostgres(server, claim, options.Schema, owner, OwnerSetup.As(owner, role), jobsRole is null ? null : OwnerSetup.As(owner, jobsRole), drain,
                Configured(owner, server.Tls.RootCertificate, [("app", role), ("jobs", jobsRole),
                    .. options.Plan is null ? [("drain", drainRole)] : planned.Select(l => (l, (string?)l))]));
        }
        catch
        {
            if (claim is not null)
            {
                await claim.FailedAsync().ConfigureAwait(false);
            }
            else
            {
                await server.DisposeAsync().ConfigureAwait(false);
            }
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

    /// <summary>
    /// The billed vendor sends recorded under <paramref name="scope"/> (a tenant's key; <c>""</c> for an unscoped operation's),
    /// oldest first: what a pipeline test asserts of the sends its operations made, read as the app's role, held to that scope
    /// by row-level security as <c>IBilledSends</c> is in a handler, never as the owner past it. Read as a call holding no
    /// holder; a held call's are read by <see cref="BilledSendsHoldingAsync"/>.
    /// </summary>
    public Task<IReadOnlyList<BilledSend>> BilledSendsAsync(string scope, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return ReadBilledSendsAsync(scope, "", ct);
    }

    /// <summary>
    /// The billed vendor sends recorded under <paramref name="scope"/> as a call holding <paramref name="holder"/> reads them
    /// (<c>agent:42</c>; its <c>Holding</c>): that holder's own and those no holder's call made, never another holder's, oldest
    /// first, read as the app's role.
    /// </summary>
    public Task<IReadOnlyList<BilledSend>> BilledSendsHoldingAsync(string scope, string holder, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(holder);
        return ReadBilledSendsAsync(scope, holder, ct);
    }

    private async Task<IReadOnlyList<BilledSend>> ReadBilledSendsAsync(string scope, string holder, CancellationToken ct)
    {
        await using var connection = new Npgsql.NpgsqlConnection(App);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var tx = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (var readOnly = new Npgsql.NpgsqlCommand("set transaction read only", connection, tx))
        {
            await readOnly.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        // Each setting the policy reads, as the unit of work sets them for a tenant's operation, so no default of the role's
        // (a member's unpinned transaction, a parent's level) reads another scope's or none. Its own statement: a setting
        // made in the read itself may come after its rows.
        await using (var scoped = new Npgsql.NpgsqlCommand("""
            select set_config('levee.scope', $1, true), set_config('levee.platform', 'off', true), set_config('levee.membered', '', true),
              set_config('levee.member', '', true), set_config('levee.parent', '', true), set_config('levee.holder', $2, true),
              set_config('levee.holders', '', true)
            """, connection, tx))
        {
            scoped.Parameters.Add(new() { Value = scope });
            scoped.Parameters.Add(new() { Value = holder });
            await scoped.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        // Row-level security holds it to the scope; the scope named again is what lets (scope, at) serve it.
        await using var read = new Npgsql.NpgsqlCommand(
            $"select {BilledSendRows.Columns} from {OwnerSetup.Identifier(_schema)}.{EntityFrameworkCore.LeveeSchema.BilledSendTable} where scope = $1 order by at, id",
            connection, tx);
        read.Parameters.Add(new() { Value = scope });
        await using var rows = await read.ExecuteReaderAsync(ct).ConfigureAwait(false);
        T? Field<T>(string column) => rows.GetOrdinal(column) is var at && rows.IsDBNull(at) ? default : rows.GetFieldValue<T>(at);
        var sends = new List<BilledSend>();
        while (await rows.ReadAsync(ct).ConfigureAwait(false))
        {
            sends.Add(new BilledSendRows.Row(Field<Guid>("Id"), Field<DateTimeOffset>("At"), Field<string>("Provider")!, Field<string>("Action")!,
                Field<string>("Operation")!, Field<string>("Subject")!, Field<string>("Outcome"), Field<int?>("Status"), Field<string>("Failure"),
                Field<bool?>("MayHaveReached"), Field<string>("Connection"), Field<Guid?>("RetryOf"), Field<string>("Origin"), Field<long?>("ElapsedMs")).Send());
        }
        return sends;
    }

    /// <summary>Runs <paramref name="sql"/> as the owner.</summary>
    public Task ExecuteAsync(string sql, CancellationToken ct = default) => ExecuteAsync(Owner, sql, ct);

    /// <summary>A shared start's database dropped, its server left to the run; a fixture's own container stopped.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }
        if (_claim is not null)
        {
            await _claim.DisposeAsync(App, Jobs, Drain).ConfigureAwait(false);
        }
        else
        {
            await _server.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static Task ExecuteAsync(string connectionString, string sql, CancellationToken ct) => OwnerSetup.ExecuteAsync(connectionString, sql, ct);
}
