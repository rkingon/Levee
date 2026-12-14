using Levee.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// The sign-in store's own migrations, apart from Levee's schema (which the release snapshots hold): an installation at the
/// release before, holding people and their sign-ins, migrated as the Tool does every deploy, twice, keeps them and gains this
/// release's tables, reached by the identity role alone.
/// </summary>
public sealed class IdentityStoreMigrationTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The last of 0.11.0's sign-in store's migrations.</summary>
    private const string Before = "20261210000000_ThirdPartyClients";

    [Fact]
    public async Task A_sign_in_store_of_the_release_before_with_people_in_it_migrated_twice_keeps_them_and_ends_sessions_as_the_identity_role()
    {
        var name = $"store_{Guid.CreateVersion7():N}";
        await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await postgres.ExecuteAsync("""
            do $$ begin
              if not exists (select from pg_roles where rolname = 'identity') then
                create role identity login password 'identity' nosuperuser nobypassrls nocreaterole nocreatedb;
              end if;
            end $$;
            """);
        await using var source = NpgsqlDataSource.Create(owner);
        await using (var users = LeveeIdentitySetup.Users(source))
        {
            await users.GetService<IMigrator>().MigrateAsync(Before, cancellationToken: Ct);
        }
        await ExecuteAsync(source, """
            insert into identity."AspNetUsers" ("Id", "UserName", "NormalizedUserName", "EmailConfirmed", "PhoneNumberConfirmed", "TwoFactorEnabled", "LockoutEnabled", "AccessFailedCount")
            values ('before-0-12', 'kept@example.test', 'KEPT@EXAMPLE.TEST', false, false, false, true, 0);
            """);

        await LeveeIdentitySetup.MigrateAsync(source, Ct);
        await LeveeIdentitySetup.MigrateAsync(source, Ct);
        await ExecuteAsync(source, LeveeIdentitySetup.Grants("identity"));
        var identity = new NpgsqlConnectionStringBuilder(owner) { Username = "identity", Password = "identity" }.ConnectionString;
        await using var asIdentity = NpgsqlDataSource.Create(identity);
        await ExecuteAsync(asIdentity, "insert into identity.levee_ended_sessions (session, subject, ended_at) values ('s1', 'before-0-12', now())");

        Assert.Equal("kept@example.test", await ScalarAsync(source, "select \"UserName\" from identity.\"AspNetUsers\" where \"Id\" = 'before-0-12'"));
        Assert.Equal("s1", await ScalarAsync(asIdentity, "select session from identity.levee_ended_sessions where subject = 'before-0-12'"));
        Assert.Equal(1L, await ScalarAsync(source, "select count(*) from identity.levee_identity_users_migrations where \"MigrationId\" = '20261211000000_EndedSessions'"));
    }

    [Fact]
    public async Task A_sign_in_store_of_0_12_2_with_a_guest_in_it_migrated_twice_keeps_it_a_browsers_and_records_a_webs_as_the_identity_role()
    {
        var name = $"store_{Guid.CreateVersion7():N}";
        await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await postgres.ExecuteAsync("""
            do $$ begin
              if not exists (select from pg_roles where rolname = 'identity') then
                create role identity login password 'identity' nosuperuser nobypassrls nocreaterole nocreatedb;
              end if;
            end $$;
            """);
        await using var source = NpgsqlDataSource.Create(owner);
        await using (var users = LeveeIdentitySetup.Users(source))
        {
            // 0.12.2's last.
            await users.GetService<IMigrator>().MigrateAsync("20261211000000_EndedSessions", cancellationToken: Ct);
        }
        await ExecuteAsync(source, "insert into identity.levee_guests (subject, client, created_at) values ('guest-before', '203.0.113.1', now())");

        await LeveeIdentitySetup.MigrateAsync(source, Ct);
        await LeveeIdentitySetup.MigrateAsync(source, Ct);
        await ExecuteAsync(source, LeveeIdentitySetup.Grants("identity"));
        var identity = new NpgsqlConnectionStringBuilder(owner) { Username = "identity", Password = "identity" }.ConnectionString;
        await using var asIdentity = NpgsqlDataSource.Create(identity);
        await ExecuteAsync(asIdentity, "insert into identity.levee_guests (subject, client, created_at, web_client) values ('guest-after', '203.0.113.2', now(), 'funnel')");

        Assert.Equal(DBNull.Value, await ScalarAsync(asIdentity, "select web_client from identity.levee_guests where subject = 'guest-before'"));
        Assert.Equal("funnel", await ScalarAsync(asIdentity, "select web_client from identity.levee_guests where subject = 'guest-after'"));
        Assert.Equal(1L, await ScalarAsync(source, "select count(*) from identity.levee_identity_users_migrations where \"MigrationId\" = '20261212000000_WebGuests'"));
    }

    /// <summary>
    /// A 0.14 store holding a guest's merge 0.14 decided and didn't finish is refused, naming it, with nothing migrated: only
    /// 0.14's finisher knows what its send did. Settled under 0.14, it migrates, twice, keeping a guest 0.14 promoted in place
    /// as the person's and one merged as gone, and the identity role reaches the moves.
    /// </summary>
    [Fact]
    public async Task A_sign_in_store_of_0_14_with_a_merge_it_left_unfinished_is_refused_until_its_settled_then_migrates_keeping_the_rest()
    {
        var name = $"store_{Guid.CreateVersion7():N}";
        await postgres.DatabaseAsync(name);
        var owner = new NpgsqlConnectionStringBuilder(postgres.Owner) { Database = name }.ConnectionString;
        await postgres.ExecuteAsync("""
            do $$ begin
              if not exists (select from pg_roles where rolname = 'identity') then
                create role identity login password 'identity' nosuperuser nobypassrls nocreaterole nocreatedb;
              end if;
            end $$;
            """);
        await using var source = NpgsqlDataSource.Create(owner);
        await using (var users = LeveeIdentitySetup.Users(source))
        {
            // 0.14.0's last.
            await users.GetService<IMigrator>().MigrateAsync("20261214000012_Provisionings", cancellationToken: Ct);
        }
        await ExecuteAsync(source, """
            insert into identity.levee_guests (subject, created_at, member, proof, decided_at) values ('left-decided', now(), 'someone', 'email:left@example.test', now());
            insert into identity.levee_guests (subject, created_at, member, proof, decided_at, promoted_at) values ('in-place', now(), 'in-place', 'email:kept@example.test', now(), now());
            insert into identity.levee_guests (subject, created_at, member, proof, decided_at, promoted_at, deleted_at)
              values ('merged', now(), 'someone', 'web:funnel:t', now(), now(), now());
            insert into identity.levee_guests (subject, created_at, used_at, return_key, return_hash, return_client, return_url, handoff_hash, handoff_client, handoff_until)
              values ('linked', now(), now(), '\x01', '\x02', 'web', '/', '\x03', 'app', now() + interval '5 minutes');
            """);

        var preflight = await Assert.ThrowsAsync<InvalidOperationException>(() => LeveeIdentitySetup.CheckUpgradeAsync(source, Ct));
        var refused = await Assert.ThrowsAsync<PostgresException>(() => LeveeIdentitySetup.MigrateAsync(source, Ct));
        var unmigrated = await ScalarAsync(source, "select to_regclass('identity.levee_guest_moves') is null");
        // As 0.14's finisher would leave it.
        await ExecuteAsync(source, "update identity.levee_guests set promoted_at = now(), deleted_at = now() where subject = 'left-decided'");
        await LeveeIdentitySetup.CheckUpgradeAsync(source, Ct);
        await LeveeIdentitySetup.MigrateAsync(source, Ct);
        await LeveeIdentitySetup.MigrateAsync(source, Ct);
        await ExecuteAsync(source, LeveeIdentitySetup.Grants("identity"));
        var identity = new NpgsqlConnectionStringBuilder(owner) { Username = "identity", Password = "identity" }.ConnectionString;
        await using var asIdentity = NpgsqlDataSource.Create(identity);
        await ExecuteAsync(asIdentity, """
            insert into identity.levee_guest_moves (id, guest, guest_session, member, client, state, created_at, expires_at)
            values ('move-after-the-upgrade', 'g', 's', 'm', 'funnel', 'pending', now(), now() + interval '1 hour')
            """);

        Assert.Contains("(left-decided)", preflight.Message, StringComparison.Ordinal);
        Assert.Contains("left-decided", refused.MessageText, StringComparison.Ordinal);
        Assert.Contains("Fix:", refused.Hint, StringComparison.Ordinal);
        Assert.Equal(true, unmigrated);
        Assert.Equal("in-place|in-place|t|f", await ScalarAsync(source,
            "select concat_ws('|', subject, member, promoted_at is not null, deleted_at is not null) from identity.levee_guests where subject = 'in-place'"));
        Assert.Equal(1L, await ScalarAsync(asIdentity, "select count(*) from identity.levee_guest_moves"));
        // A link's key and a native app's proof outstanding at the upgrade end with it; when the guest was last come back to stays.
        Assert.Equal("used_at", await ScalarAsync(source, """
            select string_agg(column_name, ',') from information_schema.columns where table_schema = 'identity' and table_name = 'levee_guests'
              and (column_name like 'return%' or column_name like 'handoff%' or column_name in ('keeps', 'used_at'))
            """));
        Assert.Equal(1L, await ScalarAsync(asIdentity, "select count(*) from identity.levee_guests where subject = 'linked' and used_at is not null"));
        Assert.Equal(1L, await ScalarAsync(source, "select count(*) from identity.levee_identity_users_migrations where \"MigrationId\" = '20261217000000_GuestMoves'"));
    }

    private static async Task ExecuteAsync(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<object?> ScalarAsync(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        return await command.ExecuteScalarAsync(Ct);
    }
}
