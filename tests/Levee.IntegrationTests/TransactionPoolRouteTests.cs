using Levee.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// A connection taking a held transaction pool's route, read as Npgsql reads both: its keys' aliases, its default port and
/// the database named for the user where none is. No database is reached.
/// </summary>
public sealed class TransactionPoolRouteTests
{
    [Theory]
    [InlineData("Host=db.internal;Username=app;Database=app", true)]
    [InlineData("Server=DB.internal;User ID=app;Database=app", true)]
    [InlineData("Host=db.internal;Port=5432;User Name=app", true)]
    [InlineData("Host=db.internal;Username=app;Database=other", false)]
    [InlineData("Host=db.internal;Port=6432;Username=app;Database=app", false)]
    [InlineData("Server=db.internal;User ID=jobs;Database=app", false)]
    [InlineData("Host=elsewhere.internal;Username=app;Database=app", false)]
    public void A_connection_string_is_held_to_a_pools_route_as_Npgsql_reads_each(string connection, bool pooled)
    {
        using var pool = NpgsqlDataSource.Create("Host=db.internal;Username=app;Database=app");
        TransactionPools.Add(pool, "app", NpgsqlRoute.Of);
        using var services = new ServiceCollection()
            .AddSingleton(new HeldConnection("pool", "the app's pool", _ => new HeldDatabase(pool, pool.ConnectionString)))
            .BuildServiceProvider();

        var held = TransactionPools.Holds(new HeldDatabase(null, connection), services, out var login);

        Assert.Equal((pooled, pooled ? "app" : null), (held, login));
    }
}
