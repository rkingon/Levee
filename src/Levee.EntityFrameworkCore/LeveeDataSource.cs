using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Levee.EntityFrameworkCore;

/// <summary>
/// A data source for one of the database's logins, from the app's settings: the server, database and root certificate every
/// login shares, under <c>Postgres</c>, and the login's own under <c>Postgres:Logins:&lt;login&gt;</c>. Verified TLS
/// (<c>SSL Mode=VerifyFull</c>) unless the environment is Development.
/// </summary>
[Brief("The app's database logins (the app, the jobs, a Tool's owner), over verified TLS",
    Shape = "LeveeDataSource.Create(configuration, environment, \"app\") where the app composes, one per login (\"jobs\" for AddLeveeOxbow, \"owner\" in a Tool), from Postgres:Host, Database, RootCertificate and Logins:<login>:Username/Password (and :MaxConnections, the process's ceiling for the login, made once and handed to each holder). Never NpgsqlDataSource.Create from a connection string.",
    Index = "`LeveeDataSource.Create(configuration, environment, \"app\")` where the app composes",
    Doc = "docs/postgres.md#TLS to Postgres")]
public static class LeveeDataSource
{
    private const string Section = "Postgres";

    /// <summary>
    /// The settings that say where a login is reached, each the login's own (<c>Postgres:Logins:&lt;login&gt;:Host</c>) over the
    /// server's (<c>Postgres:Host</c>): a pooler in front of the database is reached apart from it. <c>dotnet levee dev</c> reads
    /// them by this rule too, so it never gives its database to a Host whose login is reached elsewhere.
    /// </summary>
    internal static readonly string[] Endpoint = ["Host", "Port"];

    /// <summary>The key of <paramref name="login"/>'s own <paramref name="name"/>, one of <see cref="Endpoint"/>: <c>Postgres:Logins:&lt;login&gt;:Host</c>.</summary>
    internal static string LoginKey(string login, string name) => $"{Section}:Logins:{login}:{name}";

    /// <summary>The key under <c>Postgres</c> that <paramref name="name"/>, one of <see cref="Endpoint"/>, is read from for <paramref name="login"/>.</summary>
    internal static string Reached(IConfiguration configuration, string login, string name) =>
        string.IsNullOrWhiteSpace(configuration[LoginKey(login, name)]) ? name : $"Logins:{login}:{name}";

