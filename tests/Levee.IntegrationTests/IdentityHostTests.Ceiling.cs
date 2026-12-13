using Levee.EntityFrameworkCore;
using Levee.Identity;
using Levee.Oxbow;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>
/// The identity login's ceiling where third-party clients consent: sign-in's sweep holds a connection for its run while it
/// takes another, as a consent does for its turn, so the login's least is one more than another login's.
/// </summary>
public sealed partial class IdentityHostTests
{
    private static Dictionary<string, string?> IdentityCeiling(int most) => new() { ["Postgres:Logins:identity:MaxConnections"] = $"{most}" };

    [Fact]
    public async Task An_identity_login_held_under_four_connections_with_third_party_clients_is_refused_at_start()
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => ThirdPartyHostAsync(db, settings: IdentityCeiling(3)));

        Assert.Contains("The identity login's data source pools 2 connections for sign-in, and with third-party clients or guests it needs 3 at least", refused.Message,
            StringComparison.Ordinal);
        Assert.Contains("Fix: Postgres:Logins:identity:MaxConnections=4 or more", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_identity_login_at_four_connections_with_guests_sweeps_an_earlier_releases_promotion_in_place_to_its_end()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, Guests, settings: IdentityCeiling(4));
        using var http = Client(app);
        var subject = (await SendAsync(http, "identity.whoami", new { }, Access(await GuestAsync(http)))).Body.GetProperty("subject").GetString()!;
        var address = Address();
        await OwnerAsync(db, $"""
            update identity.levee_guests set member = subject, proof = '{Accounts.Proof(CodeChannel.Email, address)}', decided_at = now() - interval '10 minutes'
            where subject = '{subject}'
            """);

        await SweepAsync(app);

        Assert.Equal(1, Outbox.Promotions[$"{subject}->{subject}"]);
        Assert.Equal((address, true), ((await FindAsync(app, subject))!.Email, (await FindAsync(app, subject))!.EmailConfirmed));
    }

    [Fact]
    public async Task An_identity_login_held_under_four_connections_with_guests_is_refused_at_start_and_without_them_starts()
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostAsync(db, Guests, settings: IdentityCeiling(3)));
        await using var app = await HostAsync(db, settings: IdentityCeiling(3));

        Assert.Contains("with third-party clients or guests it needs 3 at least", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_identity_data_source_registered_in_the_defaults_place_with_a_pool_of_two_under_a_ceiling_is_refused_at_start()
    {
        var db = await DatabaseAsync();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => ThirdPartyHostAsync(db, settings: IdentityCeiling(4), services: PoolOfTwo));

        Assert.Contains("The identity login's data source pools 2 connections for sign-in", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_identity_data_source_registered_in_the_defaults_place_with_a_pool_of_two_and_no_ceiling_starts_as_before()
    {
        var db = await DatabaseAsync();

        await using var app = await ThirdPartyHostAsync(db, services: PoolOfTwo);
    }

    /// <summary>The refusal names the login the data source was made for, whatever key registers it.</summary>
    [Fact]
    public async Task An_identity_data_source_made_for_another_login_is_refused_naming_that_logins_ceiling_and_starts_once_it_is_raised()
    {
        var db = await DatabaseAsync();
        Dictionary<string, string?> Auth(int most) => new()
        {
            ["Postgres:Logins:auth:Username"] = "identity",
            ["Postgres:Logins:auth:Password"] = "identity",
            ["Postgres:Logins:auth:MaxConnections"] = $"{most}",
        };
        static void AuthLogin(IServiceCollection services) =>
            services.AddKeyedSingleton(IdentitySchema.Login, (sp, _) => LeveeDataSource.Create(sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<IHostEnvironment>(), "auth"));

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => ThirdPartyHostAsync(db, settings: Auth(3), services: AuthLogin));
        await using var app = await ThirdPartyHostAsync(db, settings: Auth(4), services: AuthLogin);

        Assert.Contains("The auth login's data source pools 2 connections for sign-in", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: Postgres:Logins:auth:MaxConnections=4 or more", refused.Message, StringComparison.Ordinal);
    }

    private static void PoolOfTwo(IServiceCollection services) =>
        services.AddKeyedSingleton(IdentitySchema.Login, (sp, _) => LeveeDataSource.Create(sp.GetRequiredService<IConfiguration>(),
            sp.GetRequiredService<IHostEnvironment>(), IdentitySchema.Login, o => o.Builder = b => b.ConnectionStringBuilder.MaxPoolSize = 2));

    [Fact]
    public async Task An_identity_login_held_to_three_connections_without_third_party_clients_starts()
    {
        var db = await DatabaseAsync();

        await using var app = await ThirdPartyHostAsync(db, thirdParty: false, settings: IdentityCeiling(3));
    }

    /// <summary>
    /// At its least, on an installation of 0.12.1 upgraded, a consent asking openid and profile, and its refresh, finish while
    /// the sweep holds its connection: the sweep's one, the consent's turn, and the one the consent takes beside it.
    /// </summary>
    [Fact]
    public async Task A_consent_and_its_refresh_finish_at_the_identity_logins_least_while_the_sweep_holds_its_connection()
    {
        var db = await DatabaseAsync(upgradedFrom: "0.12.1");
        await using var app = await ThirdPartyHostAsync(db, settings: IdentityCeiling(4), services: s =>
        {
            // 0.12.1's installation has Oxbow's tables, which a Host holds only where it registers Oxbow.
            s.AddLeveeOxbow(_ => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(db.Owner) { Username = "jobs", Password = "jobs" }.ConnectionString));
            // The test's sweep alone, so none of the Host's comes between.
            s.Remove(s.Single(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(IdentitySweep)));
        });
        using var http = Connector(app);
        var ada = await UserAsync(app, "ada.ceiling@example.test", "Correct-horse-81");
        await MemberAsync(db, "acme", ada, "owner");
        var identity = new NpgsqlConnectionStringBuilder(db.Owner) { Username = "identity", Password = "identity" }.ConnectionString;

        // The sweep's first statement, on the connection it holds for its run, waits behind the identity role's lock.
        await using var locker = new NpgsqlConnection(identity);
        await locker.OpenAsync(Ct);
        var held = await locker.BeginTransactionAsync(Ct);
        await using (var hold = new NpgsqlCommand("lock table identity.levee_sign_in_codes in access exclusive mode", locker, held))
        {
            await hold.ExecuteNonQueryAsync(Ct);
        }
        var swept = ActivatorUtilities.CreateInstance<IdentitySweep>(app.Services).SweepAsync(Ct);
        bool finished;
        try
        {
            await using (var watcher = new NpgsqlConnection(identity))
            {
                await watcher.OpenAsync(Ct);
                using var waiting = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                waiting.CancelAfter(TimeSpan.FromSeconds(10));
                await using var blocked = new NpgsqlCommand(
                    "select count(*) from pg_stat_activity where $1 = any(pg_blocking_pids(pid)) and query like 'delete from identity.levee_sign_in_codes%'", watcher)
                {
                    Parameters = { new() { Value = locker.ProcessID } },
                };
                while ((long)(await blocked.ExecuteScalarAsync(waiting.Token))! == 0)
                {
                    Assert.False(swept.IsCompleted, "The sweep finished without waiting on the lock.");
                    await Task.Delay(50, waiting.Token);
                }
            }

            var flow = Start(scope: "openid profile offline_access");
            var tokens = await ExchangeAsync(http, flow, Returned(await AnswerAsync(http, await SignedInAsync(http, flow.Authorize, "ada.ceiling@example.test", "Correct-horse-81")))["code"]!);
            var renewed = await RenewAsync(http, tokens);

            Assert.Equal(["integration", "keys", "offline_access", "openid", "profile"], Scopes(tokens));
            Assert.Equal(ada, Payload(renewed.GetProperty("id_token").GetString()!).GetProperty("sub").GetString());
        }
        finally
        {
            // Let go and awaited whatever failed, so the sweep never outlives its Host.
            await held.RollbackAsync(CancellationToken.None);
            finished = await swept;
        }
        Assert.True(finished);
    }
}
