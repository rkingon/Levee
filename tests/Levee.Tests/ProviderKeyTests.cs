using System.Net;
using System.Net.Sockets;
using Levee.Generated;
using Levee.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;

namespace Levee.Tests;

/// <summary>A vendor of deliveries whose own key is a record of its own: Development captures each send and never asks for the key.</summary>
[Provider("keyed_mail", Dev = DevUses.StandIn)]
internal sealed class KeyedMailer(ProviderClient<KeyedMailer> mail)
{
    [ProviderAction("messages.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> SendAsync(KeyedMessage message, string key, CancellationToken ct) =>
        mail.SendAsync<Unit>(ProviderRequest.Post("messages", message).WithIdempotencyKey(key), ct);
}

/// <summary>A delivery beside a read, one provider: the read stood in, or refused for want of a stand-in.</summary>
[Provider("keyed_mixed", Dev = DevUses.StandIn)]
internal sealed class KeyedMixed(ProviderClient<KeyedMixed> mail)
{
    [ProviderAction("messages.send", Acts.ByKey), Delivers(DeliveryChannel.Email)]
    public Task<Result<Unit>> SendAsync(KeyedMessage message, string key, CancellationToken ct) =>
        mail.SendAsync<Unit>(ProviderRequest.Post("messages", message).WithIdempotencyKey(key), ct);

    [ProviderAction("lists.read", Acts.Reads)]
    public Task<Result<KeyedList>> ListAsync(CancellationToken ct) => mail.SendAsync<KeyedList>(ProviderRequest.Get("lists"), ct);

    [ProviderAction("lists.read_marked", Acts.Reads)]
    public Task<Result<KeyedList>> ListMarkedAsync(string mark, CancellationToken ct) =>
        mail.SendAsync<KeyedList>(ProviderRequest.Get("lists").WithHeader("X-Mail-Key", mark), ct);

    [ProviderAction("lists.read_queried", Acts.Reads)]
    public Task<Result<KeyedList>> ListQueriedAsync(string page, CancellationToken ct) =>
        mail.SendAsync<KeyedList>(ProviderRequest.Get("lists").WithQuery("page", page), ct);

    [ProviderAction("lists.read_for", Acts.Reads)]
    public Task<Result<KeyedList>> ListForAsync(ProviderCredential credential, CancellationToken ct) =>
        mail.SendAsync<KeyedList>(ProviderRequest.Get("lists").WithCredential(credential), ct);
}

/// <summary>A beacon dropped in Development: every send answered as sent, nothing leaving.</summary>
[Provider("keyed_beacon", Dev = DevUses.Drop)]
internal sealed class KeyedBeacon(ProviderClient<KeyedBeacon> beacon)
{
    [ProviderAction("hits.send", Acts.Idempotently)]
    public Task<Result<Unit>> HitAsync(CancellationToken ct) => beacon.SendAsync<Unit>(ProviderRequest.Put("hits/1", new KeyedList(1)), ct);
}

/// <summary>A vendor authenticated by client credentials, its client a key record of its own.</summary>
[Provider("keyed_tokens", Dev = DevUses.StandIn)]
internal sealed class KeyedTokens(ProviderClient<KeyedTokens> notes)
{
    [ProviderAction("notes.send", Acts.ByKey), Delivers(DeliveryChannel.Other)]
    public Task<Result<Unit>> SendAsync(KeyedMessage message, string key, CancellationToken ct) =>
        notes.SendAsync<Unit>(ProviderRequest.Post("notes", message).WithIdempotencyKey(key), ct);
}

internal sealed record KeyedMessage(string To, string Subject);

internal sealed record KeyedList(int Count);

/// <summary>Keyed mail's key, its configuration key KeyedMail:Key: nothing else is made from it.</summary>
[Settings("KeyedMail", KeyOf = typeof(KeyedMailer))]
internal sealed partial record KeyedMailKey([property: Secret] string Key, string? Account = null);

[Settings("KeyedMixed", KeyOf = typeof(KeyedMixed))]
internal sealed partial record KeyedMixedKey([property: Secret] string Key, string? Account = null);

[Settings("KeyedBeacon", KeyOf = typeof(KeyedBeacon))]
internal sealed partial record KeyedBeaconKey([property: Secret] string Key);

/// <summary>The token endpoint, an address every exchange needs, beside the client it exchanges under the same section.</summary>
[Settings("KeyedTokens")]
internal sealed record KeyedTokensSettings(Uri? TokenUrl);

[Settings("KeyedTokens", KeyOf = typeof(KeyedTokens))]
internal sealed partial record KeyedTokensClient(string ClientId, [property: Secret] string Secret);

/// <summary>A key record whose member isn't marked a secret: refused as the key is declared.</summary>
[Settings("KeyedPlain", KeyOf = typeof(KeyedMailer))]
internal sealed record KeyedPlainKey(string Key);

/// <summary>A handler that takes the key record from the container, as an authentication handler used to.</summary>
internal sealed class KeyedHandler(KeyedMailKey key) : DelegatingHandler
{
    public KeyedMailKey Key => key;
}

/// <summary>
/// A provider's own key (<c>KeyOf</c> + <c>AddLeveeKey</c>): where Development answers every send itself, the Host starts
/// without it, nothing reads it and nothing leaves; where a send may reach the vendor, it's asked for as the Host starts and
/// put on that send alone.
/// </summary>
[Collection(nameof(DevCaptureAlone))]
public sealed class ProviderKeyTests : IDisposable
{
    private readonly Transport _transport = new();
    private readonly RecordingSink _sink = new();
    private readonly Listener _listener = new();
    private readonly string _recordings = Directory.CreateTempSubdirectory("levee-key-recordings-").FullName;

    public void Dispose()
    {
        _transport.Dispose();
        _sink.Dispose();
        _listener.Dispose();
        Directory.Delete(_recordings, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly KeyedMessage Welcome = new("ada@example.com", "Welcome");

    private static readonly SettingsRecord MailKey = new(typeof(KeyedMailKey), "KeyedMail",
        [new Setting("Key", typeof(string), true, true), new Setting("Account", typeof(string), false, false)],
        v => new KeyedMailKey((string)v[0]!, (string?)v[1])) { KeyOf = typeof(KeyedMailer) };

    private static readonly SettingsRecord MixedKey = new(typeof(KeyedMixedKey), "KeyedMixed",
        [new Setting("Key", typeof(string), true, true), new Setting("Account", typeof(string), false, false)],
        v => new KeyedMixedKey((string)v[0]!, (string?)v[1])) { KeyOf = typeof(KeyedMixed) };

    private static readonly SettingsRecord BeaconKey = new(typeof(KeyedBeaconKey), "KeyedBeacon",
        [new Setting("Key", typeof(string), true, true)], v => new KeyedBeaconKey((string)v[0]!)) { KeyOf = typeof(KeyedBeacon) };

    private static readonly SettingsRecord TokensSettings = new(typeof(KeyedTokensSettings), "KeyedTokens",
        [new Setting("TokenUrl", typeof(Uri), true, false)], v => new KeyedTokensSettings((Uri)v[0]!));

    private static readonly SettingsRecord TokensClient = new(typeof(KeyedTokensClient), "KeyedTokens",
        [new Setting("ClientId", typeof(string), true, false), new Setting("Secret", typeof(string), true, true)],
        v => new KeyedTokensClient((string)v[0]!, (string)v[1]!)) { KeyOf = typeof(KeyedTokens) };

    /// <summary>An address shared by mail and anything else the app sends through: ordinary settings, read wherever they're taken.</summary>
    private sealed record SharedMail(Uri Url, string Key);

    private static readonly SettingsRecord Shared = new(typeof(SharedMail), "SharedMail",
        [new Setting("Url", typeof(Uri), true, false), new Setting("Key", typeof(string), true, true)], v => new SharedMail((Uri)v[0]!, (string)v[1]!));

    [Fact]
    public async Task A_captured_provider_starts_without_its_key_reads_it_never_and_sends_nothing()
    {
        await using var host = await StartedAsync("Development", [], s => s.AddLeveeProvider<KeyedMailer>(http => http.BaseAddress = _listener.Address)
            .AddLeveeKey(ProviderKey.Bearer<KeyedMailKey>(key => key.Key)), MailKey);

        var sent = await Charging(() => host.Services.GetRequiredService<KeyedMailer>().SendAsync(Welcome, "welcome-1", Ct));

        Assert.True(sent.IsSuccess);
        Assert.Equal("Welcome", Assert.Single(_sink.Sends).Subject);
        Assert.Equal(0, _listener.Accepted);
        Assert.Equal(0, host.Reads);
        // Its transport is refused, never connected: a send that reached it would fail, not leave.
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Transport(host, "KeyedMailer").SendAsync(new HttpRequestMessage(HttpMethod.Post, _listener.Address), Ct));
        Assert.StartsWith("keyed_mail is answered in Development without its vendor, and a send of it reached its transport", refused.Message, StringComparison.Ordinal);
        Assert.Equal(0, _listener.Accepted);
    }

    [Fact]
    public async Task A_provider_whose_delivery_beside_a_read_is_answered_in_process_starts_without_its_key_whatever_answers_the_read()
    {
        await using var host = await StartedAsync("Development", [], s => s.AddLeveeProvider<KeyedMixed>(http => http.BaseAddress = _listener.Address, o => o.RetryDelay = TimeSpan.Zero)
            .AddLeveeKey(ProviderKey.Bearer<KeyedMixedKey>(key => key.Key)), MixedKey);

        var sent = await Charging(() => host.Services.GetRequiredService<KeyedMixed>().SendAsync(Welcome, "welcome-1", Ct));
        // No stand-in answers the read: refused in Development, still never sent.
        var unanswered = await Assert.ThrowsAsync<InvalidOperationException>(() => Charging(() => host.Services.GetRequiredService<KeyedMixed>().ListAsync(Ct)));

        Assert.True(sent.IsSuccess);
        Assert.StartsWith("keyed_mixed is answered by a stand-in in Development, and KeyedMixed has none", unanswered.Message, StringComparison.Ordinal);
        Assert.Equal((0, 0), (_listener.Accepted, host.Reads));
    }

    [Fact]
    public async Task A_provider_off_for_the_run_or_dropped_starts_without_its_key_and_sends_nothing()
    {
        await using var off = await StartedAsync("Development", [], s => s.AddLeveeProvider<KeyedMixed>(http => http.BaseAddress = _listener.Address, o => o.RetryDelay = TimeSpan.Zero)
            .AddLeveeKey(ProviderKey.Bearer<KeyedMixedKey>(key => key.Key)), [MixedKey], run: "keyed_mixed=off");
        await using var dropped = await StartedAsync("Development", [], s => s.AddLeveeProvider<KeyedBeacon>(http => http.BaseAddress = _listener.Address)
            .AddLeveeKey(ProviderKey.Bearer<KeyedBeaconKey>(key => key.Key)), BeaconKey);

        var down = await Charging(() => off.Services.GetRequiredService<KeyedMixed>().ListAsync(Ct));
        var hit = await Charging(() => dropped.Services.GetRequiredService<KeyedBeacon>().HitAsync(Ct));

        Assert.False(down.IsSuccess);
        Assert.True(hit.IsSuccess);
        Assert.Equal((0, 0, 0), (_listener.Accepted, off.Reads, dropped.Reads));
    }

    [Fact]
    public async Task A_captured_provider_authenticated_by_a_keyed_client_has_no_token_and_reads_no_client()
    {
        var address = new Uri($"https://127.0.0.1:{_listener.Port}/");
        await using var host = await StartedAsync("Development", new() { ["KeyedTokens:TokenUrl"] = $"{address}oauth/token" }, s =>
        {
            s.AddLeveeProvider<KeyedTokens>(http => http.BaseAddress = address)
                .AddLeveeClientCredentials<KeyedTokensSettings, KeyedTokensClient>(settings => settings.TokenUrl!, client => client.ClientId, client => client.Secret);
            s.AddLeveeDelivery<KeyedTokens, KeyedMessage>(nameof(KeyedTokens.SendAsync), m => new DevDelivery([m.To]) { Subject = m.Subject });
        }, TokensSettings, TokensClient);

        var sent = await Charging(() => host.Services.GetRequiredService<KeyedTokens>().SendAsync(Welcome, "note-1", Ct));
        // Its token's client made, as an exchange would make it, reads nothing either.
        _ = host.Services.GetRequiredService<IHttpClientFactory>().CreateClient("Levee.Http:Levee.Tests.KeyedTokens:client_credentials");

        Assert.True(sent.IsSuccess);
        Assert.Equal((0, 0), (_listener.Accepted, host.Reads));
    }

    [Theory]
    [InlineData(TokenEndpointAuthentication.Basic)]
    [InlineData(TokenEndpointAuthentication.Body)]
    public async Task A_keyed_client_is_exchanged_with_its_members_where_the_provider_reaches_its_vendor(TokenEndpointAuthentication authentication)
    {
        await using var host = await StartedAsync("Production", new()
        {
            ["KeyedTokens:TokenUrl"] = "https://auth.test/oauth/token",
            ["KeyedTokens:ClientId"] = "client-1",
            ["KeyedTokens:Secret"] = "secret-1",
        }, s =>
        {
            s.AddLeveeProvider<KeyedTokens>(http => http.BaseAddress = new Uri("https://notes.test/"), o => o.RetryDelay = TimeSpan.Zero)
                .AddLeveeClientCredentials<KeyedTokensSettings, KeyedTokensClient>(settings => settings.TokenUrl!, client => client.ClientId, client => client.Secret,
                    o => o.Authentication = authentication)
                .ConfigurePrimaryHttpMessageHandler(() => _transport);
            s.AddHttpClient("Levee.Http:Levee.Tests.KeyedTokens:client_credentials").ConfigurePrimaryHttpMessageHandler(() => _transport);
            s.AddLeveeDelivery<KeyedTokens, KeyedMessage>(nameof(KeyedTokens.SendAsync), m => new DevDelivery([m.To]));
        }, TokensSettings, TokensClient);
        _transport.Then(HttpStatusCode.OK, """{"access_token":"tok-1","token_type":"Bearer","expires_in":3600}""").Then(HttpStatusCode.Accepted);

        var sent = await Charging(() => host.Services.GetRequiredService<KeyedTokens>().SendAsync(Welcome, "note-1", Ct));

        Assert.True(sent.IsSuccess);
        var (exchange, send) = (_transport.Sent.First(), _transport.Sent.Last());
        if (authentication == TokenEndpointAuthentication.Body)
        {
            Assert.Contains("client_id=client-1", exchange.Body, StringComparison.Ordinal);
            Assert.Contains("client_secret=secret-1", exchange.Body, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal($"Basic {Convert.ToBase64String("client-1:secret-1"u8)}", exchange.Auth);
        }
        Assert.Equal("Bearer tok-1", send.Auth);
    }

    [Fact]
    public async Task A_keyed_clients_token_endpoint_takes_no_handler_of_the_apps()
    {
        await using var host = await StartedAsync("Production", new()
        {
            ["KeyedTokens:TokenUrl"] = "https://auth.test/oauth/token",
            ["KeyedTokens:ClientId"] = "client-1",
            ["KeyedTokens:Secret"] = "secret-1",
        }, s =>
        {
            s.AddLeveeProvider<KeyedTokens>(http => http.BaseAddress = new Uri("https://notes.test/"))
                .AddLeveeClientCredentials<KeyedTokensSettings, KeyedTokensClient>(settings => settings.TokenUrl!, client => client.ClientId, client => client.Secret);
            s.AddHttpClient("Levee.Http:Levee.Tests.KeyedTokens:client_credentials").AddHttpMessageHandler(() => new ApiKey());
        }, TokensSettings, TokensClient);

        var refused = Assert.Throws<InvalidOperationException>(() => host.Services.GetRequiredService<IHttpClientFactory>().CreateClient("Levee.Http:Levee.Tests.KeyedTokens:client_credentials"));

        Assert.StartsWith("keyed_tokens's token endpoint takes a handler of the app's, ApiKey", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_keyed_client_its_record_may_leave_empty_is_refused_as_the_Host_starts()
    {
        var optional = new SettingsRecord(typeof(KeyedTokensClient), "KeyedTokens",
            [new Setting("ClientId", typeof(string), false, false), new Setting("Secret", typeof(string), true, true)],
            v => new KeyedTokensClient((string)v[0]!, (string)v[1]!)) { KeyOf = typeof(KeyedTokens) };

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Production",
            new() { ["KeyedTokens:TokenUrl"] = "https://auth.test/oauth/token", ["KeyedTokens:Secret"] = "secret-1" },
            s => s.AddLeveeProvider<KeyedTokens>(http => http.BaseAddress = new Uri("https://notes.test/"))
                .AddLeveeClientCredentials<KeyedTokensSettings, KeyedTokensClient>(settings => settings.TokenUrl!, client => client.ClientId, client => client.Secret),
            TokensSettings, optional));

        Assert.Contains("KeyedTokensClient's ClientId can't be sent as the provider's key: it's unset", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_keyed_clients_token_endpoint_takes_no_wrapper_of_its_transport()
    {
        await using var host = await StartedAsync("Production", new()
        {
            ["KeyedTokens:TokenUrl"] = "https://auth.test/oauth/token",
            ["KeyedTokens:ClientId"] = "client-1",
            ["KeyedTokens:Secret"] = "secret-1",
        }, s =>
        {
            s.AddLeveeProvider<KeyedTokens>(http => http.BaseAddress = new Uri("https://notes.test/"), o => o.RetryDelay = TimeSpan.Zero)
                .AddLeveeClientCredentials<KeyedTokensSettings, KeyedTokensClient>(settings => settings.TokenUrl!, client => client.ClientId, client => client.Secret)
                .ConfigurePrimaryHttpMessageHandler(() => _transport);
            s.AddHttpClient("Levee.Http:Levee.Tests.KeyedTokens:client_credentials").ConfigurePrimaryHttpMessageHandler(() => new ApiKey { InnerHandler = _transport });
            s.AddLeveeDelivery<KeyedTokens, KeyedMessage>(nameof(KeyedTokens.SendAsync), m => new DevDelivery([m.To]));
        }, TokensSettings, TokensClient);

        var refused = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Charging(() => host.Services.GetRequiredService<KeyedTokens>().SendAsync(Welcome, "note-1", Ct)));

        Assert.StartsWith("keyed_tokens's token endpoint takes a handler of the app's, ApiKey", refused.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    [Theory]
    [InlineData("Production", null)]
    [InlineData("Development", "keyed_mail=real")]
    public async Task Where_a_send_may_reach_the_vendor_the_key_is_asked_for_as_the_Host_starts_and_sent(string environment, string? run)
    {
        var unset = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync(environment, [], Keyed, [MailKey], run));
        await using var host = await StartedAsync(environment, new() { ["KeyedMail:Key"] = "k-1" }, Keyed, [MailKey], run);
        _transport.Then(HttpStatusCode.Accepted);

        var sent = await Charging(() => host.Services.GetRequiredService<KeyedMailer>().SendAsync(Welcome, "welcome-1", Ct));

        Assert.Contains("KeyedMail:Key (KeyedMail__Key), KeyedMailKey.Key: unset", unset.Message, StringComparison.Ordinal);
        Assert.True(sent.IsSuccess);
        Assert.Equal("Bearer k-1", Assert.Single(_transport.Sent).Auth);
    }

    [Fact]
    public async Task A_recorded_run_puts_the_key_on_the_send_nothing_was_saved_for_and_on_no_replay()
    {
        await using var host = await StartedAsync("Development", new() { ["KeyedMail:Key"] = "k-1" }, Keyed, [MailKey], "keyed_mail=record");
        _transport.Then(HttpStatusCode.Accepted);

        var first = await Charging(() => host.Services.GetRequiredService<KeyedMailer>().SendAsync(Welcome, "welcome-1", Ct));
        var replayed = await Charging(() => host.Services.GetRequiredService<KeyedMailer>().SendAsync(Welcome, "welcome-1", Ct));

        Assert.True(first.IsSuccess && replayed.IsSuccess);
        Assert.Equal("Bearer k-1", Assert.Single(_transport.Sent).Auth);
        // A recorded run may reach the vendor, so its start asks for the key whether or not a send then replays.
        await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Development", [], Keyed, [MailKey], "keyed_mail=record"));
    }

    [Fact]
    public async Task A_key_goes_where_its_vendor_reads_it_and_comes_off_again()
    {
        await using var host = await StartedAsync("Production", new() { ["KeyedMixed:Key"] = "k-1", ["KeyedMixed:Account"] = "acct" },
            s => s.AddLeveeProvider<KeyedMixed>(http => http.BaseAddress = new Uri("https://mail.test/v1/"))
                .AddLeveeKey(ProviderKey.Query<KeyedMixedKey>("api_key", key => key.Key)).ConfigurePrimaryHttpMessageHandler(() => _transport), MixedKey);
        await using var basic = await StartedAsync("Production", new() { ["KeyedMixed:Key"] = "k-1", ["KeyedMixed:Account"] = "acct" },
            s => s.AddLeveeProvider<KeyedMixed>(http => http.BaseAddress = new Uri("https://mail.test/v1/"))
                .AddLeveeKey(ProviderKey.Basic<KeyedMixedKey>(key => key.Account, key => key.Key)).ConfigurePrimaryHttpMessageHandler(() => _transport), MixedKey);
        HttpRequestMessage? seen = null;
        _transport.Then((request, _) =>
        {
            seen = request;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"count":2}""", System.Text.Encoding.UTF8, "application/json") });
        }).Then(HttpStatusCode.OK, """{"count":3}""");

        var queried = await host.Services.GetRequiredService<KeyedMixed>().ListQueriedAsync("2", Ct);
        var authorized = await basic.Services.GetRequiredService<KeyedMixed>().ListAsync(Ct);

        Assert.Equal((2, 3), (queried.Value.Count, authorized.Value.Count));
        Assert.Equal("https://mail.test/v1/lists?page=2&api_key=k-1", _transport.Sent.First().Uri.AbsoluteUri);
        Assert.Equal("https://mail.test/v1/lists?page=2", seen!.RequestUri!.AbsoluteUri);
        Assert.Equal($"Basic {Convert.ToBase64String("acct:k-1"u8)}", _transport.Sent.Last().Auth);
    }

    [Fact]
    public async Task A_send_already_carrying_the_keys_header_is_refused_and_one_with_its_own_credential_carries_that()
    {
        await using var host = await StartedAsync("Production", new() { ["KeyedMixed:Key"] = "k-1" },
            s => s.AddLeveeProvider<KeyedMixed>(http => http.BaseAddress = new Uri("https://mail.test/"))
                .AddLeveeKey(ProviderKey.Header<KeyedMixedKey>("X-Mail-Key", key => key.Key)).ConfigurePrimaryHttpMessageHandler(() => _transport), MixedKey);
        _transport.Then(HttpStatusCode.OK, """{"count":1}""");
        var mail = host.Services.GetRequiredService<KeyedMixed>();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => mail.ListMarkedAsync("mine", Ct));
        var own = await mail.ListForAsync(ProviderCredential.Bearer("conn-acme", "tenant-token"), Ct);

        Assert.StartsWith("keyed_mixed lists.read_marked carries the provider's key in X-Mail-Key, and the request has it already", refused.Message, StringComparison.Ordinal);
        Assert.True(own.IsSuccess);
        var sent = Assert.Single(_transport.Sent);
        Assert.Equal("Bearer tenant-token", sent.Auth);
        Assert.Equal(0, _transport.ApiKeys.Single());
    }

    [Fact]
    public async Task A_key_that_cant_be_read_as_the_send_leaves_fails_it_before_the_wire()
    {
        // Composed without a Host's start (a Tool's, a test's): what the start would have refused is refused as the send leaves.
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IHostEnvironment>(new Environment("Production"));
        SettingsBinding.Add(services, new ConfigurationBuilder().Build(), MixedKey);
        services.AddLeveeProvider<KeyedMixed>(http => http.BaseAddress = new Uri("https://mail.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .AddLeveeKey(ProviderKey.Bearer<KeyedMixedKey>(key => key.Key)).ConfigurePrimaryHttpMessageHandler(() => _transport);
        await using var provider = services.BuildServiceProvider();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => provider.GetRequiredService<KeyedMixed>().ListAsync(Ct));

        Assert.Contains("KeyedMixed:Key (KeyedMixed__Key), KeyedMixedKey.Key: unset", refused.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_key_goes_to_its_registrations_address_alone()
    {
        await using var host = await StartedAsync("Production", new() { ["KeyedMixed:Key"] = "k-1" },
            s => s.AddLeveeProvider<KeyedMixed>(http => http.BaseAddress = new Uri("https://mail.test/"))
                .AddLeveeKey(ProviderKey.Bearer<KeyedMixedKey>(key => key.Key))
                .ConfigureHttpClient(http => http.BaseAddress = new Uri("https://elsewhere.test/"))
                .ConfigurePrimaryHttpMessageHandler(() => _transport), MixedKey);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.Services.GetRequiredService<KeyedMixed>().ListAsync(Ct));

        Assert.StartsWith("keyed_mixed lists.read is addressed to https://elsewhere.test, and its key goes only to the address its registration made, https://mail.test",
            refused.Message, StringComparison.Ordinal);
        Assert.Empty(_transport.Sent);
    }

    [Fact]
    public async Task A_shared_record_holding_a_captured_providers_key_is_still_asked_for_and_told_how_to_split()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Development", [],
            s => s.AddLeveeProvider<KeyedMailer>(http => http.BaseAddress = _listener.Address), Shared));

        Assert.Contains("SharedMail:Key (SharedMail__Key), SharedMail.Key: unset", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: set each", refused.Message, StringComparison.Ordinal);
        Assert.Contains("SharedMail:Key is a secret, and Development answers keyed_mail here without the vendor", refused.Message, StringComparison.Ordinal);
        Assert.Contains("[Settings(\"SharedMail\", KeyOf = typeof(<YourProviderApi>))] internal sealed partial record <YourProviderKey>([property: Secret] string Key)",
            refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_secret_where_no_provider_is_captured_is_asked_for_without_the_split()
    {
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Production", [],
            s => s.AddLeveeProvider<KeyedMailer>(http => http.BaseAddress = _listener.Address), Shared));

        Assert.Contains("SharedMail:Key (SharedMail__Key), SharedMail.Key: unset", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("KeyOf", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_record_taken_from_the_container_is_refused_and_one_no_registration_sends_is_named()
    {
        var unread = await Assert.ThrowsAsync<InvalidOperationException>(() => StartedAsync("Development", [],
            s => s.AddLeveeProvider<KeyedMailer>(http => http.BaseAddress = _listener.Address), MailKey));
        await using var host = await StartedAsync("Development", [], s =>
        {
            Keyed(s);
            s.AddTransient<KeyedHandler>();
        }, MailKey);

        var taken = Assert.Throws<InvalidOperationException>(() => host.Services.GetRequiredService<KeyedHandler>());

        Assert.Contains("KeyedMailKey is KeyedMailer's key (KeyOf = typeof(KeyedMailer)), and no registration of KeyedMailer reads it", unread.Message, StringComparison.Ordinal);
        Assert.StartsWith("KeyedMailKey is KeyedMailer's key (KeyOf = typeof(KeyedMailer)), and something took it from the container", taken.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_key_is_declared_on_its_providers_record_by_a_secret_member_selected_as_itself()
    {
        var services = new ServiceCollection();
        var mail = services.AddLeveeProvider<KeyedMailer>(http => http.BaseAddress = new Uri("https://mail.test/"));

        Assert.StartsWith("SharedMail is read as a provider's key, and it isn't one",
            Assert.Throws<ArgumentException>(() => ProviderKey.Bearer<SharedMail>(s => s.Key)).Message, StringComparison.Ordinal);
        Assert.StartsWith("KeyedPlainKey.Key is what a provider's key sends, and it isn't a [Secret]",
            Assert.Throws<ArgumentException>(() => ProviderKey.Bearer<KeyedPlainKey>(k => k.Key)).Message, StringComparison.Ordinal);
        Assert.Contains("doesn't select one of KeyedMailKey's settings as itself",
            Assert.Throws<ArgumentException>(() => ProviderKey.Bearer<KeyedMailKey>(k => k.Key.Trim())).Message, StringComparison.Ordinal);
        Assert.StartsWith("KeyedMailKey's key names the header Host",
            Assert.Throws<ArgumentException>(() => ProviderKey.Header<KeyedMailKey>("Host", k => k.Key)).Message, StringComparison.Ordinal);
        Assert.StartsWith("KeyedMixedKey is KeyedMixed's key (KeyOf = typeof(KeyedMixed)), and it's registered for KeyedMailer",
            Assert.Throws<InvalidOperationException>(() => mail.AddLeveeKey(ProviderKey.Bearer<KeyedMixedKey>(k => k.Key))).Message, StringComparison.Ordinal);
        mail.AddLeveeKey(ProviderKey.Bearer<KeyedMailKey>(k => k.Key));
        Assert.StartsWith("keyed_mail's key is registered twice",
            Assert.Throws<InvalidOperationException>(() => mail.AddLeveeKey(ProviderKey.Bearer<KeyedMailKey>(k => k.Key))).Message, StringComparison.Ordinal);
        Assert.StartsWith("keyed_mail's own sends are authenticated by AddLeveeKey and by AddLeveeClientCredentials",
            Assert.Throws<InvalidOperationException>(() => mail.AddLeveeClientCredentials<KeyedTokensSettings>(s => new ClientCredentials(s.TokenUrl!, "id", "secret"))).Message,
            StringComparison.Ordinal);
        Assert.StartsWith("KeyedTokensClient is KeyedTokens's key (KeyOf = typeof(KeyedTokens)), and AddLeveeClientCredentials hands it to a function of the app's",
            Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<KeyedTokens>(http => http.BaseAddress = new Uri("https://notes.test/"))
                .AddLeveeClientCredentials<KeyedTokensClient>(c => new ClientCredentials(new Uri("https://auth.test/token"), c.ClientId, c.Secret))).Message, StringComparison.Ordinal);
        Assert.StartsWith("KeyedMailKey is KeyedMailer's key (KeyOf = typeof(KeyedMailer)), and AddLeveeProvider<KeyedMailer, KeyedMailKey> reads its address from it",
            Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeProvider<KeyedMailer, KeyedMailKey>(k => new Uri(k.Key))).Message, StringComparison.Ordinal);
        Assert.StartsWith("KeyedMailer sends to tenants' endpoints, where nothing of the platform's goes",
            Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLeveeEndpointProvider<KeyedMailer>().AddLeveeKey(ProviderKey.Bearer<KeyedMailKey>(k => k.Key))).Message,
            StringComparison.Ordinal);
    }

    private void Keyed(IServiceCollection services) =>
        services.AddLeveeProvider<KeyedMailer>(http => http.BaseAddress = new Uri("https://mail.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .AddLeveeKey(ProviderKey.Bearer<KeyedMailKey>(key => key.Key))
            .ConfigurePrimaryHttpMessageHandler(() => _transport);

    private Task<Started> StartedAsync(string environment, Dictionary<string, string?> settings, Action<IServiceCollection> register, params SettingsRecord[] records) =>
        StartedAsync(environment, settings, register, records, run: null);

    /// <summary>
    /// A Host started as an app's is: its start checks run (Levee.Http's, as a Host without a database runs them), and every
    /// setting checked, as the unit of work's start and the dispatcher check them.
    /// </summary>
    private async Task<Started> StartedAsync(string environment, Dictionary<string, string?> settings, Action<IServiceCollection> register, SettingsRecord[] records,
        string? run)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment, DisableDefaults = true });
        var counted = new CountedSource(settings);
        builder.Configuration.Sources.Add(counted);
        SettingsBinding.Add(builder.Services, builder.Configuration, records);
        builder.Services.AddSingleton(new DevProviderVariables(name => name switch
        {
            DevProviders.Variable => run,
            DevProviders.RecordingsVariable => run?.EndsWith("=record", StringComparison.Ordinal) == true ? _recordings : null,
            _ => null,
        }));
        builder.Services.AddSingleton<IVendorKeyring>(FixedVendorKeyring.Testing);
        builder.Services.AddSingleton<DevSink>(_sink);
        register(builder.Services);
        builder.Services.AddLeveeDelivery<KeyedMailer, KeyedMessage>(nameof(KeyedMailer.SendAsync), m => new DevDelivery([m.To]) { Subject = m.Subject });
        builder.Services.AddLeveeDelivery<KeyedMixed, KeyedMessage>(nameof(KeyedMixed.SendAsync), m => new DevDelivery([m.To]) { Subject = m.Subject });
        var host = builder.Build();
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
        return new Started(host, counted);
    }

    /// <summary>The innermost handler a provider's sends reach, once one has been through its pipeline.</summary>
    private static HttpMessageInvoker Transport(Started host, string client)
    {
        HttpMessageHandler handler = host.Services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler($"Levee.Http:Levee.Tests.{client}");
        while (handler is DelegatingHandler delegating)
        {
            handler = delegating.InnerHandler!;
        }
        return new HttpMessageInvoker(handler, disposeHandler: false);
    }

    private static async Task<T> Charging<T>(Func<Task<T>> send)
    {
        using (AmbientOperation.Enter(new OperationContext(new Member("ada", "acme"), LeveeComposition.Catalog.Find("probe.charge")!, new WorkScope("acme", ReadOnly: false),
            DateTimeOffset.UnixEpoch)))
        {
            return await send();
        }
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "Levee.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    private sealed class Started(IHost host, CountedSource counted) : IAsyncDisposable
    {
        public IServiceProvider Services => host.Services;

        /// <summary>How many times a key's setting was read from the configuration.</summary>
        public int Reads => counted.Reads;

        public async ValueTask DisposeAsync()
        {
            await host.StopAsync();
            host.Dispose();
        }
    }

    /// <summary>The configuration, counting each read of a provider's key.</summary>
    private sealed class CountedSource(Dictionary<string, string?> values) : ConfigurationProvider, IConfigurationSource
    {
        private static readonly HashSet<string> Keys = new(["KeyedMail:Key", "KeyedMixed:Key", "KeyedBeacon:Key", "KeyedTokens:ClientId", "KeyedTokens:Secret"],
            StringComparer.OrdinalIgnoreCase);

        private int _reads;

        public int Reads => _reads;

        public IConfigurationProvider Build(IConfigurationBuilder builder) => this;

        public override void Load() => Data = new Dictionary<string, string?>(values, StringComparer.OrdinalIgnoreCase);

        public override bool TryGet(string key, out string? value)
        {
            if (Keys.Contains(key))
            {
                Interlocked.Increment(ref _reads);
            }
            return base.TryGet(key, out value);
        }
    }

    /// <summary>A vendor's address nothing should ever connect to: every connection it's handed is counted, then closed.</summary>
    private sealed class Listener : IDisposable
    {
        private readonly TcpListener _tcp = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private int _accepted;

        public Listener()
        {
            _tcp.Start();
            _ = AcceptAsync();
        }

        public int Port => ((IPEndPoint)_tcp.LocalEndpoint).Port;

        public Uri Address => new($"http://127.0.0.1:{Port}/");

        public int Accepted => Volatile.Read(ref _accepted);

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    using var client = await _tcp.AcceptTcpClientAsync(_stop.Token);
                    Interlocked.Increment(ref _accepted);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (SocketException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _tcp.Stop();
            _stop.Dispose();
        }
    }
}