    /// <summary>
    /// The data source <paramref name="login"/> connects as: <c>Postgres:Host</c>, <c>Postgres:Port</c> (5432 unset),
    /// <c>Postgres:Database</c>, <c>Postgres:RootCertificate</c> (the CA's path, where the server's certificate doesn't chain to
    /// the OS's trust store) and <c>Postgres:SslMode</c>, shared; <c>Postgres:Logins:&lt;login&gt;:Username</c> and
    /// <c>:Password</c>, the login's own. Outside Development its SSL Mode is VerifyFull, and anything weaker is refused: by a
    /// Host's start, naming every data source at once, and by a Tool here. Every setting missing is named at once.
    /// <c>Postgres:Logins:&lt;login&gt;:MaxConnections</c>, where it's set, holds the login's pools to it together, one
    /// connection kept for Levee's writes beside an operation's; a Host refuses to hold two data sources of such a login.
    /// <c>Postgres:Logins:&lt;login&gt;:Host</c> and <c>:Port</c>, where they're set, are where the login is reached instead (a
    /// pooler in front of the database). <c>Postgres:Logins:&lt;login&gt;:PoolMode</c> <c>Transaction</c> says that pooler hands
    /// a backend to another client between transactions: nothing a session holds is held there, so a Host refuses to listen
    /// for signals, hold a lock across transactions or let Oxbow listen on it.
    /// </summary>
    /// <param name="environment">The host's: only Development connects unverified, and is Prefer unless <c>Postgres:SslMode</c> says.</param>
    /// <param name="login">The login's key under <c>Postgres:Logins</c>: <c>app</c>, <c>jobs</c>, <c>owner</c>.</param>
    public static NpgsqlDataSource Create(IConfiguration configuration, IHostEnvironment environment, string login, Action<LeveeDataSourceOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentException.ThrowIfNullOrWhiteSpace(login);
        var options = new LeveeDataSourceOptions();
        configure?.Invoke(options);
        if (options.VerifiedElsewhere is { } reason && string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException(DataSourceChecks.NoReason.Format(login), nameof(configure));
        }

        var problems = new List<(string Key, string Line)>();
        string? Read(string name, bool required)
        {
            var key = $"{Section}:{name}";
            var value = configuration[key];
            if (string.IsNullOrWhiteSpace(value))
            {
                if (required)
                {
                    problems.Add((key, $"{key} ({Variable(key)}): unset"));
                }
                return null;
            }
            return value;
        }
        var host = Read(Reached(configuration, login, "Host"), required: true)?.Trim();
        var database = Read("Database", required: true)?.Trim();
        var username = Read($"Logins:{login}:Username", required: true)?.Trim();
        // A password's own spaces are part of it; it's never written into a message.
        var password = configuration[$"{Section}:Logins:{login}:Password"];
        var root = Read("RootCertificate", required: false)?.Trim();
        var port = 5432;
        var portKey = Reached(configuration, login, "Port");
        if (Read(portKey, required: false) is { } portText && !(int.TryParse(portText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is > 0 and < 65536))
        {
            var key = $"{Section}:{portKey}";
            problems.Add((key, $"{key} ({Variable(key)}): '{portText}' isn't a port, a whole number from 1 to 65535"));
        }
        var transactionPool = false;
        if (Read($"Logins:{login}:PoolMode", required: false) is { } poolMode)
        {
            if (string.Equals(poolMode.Trim(), "Transaction", StringComparison.OrdinalIgnoreCase))
            {
                transactionPool = true;
            }
            else if (!string.Equals(poolMode.Trim(), "Session", StringComparison.OrdinalIgnoreCase))
            {
                var key = $"{Section}:Logins:{login}:PoolMode";
                problems.Add((key, $"{key} ({Variable(key)}): '{poolMode}' isn't a pool mode: Transaction (a pooler hands the backend to another client between transactions) or Session"));
            }
        }
        SslMode? mode = null;
        if (Read("SslMode", required: false) is { } modeText)
        {
            if (Enum.GetNames<SslMode>().FirstOrDefault(n => string.Equals(n, modeText.Trim(), StringComparison.OrdinalIgnoreCase)) is { } name)
            {
                mode = Enum.Parse<SslMode>(name);
            }
            else
            {
                problems.Add(($"{Section}:SslMode", $"{Section}:SslMode ({Variable($"{Section}:SslMode")}): '{modeText}' isn't one of {string.Join(", ", Enum.GetNames<SslMode>())}"));
            }
        }
        int? ceiling = null;
        if (Read($"Logins:{login}:MaxConnections", required: false) is { } ceilingText)
        {
            if (int.TryParse(ceilingText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var most) && most >= 3)
            {
                ceiling = most;
            }
            else
            {
                var key = $"{Section}:Logins:{login}:MaxConnections";
                problems.Add((key, $"{key} ({Variable(key)}): '{ceilingText}' isn't a ceiling, a whole number from 3: one connection kept for Levee's writes beside an operation's, and two for work that holds one while it takes another"));
            }
        }
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(DataSourceChecks.Unset.Format(login, string.Concat(problems.Select(p => "\n  " + p.Line)),
                problems[0].Key, Variable(problems[0].Key)));
        }

        var development = environment.IsDevelopment();
        NpgsqlDataSourceBuilder Builder(bool beside)
        {
            var builder = new NpgsqlDataSourceBuilder();
            var settings = builder.ConnectionStringBuilder;
            settings.Host = host;
            settings.Port = port;
            settings.Database = database;
            settings.Username = username;
            settings.Password = password;
            // Kerberos isn't how an app's roles log in, and asking for it loads libgssapi_krb5, which a chiseled image doesn't have.
            settings.GssEncryptionMode = GssEncryptionMode.Disable;
            settings.RootCertificate = root;
            settings.SslMode = mode ?? (development || DatabaseTls.Socket(host!) ? SslMode.Prefer : SslMode.VerifyFull);
            options.Builder?.Invoke(builder);
            // Npgsql's reset as a connection goes back to its pool (DISCARD ALL) would run on whichever backend the pooler
            // hands it then, outside any transaction: the pooler resets its own backends.
            if (transactionPool)
            {
                settings.NoResetOnClose = true;
            }
            if (beside)
            {
                settings.Enlist = false;
                settings.ApplicationName = PostgresUnitOfWork.Beside(settings.ApplicationName);
            }
            // After the app's callback, so the ceiling holds whatever it set: Npgsql bounds each pool alone, so the login's
            // connections are split between the two, one kept for a write beside an operation that holds its own.
            if (ceiling is { } most)
            {
                settings.MaxPoolSize = beside ? 1 : Math.Min(settings.MaxPoolSize, most - 1);
                settings.MinPoolSize = Math.Min(settings.MinPoolSize, settings.MaxPoolSize);
            }
            return builder;
        }
        // Npgsql bounds a pool, not a login: unpooled, every connection opened is a new one; given a host list, it keeps a
        // pool per host, each to its maximum.
        string? Unheld(NpgsqlConnectionStringBuilder settings, bool beside) => ceiling is null ? null
            : !settings.Pooling ? "Pooling is off, so every connection opened is a new one"
            : settings.Host?.Contains(',', StringComparison.Ordinal) == true ? $"its Host is a list ({settings.Host}), and each host gets a pool of its own"
            : !beside && settings.MaxPoolSize < 2 ? $"its builder sets Maximum Pool Size {settings.MaxPoolSize}, and work that holds one connection while it takes another (a signal listener beside an operation, a consent's turn) needs two"
            : null;
        var made = Builder(beside: false);
        var source = made.Build();
        if (Unheld(new NpgsqlConnectionStringBuilder(source.ConnectionString), beside: false) is { } unheld)
        {
            source.Dispose();
            throw new InvalidOperationException(DataSourceChecks.CeilingUnheld.Format(login, "", ceiling!.Value, unheld));
        }
        if (transactionPool)
        {
            TransactionPools.Add(source, login, NpgsqlRoute.Of);
        }
        var weak = DatabaseTls.Weakness(source.ConnectionString);
        // A Host's start refuses every unverified data source at once; a Tool has no start, so it's refused as it's made.
        if (!development && options.VerifiedElsewhere is null && weak is not null && LeveeRoleAttribute.IsTool(System.Reflection.Assembly.GetEntryAssembly()))
        {
            source.Dispose();
            throw new InvalidOperationException(DataSourceChecks.Unverified.Format($"\n  the {login} login's data source: {weak}"));
        }
        if (development)
        {
            Named(made, source);
        }
        // The connection beside an operation's is a pool of its own built the same way: a clone of a connection keeps the
        // data source's client certificate and SSL options callbacks, but not a root certificate callback. Built later, by the
        // callback again, so it's held to what this one was.
        DatabaseTls.Made.AddOrUpdate(source, new MadeDataSource(options.VerifiedElsewhere, development, login, ceiling, new Lazy<NpgsqlDataSource>(() =>
        {
            var again = Builder(beside: true);
            var beside = again.Build();
            if (Unheld(new NpgsqlConnectionStringBuilder(beside.ConnectionString), beside: true) is { } unheldBeside)
            {
                beside.Dispose();
                throw new InvalidOperationException(DataSourceChecks.CeilingUnheld.Format(login, ", as built again beside an operation,", ceiling!.Value, unheldBeside));
            }
            if (weak is null && DatabaseTls.Weakness(beside.ConnectionString) is { } weaker)
            {
                beside.Dispose();
                throw new InvalidOperationException(DataSourceChecks.Unverified.Format($"\n  the {login} login's data source, as built again beside an operation: {weaker}"));
            }
            if (transactionPool)
            {
                TransactionPools.Add(beside, login, NpgsqlRoute.Of);
            }
            if (development)
            {
                Named(again, beside);
            }
            return beside;
        })));
        return source;
    }

