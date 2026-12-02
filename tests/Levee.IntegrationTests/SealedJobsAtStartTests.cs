using System.Security.Cryptography;
using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Oxbow;
using Sample.Adapters;

namespace Levee.IntegrationTests;

/// <summary>
/// Sealed jobs are checked as the Host starts: what seals them, and the key a unique sealed job is hashed with, which Oxbow
/// asks for only as the first one is inserted.
/// </summary>
public sealed class SealedJobsAtStartTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IHost Build(Action<IOxbowBuilder>? seal)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres.App));
        builder.Services.AddDbContext<SampleDbContext>((sp, o) => o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        builder.Services.AddDataProtection();
        var oxbow = builder.Services.AddLeveeOxbow(postgres.JobsSource).AddLeveeJobs(sealSecrets: true);
        seal?.Invoke(oxbow);
        builder.Services.AddSingleton<IAccessPolicy, TenantAccess>();
        return builder.Build();
    }

    [Fact]
    public async Task Sealing_with_nothing_registered_to_seal_is_refused_at_start()
    {
        using var host = Build(seal: null);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains(SealChecks.NoProtector.Format()[..80], refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sealing_without_a_unique_key_secret_is_refused_at_start()
    {
        using var host = Build(o => o.AddArgsEncryption());

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains(SealChecks.NoUniqueKey.Format()[..80], refused.Message, StringComparison.Ordinal);
    }

    // Oxbow refuses a short one itself, as its protector is made with the hosted services, before any check runs.
    [Fact]
    public async Task A_unique_key_secret_under_32_bytes_is_refused_at_start()
    {
        using var host = Build(o => o.AddArgsEncryption(e => e.UniqueKeySecret = RandomNumberGenerator.GetBytes(16)));

        var refused = await Assert.ThrowsAnyAsync<ArgumentException>(() => host.StartAsync(Ct));

        Assert.Contains("32 bytes", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sealing_with_a_unique_key_secret_starts()
    {
        using var host = Build(o => o.AddArgsEncryption(e => e.UniqueKeySecret = RandomNumberGenerator.GetBytes(32)));

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
    }
}
