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
    public void A_routes_host_and_port_are_those_Npgsql_builds_its_data_source_with(string connection)
    {
        using var built = NpgsqlDataSource.Create(connection);
        // What the data source connects with, as Npgsql settles it while building.
        var settings = typeof(NpgsqlDataSource).GetProperty("Settings", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(built)!;
        var host = (string)settings.GetType().GetProperty("Host")!.GetValue(settings)!;

        var route = NpgsqlRoute.Of(connection)!;

        Assert.Equal((host.StartsWith('/') ? host : host.ToLowerInvariant(), (int)settings.GetType().GetProperty("Port")!.GetValue(settings)!), (route.Host, route.Port));
    }
}