    private static string Variable(string key) => key.Replace(":", "__", StringComparison.Ordinal);

    // The name Npgsql tags each command's span with, and the login it signs in as after the app's callback: what a dev trace
    // names each statement's role by, in Development alone, and only once the data source is held to its checks. Unnamed, it's
    // the settings as built without the password; for a host list, each host's pool is named by its own, its host and port
    // split off as Npgsql splits them.
    private static void Named(NpgsqlDataSourceBuilder builder, NpgsqlDataSource built)
    {
        var settings = new NpgsqlConnectionStringBuilder(built.ConnectionString) { Password = null };
        var login = settings.Username;
        if (builder.Name is { } name)
        {
            DevStatements.Named(name, login);
            return;
        }
        DevStatements.Named(settings.ToString(), login);
        if (settings.Host is { } hosts && hosts.Contains(',', StringComparison.Ordinal))
        {
            foreach (var each in hosts.Split(',', StringSplitOptions.TrimEntries))
            {
                var pool = new NpgsqlConnectionStringBuilder(settings.ConnectionString);
                if (NpgsqlRoute.Split(each) is ({ } host, { } port))
                {
                    (pool.Host, pool.Port) = (host, port);
                }
                else
                {
                    pool.Host = each;
                }
                DevStatements.Named(pool.ToString(), login);
            }
        }
    }
}

