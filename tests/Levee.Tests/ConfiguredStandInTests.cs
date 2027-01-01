using System.Net;
using Levee.Generated;
using Levee.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Levee.Tests;

/// <summary>A vendor with a read and a delivery, stood in by its configuration where the Host isn't Development.</summary>
[Provider("staged_parts", Dev = DevUses.StandIn)]
internal sealed class StagedParts(ProviderClient<StagedParts> vendor)
{
    [ProviderAction("parts.read", Acts.Reads)]
    public Task<Result<StagedPart>> PartAsync(string part, CancellationToken ct) => vendor.SendAsync<StagedPart>(ProviderRequest.Get($"parts/{part}"), ct);

    [ProviderAction("notes.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> NoteAsync(StagedNote note, string key, CancellationToken ct) =>
        vendor.SendAsync<Unit>(ProviderRequest.Post("notes", note).WithIdempotencyKey(key), ct);
}

/// <summary>A mailer registered as Acme Mail's example registers it: its key on each send that reaches the vendor, every send a delivery.</summary>
[Provider("staged_mail", Dev = DevUses.Sandbox)]
internal sealed class StagedMail(ProviderClient<StagedMail> mail)
{
    [ProviderAction("messages.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> SendAsync(StagedNote note, string key, CancellationToken ct) =>
        mail.SendAsync<Unit>(ProviderRequest.Post("messages", note).WithIdempotencyKey(key), ct);
}

/// <summary>A vendor authenticated by client credentials, its client a key record of its own.</summary>
[Provider("staged_tokens", Dev = DevUses.StandIn)]
internal sealed class StagedTokens(ProviderClient<StagedTokens> vendor)
{
    [ProviderAction("notes.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> NoteAsync(StagedNote note, string key, CancellationToken ct) =>
        vendor.SendAsync<Unit>(ProviderRequest.Post("notes", note).WithIdempotencyKey(key), ct);
}

/// <summary>A vendor whose client-credentials client the app projects from its own settings record.</summary>
[Provider("staged_projected", Dev = DevUses.StandIn)]
internal sealed class StagedProjected(ProviderClient<StagedProjected> vendor)
{
    [ProviderAction("notes.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> NoteAsync(StagedNote note, string key, CancellationToken ct) =>
        vendor.SendAsync<Unit>(ProviderRequest.Post("notes", note).WithIdempotencyKey(key), ct);
}

[Provider("staged_case", Dev = DevUses.Off)]
internal sealed class StagedLower(ProviderClient<StagedLower> vendor)
{
    [ProviderAction("pings.send", Acts.Idempotently)]
    public Task<Result<Unit>> PingAsync(CancellationToken ct) => vendor.SendAsync<Unit>(ProviderRequest.Put("pings/1", new StagedPart("p", 1m)), ct);
}

[Provider("Staged_Case", Dev = DevUses.Off)]
internal sealed class StagedUpper(ProviderClient<StagedUpper> vendor)
{
    [ProviderAction("pings.send", Acts.Idempotently)]
    public Task<Result<Unit>> PingAsync(CancellationToken ct) => vendor.SendAsync<Unit>(ProviderRequest.Put("pings/1", new StagedPart("p", 1m)), ct);
}

internal sealed record StagedPart(string Number, decimal Price);

internal sealed record StagedNote(string To, [property: Secret] string Code);

[Settings("StagedMail", KeyOf = typeof(StagedMail))]
internal sealed partial record StagedMailKey([property: Secret] string Key);

[Settings("StagedTokens")]
internal sealed record StagedTokensSettings(Uri? TokenUrl);

[Settings("StagedTokens", KeyOf = typeof(StagedTokens))]
internal sealed partial record StagedTokensClient(string? ClientId, [property: Secret] string? Secret);

[Settings("StagedProjected")]
internal sealed partial record StagedProjectedSettings(Uri? TokenUrl, string? ClientId, [property: Secret] string? ClientSecret, [property: Secret] string? Signing);

/// <summary>
/// Each provider's way by configuration (<c>Levee:Providers:&lt;name&gt;:Uses</c>) where the Host is neither Development nor
/// Production: a provider Levee answers itself there behaves as in Development, one left Real reaches its vendor, and
/// Production refuses any but Real.
/// </summary>
[Collection(nameof(DevCaptureAlone))]
public sealed class ConfiguredStandInTests : IDisposable
{
    private readonly Transport _transport = new();
    private readonly Logs _logs = new();

    public void Dispose()
    {
        _transport.Dispose();
        _logs.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly StagedNote Welcome = new("ada@example.com", "123456");

    private static readonly SettingsRecord MailKey = new(typeof(StagedMailKey), "StagedMail", [new Setting("Key", typeof(string), true, true)],
        v => new StagedMailKey((string)v[0]!)) { KeyOf = typeof(StagedMail) };

    private static readonly SettingsRecord TokensSettings = new(typeof(StagedTokensSettings), "StagedTokens", [new Setting("TokenUrl", typeof(Uri), false, false)],
        v => new StagedTokensSettings((Uri?)v[0]));

    private static readonly SettingsRecord TokensClient = new(typeof(StagedTokensClient), "StagedTokens",
        [new Setting("ClientId", typeof(string), false, false), new Setting("Secret", typeof(string), false, true)],
        v => new StagedTokensClient((string?)v[0], (string?)v[1])) { KeyOf = typeof(StagedTokens) };

    private static readonly SettingsRecord ProjectedSettings = new(typeof(StagedProjectedSettings), "StagedProjected",
        [new Setting("TokenUrl", typeof(Uri), false, false), new Setting("ClientId", typeof(string), false, false), new Setting("ClientSecret", typeof(string), false, true),
            new Setting("Signing", typeof(string), false, true)],
        v => new StagedProjectedSettings((Uri?)v[0], (string?)v[1], (string?)v[2], (string?)v[3]));

    private static Dictionary<string, string?> Uses(string provider, string uses, string? scenario = null) => new()
    {
        [$"Levee:Providers:{provider}:Uses"] = uses,
        [$"Levee:Providers:{provider}:Scenario"] = scenario,
    };

    [Fact]
    public async Task A_provider_configured_StandIn_in_staging_is_answered_by_its_stand_in_and_reaches_nothing()
    {
        await using var host = await StartedAsync("Staging", Parts, Uses("staged_parts", "StandIn"));

        var part = await Charging(() => host.Services.GetRequiredService<StagedParts>().PartAsync("p-1", Ct));

        Assert.Equal(new StagedPart("p-1", 4.5m), part.Value);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_configured_scenario_is_the_stand_in_its_name_declares()
    {
        await using var host = await StartedAsync("Staging", Parts, Uses("staged_parts", "standin", "expensive"));

        var part = await Charging(() => host.Services.GetRequiredService<StagedParts>().PartAsync("p-1", Ct));

        Assert.Equal(900m, part.Value.Price);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_provider_configured_nothing_reaches_its_vendor_whatever_it_declares_for_Development()
    {
        _transport.Then(HttpStatusCode.OK, """{"number":"p-1","price":2}""");
        await using var host = await StartedAsync("Staging", Parts, []);

        var part = await Charging(() => host.Services.GetRequiredService<StagedParts>().PartAsync("p-1", Ct));

        Assert.Equal(2m, part.Value.Price);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task One_provider_stood_in_beside_another_left_Real_which_sends_its_deliveries_with_its_key()
    {
        _transport.Then(HttpStatusCode.Accepted);
        await using var host = await StartedAsync("Staging", s =>
        {
            Parts(s);
            Mail(s);
        }, new(Uses("staged_parts", "StandIn")) { ["Levee:Providers:staged_mail:Uses"] = "Real", ["StagedMail:Key"] = "staging-key" });

        var noted = await Charging(() => host.Services.GetRequiredService<StagedParts>().NoteAsync(Welcome, "note-1", Ct));
        var mailed = await Charging(() => host.Services.GetRequiredService<StagedMail>().SendAsync(Welcome, "mail-1", Ct));

        Assert.True(noted.IsSuccess);
        Assert.True(mailed.IsSuccess);
        var sent = Assert.Single(_transport.Sent);
        Assert.Equal(("/messages", "Bearer staging-key"), (sent.Uri.AbsolutePath, sent.Auth));
    }

    [Fact]
    public async Task A_delivery_of_a_provider_Levee_answers_is_captured_never_sent_and_logged_with_its_secrets_replaced()
    {
        await using var host = await StartedAsync("Staging", Parts, Uses("staged_parts", "StandIn"));

        var noted = await Charging(() => host.Services.GetRequiredService<StagedParts>().NoteAsync(Welcome, "note-1", Ct));

        Assert.True(noted.IsSuccess);
        Assert.Empty(_transport.Sent);
        var logged = Assert.Single(_logs.Written, m => m.StartsWith("staged_parts notes.send captured, never sent", StringComparison.Ordinal));
        Assert.Contains("ada@example.com", logged, StringComparison.Ordinal);
        Assert.DoesNotContain("123456", logged, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_provider_configured_Drop_answers_as_sent_logged_and_one_configured_Off_fails_as_the_vendor_down()
    {
        await using var dropped = await StartedAsync("Staging", Mail, Uses("staged_mail", "Drop"));
        await using var off = await StartedAsync("Staging", Parts, Uses("staged_parts", "Off"));

        var hit = await Charging(() => dropped.Services.GetRequiredService<StagedMail>().SendAsync(Welcome, "mail-1", Ct));
        var down = await Charging(() => off.Services.GetRequiredService<StagedParts>().PartAsync("p-1", Ct));

        Assert.True(hit.IsSuccess);
        Assert.Equal(LeveeErrors.ProviderUnavailable, down.Error!.Code);
        Assert.Empty(_transport.Sent);
        Assert.Contains(_logs.Written, m => m.StartsWith("staged_mail messages.send captured, never sent", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("nobody", "StandIn", null, "The configuration names Levee:Providers:nobody, and the Host registers no provider named nobody (staged_parts)")]
    [InlineData("staged_parts", "Sandbox", null, "Levee:Providers:staged_parts:Uses is 'Sandbox', which isn't a way a provider is answered")]
    [InlineData("staged_parts", "StandIn", "slwo", "Levee:Providers:staged_parts:Scenario is 'slwo', and StagedParts declares 'expensive'")]
    [InlineData("staged_parts", "Real", "expensive", "Levee:Providers:staged_parts:Scenario is 'expensive', and staged_parts isn't answered by its stand-in (Uses is Real)")]
    public async Task A_configured_way_the_Host_cant_answer_by_refuses_the_start(string provider, string uses, string? scenario, string message)
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Staging", Parts, Uses(provider, uses, scenario)));

        Assert.Contains(message, refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix:", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_provider_configured_StandIn_with_no_stand_in_refuses_the_start()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Staging", s => Parts(s, standIn: false), Uses("staged_parts", "StandIn")));

        Assert.Contains("Levee:Providers:staged_parts:Uses is StandIn, and StagedParts has no stand-in", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("StandIn", null, "Levee:Providers:staged_parts:Uses to 'StandIn'")]
    [InlineData("Real", "expensive", "Levee:Providers:staged_parts:Scenario to 'expensive'")]
    public async Task Production_refuses_any_provider_configured_other_than_Real_or_with_a_scenario(string uses, string? scenario, string named)
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Production", Parts, Uses("staged_parts", uses, scenario)));

        Assert.Contains($"The Host runs in Production, and its configuration sets {named}", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Production_Host_built_and_never_started_never_answers_by_its_configuration()
    {
        _transport.Then(HttpStatusCode.OK, """{"number":"p-1","price":2}""");
        using var built = Built("Production", Parts, Uses("staged_parts", "StandIn"));

        var part = await Charging(() => built.GetRequiredService<StagedParts>().PartAsync("p-1", Ct));

        Assert.Equal(2m, part.Value.Price);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task A_runs_choices_handed_to_a_staging_Host_refuse_its_start()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Staging", Parts, [], run: "staged_parts=off"));

        Assert.Contains("The Host is handed LEVEE_DEV_PROVIDERS in Staging, outside Development", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_ordinary_key_registration_starts_with_no_key_where_Levee_answers_its_provider()
    {
        await using var host = await StartedAsync("Staging", Mail, Uses("staged_mail", "StandIn"));

        Assert.True((await Charging(() => host.Services.GetRequiredService<StagedMail>().SendAsync(Welcome, "mail-1", Ct))).IsSuccess);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_key_configured_for_a_provider_Levee_answers_refuses_the_start_naming_its_key_alone()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Staging", Mail,
            new(Uses("staged_mail", "StandIn")) { ["StagedMail:Key"] = "sk-live-sentinel" }));

        Assert.Contains("staged_mail is answered by Levee itself here (Levee:Providers:staged_mail:Uses is StandIn), and its key is configured for it (StagedMailKey)",
            refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: unset StagedMail:Key in this environment's configuration", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-live-sentinel", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("client-1", null, "StagedTokens:ClientId")]
    [InlineData(null, "secret-1", "StagedTokens:Secret")]
    public async Task A_keyed_client_configured_in_either_member_refuses_the_start_and_none_starts_with_no_token_had(string? id, string? secret, string? named)
    {
        var settings = new Dictionary<string, string?>(Uses("staged_tokens", "StandIn"))
        {
            ["StagedTokens:TokenUrl"] = "https://auth.test/oauth/token", ["StagedTokens:ClientId"] = id, ["StagedTokens:Secret"] = secret,
        };
        void Register(IServiceCollection s)
        {
            s.AddLeveeProvider<StagedTokens>(http => http.BaseAddress = new Uri("https://tokens.test/"), o => o.RetryDelay = TimeSpan.Zero)
                .AddLeveeClientCredentials<StagedTokensSettings, StagedTokensClient>(t => t.TokenUrl!, c => c.ClientId, c => c.Secret)
                .ConfigurePrimaryHttpMessageHandler(() => _transport);
            s.AddHttpClient("Levee.Http:Levee.Tests.StagedTokens:client_credentials").ConfigurePrimaryHttpMessageHandler(() => _transport);
            s.AddLeveeDelivery<StagedTokens, StagedNote>(nameof(StagedTokens.NoteAsync), n => new DevDelivery([n.To]));
        }
        if (named is not null)
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Staging", Register, settings));
            Assert.Contains($"its client's key is configured for it (StagedTokensClient): a credential has no place where nothing is sent to its vendor. Fix: unset {named}",
                refused.Message, StringComparison.Ordinal);
            return;
        }
        await using var host = await StartedAsync("Staging", Register, settings);

        Assert.True((await Charging(() => host.Services.GetRequiredService<StagedTokens>().NoteAsync(Welcome, "note-1", Ct))).IsSuccess);
        Assert.Empty(_transport.Sent);
    }

    [Theory]
    [InlineData(null, null, null, null)]
    [InlineData("client-1", null, null, "StagedProjected:ClientId")]
    [InlineData(null, "secret-sentinel", null, "StagedProjected:ClientSecret")]
    [InlineData(null, null, "signing-secret", null)]
    public async Task A_projected_client_configured_in_a_member_it_reads_refuses_the_start_and_an_unrelated_secret_doesnt(string? id, string? secret, string? signing,
        string? named)
    {
        var settings = new Dictionary<string, string?>(Uses("staged_projected", "StandIn"))
        {
            ["StagedProjected:TokenUrl"] = "https://auth.test/oauth/token", ["StagedProjected:ClientId"] = id, ["StagedProjected:ClientSecret"] = secret,
            ["StagedProjected:Signing"] = signing,
        };
        void Register(IServiceCollection s) => Projected(s, p => new ClientCredentials(p.TokenUrl!, p.ClientId!, p.ClientSecret!));
        if (named is not null)
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Staging", Register, settings));
            Assert.Contains($"its client is configured for it (StagedProjectedSettings): a credential has no place where nothing is sent to its vendor. Fix: unset {named}",
                refused.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("secret-sentinel", refused.Message, StringComparison.Ordinal);
            return;
        }
        await using var host = await StartedAsync("Staging", Register, settings);

        Assert.True((await Charging(() => host.Services.GetRequiredService<StagedProjected>().NoteAsync(Welcome, "note-1", Ct))).IsSuccess);
    }

    [Fact]
    public async Task A_projected_clients_fallback_member_configured_alone_refuses_the_start()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Staging",
            s => Projected(s, p => new ClientCredentials(p.TokenUrl!, p.ClientId!, p.ClientSecret ?? p.Signing!)),
            new(Uses("staged_projected", "StandIn")) { ["StagedProjected:TokenUrl"] = "https://auth.test/oauth/token", ["StagedProjected:Signing"] = "legacy-secret" }));

        Assert.Contains("its client is configured for it (StagedProjectedSettings): a credential has no place where nothing is sent to its vendor. Fix: unset StagedProjected:Signing",
            refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_projected_client_that_changes_a_member_it_reads_refuses_the_start()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Staging",
            s => Projected(s, p => new ClientCredentials(p.TokenUrl!, p.ClientId!, $"prefix-{p.ClientSecret}")), Uses("staged_projected", "StandIn")));

        Assert.Contains("Levee can't read (it reads the client's id or its secret from one of the record's members, changed)", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Drop_configured_for_a_provider_whose_action_answers_something_refuses_the_start()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Staging", Parts, Uses("staged_parts", "Drop")));

        Assert.Contains("Levee:Providers:staged_parts:Uses is Drop, and StagedParts.PartAsync answers StagedPart", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_section_naming_two_providers_apart_only_by_case_refuses_the_start()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Staging", s =>
        {
            s.AddLeveeProvider<StagedLower>(http => http.BaseAddress = new Uri("https://lower.test/"));
            s.AddLeveeProvider<StagedUpper>(http => http.BaseAddress = new Uri("https://upper.test/"));
        }, new() { ["Levee:Providers:staged_case:Uses"] = "Off" }));

        Assert.Contains("Levee:Providers:staged_case names Staged_Case and staged_case, whose names differ only by case", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_projected_client_whose_members_cant_be_told_refuses_the_start_with_the_keyed_overload_as_its_fix()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Staging",
            s => Projected(s, p => new ClientCredentials(p.TokenUrl!, "fixed-client", "fixed-secret")), Uses("staged_projected", "StandIn")));

        Assert.Contains("its client-credentials client is made by a projection of StagedProjectedSettings Levee can't read "
            + "(it doesn't read the client's id and its secret each as one of the record's members, unchanged)", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: name the client's members, AddLeveeClientCredentials<StagedProjectedSettings, YourKey>", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Development_answers_by_each_providers_declaration_and_the_run_never_by_its_configuration()
    {
        await using var host = await StartedAsync("Development", Parts, Uses("staged_parts", "Off"));

        var part = await Charging(() => host.Services.GetRequiredService<StagedParts>().PartAsync("p-1", Ct));

        Assert.Equal(4.5m, part.Value.Price);
        Assert.Empty(_transport.Sent);
    }

    private void Parts(IServiceCollection services) => Parts(services, standIn: true);

    private void Parts(IServiceCollection services, bool standIn)
    {
        services.AddLeveeProvider<StagedParts>(http => http.BaseAddress = new Uri("https://parts.test/v1/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _transport);
        if (standIn)
        {
            StandInRegistry.Add<StagedParts>(services, typeof(StagedPartsStandIn), null,
                (_, _, request) => (StandInAnswer<StagedPart>)new StagedPart(request.Path["parts/".Length..], 4.5m));
            StandInRegistry.Add<StagedParts>(services, typeof(StagedPartsExpensive), "expensive",
                (_, _, request) => (StandInAnswer<StagedPart>)new StagedPart(request.Path["parts/".Length..], 900m));
        }
        services.AddLeveeDelivery<StagedParts, StagedNote>(nameof(StagedParts.NoteAsync), n => new DevDelivery([n.To]) { Text = n.Code, CodeBearing = true });
    }

    private sealed class StagedPartsStandIn;

    private sealed class StagedPartsExpensive;

    // As Acme Mail's example registers it: its key on each send that reaches the vendor, its capture what's shown of it.
    private void Mail(IServiceCollection services)
    {
        services.AddLeveeProvider<StagedMail>(http => http.BaseAddress = new Uri("https://mail.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .AddLeveeKey(ProviderKey.Bearer<StagedMailKey>(key => key.Key))
            .ConfigurePrimaryHttpMessageHandler(() => _transport);
        services.AddLeveeDelivery<StagedMail, StagedNote>(nameof(StagedMail.SendAsync), n => new DevDelivery([n.To]) { Text = n.Code });
    }

    private void Projected(IServiceCollection services, Func<StagedProjectedSettings, ClientCredentials> client)
    {
        services.AddLeveeProvider<StagedProjected>(http => http.BaseAddress = new Uri("https://projected.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .AddLeveeClientCredentials(client)
            .ConfigurePrimaryHttpMessageHandler(() => _transport);
        services.AddLeveeDelivery<StagedProjected, StagedNote>(nameof(StagedProjected.NoteAsync), n => new DevDelivery([n.To]));
    }

    private static readonly SettingsRecord[] Records = [MailKey, TokensSettings, TokensClient, ProjectedSettings];

    private HostApplicationBuilder Builder(string environment, Action<IServiceCollection> register, Dictionary<string, string?> settings, string? run)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment, DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Logging.AddProvider(_logs).SetMinimumLevel(LogLevel.Trace);
        SettingsBinding.Add(builder.Services, builder.Configuration, Records);
        builder.Services.AddSingleton(new DevProviderVariables(name => name == DevProviders.Variable ? run : null));
        builder.Services.AddSingleton<IVendorKeyring>(FixedVendorKeyring.Testing);
        register(builder.Services);
        return builder;
    }

    private ServiceProvider Built(string environment, Action<IServiceCollection> register, Dictionary<string, string?> settings) =>
        (ServiceProvider)Builder(environment, register, settings, run: null).Build().Services;

    /// <summary>A Host started as an app's is: its start checks run, and every setting checked, as the unit of work's start checks them.</summary>
    private async Task<Started> StartedAsync(string environment, Action<IServiceCollection> register, Dictionary<string, string?> settings, string? run = null)
    {
        var host = Builder(environment, register, settings, run).Build();
        try
        {
            await StartChecks.RunAsync(host.Services, Ct);
            await host.StartAsync(Ct);
            if (global::Levee.Configured.Problems(host.Services, System.Reflection.Assembly.GetEntryAssembly()) is { Count: > 0 } problems)
            {
                throw new InvalidOperationException(string.Join(" ", problems));
            }
        }
        catch
        {
            host.Dispose();
            throw;
        }
        return new Started(host);
    }

    private static async Task<T> Charging<T>(Func<Task<T>> send)
    {
        using (AmbientOperation.Enter(new OperationContext(new Member("ada", "acme"), LeveeComposition.Catalog.Find("probe.charge")!, new WorkScope("acme", ReadOnly: false),
            DateTimeOffset.UnixEpoch)))
        {
            return await send();
        }
    }

    private sealed class Started(IHost host) : IAsyncDisposable
    {
        public IServiceProvider Services => host.Services;

        public async ValueTask DisposeAsync()
        {
            await host.StopAsync();
            host.Dispose();
        }
    }
}
