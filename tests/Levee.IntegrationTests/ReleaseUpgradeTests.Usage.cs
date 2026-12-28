using Levee.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// 0.23.0 adds the record of a recorded meter's reports: on an installation of 0.22.0 a Host declaring one is refused until the
/// owner upgrades, and until the grants run after it the runtime role reaches nothing of it, the holder's reads not yet on it;
/// once granted, it starts and the role reads it.
/// </summary>
public sealed partial class ReleaseUpgradeTests
{
    [Fact]
    public async Task A_recorded_meter_is_refused_on_0_22_0_until_the_owner_upgrades_and_grants_and_the_role_reaches_nothing_between()
    {
        var upgrades = Path.Combine(AppContext.BaseDirectory, "Upgrades", "0.22.0");
        var owner = await InstalledAsync("usage",
            await File.ReadAllTextAsync(Path.Combine(upgrades, "schema.sql"), Ct),
            await File.ReadAllTextAsync(Path.Combine(upgrades, "grants.sql"), Ct));
        var app = AppOf(owner);
        var meters = new[] { new MeterDeclaration("probe.usage.cost", "USD", true, "Probe") };
        async Task<string?> MissingAsync()
        {
            await using var db = new SampleDbContext(new DbContextOptionsBuilder<SampleDbContext>().UseNpgsql(app).Options);
            return await UsageReadChecks.MissingAsync(db, meters, Ct);
        }
        async Task<string> ReachedAsync()
        {
            await using var connection = new NpgsqlConnection(owner);
            await connection.OpenAsync(Ct);
            await using var reached = new NpgsqlCommand("""
                select has_table_privilege('app', 'public.levee_usage', 'select')::text || '|'
                  || has_function_privilege('app', 'public.levee_usage_record(uuid, text, text, text, text, text, text, text, numeric)', 'execute')::text || '|'
                  || exists (select 1 from pg_policies where tablename = 'levee_usage' and policyname = 'levee_holder_reads')::text
                """, connection);
            return (string)(await reached.ExecuteScalarAsync(Ct))!;
        }

        var before = await MissingAsync();
        await OwnerAsync(owner, PostgresFixture.SchemaUpgrade + "\n" + PostgresFixture.Modules);
        var between = await MissingAsync();
        var reachedBetween = await ReachedAsync();
        await OwnerAsync(owner, PostgresFixture.Modules + "\n" + PostgresFixture.Grants);

        Assert.Contains("The meter probe.usage.cost is recorded, and public's Levee schema has no levee_usage or its writer (an installation from before 0.23.0)", before, StringComparison.Ordinal);
        Assert.Contains("the runtime role isn't granted public.levee_usage's read and its writer", between, StringComparison.Ordinal);
        Assert.Equal("false|false|false", reachedBetween);
        Assert.Null(await MissingAsync());
        Assert.Equal("true|true|true", await ReachedAsync());
    }
}