/// <summary>How <see cref="LeveeDataSource.Create"/> builds a data source beyond its settings.</summary>
public sealed class LeveeDataSourceOptions
{
    /// <summary>
    /// What else the data source is built with (a type mapping, <c>EnableDynamicJson</c>, a root certificate callback, a periodic
    /// password provider), after the settings: an SSL Mode it weakens is refused as the settings' would be. Run again for the
    /// pool of its own Levee writes beside an operation from (a billed send's record), so that pool is built the same way. A
    /// callback that verifies the server itself (an SSL options callback's validation, its target host) is the app's to get
    /// right: Levee judges the mode, not the code.
    /// </summary>
    public Action<NpgsqlDataSourceBuilder>? Builder { get; set; }

    /// <summary>
    /// Why this data source isn't verified TLS and needn't be: what verifies the server instead (a proxy beside the process,
    /// Cloud SQL's Auth Proxy). Set, a Host's start lets it connect unverified outside Development, and says so, with this
    /// reason, every time it starts. Never set to quiet the refusal: set <c>Postgres:RootCertificate</c> instead.
    /// </summary>
    public string? VerifiedElsewhere { get; set; }
}

/// <summary>
/// A data source <see cref="LeveeDataSource.Create"/> made: why it may connect unverified if it may, and its twin for
/// connections beside an operation's, made as it's first needed and kept for the process.
/// </summary>
/// <param name="Development">Whether it was made where the environment is Development, which lets it connect unverified.</param>
/// <param name="Ceiling">The login's <c>Postgres:Logins:&lt;login&gt;:MaxConnections</c>, its two pools' together; null where unset.</param>
internal sealed record MadeDataSource(string? VerifiedElsewhere, bool Development, string Login, int? Ceiling, Lazy<NpgsqlDataSource> Beside);

/// <summary>What verified TLS to the database is, for a connection string, and the data sources Levee made.</summary>
internal static class DatabaseTls
{
    /// <summary>Each data source <see cref="LeveeDataSource.Create"/> made, for as long as it's held: by the instance, never its settings.</summary>
    public static System.Runtime.CompilerServices.ConditionalWeakTable<System.Data.Common.DbDataSource, MadeDataSource> Made { get; } = new();

    /// <summary>
    /// The data source <see cref="LeveeDataSource.Create"/> made that made the context's connection, as it is now (its
    /// provider's, or one <c>SetDbConnection</c> put in its place); null where none did. With that connection string.
    /// </summary>
    public static HeldDatabase Of(DbContext db) => Of(db.Database.GetDbConnection());

    /// <summary>The data source <see cref="LeveeDataSource.Create"/> made that made <paramref name="connection"/>; null where none did.</summary>
    public static HeldDatabase Of(System.Data.Common.DbConnection connection) =>
        // By the instance that made it: two data sources of identical settings are two pools, each its own TLS judgment and ceiling.
        new(connection is NpgsqlConnection npgsql && MadeBy(npgsql) is { } source && Made.TryGetValue(source, out _) ? source : null,
            connection.ConnectionString);

