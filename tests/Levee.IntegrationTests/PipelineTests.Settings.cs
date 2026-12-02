using Levee.EntityFrameworkCore;
using Levee.Generated;
using Levee.Oxbow;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Sample.Adapters;
using Sample.Contracts;

namespace Levee.IntegrationTests;

public sealed partial class PipelineTests
{
    [Theory]
    [InlineData("list", "note.banned")]
    [InlineData("none", null)]
    public async Task A_setting_chooses_which_adapter_serves_a_port(string bannedWords, string? refusal)
    {
        using var host = Build(bannedWords: bannedWords);
        var (acme, ada) = NewTenant();

        var result = await host.Services.GetRequiredService<Dispatcher>().SendAsync(new CreateNote(Guid.CreateVersion7(), acme, "buy spam"), ada, Ct);

        Assert.Equal(refusal, result.Error?.Code);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("shouty")]
    public async Task A_port_without_a_valid_setting_fails_at_startup(string? bannedWords)
    {
        using var host = Build(bannedWords: bannedWords);

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("Sample:BannedWords chooses the adapter for Sample.Application.IBannedWords: one of list, none", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_setting_the_host_lacks_is_named_in_the_one_refusal_of_its_start()
    {
        using var host = Build(bannedWords: null, translations: "lingo");
        host.Services.GetRequiredService<IConfiguration>()["Sample:Notes:Listed"] = "many";

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.Contains("Sample:BannedWords chooses the adapter for Sample.Application.IBannedWords", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Lingo:Url (Lingo__Url), LingoSettings.Url: unset", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Lingo:Key (Lingo__Key), LingoSettings.Key: unset", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Sample:Notes:Listed (Sample__Notes__Listed), NoteSettings.Listed: 'many' isn't a whole number", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_hosted_service_taking_a_record_doesnt_narrow_the_refusal_to_that_record()
    {
        // .NET makes every hosted service before the start's own check runs, so the record is resolved first.
        using var host = Build(bannedWords: null, translations: "lingo", more: services => services.AddHostedService<BatchWorker>());
        host.Services.GetRequiredService<IConfiguration>()["Probe:Batch:Size"] = "lots";

        // Not an OptionsValidationException: Levee's core holds no Options, and the record's own resolution throws it.
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("Probe:Batch:Size (Probe__Batch__Size), BatchSettings.Size: 'lots' isn't a whole number", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Lingo:Key (Lingo__Key), LingoSettings.Key: unset", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Sample:BannedWords chooses the adapter for Sample.Application.IBannedWords", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_adapters_settings_arent_asked_of_a_host_that_doesnt_choose_it()
    {
        using var host = Build(translations: "none");

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
    }

    /// <summary>A process that never starts its host, but isn't a Tool, is held to every setting before its first operation.</summary>
    [Fact]
    public void A_host_never_started_is_refused_its_first_operation()
    {
        using var host = Build(bannedWords: null);

        var refused = Assert.Throws<InvalidOperationException>(() => host.Services.GetRequiredService<Dispatcher>());

        Assert.Contains("Sample:BannedWords chooses the adapter for Sample.Application.IBannedWords", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>A Host composed as the scaffold composes it, its connection strings what configuration gave it.</summary>
    private static IHost Composed(string postgres, string? jobs)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:BannedWords"] = "none";
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(postgres));
        builder.Services.AddDbContext<SampleDbContext>((provider, options) => options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddLeveeOperations(builder.Configuration);
        builder.Services.AddLeveePostgres<SampleDbContext>();
        if (jobs is not null)
        {
            builder.Services.AddLeveeOxbow(_ => NpgsqlDataSource.Create(jobs));
        }
        return builder.Build();
    }

    [Theory]
    [InlineData("")]
    [InlineData("Port=5432;Username=app")]
    public async Task A_Host_whose_connection_string_is_unset_refuses_to_start_naming_the_setting_and_dev(string unset)
    {
        using var host = Composed(unset, jobs: null);

        var refused = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => host.StartAsync(Ct));

        Assert.StartsWith("SampleDbContext has no database to connect to: its connection string is unset or names no server", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: in Development, run dotnet levee dev", refused.Message, StringComparison.Ordinal);
        Assert.Contains("elsewhere, set Postgres:Host, Postgres:Database and Postgres:Logins:app", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Host_whose_jobs_connection_string_is_unset_refuses_to_start_before_Oxbow_works_its_queue()
    {
        using var host = Composed(postgres.App, jobs: "");

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.StartsWith("Oxbow's data source, the jobs role's, has no database to connect to", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: in Development, run dotnet levee dev", refused.Message, StringComparison.Ordinal);
        Assert.Contains("elsewhere, set Postgres:Logins:jobs", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Host_whose_connection_strings_are_set_starts()
    {
        using var host = Composed(postgres.App, jobs: postgres.Jobs);

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
    }
}

/// <summary>Settings a hosted service takes, defaulted so every other host here composes without setting them.</summary>
[Settings("Probe:Batch")]
internal sealed record BatchSettings(int Size = 10);

internal sealed class BatchWorker(BatchSettings settings) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.Delay(settings.Size, stoppingToken);
}
