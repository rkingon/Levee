using Levee.EntityFrameworkCore;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>Row-level security binds a table's owner too, so the owner's bootstrap write is held across scopes, in its own transaction alone.</summary>
public sealed class OwnerAcrossScopesTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_owners_write_to_a_platform_table_passes_only_in_a_transaction_held_across_scopes()
    {
        await postgres.ExecuteAsync($"""
            create role seeding_owner login password 'seeding' nosuperuser nobypassrls;
            grant usage, create on schema public to seeding_owner;
            create table seeded_operators (id uuid primary key, subject text not null unique);
            alter table seeded_operators owner to seeding_owner;
            {LeveeSchema.Shared("seeded_operators")}
            """);
        await using var owner = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.Owner) { Username = "seeding_owner", Password = "seeding" }.ConnectionString);
        await owner.OpenAsync(Ct);
        async Task InsertAsync(NpgsqlTransaction tx, string subject)
        {
            await using var insert = new NpgsqlCommand("insert into seeded_operators (id, subject) values (gen_random_uuid(), $1)", owner, tx) { Parameters = { new() { Value = subject } } };
            await insert.ExecuteNonQueryAsync(Ct);
        }

        await using (var plain = await owner.BeginTransactionAsync(Ct))
        {
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => InsertAsync(plain, "ada"))).SqlState);
        }
        await using (var seed = await owner.BeginTransactionAsync(Ct))
        {
            await LeveeOwner.AcrossScopesAsync(seed, Ct);
            await InsertAsync(seed, "ada");
            await seed.CommitAsync(Ct);
        }
        // Held for that transaction alone: the next one is the owner's as before.
        await using (var after = await owner.BeginTransactionAsync(Ct))
        {
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() => InsertAsync(after, "grace"))).SqlState);
        }

        Assert.Equal(1, await postgres.CountAsync("select count(*) from seeded_operators"));
    }
}