    /// <summary>The data source that made <paramref name="connection"/>: one of Npgsql's own where it was made from a connection string.</summary>
    public static NpgsqlDataSource? MadeBy(NpgsqlConnection connection) => DataSource(connection);

    // Npgsql keeps the data source a connection came from, set as it's made, and says so nowhere public.
    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = "_dataSource")]
    private static extern ref NpgsqlDataSource? DataSource(NpgsqlConnection connection);

    /// <summary>
    /// Why <paramref name="held"/> may not connect here, or null: verified TLS, a socket, or a data source Levee made that says
    /// what verifies it instead (its reason, in <paramref name="elsewhere"/>).
    /// </summary>
    public static string? Problem(HeldDatabase held, out string? elsewhere)
    {
        elsewhere = null;
        if (Weakness(held.ConnectionString) is not { } weak)
        {
            return null;
        }
        if (held.Source is { } source && Made.TryGetValue(source, out var made) && made.VerifiedElsewhere is { } reason)
        {
            elsewhere = reason;
            return null;
        }
        return weak;
    }

    /// <summary>
    /// Why the owner's <paramref name="connection"/> may not work across scopes, or null: verified TLS, a socket, or made by a data
    /// source <see cref="LeveeDataSource.Create"/> let connect unverified as it made it (in Development, or verified elsewhere).
    /// The owner's needs no Host's start: its maker's own judgment is the one that held it.
    /// </summary>
    public static string? OwnerProblem(System.Data.Common.DbConnection connection)
    {
        if (Weakness(connection.ConnectionString) is not { } weak)
        {
            return null;
        }
        var held = Of(connection);
        if (held.Source is not { } source || !Made.TryGetValue(source, out var made))
        {
            return DataSourceChecks.OwnerUnverified.Format(weak, "no data source LeveeDataSource.Create made opened it", DataSourceChecks.OwnerUnmade);
        }
        return made.Development || made.VerifiedElsewhere is not null ? null
            : DataSourceChecks.OwnerUnverified.Format(weak, $"the {made.Login} login's data source that opened it was made outside Development and isn't VerifiedElsewhere",
                DataSourceChecks.OwnerUnjustified);
    }

    /// <summary>A Unix-domain socket's path (or an abstract one's): no network, so nothing for TLS to verify.</summary>
    public static bool Socket(string host) => host.Split(',').All(h => h.TrimStart().StartsWith('/') || h.TrimStart().StartsWith('@'));

    /// <summary>Why <paramref name="connectionString"/> isn't verified TLS, or null where it is (or reaches a socket).</summary>
    public static string? Weakness(string connectionString)
    {
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(settings.Host) || Socket(settings.Host))
        {
            return null;
        }
        if (settings.SslMode != SslMode.VerifyFull)
        {
            return settings.SslMode == SslMode.VerifyCA
                ? "SSL Mode=VerifyCA, which takes any certificate its CA signed (RDS's bundle signs every instance in the region), never checking it's this server's"
                : $"SSL Mode={settings.SslMode}, which {settings.SslMode switch
                {
                    SslMode.Disable => "sends everything in the clear",
                    SslMode.Require => "encrypts, refusing a server that doesn't, but never verifies who answered",
                    _ => "encrypts if the server offers it, and never verifies who answered",
                }}";
        }
        return Unreadable(settings.RootCertificate);
    }

    /// <summary>Why a Root Certificate named can't be read, or null.</summary>
    public static string? Unreadable(string? rootCertificate)
    {
        if (string.IsNullOrWhiteSpace(rootCertificate))
        {
            return null;
        }
        try
        {
            using var file = File.OpenRead(rootCertificate);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $"its Root Certificate {rootCertificate} can't be read ({e.Message})";
        }
    }
}

