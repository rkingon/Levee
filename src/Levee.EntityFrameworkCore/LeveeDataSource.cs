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
[Brief("The app's database (the app's role, the jobs role, a Tool's owner), over verified TLS",
    Shape = "LeveeDataSource.Create(configuration, environment, \"app\") where the app composes, one per login (\"jobs\" for AddLeveeOxbow, \"owner\" in a Tool), from Postgres:Host, Postgres:Database, Postgres:RootCertificate and Postgres:Logins:<login>:Username/Password: SSL Mode=VerifyFull outside Development, never NpgsqlDataSource.Create from a connection string.",
    Index = "`LeveeDataSource.Create(configuration, environment, \"app\")` where the app composes",
    Doc = "docs/postgres.md#TLS to Postgres")]
public static class LeveeDataSource
{
    private const string Section = "Postgres";

    /// <summary>
    /// The data source <paramref name="login"/> connects as: <c>Postgres:Host</c>, <c>Postgres:Port</c> (5432 unset),
    /// <c>Postgres:Database</c>, <c>Postgres:RootCertificate</c> (the CA's path, where the server's certificate doesn't chain to
    /// the OS's trust store) and <c>Postgres:SslMode</c>, shared; <c>Postgres:Logins:&lt;login&gt;:Username</c> and
    /// <c>:Password</c>, the login's own. Outside Development its SSL Mode is VerifyFull, and anything weaker is refused: by a
    /// Host's start, naming every data source at once, and by a Tool here. Every setting missing is named at once.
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
        var host = Read("Host", required: true)?.Trim();
        var database = Read("Database", required: true)?.Trim();
        var username = Read($"Logins:{login}:Username", required: true)?.Trim();
        // A password's own spaces are part of it; it's never written into a message.
        var password = configuration[$"{Section}:Logins:{login}:Password"];
        var root = Read("RootCertificate", required: false)?.Trim();
        var port = 5432;
        if (Read("Port", required: false) is { } portText && !(int.TryParse(portText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is > 0 and < 65536))
        {
            problems.Add(($"{Section}:Port", $"{Section}:Port ({Variable($"{Section}:Port")}): '{portText}' isn't a port, a whole number from 1 to 65535"));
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
            if (beside)
            {
                settings.Enlist = false;
                settings.ApplicationName = PostgresUnitOfWork.Beside(settings.ApplicationName);
            }
            return builder;
        }
        var source = Builder(beside: false).Build();
        // The connection beside an operation's is a pool of its own built the same way: a clone of a connection keeps the
        // data source's client certificate and SSL options callbacks, but not a root certificate callback.
        DatabaseTls.Made[DatabaseTls.Key(source.ConnectionString)] = new MadeDataSource(options.VerifiedElsewhere,
            new Lazy<NpgsqlDataSource>(() => Builder(beside: true).Build()));
        // A Host's start refuses every unverified data source at once; a Tool has no start, so it's refused as it's made.
        if (!development && options.VerifiedElsewhere is null && LeveeRoleAttribute.IsTool(System.Reflection.Assembly.GetEntryAssembly())
            && DatabaseTls.Weakness(source.ConnectionString) is { } weak)
        {
            source.Dispose();
            throw new InvalidOperationException(DataSourceChecks.Unverified.Format($"\n  the {login} login's data source: {weak}"));
        }
        return source;
    }

    private static string Variable(string key) => key.Replace(":", "__", StringComparison.Ordinal);
}

/// <summary>How <see cref="LeveeDataSource.Create"/> builds a data source beyond its settings.</summary>
public sealed class LeveeDataSourceOptions
{
    /// <summary>
    /// What else the data source is built with (a type mapping, <c>EnableDynamicJson</c>, a root certificate callback, a periodic
    /// password provider), after the settings: an SSL Mode it weakens is refused as the settings' would be. Run again for the
    /// pool of its own Levee writes beside an operation from (a billed send's record), so that pool is built the same way.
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
internal sealed record MadeDataSource(string? VerifiedElsewhere, Lazy<NpgsqlDataSource> Beside);

/// <summary>What verified TLS to the database is, for a connection string, and the data sources Levee made.</summary>
internal static class DatabaseTls
{
    /// <summary>By the connection string, without its password, of every data source <see cref="LeveeDataSource.Create"/> made.</summary>
    public static ConcurrentDictionary<string, MadeDataSource> Made { get; } = new(StringComparer.Ordinal);

    public static string Key(string connectionString)
    {
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        settings.Remove("Password");
        settings.Remove("Persist Security Info");
        return settings.ConnectionString;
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
                : $"SSL Mode={settings.SslMode}, which {(settings.SslMode is SslMode.Disable ? "sends everything in the clear" : "encrypts, if the server offers it, but never verifies who answered")}";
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
/// what verifies it instead) named in one refusal, before anything connects.
/// </summary>
internal sealed class TlsAtStart : IStartCheck
{
    public Task<IReadOnlyList<string>> ProblemsAsync(IServiceProvider services, CancellationToken ct)
    {
        // Fail closed: a process with no host environment isn't Development.
        if (services.GetService<IHostEnvironment>()?.IsDevelopment() == true)
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }
        var log = services.GetService<ILoggerFactory>()?.CreateLogger("Levee.EntityFrameworkCore")
            ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        var lines = new List<string>();
        foreach (var held in services.GetServices<HeldConnection>())
        {
            string? connectionString;
            try
            {
                connectionString = held.ConnectionString(services);
            }
            // What it lacks (a setting, a connection string) is the other checks' to name, as they reach it.
            catch (Exception e) when (e is InvalidOperationException or ArgumentException)
            {
                continue;
            }
            if (string.IsNullOrWhiteSpace(connectionString) || DatabaseTls.Weakness(connectionString) is not { } weak)
            {
                continue;
            }
            if (DatabaseTls.Made.TryGetValue(DatabaseTls.Key(connectionString), out var made) && made.VerifiedElsewhere is { } reason)
            {
                DataSourceLog.VerifiedElsewhere(log, held.Name, weak, reason);
                continue;
            }
            lines.Add($"\n  {held.Name}: {weak}");
        }
        return Task.FromResult<IReadOnlyList<string>>(lines.Count == 0 ? [] : [DataSourceChecks.Unverified.Format(string.Concat(lines))]);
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

    public static readonly StartupCheck NoReason = new(Area,
        "The {0} login's data source is VerifiedElsewhere, but says nothing of what verifies it. Fix: name it, "
        + "o.VerifiedElsewhere = \"<YourReason>\" (the proxy beside the process that verifies the server); where nothing does, "
        + "set Postgres:RootCertificate instead and leave VerifiedElsewhere unset.");

    public static readonly StartupCheck OwnerUnverified = new(Area,
        "LeveeOwner.AcrossScopesAsync was handed a transaction whose connection isn't verified TLS ({0}), and LeveeDataSource.Create "
        + "didn't make it, so nothing held it to the environment the Tool runs in. Fix: open the owner's connection from "
        + "LeveeDataSource.Create(builder.Configuration, builder.Environment, \"owner\").");
}
