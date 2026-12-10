using Levee.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>Row-level security binds a table's owner too, so the owner's bootstrap write is held across scopes, in its own transaction alone.</summary>
public sealed class OwnerAcrossScopesTests(OwnPostgresFixture postgres) : IClassFixture<OwnPostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>An ordinary owner (no superuser, row-level security binding it) of a Levee schema of its own.</summary>
    [Fact]
    public async Task An_owners_write_to_a_platform_table_passes_only_in_a_transaction_held_across_scopes()
    {
        await postgres.ExecuteAsync("create role seeding_owner login password 'seeding' nosuperuser nobypassrls; create schema seeding authorization seeding_owner;");
        await using var owner = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.Owner) { Username = "seeding_owner", Password = "seeding" }.ConnectionString);
        await owner.OpenAsync(Ct);
        await using (var install = new NpgsqlCommand($"""
            {LeveeSchema.Create("seeding")}
            create table seeding.operators (id uuid primary key, subject text not null unique);
            {LeveeSchema.Shared("seeding.operators", "seeding")}
            """, owner))
        {
            await install.ExecuteNonQueryAsync(Ct);
        }
        async Task InsertAsync(NpgsqlTransaction tx, string subject)
        {
            await using var insert = new NpgsqlCommand("insert into seeding.operators (id, subject) values (gen_random_uuid(), $1)", owner, tx) { Parameters = { new() { Value = subject } } };
            await insert.ExecuteNonQueryAsync(Ct);
        }

        await using (var plain = await owner.BeginTransactionAsync(Ct))
        {
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => InsertAsync(plain, "ada"))).SqlState);
        }
        await using (var seed = await owner.BeginTransactionAsync(Ct))
        {
            await LeveeOwner.AcrossScopesAsync(seed, "seeding", Ct);
            await InsertAsync(seed, "ada");
            await seed.CommitAsync(Ct);
        }
        // Held for that transaction alone: the next one is the owner's as before.
        await using (var after = await owner.BeginTransactionAsync(Ct))
        {
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => InsertAsync(after, "grace"))).SqlState);
        }

        Assert.Equal(1, await postgres.CountAsync("select count(*) from seeding.operators"));
    }

    /// <summary>A member of the owner's role, granted with neither inherit nor set: it holds none of the owner's rights, nor this.</summary>
    [Fact]
    public async Task A_member_of_the_owners_role_without_its_rights_is_never_held_across_scopes()
    {
        await postgres.ExecuteAsync("""
            create role restricted_owner nologin nosuperuser nobypassrls; create schema restricted authorization restricted_owner;
            create role restricted_member login password 'restricted' nosuperuser nobypassrls;
            grant restricted_owner to restricted_member with inherit false, set false;
            grant usage on schema restricted to restricted_member;
            """);
        await postgres.ExecuteAsync("set role restricted_owner;\n" + LeveeSchema.Create("restricted") + "\nreset role;");
        await using var member = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.Owner) { Username = "restricted_member", Password = "restricted" }.ConnectionString);
        await member.OpenAsync(Ct);
        await using var tx = await member.BeginTransactionAsync(Ct);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => LeveeOwner.AcrossScopesAsync(tx, "restricted", Ct));

        Assert.StartsWith("LeveeOwner.AcrossScopesAsync was handed a transaction of a role that doesn't own restricted's Levee schema", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_runtime_roles_transaction_is_never_held_across_scopes()
    {
        await using var app = new NpgsqlConnection(postgres.App);
        await app.OpenAsync(Ct);
        await using var tx = await app.BeginTransactionAsync(Ct);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => LeveeOwner.AcrossScopesAsync(tx, Ct));

        Assert.StartsWith("LeveeOwner.AcrossScopesAsync was handed a transaction of a role that doesn't own public's Levee schema", refused.Message, StringComparison.Ordinal);
        await using var platform = new NpgsqlCommand("select coalesce(current_setting('levee.platform', true), '')", app, tx);
        Assert.Equal("", await platform.ExecuteScalarAsync(Ct));
    }
}
