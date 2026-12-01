using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Serialization;
using Levee.Http;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Levee.IntegrationTests;

/// <summary>A vendor whose calls are authenticated by each connection's OAuth grant.</summary>
[Provider("ledger", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class LedgerApi(ProviderClient<LedgerApi> ledger)
{
    [ProviderAction("balance", Acts.Reads)]
    public Task<Result<LedgerBalance>> BalanceAsync(string connection, CancellationToken ct) =>
        ledger.SendAsync<LedgerBalance>(ProviderRequest.Get("balance").WithCredential(ProviderCredential.OAuth(connection)), ct);

    [ProviderAction("statement", Acts.Reads, Billed = true)]
    public Task<Result<LedgerBalance>> StatementAsync(string connection, CancellationToken ct) =>
        ledger.SendAsync<LedgerBalance>(ProviderRequest.Get("statement").WithCredential(ProviderCredential.OAuth(connection)), ct);

    [ProviderAction("balance.own", Acts.Reads)]
    public Task<Result<LedgerBalance>> OwnBalanceAsync(CancellationToken ct) => ledger.SendAsync<LedgerBalance>(ProviderRequest.Get("balance"), ct);

    [ProviderAction("balance.as", Acts.Reads)]
    public Task<Result<LedgerBalance>> BalanceAsAsync(ProviderCredential credential, CancellationToken ct) =>
        ledger.SendAsync<LedgerBalance>(ProviderRequest.Get("balance").WithCredential(credential), ct);

    [ProviderAction("balance.keyed_by_hand", Acts.Reads)]
    public Task<Result<LedgerBalance>> BalanceByHandAsync(string connection, CancellationToken ct) =>
        ledger.SendAsync<LedgerBalance>(ProviderRequest.Get("balance").WithHeader("Authorization", "Bearer mine").WithCredential(ProviderCredential.OAuth(connection)), ct);
}

internal sealed record LedgerBalance(decimal Balance);

/// <summary>The ledger's API and its token endpoint, faked: what each was sent, and each answer as the test says.</summary>
internal sealed class LedgerWire : HttpMessageHandler
{
    public ConcurrentQueue<(string Host, string Path, string? Authorization, string Body)> Sent { get; } = new();

    public Func<string, Task<HttpResponseMessage>> Token { get; set; } = _ => Task.FromResult(Issued("token-1", 3600));

    public Func<HttpRequestMessage, Task<HttpResponseMessage>> Api { get; set; } = _ => Task.FromResult(Json(HttpStatusCode.OK, """{"balance":5}"""));

    public IEnumerable<(string Host, string Path, string? Authorization, string Body)> Exchanges => Sent.Where(s => s.Host == "auth.ledger.test");

    public IEnumerable<(string Host, string Path, string? Authorization, string Body)> Calls => Sent.Where(s => s.Host == "api.ledger.test");

    public static HttpResponseMessage Issued(string token, int? expiresIn, string? refresh = null) => Json(HttpStatusCode.OK,
        $$"""{"access_token":"{{token}}","token_type":"bearer"{{(expiresIn is { } e ? $",\"expires_in\":{e}" : "")}}{{(refresh is null ? "" : $",\"refresh_token\":\"{refresh}\"")}}}""");

    public static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        Sent.Enqueue((request.RequestUri!.Host, request.RequestUri.AbsolutePath, request.Headers.Authorization?.ToString(), body));
        return request.RequestUri.Host == "auth.ledger.test" ? await Token(body) : await Api(request);
    }
}

/// <summary>An adapter's handler that sets its own authorization, as one written before OAuth was Levee's would.</summary>
internal sealed class OwnAuthorization : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "the-adapters-own");
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>A clock a test moves.</summary>
internal sealed class MovedClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>A provider's OAuth as Levee holds it: its tokens had, kept, refreshed and sent, outside any database.</summary>
public sealed class ProviderOAuthTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly LedgerWire _wire = new();
    private readonly Logs _logs = new();

    public void Dispose()
    {
        _wire.Dispose();
        _logs.Dispose();
    }

    private ServiceProvider Build(OAuthGrant grant, IProviderGrantStore? store = null, Action<IServiceCollection>? more = null,
        Action<ProviderOAuthOptions>? oauth = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(l => l.AddProvider(_logs).SetMinimumLevel(LogLevel.Trace));
        more?.Invoke(services);
        services.AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .AddLeveeOAuth(o =>
            {
                o.TokenEndpoint = new Uri("https://auth.ledger.test/oauth2/token");
                o.Grant = grant;
                o.ClientId = "ledger-client";
                o.ClientSecret = "client-secret-value";
                oauth?.Invoke(o);
            });
        services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => _wire));
        if (store is not null)
        {
            services.Replace(ServiceDescriptor.Singleton(store));
        }
        return services.BuildServiceProvider();
    }

    private static ProviderGrantsInMemory Store()
    {
        var services = new ServiceCollection();
        return services.AddLeveeProviderGrantsInMemory();
    }

    [Fact]
    public async Task A_clients_own_token_is_exchanged_once_with_basic_authentication_and_sent_as_a_bearer_token_until_it_expires()
    {
        await using var services = Build(OAuthGrant.ClientCredentials, oauth: o => o.Scope = "ledger.read");
        var ledger = services.GetRequiredService<LedgerApi>();

        var first = await ledger.OwnBalanceAsync(Ct);
        var second = await ledger.OwnBalanceAsync(Ct);

        Assert.Equal((5m, 5m), (first.Value!.Balance, second.Value!.Balance));
        var exchange = Assert.Single(_wire.Exchanges);
        Assert.Equal("/oauth2/token", exchange.Path);
        Assert.Equal("grant_type=client_credentials&scope=ledger.read", exchange.Body);
        Assert.Equal($"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes("ledger-client:client-secret-value"))}", exchange.Authorization);
        Assert.All(_wire.Calls, c => Assert.Equal("Bearer token-1", c.Authorization));
        Assert.Equal(2, _wire.Calls.Count());
    }

    [Fact]
    public async Task A_client_sent_in_the_body_is_two_fields_of_the_form()
    {
        await using var services = Build(OAuthGrant.ClientCredentials, oauth: o => o.ClientAuthentication = OAuthClientAuthentication.Body);

        await services.GetRequiredService<LedgerApi>().OwnBalanceAsync(Ct);

        var exchange = Assert.Single(_wire.Exchanges);
        Assert.Equal("grant_type=client_credentials&client_id=ledger-client&client_secret=client-secret-value", exchange.Body);
        Assert.Null(exchange.Authorization);
    }

    [Fact]
    public async Task A_token_is_had_again_a_skew_before_it_expires()
    {
        var clock = new MovedClock();
        await using var services = Build(OAuthGrant.ClientCredentials, more: s => s.AddSingleton<TimeProvider>(clock));
        var ledger = services.GetRequiredService<LedgerApi>();
        var issued = 0;
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued($"token-{Interlocked.Increment(ref issued)}", 300));

        await ledger.OwnBalanceAsync(Ct);
        clock.Now += TimeSpan.FromSeconds(239);
        await ledger.OwnBalanceAsync(Ct);
        clock.Now += TimeSpan.FromSeconds(2);
        await ledger.OwnBalanceAsync(Ct);

        Assert.Equal(["Bearer token-1", "Bearer token-1", "Bearer token-2"], _wire.Calls.Select(c => c.Authorization));
    }

    [Fact]
    public async Task Sends_waiting_on_one_token_have_it_by_one_exchange()
    {
        await using var services = Build(OAuthGrant.ClientCredentials);
        var ledger = services.GetRequiredService<LedgerApi>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _wire.Token = async _ =>
        {
            await gate.Task;
            return LedgerWire.Issued("token-1", 3600);
        };

        var sends = Enumerable.Range(0, 20).Select(_ => ledger.OwnBalanceAsync(Ct)).ToList();
        await Task.Delay(100, Ct);
        gate.SetResult();
        var balances = await Task.WhenAll(sends);

        Assert.All(balances, b => Assert.True(b.IsSuccess));
        Assert.Single(_wire.Exchanges);
        Assert.Equal(20, _wire.Calls.Count());
    }

    [Fact]
    public async Task A_401_has_the_token_again_and_sends_once_more_as_two_billed_sends()
    {
        var store = Store();
        BilledSendRecorder recorder = null!;
        await using var services = Build(OAuthGrant.RefreshToken, store, s => recorder = s.AddLeveeBilledSendRecorder());
        var issued = 0;
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued($"token-{Interlocked.Increment(ref issued)}", 3600, "refresh-1"));
        _wire.Api = request => Task.FromResult(request.Headers.Authorization?.Parameter == "token-1"
            ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
            : LedgerWire.Json(HttpStatusCode.OK, """{"balance":7}"""));
        using var operation = AdapterOperation.Enter(Effects.Read);
        await services.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-0", Ct);

        var statement = await services.GetRequiredService<LedgerApi>().StatementAsync("conn-1", Ct);

        Assert.Equal(7m, statement.Value!.Balance);
        Assert.Equal(["Bearer token-1", "Bearer token-2"], _wire.Calls.Select(c => c.Authorization));
        Assert.Equal(2, _wire.Exchanges.Count());
        Assert.Equal([(BilledOutcome.Answered, (int?)401), (BilledOutcome.Answered, 200)], recorder.Sends.Select(s => (s.Outcome, s.Status)));
        Assert.All(recorder.Sends, s => Assert.Equal("conn-1", s.Connection));
    }

    [Fact]
    public async Task A_second_401_is_the_actions_to_read()
    {
        await using var services = Build(OAuthGrant.ClientCredentials);
        var issued = 0;
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued($"token-{Interlocked.Increment(ref issued)}", 3600));
        _wire.Api = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var balance = await services.GetRequiredService<LedgerApi>().OwnBalanceAsync(Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, balance.Error?.Code);
        Assert.Equal(["Bearer token-1", "Bearer token-2"], _wire.Calls.Select(c => c.Authorization));
        Assert.Equal(2, _wire.Exchanges.Count());
    }

    [Fact]
    public async Task A_connection_with_no_grant_answers_not_connected_and_sends_nothing()
    {
        await using var services = Build(OAuthGrant.RefreshToken, Store());
        using var operation = AdapterOperation.Enter(Effects.Read);

        var balance = await services.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);

        Assert.Equal(LeveeErrors.ProviderNotConnected, balance.Error?.Code);
        Assert.Empty(_wire.Sent);
    }

    [Fact]
    public async Task A_refresh_keeps_the_rotated_token_and_another_node_sends_what_it_got_without_an_exchange()
    {
        var store = Store();
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued("token-1", 3600, "refresh-1"));
        using var operation = AdapterOperation.Enter(Effects.Read);
        await using (var first = Build(OAuthGrant.RefreshToken, store))
        {
            await first.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-0", Ct);
            await first.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);
        }
        await using var second = Build(OAuthGrant.RefreshToken, store);

        var balance = await second.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);

        Assert.Equal(5m, balance.Value!.Balance);
        var exchange = Assert.Single(_wire.Exchanges);
        Assert.Equal("grant_type=refresh_token&refresh_token=refresh-0", exchange.Body);
        Assert.Equal(["Bearer token-1", "Bearer token-1"], _wire.Calls.Select(c => c.Authorization));
        Assert.Contains("refresh-1", Encoding.UTF8.GetString((await store.ReadAsync(new ProviderGrantKey("ledger", "conn-1", ""), Ct))!), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_grant_the_vendor_refuses_is_forgotten_and_answers_not_connected()
    {
        var store = Store();
        await using var services = Build(OAuthGrant.RefreshToken, store);
        _wire.Token = _ => Task.FromResult(LedgerWire.Json(HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"revoked for ada@example.com"}"""));
        using var operation = AdapterOperation.Enter(Effects.Read);
        await services.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-0", Ct);

        var first = await services.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);
        var second = await services.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);

        Assert.Equal((LeveeErrors.ProviderNotConnected, LeveeErrors.ProviderNotConnected), (first.Error?.Code, second.Error?.Code));
        Assert.Single(_wire.Exchanges);
        Assert.Empty(_wire.Calls);
        Assert.Null(await store.ReadAsync(new ProviderGrantKey("ledger", "conn-1", ""), Ct));
        Assert.DoesNotContain(_logs.Entries, e => e.Message.Contains("ada@example.com", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_consents_code_is_exchanged_for_the_grant_it_keeps()
    {
        var store = Store();
        await using var services = Build(OAuthGrant.RefreshToken, store);
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued("token-1", 3600, "refresh-1"));
        using var operation = AdapterOperation.Enter(Effects.Read);

        var connected = await services.GetRequiredService<ProviderGrants<LedgerApi>>()
            .ConnectAsync("conn-1", "code-1", new Uri("https://app.test/connect/ledger"), "verifier-1", Ct);
        var balance = await services.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);

        Assert.True(connected.IsSuccess);
        Assert.Equal(5m, balance.Value!.Balance);
        Assert.Equal("grant_type=authorization_code&code=code-1&redirect_uri=https%3A%2F%2Fapp.test%2Fconnect%2Fledger&code_verifier=verifier-1",
            Assert.Single(_wire.Exchanges).Body);
        Assert.Equal("Bearer token-1", Assert.Single(_wire.Calls).Authorization);
    }

    [Fact]
    public async Task A_disconnected_grant_answers_not_connected()
    {
        await using var services = Build(OAuthGrant.RefreshToken, Store());
        using var operation = AdapterOperation.Enter(Effects.Read);
        var grants = services.GetRequiredService<ProviderGrants<LedgerApi>>();
        await grants.ConnectWithRefreshTokenAsync("conn-1", "refresh-0", Ct);
        await services.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);

        await grants.DisconnectAsync("conn-1", Ct);
        var balance = await services.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);

        Assert.Equal(LeveeErrors.ProviderNotConnected, balance.Error?.Code);
        Assert.Single(_wire.Calls);
    }

    [Fact]
    public async Task A_refresh_whose_caller_stopped_waiting_keeps_the_rotated_token()
    {
        var store = Store();
        await using var services = Build(OAuthGrant.RefreshToken, store);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _wire.Token = async _ =>
        {
            asked.SetResult();
            await gate.Task;
            return LedgerWire.Issued("token-1", 3600, "refresh-rotated");
        };
        using var operation = AdapterOperation.Enter(Effects.Read);
        await services.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-0", Ct);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var sending = services.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", caller.Token);
        await asked.Task.WaitAsync(Ct);
        await caller.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        gate.SetResult();
        var key = new ProviderGrantKey("ledger", "conn-1", "");
        for (var waited = 0; waited < 100 && !Encoding.UTF8.GetString((await store.ReadAsync(key, Ct))!).Contains("refresh-rotated", StringComparison.Ordinal); waited++)
        {
            await Task.Delay(20, Ct);
        }

        Assert.Contains("refresh-rotated", Encoding.UTF8.GetString((await store.ReadAsync(key, Ct))!), StringComparison.Ordinal);
        Assert.Empty(_wire.Calls);
    }

    [Fact]
    public async Task No_token_secret_or_refresh_token_is_logged()
    {
        await using var services = Build(OAuthGrant.RefreshToken, Store());
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued("token-value-1", 3600, "refresh-value-1"));
        _wire.Api = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        using var operation = AdapterOperation.Enter(Effects.Read);
        await services.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-value-0", Ct);

        await services.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);

        Assert.Contains(_logs.Entries, e => e.Message.Contains("ledger_oauth token attempt 1 answered 200", StringComparison.Ordinal));
        Assert.Contains(_logs.Entries, e => e.Message.Contains("ledger balance was answered 401 to its OAuth token", StringComparison.Ordinal));
        Assert.All(_logs.Entries, e => Assert.DoesNotMatch("token-value|refresh-value|client-secret-value", $"{e.Message} {e.Exception}"));
    }

    [Fact]
    public async Task A_request_carries_no_credential_of_its_own_and_names_its_connection_as_the_grant_says()
    {
        await using var refreshed = Build(OAuthGrant.RefreshToken, Store());
        var ledger = refreshed.GetRequiredService<LedgerApi>();
        using var operation = AdapterOperation.Enter(Effects.Read);

        var unnamed = await Assert.ThrowsAsync<InvalidOperationException>(() => ledger.OwnBalanceAsync(Ct));
        var credential = await Assert.ThrowsAsync<InvalidOperationException>(() => ledger.BalanceAsAsync(ProviderCredential.Bearer("conn-1", "theirs"), Ct));
        var byHand = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await refreshed.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-0", Ct);
            await ledger.BalanceByHandAsync("conn-1", Ct);
        });
        await using var clients = Build(OAuthGrant.ClientCredentials);
        var named = await Assert.ThrowsAsync<InvalidOperationException>(() => clients.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct));

        Assert.StartsWith("ledger balance.own names no connection", unnamed.Message, StringComparison.Ordinal);
        Assert.StartsWith("ledger balance.as carries a credential of its own", credential.Message, StringComparison.Ordinal);
        Assert.StartsWith("ledger balance.keyed_by_hand carries a credential of its own", byHand.Message, StringComparison.Ordinal);
        Assert.StartsWith("ledger balance names a connection's OAuth grant (ProviderCredential.OAuth), and ledger authenticates by its client's own OAuth grant", named.Message, StringComparison.Ordinal);
        Assert.Empty(_wire.Calls);
    }

    [Fact]
    public async Task A_connections_grant_is_had_only_in_an_operation()
    {
        await using var services = Build(OAuthGrant.RefreshToken, Store());

        var outside = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct));

        Assert.StartsWith("ledger balance is sent with a connection's OAuth grant outside any operation's handler", outside.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_handler_that_sets_its_own_authorization_is_thrown_at_the_wire()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .AddLeveeOAuth(o =>
            {
                o.TokenEndpoint = new Uri("https://auth.ledger.test/oauth2/token");
                o.ClientId = "ledger-client";
                o.ClientSecret = "client-secret-value";
            })
            .AddHttpMessageHandler(() => new OwnAuthorization());
        services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => _wire));
        await using var built = services.BuildServiceProvider();

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => built.GetRequiredService<LedgerApi>().OwnBalanceAsync(Ct));

        Assert.StartsWith("ledger balance.own's OAuth token was changed or added to by a handler of the provider's", thrown.Message, StringComparison.Ordinal);
        Assert.Empty(_wire.Calls);
    }

    [Fact]
    public void OAuth_is_registered_with_its_endpoint_and_client_once()
    {
        var services = new ServiceCollection();
        var provider = services.AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/"));

        var unaddressed = Assert.Throws<InvalidOperationException>(() => provider.AddLeveeOAuth(o => o.ClientId = "c"));
        provider.AddLeveeOAuth(o => (o.TokenEndpoint, o.ClientId, o.ClientSecret) = (new Uri("https://auth.ledger.test/token"), "c", "s"));
        var twice = Assert.Throws<InvalidOperationException>(() => provider.AddLeveeOAuth(o => (o.TokenEndpoint, o.ClientId, o.ClientSecret) = (new Uri("https://auth.ledger.test/token"), "c", "s")));

        Assert.StartsWith("ledger's OAuth token endpoint is an absolute https address", unaddressed.Message, StringComparison.Ordinal);
        Assert.Equal("ledger's OAuth is registered twice: register it once, where its typed client is.", twice.Message);
    }

    [Fact]
    public async Task A_client_with_no_secret_composes_and_exchanges_nothing()
    {
        await using var services = Build(OAuthGrant.ClientCredentials, oauth: o => o.ClientSecret = null);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetRequiredService<LedgerApi>().OwnBalanceAsync(Ct));

        Assert.StartsWith("ledger's OAuth client id and secret aren't both set, so no token is exchanged", thrown.Message, StringComparison.Ordinal);
        Assert.Empty(_wire.Sent);
    }

    [Fact]
    public async Task The_in_memory_store_holds_what_every_store_holds() => await ProviderGrantStoreConformance.CheckAsync(Store(), Ct);
}