/// <summary>
/// Every data source Levee is handed, as a Host starts outside Development: each one that isn't verified TLS (and doesn't say
/// what verifies it instead) named in one refusal. It gates the start's other checks, which connect.
/// </summary>
internal sealed class TlsAtStart : ILeveeStartCheck
{
    public bool Gates => true;

    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var tls = services.GetRequiredService<TlsChecked>();
        if (tls.Relaxed)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }
        var lines = new List<string>();
        foreach (var held in services.GetServices<HeldConnection>())
        {
            HeldDatabase? database;
            try
            {
                database = held.Resolve(services);
            }
            // What it lacks (a setting, a connection string) is the other checks' to name, as they reach it.
            catch (Exception e) when (e is InvalidOperationException or ArgumentException)
            {
                continue;
            }
            if (database is not null && tls.Problem(held.Name, database) is { } weak)
            {
                lines.Add($"\n  {held.Name}: {weak}");
            }
        }
        return Task.FromResult<IReadOnlyList<string>>(lines.Count == 0 ? [] : [DataSourceChecks.Unverified.Format(string.Concat(lines))]);
    }
}

/// <summary>
/// Each login whose connections a ceiling holds (<c>Postgres:Logins:&lt;login&gt;:MaxConnections</c>), as a Host starts: Npgsql
/// bounds each data source's pools alone, so the ceiling holds the process only where the Host holds one data source of the
/// login's, every holder handed it. More than one is refused, naming each login's holders at once.
/// </summary>
internal sealed class CeilingAtStart : ILeveeStartCheck
{
    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        var ceilings = services.GetRequiredService<CeilingChecked>();
        var held = new List<(string Name, NpgsqlDataSource Source, MadeDataSource Made)>();
        foreach (var connection in services.GetServices<HeldConnection>())
        {
            HeldDatabase? database;
            try
            {
                database = connection.Resolve(services);
            }
            // What it lacks is the other checks' to name, as they reach it.
            catch (Exception e) when (e is InvalidOperationException or ArgumentException)
            {
                continue;
            }
            // One of the login's made without a ceiling (another configuration's) counts too, so none is left out.
            if (database?.Source is NpgsqlDataSource source && DatabaseTls.Made.TryGetValue(source, out var made))
            {
                held.Add((connection.Name, source, made));
                ceilings.Hold(source, made);
            }
        }
        var split = held
            .GroupBy(h => h.Made.Login, StringComparer.OrdinalIgnoreCase)
            .Where(login => login.Any(h => h.Made.Ceiling is not null) && login.Select(h => h.Source).Distinct().Count() > 1)
            .OrderBy(login => login.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var login in split)
        {
            ceilings.Refused(login.Key);
        }
        IReadOnlyList<string> problems = [.. split.Select(login => DataSourceChecks.CeilingSplit.Format(login.Key, login.Max(h => h.Made.Ceiling)!.Value,
            string.Join(", ", login.Select(h => h.Name)), login.Select(h => h.Source).Distinct().Count()))];
        return Task.FromResult(problems);
    }
}

/// <summary>
/// The one data source of each login a ceiling holds, as the Host's start found it or its first operation did: an operation
/// whose context is given another of the login's (a data source chosen per call) is refused before it connects, as the start
/// refuses two.
/// </summary>
internal sealed class CeilingChecked
{
    // A login is a configuration key, whose case its settings ignore.
    private readonly ConcurrentDictionary<string, (NpgsqlDataSource Source, int? Ceiling)> _held = new(StringComparer.OrdinalIgnoreCase);

    // A login the start already refused, naming each holder: a later check reaching one of them would refuse it again, naming fewer.
    private readonly ConcurrentDictionary<string, byte> _refused = new(StringComparer.OrdinalIgnoreCase);

    public void Hold(NpgsqlDataSource source, MadeDataSource made) => _held.TryAdd(made.Login, (source, made.Ceiling));

    public void Refused(string login) => _refused.TryAdd(login, 0);

    /// <summary>Refuses <paramref name="db"/>'s data source where another of its login's is held and either has a ceiling.</summary>
    public void Verify(DbContext db) => Verify(DatabaseTls.Of(db).Source, $"{db.GetType().Name}'s, chosen per call");

