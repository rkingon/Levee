using Levee.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Levee.IntegrationTests;

/// <summary>Sign-in's readiness: its store as the identity role finds it, and its sweep's last turn.</summary>
public sealed partial class IdentityHostTests
{
    [Fact]
    public async Task A_failed_sweep_degrades_readiness_with_the_store_healthy_a_turn_another_replica_took_keeps_it_and_a_completed_sweep_clears_it()
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db, services: s =>
            s.Remove(s.Single(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(IdentitySweep))));
        var checks = app.Services.GetRequiredService<HealthCheckService>();
        var sweep = ActivatorUtilities.CreateInstance<IdentitySweep>(app.Services);
        await sweep.TurnAsync(Ct);
        Assert.Equal(HealthStatus.Healthy, (await checks.CheckHealthAsync(Ct)).Status);

        await PostgresFixture.ExecuteOnAsync(db.Owner, "revoke delete on identity.levee_sign_in_codes from identity");
        await sweep.TurnAsync(Ct);
        var failed = await checks.CheckHealthAsync(Ct);

        Assert.Equal(HealthStatus.Degraded, failed.Status);
        Assert.Equal(HealthStatus.Degraded, failed.Entries["Levee: sign-in's sweep"].Status);
        Assert.StartsWith("Sign-in's sweep failed at", failed.Entries["Levee: sign-in's sweep"].Description, StringComparison.Ordinal);
        Assert.Equal(HealthStatus.Healthy, failed.Entries["Levee: sign-in's store"].Status);

        await PostgresFixture.ExecuteOnAsync(db.Owner, "grant delete on identity.levee_sign_in_codes to identity");
        await using (var elsewhere = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(db.Owner) { Username = "identity", Password = "identity" }.ConnectionString))
        {
            await elsewhere.OpenAsync(Ct);
            await using (var take = new NpgsqlCommand($"select pg_advisory_lock({0x4c65766565_5357L})", elsewhere))
            {
                await take.ExecuteNonQueryAsync(Ct);
            }
            Assert.False(await sweep.SweepAsync(Ct));
            await sweep.TurnAsync(Ct);
            Assert.Equal(HealthStatus.Degraded, (await checks.CheckHealthAsync(Ct)).Entries["Levee: sign-in's sweep"].Status);
            // A session's lock outlives the connection's return to its pool.
            await using var release = new NpgsqlCommand($"select pg_advisory_unlock({0x4c65766565_5357L})", elsewhere);
            await release.ExecuteNonQueryAsync(Ct);
        }

        await sweep.TurnAsync(Ct);
        Assert.Equal(HealthStatus.Healthy, (await checks.CheckHealthAsync(Ct)).Status);
    }

    [Theory]
    [InlineData("insert", "\"OpenIddictTokens\"", "INSERT on OpenIddictTokens")]
    [InlineData("insert", "levee_sign_in_codes", "INSERT on levee_sign_in_codes")]
    public async Task A_grant_of_the_store_revoked_fails_readiness_and_its_return_recovers_it(string privilege, string table, string lacks)
    {
        var db = await DatabaseAsync();
        await using var app = await HostAsync(db);
        var checks = app.Services.GetRequiredService<HealthCheckService>();

        await PostgresFixture.ExecuteOnAsync(db.Owner, $"revoke {privilege} on identity.{table} from identity");
        var refused = (await checks.CheckHealthAsync(Ct)).Entries["Levee: sign-in's store"];

        Assert.Equal(HealthStatus.Unhealthy, refused.Status);
        Assert.StartsWith($"The identity role lacks {lacks}", refused.Description, StringComparison.Ordinal);
        await PostgresFixture.ExecuteOnAsync(db.Owner, $"grant {privilege} on identity.{table} to identity");
        Assert.Equal(HealthStatus.Healthy, (await checks.CheckHealthAsync(Ct)).Entries["Levee: sign-in's store"].Status);
    }

    /// <summary>Each privilege a declared feature needs, revoked alone: the host declaring it fails, the nearest without it doesn't.</summary>
    [Theory]
    [InlineData("select", "levee_external_schemes", "start", "codes")]
    [InlineData("insert", "levee_external_schemes", "supplied", "start")]
    [InlineData("select", "levee_provisionings", "provisioned", "supplied")]
    [InlineData("insert", "levee_provisionings", "provisioned", "supplied")]
    [InlineData("update", "levee_provisionings", "provisioned", "supplied")]
    [InlineData("select", "levee_sign_in_challenges", "codes", "passwords")]
    [InlineData("insert", "levee_sign_in_challenges", "codes", "passwords")]
    [InlineData("update", "levee_sign_in_challenges", "codes", "passwords")]
    public async Task A_grant_a_declared_sign_in_feature_needs_revoked_fails_readiness_only_where_its_declared(string privilege, string table, string needs, string without)
    {
        var db = await DatabaseAsync();
        Task<WebApplication> Composed(string methods) => methods switch
        {
            "codes" => HostAsync(db, Codes),
            "passwords" => HostAsync(db),
            "start" => HostAsync(db, m => Codes(m.ExternalLogins()), services: TestProviderAdded),
            "supplied" => HostAsync(db, Supplied),
            _ => HostAsync(db, Provisioning),
        };
        await using var needing = await Composed(needs);
        await using var holding = await Composed(without);

        await PostgresFixture.ExecuteOnAsync(db.Owner, $"revoke {privilege} on identity.{table} from identity");
        var refused = (await needing.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(Ct)).Entries["Levee: sign-in's store"];
        var held = (await holding.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(Ct)).Entries["Levee: sign-in's store"];

        Assert.Equal(HealthStatus.Unhealthy, refused.Status);
        Assert.StartsWith($"The identity role lacks {privilege.ToUpperInvariant()} on {table}", refused.Description, StringComparison.Ordinal);
        Assert.Equal(HealthStatus.Healthy, held.Status);
    }
}
