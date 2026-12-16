using System.Reflection;
using Levee.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A connection taking a held transaction pool's route, read as Npgsql reads both: its keys' aliases, a host's own port, its
/// default port, the database named for the user where none is, and a socket's path as it's written. No database is reached.
/// </summary>
public sealed class TransactionPoolRouteTests
{
    [Theory]
    [InlineData("Host=db.internal;Username=app;Database=app", "Host=db.internal;Username=app;Database=app", true)]
    [InlineData("Host=db.internal;Username=app;Database=app", "Server=DB.internal;User ID=app;Database=app", true)]
    [InlineData("Host=db.internal;Username=app;Database=app", "Host=db.internal;Port=5432;User Name=app", true)]
    [InlineData("Host=db.internal;Username=app;Database=app", "Host=db.internal;Username=app;Database=other", false)]
    [InlineData("Host=db.internal;Username=app;Database=app", "Host=db.internal;Port=6432;Username=app;Database=app", false)]
    [InlineData("Host=db.internal;Username=app;Database=app", "Server=db.internal;User ID=jobs;Database=app", false)]
    [InlineData("Host=db.internal;Username=app;Database=app", "Host=elsewhere.internal;Username=app;Database=app", false)]
    [InlineData("Host=db.internal;Port=6432;Username=app;Database=app", "Host=DB.internal:6432;Username=app;Database=app", true)]
    [InlineData("Host=db.internal:6432;Username=app;Database=app", "Host=db.internal;Port=6432;Username=app;Database=app", true)]
    [InlineData("Host=db.internal:6432;Username=app;Database=app", "Host=db.internal;Username=app;Database=app", false)]
    [InlineData("Host=/Var/Run/Pooler;Username=app;Database=app", "Host=/Var/Run/Pooler;Username=app;Database=app", true)]
    [InlineData("Host=/Var/Run/Pooler;Username=app;Database=app", "Host=/var/run/pooler;Username=app;Database=app", false)]
    [InlineData("Host=pool1;Port=6432;Username=app;Database=app", "Host=pool1,pool2;Port=6432;Username=app;Database=app", true)]
    [InlineData("Host=pool1;Port=6432;Username=app;Database=app", "Host=direct, POOL1:6432 ;Username=app;Database=app", true)]
    [InlineData("Host=pool1,pool2:6433;Port=6432;Username=app;Database=app", "Host=pool2;Port=6433;Username=app;Database=app", true)]
    [InlineData("Host=pool1;Port=6432;Username=app;Database=app", "Host=pool2,pool3;Port=6432;Username=app;Database=app", false)]
    [InlineData("Host=pool1;Port=6432;Username=app;Database=app", "Host=direct,pool1;Port=5432;Username=app;Database=app", false)]
    public void A_connection_string_is_held_to_a_pools_route_as_Npgsql_reads_each(string declared, string connection, bool pooled)
    {
        using var pool = NpgsqlDataSource.Create(declared);
        TransactionPools.Add(pool, "app", NpgsqlRoute.Of);
        using var services = new ServiceCollection()
            .AddSingleton(new HeldConnection("pool", "the app's pool", _ => new HeldDatabase(pool, pool.ConnectionString)))
            .BuildServiceProvider();

        var held = TransactionPools.Holds(new HeldDatabase(null, connection), services, out var login);

        Assert.Equal((pooled, pooled ? "app" : null), (held, login));
    }

    [Theory]
    [InlineData("Host=db.internal:6432;Username=app")]
    [InlineData("Host=db.internal;Port=6433;Username=app")]
    [InlineData("Host=[::1]:6432;Username=app")]
    [InlineData("Host=::1;Username=app")]
    [InlineData("Host=/Var/Run/Pooler;Username=app")]
    [InlineData("Host=pool1,pool2:6433;Port=6432;Username=app")]
    [InlineData("Host=pool1, POOL2 ;Username=app")]
    [InlineData("Host=[::1];Username=app")]
    [InlineData("Host=[::1]:6432,DB:6433;Username=app")]
    [InlineData("Host=::1:6432;Username=app")]
    [InlineData("Host=@abstract;Username=app")]
    [InlineData("Host=pool1 : 6433, pool2;Port=6432;Username=app")]
    [InlineData("Host=\" db \";Username=app")]
    [InlineData("Host=a,,b;Username=app")]
    // Each Npgsql builds, and 0.17.0's read refused or mistook: a socket's path with a colon in it, one of the abstract
    // namespace with a port-like end, its spelling kept.
    [InlineData("Host=/run/Pg:sock;Username=app")]
    [InlineData("Host=@Pool:6432;Username=app")]
    [InlineData("Host=/run/pg:6432,pool2;Username=app")]
    public void A_routes_hosts_and_ports_are_those_Npgsql_builds_its_data_source_with(string connection)
    {
        using var built = NpgsqlDataSource.Create(connection);
        // What each of the data source's pools connects with, as Npgsql settles it while building: one, or one for each host listed.
        var pools = typeof(NpgsqlDataSource).Assembly.GetType("Npgsql.NpgsqlMultiHostDataSource")!.IsInstanceOfType(built)
            ? [.. ((Array)built.GetType().GetField("_pools", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(built)!).Cast<NpgsqlDataSource>()]
            : new[] { built };
        var expected = pools.Select(pool =>
        {
            var settings = typeof(NpgsqlDataSource).GetProperty("Settings", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(pool)!;
            var host = (string)settings.GetType().GetProperty("Host")!.GetValue(settings)!;
            return (host.StartsWith('/') || host.StartsWith('@') ? host : host.ToLowerInvariant(), (int)settings.GetType().GetProperty("Port")!.GetValue(settings)!);
        });

        Assert.Equal(expected, NpgsqlRoute.Of(connection).Select(r => (r.Host, r.Port)));
    }

    [Theory]
    [InlineData("Host=db.internal:port;Username=app")]
    [InlineData("Host=pool1,pool2:;Username=app")]
    [InlineData("Host=\"   \";Username=app")]
    [InlineData("Host=db.internal:0;Username=app")]
    [InlineData("Host=pool1,db.internal:-1;Username=app")]
    public void A_host_naming_a_port_Npgsql_refuses_has_no_route_as_Npgsql_builds_it_no_data_source(string connection)
    {
        Assert.ThrowsAny<Exception>(() => NpgsqlDataSource.Create(connection).Dispose());

        Assert.Empty(NpgsqlRoute.Of(connection));
    }
}
