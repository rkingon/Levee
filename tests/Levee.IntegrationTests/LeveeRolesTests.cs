using Levee.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>The app's login roles as Levee makes them, held to what its grants accept.</summary>
public sealed class LeveeRolesTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Levees_roles_are_made_once_held_to_what_its_grants_accept_and_never_the_owner()
    {
        var (fresh, raised) = ($"r{Guid.CreateVersion7():N}"[..20], $"r{Guid.CreateVersion7():N}"[..20]);
        await postgres.ExecuteAsync($"create role {raised} login createdb createrole bypassrls");

        await postgres.ExecuteAsync(LeveeSchema.Roles(fresh, raised));
        await postgres.ExecuteAsync(LeveeSchema.Roles(fresh, raised));

        foreach (var role in new[] { fresh, raised })
        {
            Assert.Equal("t|f|f|f|f|f", await postgres.TextAsync(
                "select concat_ws('|', rolcanlogin, rolsuper, rolbypassrls, rolcreaterole, rolcreatedb, rolreplication) from pg_roles where rolname = $1", role));
        }
        Assert.Equal("False", await postgres.TextAsync("select has_schema_privilege('public', 'public', 'create')"));
        Assert.Equal("False", await postgres.TextAsync("select has_schema_privilege('public', 'public', 'usage')"));
        Assert.Equal("False", await postgres.TextAsync("select has_database_privilege('public', current_database(), 'temporary')"));
        var owner = await postgres.TextAsync("select current_user");
        var refused = await Assert.ThrowsAsync<PostgresException>(() => postgres.ExecuteAsync(LeveeSchema.Roles(owner)));
        Assert.Contains("is the owner", refused.MessageText, StringComparison.Ordinal);
        Assert.Equal("True", await postgres.TextAsync("select rolsuper from pg_roles where rolname = current_user"));
        // Levee's grants accept what Roles made: run and rolled back, so the fixture's runtime role stays the one registered.
        await using var connection = new NpgsqlConnection(postgres.Owner);
        await connection.OpenAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var grants = new NpgsqlCommand(LeveeSchema.Grants(fresh), connection, tx))
        {
            await grants.ExecuteNonQueryAsync(Ct);
        }
        await tx.RollbackAsync(Ct);
    }
}
