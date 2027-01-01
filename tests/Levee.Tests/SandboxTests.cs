using System.Net;
using Levee.Generated;
using Levee.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Levee.Tests;

[Provider("sandbox_stood", Dev = DevUses.StandIn)]
internal sealed class SandboxStood(ProviderClient<SandboxStood> vendor)
{
    [ProviderAction("parts.read", Acts.Reads)]
    public Task<Result<SandboxPart>> PartAsync(string part, CancellationToken ct) => vendor.SendAsync<SandboxPart>(ProviderRequest.Get($"parts/{part}"), ct);

    [ProviderAction("notes.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> NoteAsync(SandboxNote note, string key, CancellationToken ct) =>
        vendor.SendAsync<Unit>(ProviderRequest.Post("notes", note).WithIdempotencyKey(key), ct);
}

[Provider("sandbox_real", Dev = DevUses.Real, Because = "a test of what the sandbox refuses")]
internal sealed class SandboxReal(ProviderClient<SandboxReal> vendor)
{
    [ProviderAction("parts.read", Acts.Reads)]
    public Task<Result<SandboxPart>> PartAsync(string part, CancellationToken ct) => vendor.SendAsync<SandboxPart>(ProviderRequest.Get($"parts/{part}"), ct);
}

/// <summary>An emulator's vendor: its reads reach what the sandbox's settings name, its deliveries are captured.</summary>
[Provider("sandbox_local", Dev = DevUses.Local)]
internal sealed class SandboxLocal(ProviderClient<SandboxLocal> vendor)
{
    [ProviderAction("parts.read", Acts.Reads)]
    public Task<Result<SandboxPart>> PartAsync(string part, CancellationToken ct) => vendor.SendAsync<SandboxPart>(ProviderRequest.Get($"parts/{part}"), ct);

    [ProviderAction("notes.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> NoteAsync(SandboxNote note, string key, CancellationToken ct) =>
        vendor.SendAsync<Unit>(ProviderRequest.Post("notes", note).WithIdempotencyKey(key), ct);

    [ProviderAction("texts.send", Acts.ByKey), Delivers(DeliveryChannel.Sms)]
    public Task<Result<SandboxReceipt>> TextAsync(SandboxNote note, string key, CancellationToken ct) =>
        vendor.SendAsync<SandboxReceipt>(ProviderRequest.Post("texts", note).WithIdempotencyKey(key), ct);
}

/// <summary>A mailer whose Development reaches the vendor's test mode, as Acme Mail's example registers its key: every send a delivery.</summary>
[Provider("sandbox_mail", Dev = DevUses.Sandbox)]
internal sealed class SandboxMail(ProviderClient<SandboxMail> mail)
{
    [ProviderAction("messages.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> SendAsync(SandboxNote note, string key, CancellationToken ct) =>
        mail.SendAsync<Unit>(ProviderRequest.Post("messages", note).WithIdempotencyKey(key), ct);
}

[Provider("sandbox_off", Dev = DevUses.Off)]
internal sealed class SandboxOff(ProviderClient<SandboxOff> vendor)
{
    [ProviderAction("texts.send", Acts.ByKey), Delivers(DeliveryChannel.Sms)]
    public Task<Result<SandboxReceipt>> TextAsync(SandboxNote note, string key, CancellationToken ct) =>
        vendor.SendAsync<SandboxReceipt>(ProviderRequest.Post("texts", note).WithIdempotencyKey(key), ct);
}

[Provider("sandbox_dropped", Dev = DevUses.Drop)]
internal sealed class SandboxDropped(ProviderClient<SandboxDropped> vendor)
{
    [ProviderAction("notes.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> NoteAsync(SandboxNote note, string key, CancellationToken ct) =>
        vendor.SendAsync<Unit>(ProviderRequest.Post("notes", note).WithIdempotencyKey(key), ct);
}

/// <summary>An emulator's vendor authenticated by client credentials, its client a key record of its own.</summary>
[Provider("sandbox_tokens", Dev = DevUses.Local)]
internal sealed class SandboxTokens(ProviderClient<SandboxTokens> vendor)
{
    [ProviderAction("notes.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> NoteAsync(SandboxNote note, string key, CancellationToken ct) =>
        vendor.SendAsync<Unit>(ProviderRequest.Post("notes", note).WithIdempotencyKey(key), ct);
}

/// <summary>A stood-in vendor whose client-credentials client the app projects from its own settings record.</summary>
[Provider("sandbox_projected", Dev = DevUses.StandIn)]
internal sealed class SandboxProjected(ProviderClient<SandboxProjected> vendor)
{
    [ProviderAction("notes.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> NoteAsync(SandboxNote note, string key, CancellationToken ct) =>
        vendor.SendAsync<Unit>(ProviderRequest.Post("notes", note).WithIdempotencyKey(key), ct);
}

internal sealed record SandboxPart(string Number, decimal Price);

internal sealed record SandboxNote(string To, string Subject);

internal sealed record SandboxReceipt(string Sid);

[Settings("SandboxMail", KeyOf = typeof(SandboxMail))]
internal sealed partial record SandboxMailKey([property: Secret] string Key);

[Settings("SandboxLocal", KeyOf = typeof(SandboxLocal))]
internal sealed partial record SandboxLocalKey([property: Secret] string Key);

[Settings("SandboxTokens")]
internal sealed record SandboxTokensSettings(Uri? TokenUrl);

[Settings("SandboxTokens", KeyOf = typeof(SandboxTokens))]
internal sealed partial record SandboxTokensClient(string? ClientId, [property: Secret] string? Secret);

[Settings("SandboxProjected")]
internal sealed partial record SandboxProjectedSettings(Uri? TokenUrl, string? ClientId, [property: Secret] string? ClientSecret, [property: Secret] string? Signing);

/// <summary>
/// The sandbox: the environment named Sandbox where the app composes Levee.Sandbox, answering providers as Development does,
/// capturing every delivery into its store, and refusing what would reach a real vendor or hold a real credential.
/// </summary>
[Collection(nameof(DevCaptureAlone))]
public sealed class SandboxTests : IDisposable
{
    private readonly Transport _transport = new();
    private readonly MemoryStandInStore _store = new();

    public void Dispose() => _transport.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly SandboxNote Welcome = new("ada@example.com", "Welcome");

    private static readonly SettingsRecord MailKey = new(typeof(SandboxMailKey), "SandboxMail", [new Setting("Key", typeof(string), true, true)],
        v => new SandboxMailKey((string)v[0]!)) { KeyOf = typeof(SandboxMail) };

    private static readonly SettingsRecord LocalKey = new(typeof(SandboxLocalKey), "SandboxLocal", [new Setting("Key", typeof(string), true, true)],
        v => new SandboxLocalKey((string)v[0]!)) { KeyOf = typeof(SandboxLocal) };

    private static readonly SettingsRecord TokensSettings = new(typeof(SandboxTokensSettings), "SandboxTokens", [new Setting("TokenUrl", typeof(Uri), false, false)],
        v => new SandboxTokensSettings((Uri?)v[0]));

    private static readonly SettingsRecord TokensClient = new(typeof(SandboxTokensClient), "SandboxTokens",
        [new Setting("ClientId", typeof(string), false, false), new Setting("Secret", typeof(string), false, true)],
        v => new SandboxTokensClient((string?)v[0], (string?)v[1])) { KeyOf = typeof(SandboxTokens) };

    private static readonly SettingsRecord ProjectedSettings = new(typeof(SandboxProjectedSettings), "SandboxProjected",
        [new Setting("TokenUrl", typeof(Uri), false, false), new Setting("ClientId", typeof(string), false, false), new Setting("ClientSecret", typeof(string), false, true),
            new Setting("Signing", typeof(string), false, true)],
        v => new SandboxProjectedSettings((Uri?)v[0], (string?)v[1], (string?)v[2], (string?)v[3]));

    [Fact]
    public async Task In_the_sandbox_a_stand_in_answers_and_nothing_reaches_the_transport()
    {
        await using var host = await StartedAsync("Sandbox", s => Stood(s, (_, request) => (StandInAnswer<SandboxPart>)new SandboxPart(request.Path["parts/".Length..], 4.5m)));

        var part = await Charging(() => host.Services.GetRequiredService<SandboxStood>().PartAsync("p-1", Ct));

        Assert.Equal(new SandboxPart("p-1", 4.5m), part.Value);
        Assert.Empty(_transport.Sent);
        Assert.Equal(StandInPlace.Sandbox, host.Services.GetRequiredService<ProviderDev>().Place);
    }

    [Fact]
    public async Task A_Host_in_the_environment_named_Sandbox_that_composes_no_sandbox_reaches_its_vendors()
    {
        _transport.Then(HttpStatusCode.OK, """{"number":"p-1","price":2}""");
        await using var host = await StartedAsync("Sandbox", s => Stood(s, (_, _) => throw new InvalidOperationException("asked")), sandbox: false);

        var part = await Charging(() => host.Services.GetRequiredService<SandboxStood>().PartAsync("p-1", Ct));

        Assert.Equal(2m, part.Value.Price);
        Assert.Single(_transport.Sent);
        Assert.Equal(StandInPlace.None, host.Services.GetRequiredService<ProviderDev>().Place);
        Assert.Null(host.Services.GetService<IStandInStore>());
    }

    [Theory]
    [InlineData(DevProviders.Variable, "sandbox_stood=off")]
    [InlineData(DevProviders.Variable, ";;not a choice")]
    [InlineData(DevProviders.RecordingsVariable, "/tmp/recordings")]
    public async Task The_sandbox_refuses_each_of_a_runs_choices_at_start(string variable, string value)
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Sandbox", s => Stood(s, (_, _) => null), variables: new() { [variable] = value }));

        Assert.Contains($"The Host is handed {variable} in the sandbox", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: unset LEVEE_DEV_PROVIDERS and LEVEE_DEV_RECORDINGS in the sandbox's environment", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_sandbox_with_no_run_still_refuses_a_stood_in_provider_sent_under_a_grant()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Sandbox", s =>
        {
            Stood(s, (_, _) => null);
            s.AddKeyedSingleton<ProviderGrants>("Levee.Http:Levee.Tests.SandboxStood", (_, _) => null!);
        }));

        Assert.Contains("sandbox_stood (every action) is sent under a connection's OAuth grant", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_sandbox_refuses_a_real_vendor_at_start_and_on_a_Host_never_started()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Sandbox", Real));
        Assert.Contains("sandbox_real reaches the vendor itself (Dev = DevUses.Real), and the Host runs in the sandbox", refused.Message, StringComparison.Ordinal);

        using var built = Built("Sandbox", Real);
        var unsent = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => built.GetRequiredService<SandboxReal>().PartAsync("p-1", Ct)));

        Assert.StartsWith("sandbox_real parts.read would reach the vendor itself", unsent.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_providers_read_reaches_the_emulator_its_settings_name_and_its_delivery_is_captured()
    {
        _transport.Then(HttpStatusCode.OK, """{"number":"p-1","price":2}""");
        await using var host = await StartedAsync("Sandbox", Local);
        var local = host.Services.GetRequiredService<SandboxLocal>();

        var part = await Charging(() => local.PartAsync("p-1", Ct));
        var noted = await Charging(() => local.NoteAsync(Welcome, "note-1", Ct));

        Assert.Equal(2m, part.Value.Price);
        Assert.True(noted.IsSuccess);
        var read = Assert.Single(_transport.Sent);
        Assert.Equal("/v1/parts/p-1", read.Uri.AbsolutePath);
        // Its key isn't the sandbox's to send: a provider it captures any send of has none there.
        Assert.Null(read.Auth);
        var captured = Assert.Single(await _store.CapturedAsync(10, Ct));
        Assert.Equal(("sandbox_local", "notes.send", "Welcome"), (captured.Provider, captured.Action, captured.Subject));
    }

    [Theory]
    [InlineData("sandbox")]
    [InlineData("stand-in")]
    [InlineData("drop")]
    public async Task Every_delivery_is_captured_in_the_sandbox_and_none_is_sent(string way)
    {
        await using var host = await StartedAsync("Sandbox", s =>
        {
            switch (way)
            {
                case "sandbox":
                    Mail(s);
                    break;
                case "stand-in":
                    Stood(s, (_, _) => null);
                    break;
                default:
                    s.AddLeveeProvider<SandboxDropped>(http => http.BaseAddress = new Uri("https://dropped.test/"), o => o.RetryDelay = TimeSpan.Zero)
                        .ConfigurePrimaryHttpMessageHandler(() => _transport);
                    s.AddLeveeDelivery<SandboxDropped, SandboxNote>(nameof(SandboxDropped.NoteAsync), n => new DevDelivery([n.To]) { Subject = n.Subject });
                    break;
            }
        });

        var sent = await Charging(() => way switch
        {
            "sandbox" => host.Services.GetRequiredService<SandboxMail>().SendAsync(Welcome, "note-1", Ct),
            "stand-in" => host.Services.GetRequiredService<SandboxStood>().NoteAsync(Welcome, "note-1", Ct),
            _ => host.Services.GetRequiredService<SandboxDropped>().NoteAsync(Welcome, "note-1", Ct),
        });

        Assert.True(sent.IsSuccess);
        Assert.Empty(_transport.Sent);
        Assert.Equal("Welcome", Assert.Single(await _store.CapturedAsync(10, Ct)).Subject);
    }

    [Fact]
    public async Task Development_still_sends_a_vendor_sandbox_providers_delivery_to_its_test_mode()
    {
        _transport.Then(HttpStatusCode.Accepted);
        await using var host = await StartedAsync("Development", Mail, settings: new() { ["SandboxMail:Key"] = "test-mode-key" });

        var sent = await Charging(() => host.Services.GetRequiredService<SandboxMail>().SendAsync(Welcome, "note-1", Ct));

        Assert.True(sent.IsSuccess);
        Assert.Single(_transport.Sent);
    }

    [Fact]
    public async Task An_off_providers_delivery_fails_as_the_vendor_down_kept_as_refused_and_revealed_never()
    {
        await using var host = await StartedAsync("Sandbox", s =>
        {
            s.AddLeveeProvider<SandboxOff>(http => http.BaseAddress = new Uri("https://off.test/"), o => o.RetryDelay = TimeSpan.Zero)
                .ConfigurePrimaryHttpMessageHandler(() => _transport);
            s.AddLeveeDelivery<SandboxOff, SandboxNote, SandboxReceipt>(nameof(SandboxOff.TextAsync), n => new DevDelivery([n.To]) { Subject = n.Subject, CodeBearing = true },
                _ => new SandboxReceipt("sid-1"));
        });

        var down = await Charging(() => host.Services.GetRequiredService<SandboxOff>().TextAsync(Welcome, "text-1", Ct));

        Assert.Equal(LeveeErrors.ProviderUnavailable, down.Error!.Code);
        Assert.Empty(_transport.Sent);
        Assert.Single(await _store.CapturedAsync(10, Ct));
        Assert.Empty(await _store.CodesAsync("ada@example.com", 10, Ct));
    }

    [Fact]
    public async Task A_refused_capture_gives_way_to_the_first_that_isnt_which_then_stands()
    {
        await using var off = await StartedAsync("Sandbox", s =>
        {
            s.AddLeveeProvider<SandboxOff>(http => http.BaseAddress = new Uri("https://off.test/"), o => o.RetryDelay = TimeSpan.Zero)
                .ConfigurePrimaryHttpMessageHandler(() => _transport);
            s.AddLeveeDelivery<SandboxOff, SandboxNote, SandboxReceipt>(nameof(SandboxOff.TextAsync), n => new DevDelivery([n.To]) { CodeBearing = true }, _ => new SandboxReceipt("off"));
        });
        var answers = 0;
        await using var on = await StartedAsync("Sandbox", s => Local(s, _ => new SandboxReceipt($"sid-{++answers}")));

        Assert.False((await Charging(() => off.Services.GetRequiredService<SandboxOff>().TextAsync(Welcome, "text-1", Ct))).IsSuccess);
        // The same send, keyed alike, from a Host whose provider is back: one delivery, revealed, its receipt the first it kept.
        var sent = await Charging(() => on.Services.GetRequiredService<SandboxLocal>().TextAsync(Welcome, "text-1", Ct));
        var again = await Charging(() => on.Services.GetRequiredService<SandboxLocal>().TextAsync(Welcome, "text-1", Ct));

        Assert.Equal(("sid-1", "sid-1"), (sent.Value.Sid, again.Value.Sid));
        Assert.Single(await _store.CodesAsync("ADA@example.com ", 10, Ct));
    }

    [Fact]
    public async Task A_keyed_delivery_is_captured_once_through_two_Hosts_each_answered_the_first_answer()
    {
        var answers = 0;
        await using var first = await StartedAsync("Sandbox", s => Local(s, _ => new SandboxReceipt($"sid-{Interlocked.Increment(ref answers)}")));
        await using var second = await StartedAsync("Sandbox", s => Local(s, _ => new SandboxReceipt($"sid-{Interlocked.Increment(ref answers)}")));

        var one = await Charging(() => first.Services.GetRequiredService<SandboxLocal>().TextAsync(Welcome, "text-1", Ct));
        var two = await Charging(() => second.Services.GetRequiredService<SandboxLocal>().TextAsync(Welcome, "text-1", Ct));

        Assert.Equal("sid-1", one.Value.Sid);
        Assert.Equal("sid-1", two.Value.Sid);
        Assert.Single(await _store.CapturedAsync(10, Ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_capture_the_store_fails_is_sent_again_and_kept_once_answered_as_kept(bool kept)
    {
        var flaky = new FlakyStore(_store, keepsFirst: kept);
        var answers = 0;
        await using var host = await StartedAsync("Sandbox", s => Local(s, _ => new SandboxReceipt($"sid-{++answers}")), store: flaky);

        var sent = await Charging(() => host.Services.GetRequiredService<SandboxLocal>().TextAsync(Welcome, "text-1", Ct));

        Assert.True(sent.IsSuccess);
        Assert.Equal(2, flaky.Captures);
        Assert.Equal("sid-1", sent.Value.Sid);
        Assert.Single(await _store.CapturedAsync(10, Ct));
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task The_ordinary_key_registration_starts_in_the_sandbox_with_no_key_configured()
    {
        await using var host = await StartedAsync("Sandbox", Mail);

        Assert.True((await Charging(() => host.Services.GetRequiredService<SandboxMail>().SendAsync(Welcome, "note-1", Ct))).IsSuccess);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_key_configured_for_a_provider_the_sandbox_captures_refuses_the_start_naming_its_key_alone()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Sandbox", Mail, settings: new() { ["SandboxMail:Key"] = "sk-live-sentinel" }));

        Assert.Contains("sandbox_mail is stood in or captured in the sandbox, and its key is configured for it (SandboxMailKey)", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: unset SandboxMail:Key in the sandbox's configuration", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-live-sentinel", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_configured_for_a_provider_whose_reads_reach_an_emulator_refuses_the_start_for_its_captured_delivery()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Sandbox", Local, settings: new() { ["SandboxLocal:Key"] = "emulator-key" }));

        Assert.Contains("sandbox_local is stood in or captured in the sandbox, and its key is configured for it (SandboxLocalKey)", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("client-1", null, "SandboxTokens:ClientId")]
    [InlineData(null, "secret-1", "SandboxTokens:Secret")]
    public async Task A_keyed_client_configured_in_either_member_refuses_the_sandbox_and_none_starts_with_no_token_had(string? id, string? secret, string? named)
    {
        var settings = new Dictionary<string, string?> { ["SandboxTokens:TokenUrl"] = "https://auth.test/oauth/token", ["SandboxTokens:ClientId"] = id, ["SandboxTokens:Secret"] = secret };
        void Register(IServiceCollection s)
        {
            s.AddLeveeProvider<SandboxTokens>(http => http.BaseAddress = new Uri("https://tokens.test/"), o => o.RetryDelay = TimeSpan.Zero)
                .AddLeveeClientCredentials<SandboxTokensSettings, SandboxTokensClient>(t => t.TokenUrl!, c => c.ClientId, c => c.Secret)
                .ConfigurePrimaryHttpMessageHandler(() => _transport);
            s.AddHttpClient("Levee.Http:Levee.Tests.SandboxTokens:client_credentials").ConfigurePrimaryHttpMessageHandler(() => _transport);
            s.AddLeveeDelivery<SandboxTokens, SandboxNote>(nameof(SandboxTokens.NoteAsync), n => new DevDelivery([n.To]));
        }
        if (named is not null)
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Sandbox", Register, settings: settings));
            Assert.Contains($"its client's key is configured for it (SandboxTokensClient): a real credential has no place where nothing is sent to its vendor. Fix: unset {named}",
                refused.Message, StringComparison.Ordinal);
            return;
        }
        await using var host = await StartedAsync("Sandbox", Register, settings: settings);

        Assert.True((await Charging(() => host.Services.GetRequiredService<SandboxTokens>().NoteAsync(Welcome, "note-1", Ct))).IsSuccess);
        Assert.Empty(_transport.Sent);
    }

    [Theory]
    [InlineData(null, null, null, null)]
    [InlineData("client-1", null, null, "SandboxProjected:ClientId")]
    [InlineData(null, "secret-sentinel", null, "SandboxProjected:ClientSecret")]
    [InlineData(null, null, "signing-secret", null)]
    public async Task A_projected_client_configured_in_a_member_it_reads_refuses_the_sandbox_and_an_unrelated_secret_doesnt(string? id, string? secret, string? signing,
        string? named)
    {
        var settings = new Dictionary<string, string?>
        {
            ["SandboxProjected:TokenUrl"] = "https://auth.test/oauth/token", ["SandboxProjected:ClientId"] = id, ["SandboxProjected:ClientSecret"] = secret,
            ["SandboxProjected:Signing"] = signing,
        };
        void Register(IServiceCollection s) => Projected(s, p => new ClientCredentials(p.TokenUrl!, p.ClientId!, p.ClientSecret!));
        if (named is not null)
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Sandbox", Register, settings: settings));
            Assert.Contains($"its client is configured for it (SandboxProjectedSettings): a real credential has no place where nothing is sent to its vendor. Fix: unset {named}",
                refused.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("secret-sentinel", refused.Message, StringComparison.Ordinal);
            return;
        }
        await using var host = await StartedAsync("Sandbox", Register, settings: settings);

        Assert.True((await Charging(() => host.Services.GetRequiredService<SandboxProjected>().NoteAsync(Welcome, "note-1", Ct))).IsSuccess);
    }

    [Fact]
    public async Task A_projected_client_whose_members_cant_be_told_refuses_the_sandbox_with_the_keyed_overload_as_its_fix()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Sandbox",
            s => Projected(s, p => new ClientCredentials(p.TokenUrl!, "fixed-client", Environment.GetEnvironmentVariable("LEVEE_TEST_UNSET") ?? "fixed-secret"))));

        Assert.Contains("its client-credentials client is made by a projection of SandboxProjectedSettings Levee can't read "
            + "(it reads the client's id and secret from none of the record's members)", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: name the client's members, AddLeveeClientCredentials<SandboxProjectedSettings, <YourKey>>", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_collector_handed_to_a_sandbox_Host_is_refused_and_nothing_sinks_to_it()
    {
        var services = new ServiceCollection();
        DevSinks.Register(services, name => name switch
        {
            DevShapes.CollectorVariable => "http://127.0.0.1:5999/",
            DevShapes.TokenVariable => "t0ken",
            _ => null,
        }, _ => StandIns.SandboxEnvironment);
        using var provider = services.BuildServiceProvider();

        Assert.Null(provider.GetService<DevSink>());
        Assert.Null(provider.GetService<DevHandoff>());
    }

    private void Stood(IServiceCollection services, Func<string, StandInRequest, StandInAnswer?> answer)
    {
        services.AddLeveeProvider<SandboxStood>(http => http.BaseAddress = new Uri("https://stood.test/v1/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _transport);
        StandInRegistry.Add<SandboxStood>(services, typeof(SandboxStood), null, (_, action, request) => answer(action, request));
        services.AddLeveeDelivery<SandboxStood, SandboxNote>(nameof(SandboxStood.NoteAsync), n => new DevDelivery([n.To]) { Subject = n.Subject });
    }

    private void Real(IServiceCollection services) =>
        services.AddLeveeProvider<SandboxReal>(http => http.BaseAddress = new Uri("https://real.test/v1/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _transport);

    private void Local(IServiceCollection services) => Local(services, _ => new SandboxReceipt("sid"));

    private void Local(IServiceCollection services, Func<SandboxNote, SandboxReceipt> receipt)
    {
        services.AddLeveeProvider<SandboxLocal>(http => http.BaseAddress = new Uri("https://emulator.test/v1/"), o => o.RetryDelay = TimeSpan.Zero)
            .AddLeveeKey(ProviderKey.Bearer<SandboxLocalKey>(k => k.Key))
            .ConfigurePrimaryHttpMessageHandler(() => _transport);
        services.AddLeveeDelivery<SandboxLocal, SandboxNote>(nameof(SandboxLocal.NoteAsync), n => new DevDelivery([n.To]) { Subject = n.Subject });
        services.AddLeveeDelivery<SandboxLocal, SandboxNote, SandboxReceipt>(nameof(SandboxLocal.TextAsync), n => new DevDelivery([n.To]) { CodeBearing = true }, receipt);
    }

    // As Acme Mail's example registers it: its key on each send that reaches the vendor, its capture what the inbox shows.
    private void Mail(IServiceCollection services)
    {
        services.AddLeveeProvider<SandboxMail>(http => http.BaseAddress = new Uri("https://mail.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .AddLeveeKey(ProviderKey.Bearer<SandboxMailKey>(key => key.Key))
            .ConfigurePrimaryHttpMessageHandler(() => _transport);
        services.AddLeveeDelivery<SandboxMail, SandboxNote>(nameof(SandboxMail.SendAsync), n => new DevDelivery([n.To]) { Subject = n.Subject });
    }

    private void Projected(IServiceCollection services, Func<SandboxProjectedSettings, ClientCredentials> client)
    {
        services.AddLeveeProvider<SandboxProjected>(http => http.BaseAddress = new Uri("https://projected.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .AddLeveeClientCredentials(client)
            .ConfigurePrimaryHttpMessageHandler(() => _transport);
        StandInRegistry.Add<SandboxProjected>(services, typeof(SandboxProjected), null, (_, _, _) => null);
        services.AddLeveeDelivery<SandboxProjected, SandboxNote>(nameof(SandboxProjected.NoteAsync), n => new DevDelivery([n.To]));
    }

    private static readonly SettingsRecord[] Records = [MailKey, LocalKey, TokensSettings, TokensClient, ProjectedSettings];

    /// <summary>A Host as an app's is built, in <paramref name="environment"/>, composing Levee.Sandbox unless <paramref name="sandbox"/> says not.</summary>
    private HostApplicationBuilder Builder(string environment, Action<IServiceCollection> register, bool sandbox, Dictionary<string, string?>? settings,
        Dictionary<string, string>? variables, IStandInStore? store)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment, DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(settings ?? []);
        SettingsBinding.Add(builder.Services, builder.Configuration, Records);
        builder.Services.AddSingleton(new DevProviderVariables(name => variables?.GetValueOrDefault(name)));
        builder.Services.AddSingleton<IVendorKeyring>(FixedVendorKeyring.Testing);
        if (sandbox)
        {
            builder.Services.AddSingleton(new SandboxDeclared(_ => store ?? _store));
        }
        register(builder.Services);
        return builder;
    }

    private ServiceProvider Built(string environment, Action<IServiceCollection> register) =>
        (ServiceProvider)Builder(environment, register, sandbox: true, null, null, null).Build().Services;

    private async Task<Started> StartedAsync(string environment, Action<IServiceCollection> register, bool sandbox = true, Dictionary<string, string?>? settings = null,
        Dictionary<string, string>? variables = null, IStandInStore? store = null)
    {
        var host = Builder(environment, register, sandbox, settings, variables, store).Build();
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

    /// <summary>A store whose first capture fails: before it keeps anything, or once it has, its acknowledgement lost.</summary>
    private sealed class FlakyStore(MemoryStandInStore store, bool keepsFirst) : IStandInStore
    {
        private int _captures;

        public int Captures => _captures;

        public async ValueTask<byte[]?> CaptureAsync(CapturedDelivery delivery, CancellationToken ct)
        {
            if (Interlocked.Increment(ref _captures) == 1)
            {
                if (keepsFirst)
                {
                    await store.CaptureAsync(delivery, ct);
                }
                throw new TimeoutException("The store didn't answer.");
            }
            return await store.CaptureAsync(delivery, ct);
        }

        public ValueTask<string?> ScenarioAsync(string provider, CancellationToken ct) => store.ScenarioAsync(provider, ct);

        public ValueTask ChooseAsync(string provider, string? scenario, CancellationToken ct) => store.ChooseAsync(provider, scenario, ct);

        public ValueTask<StandInState> StateAsync(string provider, string person, CancellationToken ct) => store.StateAsync(provider, person, ct);

        public ValueTask<bool> KeepAsync(string provider, string person, string state, string generation, CancellationToken ct) =>
            store.KeepAsync(provider, person, state, generation, ct);

        public ValueTask ResetAsync(string provider, string? person, CancellationToken ct) => store.ResetAsync(provider, person, ct);

        public ValueTask<string> GenerationAsync(string provider, CancellationToken ct) => store.GenerationAsync(provider, ct);

        public ValueTask<IReadOnlyList<DevSend>> CapturedAsync(int last, CancellationToken ct) => store.CapturedAsync(last, ct);

        public ValueTask<IReadOnlyList<DevSend>> CodesAsync(string to, int last, CancellationToken ct) => store.CodesAsync(to, last, ct);
    }
}