    public void Verify(System.Data.Common.DbDataSource? chosen, string name)
    {
        if (chosen is NpgsqlDataSource source && DatabaseTls.Made.TryGetValue(source, out var made) && !_refused.ContainsKey(made.Login)
            && _held.GetOrAdd(made.Login, (source, made.Ceiling)) is var held && held.Source != source && (held.Ceiling ?? made.Ceiling) is { } ceiling)
        {
            throw new InvalidOperationException(DataSourceChecks.CeilingSplit.Format(made.Login, ceiling, $"{name}, and the one held before it", 2));
        }
    }
}

/// <summary>
/// A separate context's connection, which opens outside an operation's unit of work, judged and held as an operation's is
/// before it opens: its data source chosen as each scope configures it, or put in place by <c>SetDbConnection</c>.
/// </summary>
internal sealed class CeilingOpening : Microsoft.EntityFrameworkCore.Diagnostics.DbConnectionInterceptor
{
    public static CeilingOpening Instance { get; } = new();

    public override Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult ConnectionOpening(System.Data.Common.DbConnection connection,
        Microsoft.EntityFrameworkCore.Diagnostics.ConnectionEventData eventData, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult result)
    {
        Verify(eventData.Context, connection);
        return result;
    }

    public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult> ConnectionOpeningAsync(System.Data.Common.DbConnection connection,
        Microsoft.EntityFrameworkCore.Diagnostics.ConnectionEventData eventData, Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        Verify(eventData.Context, connection);
        return ValueTask.FromResult(result);
    }

    // The connection opening, which needn't be the context's own: EF's database creator opens an admin clone beside it.
    private static void Verify(DbContext? db, System.Data.Common.DbConnection connection)
    {
        if (db is not null && Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptions>(db)
            .FindExtension<Microsoft.EntityFrameworkCore.Infrastructure.CoreOptionsExtension>()?.ApplicationServiceProvider is { } services)
        {
            var opening = DatabaseTls.Of(connection);
            services.GetService<TlsChecked>()?.Verify(opening, db.GetType().Name);
            services.GetService<CeilingChecked>()?.Verify(opening.Source, $"{db.GetType().Name}'s, chosen per call");
        }
    }
}

/// <summary>
/// Whether this process connects unverified (Development, or no host environment at all: fail closed), and each data source
/// already judged, so one a later scope chooses (a connection chosen per call) is held before its first operation connects.
/// </summary>
internal sealed class TlsChecked(IHostEnvironment? environment, ILoggerFactory? logs)
{
    private readonly ILogger _log = logs?.CreateLogger("Levee.EntityFrameworkCore") ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, object> _passed = new();

    private readonly ConcurrentDictionary<string, byte> _passedStrings = new(StringComparer.Ordinal);

    public bool Relaxed { get; } = environment?.IsDevelopment() == true;

    /// <summary>Why <paramref name="database"/> may not connect, or null; a verified-elsewhere one said, once per data source.</summary>
    public string? Problem(string name, HeldDatabase database)
    {
        if (Relaxed || (database.Source is { } passed ? _passed.TryGetValue(passed, out _) : _passedStrings.ContainsKey(database.ConnectionString)))
        {
            return null;
        }
        if (DatabaseTls.Problem(database, out var elsewhere) is { } weak)
        {
            return weak;
        }
        if (elsewhere is not null)
        {
            DataSourceLog.VerifiedElsewhere(_log, name, DatabaseTls.Weakness(database.ConnectionString)!, elsewhere);
        }
        if (database.Source is { } source)
        {
            _passed.TryAdd(source, source);
        }
        else
        {
            _passedStrings.TryAdd(database.ConnectionString, 0);
        }
        return null;
    }

    /// <summary>Refuses a context whose connection isn't verified TLS, before it connects.</summary>
    public void Verify(DbContext db) => Verify(db, $"{db.GetType().Name}, the app's role");

    public void Verify(DbContext db, string name) => Verify(DatabaseTls.Of(db), name);

    public void Verify(HeldDatabase database, string name)
    {
        if (!Relaxed && Problem(name, database) is { } weak)
        {
            throw new InvalidOperationException(DataSourceChecks.Unverified.Format($"\n  {name}: {weak}"));
        }
    }
}

