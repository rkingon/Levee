using System.Security.Authentication;
using Microsoft.Extensions.DependencyInjection;

namespace Levee;

/// <summary>
/// A connection to the database Levee is handed, held to verified TLS as a Host starts: the app's context, a separate
/// context, Oxbow's, a drain. Registered by the package that's handed it; the unit of work's package checks them all.
/// </summary>
/// <param name="Identity">What it's registered once by: the context's type, never its name, which another namespace may share.</param>
/// <param name="Name">How the refusal names it.</param>
/// <param name="Resolve">Its data source, where it has one (what an exemption is held by), and its connection string, as the process resolves them.</param>
internal sealed record HeldConnection(object Identity, string Name, Func<IServiceProvider, HeldDatabase?> Resolve)
{
    public static IServiceCollection Add(IServiceCollection services, HeldConnection connection)
    {
        if (!services.Any(d => d.ImplementationInstance is HeldConnection held && held.Identity.Equals(connection.Identity)))
        {
            services.AddSingleton(connection);
        }
        return services;
    }
}

/// <summary>
/// Where a connection goes, as one pooler tells its pools apart: the address (a host's case is the DNS's to ignore), the
/// port, the database and the user, each as the provider reads its connection string, its defaults filled in.
/// </summary>
internal sealed record DatabaseRoute(string Host, int Port, string Database, string Username);

/// <param name="Source">The data source its connections come from; for a context, only one Levee made, null otherwise.</param>
/// <param name="ConnectionString">What it connects with, without its password.</param>
internal sealed record HeldDatabase(System.Data.Common.DbDataSource? Source, string ConnectionString);

/// <summary>
/// The data sources whose login's settings declare a pooler in transaction mode (<c>Postgres:Logins:&lt;login&gt;:PoolMode</c>):
/// each transaction may run on another backend, so nothing a session holds (a LISTEN, a session advisory lock) is held on
/// one. Kept by the instance, as Levee made it, with its route (the pooler's address, the database and the user, which a
/// pooler may each give a pool mode of their own); a pooler nothing in the Host declared can't be told from Postgres.
/// </summary>
internal static class TransactionPools
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<System.Data.Common.DbDataSource, Pool> Pooled = new();

    // RoutesOf: how the provider that declared the pool reads a connection string's routes, so Levee's core reads none.
    private sealed record Pool(string Login, IReadOnlyList<DatabaseRoute> Routes, Func<string, IReadOnlyList<DatabaseRoute>> RoutesOf);

    /// <summary>
    /// <paramref name="source"/>, <paramref name="login"/>'s, as a declared transaction pool; <paramref name="routesOf"/> the
    /// routes a connection string of its provider may take (one for each host it lists), its aliases and defaults as it reads
    /// them, none where it can't be read.
    /// </summary>
    public static void Add(System.Data.Common.DbDataSource source, string login, Func<string, IReadOnlyList<DatabaseRoute>> routesOf)
    {
        Pooled.AddOrUpdate(source, new Pool(login, routesOf(source.ConnectionString), routesOf));
    }

    /// <summary>Whether <paramref name="source"/> is a declared transaction pool, and the login that declared it.</summary>
    public static bool Holds(System.Data.Common.DbDataSource? source, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? login)
    {
        login = null;
        if (source is not null && Pooled.TryGetValue(source, out var pool))
        {
            login = pool.Login;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Whether <paramref name="source"/> is a declared transaction pool, or takes the route of one this Host holds (a
    /// <see cref="HeldConnection"/>), and the login that declared it. Only the Host's own: another's, in the same process
    /// (a test's), is no route of this one's.
    /// </summary>
    public static bool Holds(System.Data.Common.DbDataSource? source, IServiceProvider services, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? login) =>
        Holds(source is null ? null : new HeldDatabase(source, source.ConnectionString), services, out login);

    /// <summary>
    /// Whether <paramref name="held"/> is a declared transaction pool or takes the route of one this Host holds, as
    /// <see cref="Holds(System.Data.Common.DbDataSource?, IServiceProvider, out string?)"/> judges a data source: a context's
    /// connection by its connection string where no data source Levee made made it.
    /// </summary>
    public static bool Holds(HeldDatabase? held, IServiceProvider services, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? login)
    {
        if (Holds(held?.Source, out login))
        {
            return true;
        }
        if (held is null)
        {
            return false;
        }
        foreach (var connection in services.GetServices<HeldConnection>())
        {
            System.Data.Common.DbDataSource? other;
            try
            {
                other = connection.Resolve(services)?.Source;
            }
            // What it lacks is the other checks' to name, as they reach it.
            catch (Exception e) when (e is InvalidOperationException or ArgumentException)
            {
                continue;
            }
            // Any route the connection may take that the pool takes: a host list's connection may be handed any of its hosts.
            if (other is not null && other != held.Source && Pooled.TryGetValue(other, out var pool) && pool.RoutesOf(held.ConnectionString).Intersect(pool.Routes).Any())
            {
                login = pool.Login;
                return true;
            }
        }
        return false;
    }
}

internal static class DatabaseTlsChecks
{
    private const string Area = "Postgres TLS";

    public static readonly StartupCheck Untrusted = new(Area,
        "{0} couldn't verify the database server's certificate against {1}, so the Host doesn't start: {2} Fix: set "
        + "Postgres:RootCertificate (Postgres__RootCertificate) to the path of the CA that signed the server's certificate (RDS: the "
        + "global bundle, global-bundle.pem), or add that CA to the image's trust store.");

    /// <summary>The TLS handshake's own refusal, wherever Npgsql or EF wrapped it.</summary>
    public static AuthenticationException? Handshake(Exception? e) => e switch
    {
        null => null,
        AuthenticationException refused => refused,
        _ => Handshake(e.InnerException),
    };

    /// <summary>What the server's certificate was verified against, as a refusal says it.</summary>
    public static string Against(string? rootCertificate) =>
        string.IsNullOrWhiteSpace(rootCertificate) ? "the OS's trust store (no Root Certificate is named)" : $"the Root Certificate {rootCertificate}";
}
