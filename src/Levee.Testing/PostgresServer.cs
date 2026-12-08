using Npgsql;
using Testcontainers.PostgreSql;

namespace Levee.Testing;

/// <summary>A Postgres container serving verified TLS: a fixture's own, or one of the run's shared servers.</summary>
internal sealed class PostgresServer : IAsyncDisposable
{
    private readonly PostgreSqlContainer _container;

    private PostgresServer(PostgreSqlContainer container, PostgresTls tls)
    {
        _container = container;
        Tls = tls;
    }

    public PostgresTls Tls { get; }

    /// <summary>The owner's connection string to the database the container was started with.</summary>
    public string Owner => Tls.Verified(_container.GetConnectionString());

    public static async Task<PostgresServer> StartAsync(string image, string database, CancellationToken ct)
    {
        var tls = PostgresTls.Make();
        var container = tls.Serve(new PostgreSqlBuilder(image).WithDatabase(database)).Build();
        try
        {
            await container.StartAsync(ct).ConfigureAwait(false);
            var server = new PostgresServer(container, tls);
            await server.HoldsLeveeAsync(image, ct).ConfigureAwait(false);
            return server;
        }
        catch
        {
            await container.DisposeAsync().ConfigureAwait(false);
            tls.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Refuses a server older than Levee's schema runs on, before that schema fails on a function it lacks: the image may be
    /// the app's, named for development.
    /// </summary>
    private async Task HoldsLeveeAsync(string image, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(Owner) { Pooling = false, Enlist = false }.ConnectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var read = new NpgsqlCommand("select current_setting('server_version_num')::int, current_setting('server_version')", connection);
        await using var rows = await read.ExecuteReaderAsync(ct).ConfigureAwait(false);
        await rows.ReadAsync(ct).ConfigureAwait(false);
        if (rows.GetInt32(0) < MinimumVersion)
        {
            var named = AppContext.GetData(DevPostgresImage.Switch) is string configured && DevPostgresImage.Of(configured) == image
                ? $"<{DevPostgresImage.Property}> in the app's Directory.Build.props, which dotnet levee dev runs too"
                : "the fixture's LeveePostgresOptions.Image";
            throw new InvalidOperationException(TestingChecks.PostgresTooOld.Format(image, rows.GetString(1), named));
        }
    }

    /// <summary>Postgres 16: Levee's schema calls <c>pg_input_is_valid</c>.</summary>
    private const int MinimumVersion = 160000;

    public async ValueTask DisposeAsync()
    {
        await _container.DisposeAsync().ConfigureAwait(false);
        Tls.Dispose();
    }
}

/// <summary>
/// The run's shared servers, by image. Roles are the server's, and an owner's setup writes them (Levee's own, and whatever
/// an app's migrations make), which two setups at once on one server would collide on; Levee's grants also revoke what a
/// role holds on each of the server's databases, by name, which a database dropped meanwhile would fail. So a server takes
/// one setup or drop at a time, and a start that finds none free starts another. A server stays up for the run, since a
/// collection's class fixtures start one after another and a server stopped with the last of them would start again for
/// the next.
/// </summary>
internal static class SharedServers
{
    private static readonly Lock Gate = new();

    private static readonly List<Entry> Servers = [];

    private static int _named;

    static SharedServers() => AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();

    /// <summary>
    /// A database of its own on a free server of <paramref name="image"/>'s, which takes no other setup or drop until the
    /// claim is <see cref="Claim.Set"/> or <see cref="Claim.FailedAsync"/>.
    /// </summary>
    public static async Task<Claim> ClaimAsync(string image, CancellationToken ct)
    {
        Entry? entry = null;
        lock (Gate)
        {
            foreach (var server in Servers)
            {
                if (server.Image == image && server is { Retired: false, Server: not null } && server.Turn.Wait(0, ct))
                {
                    entry = server;
                    break;
                }
            }
            if (entry is null)
            {
                entry = new Entry(image);
                entry.Turn.Wait(0, ct);
                Servers.Add(entry);
            }
        }
        if (entry.Server is null)
        {
            try
            {
                entry.Server = await PostgresServer.StartAsync(image, "postgres", ct).ConfigureAwait(false);
            }
            catch
            {
                lock (Gate)
                {
                    Servers.Remove(entry);
                }
                throw;
            }
        }
        string name;
        try
        {
            name = await CreateAsync(entry.Server, ct).ConfigureAwait(false);
        }
        catch
        {
            // Whether it was made isn't known, so nothing's dropped: the server goes at the run's end.
            Retire(entry);
            throw;
        }
        return new Claim(entry, name);
    }

    /// <summary>
    /// A database under a name never used before in this process, so neither a pool nor anything Levee keeps by connection
    /// string mistakes one start's database for another's; one someone else made under it is left alone.
    /// </summary>
    private static async Task<string> CreateAsync(PostgresServer server, CancellationToken ct)
    {
        while (true)
        {
            var name = $"levee_{Interlocked.Increment(ref _named)}";
            try
            {
                await AdminAsync(server, $"create database {name}", ct).ConfigureAwait(false);
                return name;
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.DuplicateDatabase)
            {
            }
        }
    }

    /// <summary>The server takes no more starts, and its turn is released: the starts already on it finish there.</summary>
    private static void Retire(Entry entry)
    {
        lock (Gate)
        {
            entry.Retired = true;
        }
        entry.Turn.Release();
    }

    private static Task AdminAsync(PostgresServer server, string sql, CancellationToken ct) =>
        // Unpooled, so no idle session is left behind, and never enlisted in a caller's TransactionScope: neither create nor
        // drop database runs in a transaction block.
        OwnerSetup.ExecuteAsync(new NpgsqlConnectionStringBuilder(server.Owner) { Pooling = false, Enlist = false }.ConnectionString, sql, ct);

    private static void Stop()
    {
        PostgresServer[] servers;
        lock (Gate)
        {
            servers = [.. Servers.Select(s => s.Server).OfType<PostgresServer>()];
            Servers.Clear();
        }
        // Ryuk reaps them where it runs; this is for where it doesn't, bounded so a stuck Docker doesn't hold the exit, and
        // never thrown, so a Docker gone first doesn't fail a run that passed.
        try
        {
            Task.WhenAll(servers.Select(s => s.DisposeAsync().AsTask())).Wait(TimeSpan.FromSeconds(30));
        }
        catch (AggregateException)
        {
        }
    }

    internal sealed class Entry(string image)
    {
        public string Image { get; } = image;

        public PostgresServer? Server { get; set; }

        /// <summary>Held by the one setup or drop the server is running.</summary>
        public SemaphoreSlim Turn { get; } = new(1, 1);

        /// <summary>A setup failed on it, and may have left the server's roles half made: it takes no more.</summary>
        public bool Retired { get; set; }
    }

    internal sealed class Claim
    {
        private readonly Entry _entry;

        private readonly string _database;

        private int _dropped;

        internal Claim(Entry entry, string database)
        {
            _entry = entry;
            _database = database;
            Owner = new NpgsqlConnectionStringBuilder(Server.Owner) { Database = database }.ConnectionString;
        }

        public PostgresServer Server => _entry.Server!;

        /// <summary>The owner's connection string to this claim's database.</summary>
        public string Owner { get; }

        /// <summary>The database is set up: the server takes the next setup.</summary>
        public void Set() => _entry.Turn.Release();

        /// <summary>Its setup failed: the database dropped if it can be, and the server retired.</summary>
        public async Task FailedAsync()
        {
            try
            {
                await DropAsync([]).ConfigureAwait(false);
            }
            catch (NpgsqlException)
            {
                // The setup's own failure is the one to see.
            }
            Retire(_entry);
        }

        /// <summary>The database dropped, whoever's still connected; once, so a second disposal never reaches another's.</summary>
        public async Task DisposeAsync(params string?[] logins)
        {
            if (Interlocked.Exchange(ref _dropped, 1) == 1)
            {
                return;
            }
            await _entry.Turn.WaitAsync().ConfigureAwait(false);
            try
            {
                await DropAsync(logins).ConfigureAwait(false);
            }
            catch
            {
                // What holds it (a prepared transaction) may hold a role the next setup would wait on.
                Retire(_entry);
                throw;
            }
            _entry.Turn.Release();
        }

        private async Task DropAsync(string?[] logins)
        {
            foreach (var login in logins.Prepend(Owner).OfType<string>())
            {
                using var connection = new NpgsqlConnection(login);
                NpgsqlConnection.ClearPool(connection);
            }
            await AdminAsync(Server, $"drop database if exists {_database} with (force)", CancellationToken.None).ConfigureAwait(false);
        }
    }
}