internal static partial class DataSourceLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, EventName = "VerifiedElsewhere",
        Message = "{DataSource} connects to the database without verified TLS ({Weakness}): it's verified elsewhere, its data source says: {Reason}")]
    public static partial void VerifiedElsewhere(ILogger logger, string dataSource, string weakness, string reason);
}

internal static class DataSourceChecks
{
    private const string Area = "Postgres TLS";

    public static readonly StartupCheck Unverified = new(Area,
        "Outside Development every connection to the database is verified TLS, and these aren't, so whoever answers at the "
        + "database's address is taken for it:{0}\nEach is refused before anything connects. Fix: build each with LeveeDataSource.Create(configuration, environment, \"<YourLogin>\"), "
        + "whose SSL Mode is VerifyFull, and set Postgres:RootCertificate (Postgres__RootCertificate) to the CA's path where the "
        + "server's certificate doesn't chain to the OS's trust store (RDS: the global bundle, global-bundle.pem). Where something "
        + "else verifies the server (a proxy beside the process), the data source says so, with why: "
        + "LeveeDataSource.Create(configuration, environment, \"<YourLogin>\", o => o.VerifiedElsewhere = \"<YourReason>\").");

    public static readonly StartupCheck Unset = new(Area,
        "The database's settings for the login {0} aren't what LeveeDataSource.Create needs:{1}\nEach is read by its key, or by "
        + "the environment variable after it ({3} for {2}). Fix: set each; Postgres:Logins:{0}:Password in the environment or the "
        + "secret store the configuration reads (Secrets Manager, Key Vault), never in a committed appsettings file. In Development, "
        + "dotnet levee dev sets them all for the Hosts and the Tool it runs.");

    public static readonly StartupCheck CeilingSplit = new("Postgres connections",
        "Postgres:Logins:{0}:MaxConnections holds the {0} login to {1} connections in this process, but {3} data sources of the login's "
        + "are held here, each made by LeveeDataSource.Create with pools of its own ({2}), and no pool holds another's to it. "
        + "Fix: make the login's data source once and hand that one to each: var <yourDataSource> = LeveeDataSource.Create(configuration, "
        + "environment, \"{0}\"); then _ => <yourDataSource> wherever one is asked for (o.DataSource = _ => <yourDataSource> for each drain).");

    public static readonly StartupCheck CeilingUnheld = new("Postgres connections",
        "The {0} login's data source{1} can't be held to Postgres:Logins:{0}:MaxConnections ({2}): {3}. Fix: where a login has a "
        + "ceiling, leave Pooling on, the operations' pool at two or more, and Postgres:Host one host; to bound each pool of a host list instead, leave MaxConnections unset "
        + "and set the pools' size in the data source's builder: LeveeDataSource.Create(configuration, environment, \"{0}\", "
        + "o => o.Builder = b => b.ConnectionStringBuilder.MaxPoolSize = <YourPoolSize>).");

    public static readonly StartupCheck NoReason = new(Area,
        "The {0} login's data source is VerifiedElsewhere, but says nothing of what verifies it. Fix: name it, "
        + "o.VerifiedElsewhere = \"<YourReason>\" (the proxy beside the process that verifies the server); where nothing does, "
        + "set Postgres:RootCertificate instead and leave VerifiedElsewhere unset.");

    public static readonly StartupCheck OwnerUnverified = new(Area,
        "LeveeOwner.AcrossScopesAsync was handed a transaction whose connection isn't verified TLS ({0}), and {1}, so nothing held "
        + "it to the environment the Tool runs in. Fix: {2}.");

    public const string OwnerUnmade = "open the owner's connection from LeveeDataSource.Create(builder.Configuration, builder.Environment, \"owner\")";

    public const string OwnerUnjustified = "outside Development, leave Postgres:SslMode unset (or VerifyFull), with Postgres:RootCertificate where the "
        + "server's certificate doesn't chain to the OS's trust store; where a proxy beside the process verifies the server, say so on the "
        + "owner's data source, o.VerifiedElsewhere = \"<YourReason>\"";
}
