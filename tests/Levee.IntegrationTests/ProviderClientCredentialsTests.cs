using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Levee.Http;
using Levee.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Levee.IntegrationTests;

/// <summary>A vendor whose calls take a client-credentials token: its own wire camelCase, as a provider's is unless it says.</summary>
[Provider("ledger")]
internal sealed class LedgerApi(ProviderClient<LedgerApi> ledger)
{
    [ProviderAction("balance", Acts.Reads)]
    public Task<Result<LedgerBalance>> BalanceAsync(CancellationToken ct) => ledger.SendAsync<LedgerBalance>(ProviderRequest.Get("balance"), ct);

    [ProviderAction("statement", Acts.Reads, Billed = true)]
    public Task<Result<LedgerBalance>> StatementAsync(CancellationToken ct) => ledger.SendAsync<LedgerBalance>(ProviderRequest.Get("statement"), ct);

    [ProviderAction("entries.post", Acts.ByKey, Billed = true)]
    public Task<Result<LedgerBalance>> PostAsync(LedgerEntry entry, string sendId, CancellationToken ct) =>
        ledger.SendAsync<LedgerBalance>(ProviderRequest.Post("entries", entry).WithIdempotencyKey(sendId), ct);

    [ProviderAction("entries.stamp", Acts.ByKey, Billed = true)]
    public Task<Result<LedgerBalance>> StampAsync(StampedEntry entry, string sendId, CancellationToken ct) =>
        ledger.SendAsync<LedgerBalance>(ProviderRequest.Post("entries", entry).WithIdempotencyKey(sendId), ct);

    [ProviderAction("balance.as", Acts.Reads)]
    public Task<Result<LedgerBalance>> BalanceAsAsync(ProviderCredential credential, CancellationToken ct) =>
        ledger.SendAsync<LedgerBalance>(ProviderRequest.Get("balance").WithCredential(credential), ct);

    [ProviderAction("balance.by_hand", Acts.Reads)]
    public Task<Result<LedgerBalance>> BalanceByHandAsync(CancellationToken ct) =>
        ledger.SendAsync<LedgerBalance>(ProviderRequest.Get("balance").WithHeader("Authorization", "Bearer mine"), ct);
}

internal sealed record LedgerBalance(decimal Balance);

internal sealed record LedgerEntry(string Account, decimal Amount);

/// <summary>Another vendor's client that names itself as the ledger does.</summary>
[Provider("ledger")]
internal sealed class LedgerTwinApi(ProviderClient<LedgerTwinApi> twin)
{
    [ProviderAction("balance", Acts.Reads)]
    public Task<Result<LedgerBalance>> BalanceAsync(CancellationToken ct) => twin.SendAsync<LedgerBalance>(ProviderRequest.Get("balance"), ct);
}

/// <summary>A vendor whose name is what the ledger's token endpoint is registered under.</summary>
[Provider("ledger_client_credentials")]
internal sealed class LedgerTokenNamesakeApi(ProviderClient<LedgerTokenNamesakeApi> namesake)
{
    [ProviderAction("balance", Acts.Reads)]
    public Task<Result<LedgerBalance>> BalanceAsync(CancellationToken ct) => namesake.SendAsync<LedgerBalance>(ProviderRequest.Get("balance"), ct);
}

/// <summary>A second vendor with client credentials of its own.</summary>
[Provider("reports")]
internal sealed class ReportsApi(ProviderClient<ReportsApi> reports)
{
    [ProviderAction("report", Acts.Reads)]
    public Task<Result<LedgerBalance>> ReportAsync(CancellationToken ct) => reports.SendAsync<LedgerBalance>(ProviderRequest.Get("report"), ct);
}

/// <summary>The ledger's client and token endpoint as a deployment sets them: registered by hand here, bound from its section in an app.</summary>
internal sealed record LedgerSettings(Uri TokenUrl, string ClientId, string ClientSecret)
{
    public override string ToString() => $"LedgerSettings {{ TokenUrl = {TokenUrl}, ClientId = {ClientId} }}";
}

internal sealed record ReportsSettings(Uri TokenUrl, string ClientId, string ClientSecret)
{
    public override string ToString() => $"ReportsSettings {{ TokenUrl = {TokenUrl}, ClientId = {ClientId} }}";
}

internal static class LedgerClientCredentials
{
    /// <summary>The ledger's client credentials from <see cref="LedgerSettings"/>, as an adapter's setup registers them.</summary>
    public static IHttpClientBuilder AddLedgerClientCredentials(this IHttpClientBuilder ledger, Action<ClientCredentialsOptions>? options = null,
        string endpoint = "https://auth.ledger.test/oauth2/token")
    {
        ledger.Services.TryAddSingleton(new LedgerSettings(new Uri(endpoint), "ledger-client", "client-secret-value"));
        return ledger.AddLeveeClientCredentials<LedgerSettings>(settings => new ClientCredentials(settings.TokenUrl, settings.ClientId, settings.ClientSecret), options);
    }
}

/// <summary>The ledger's API and its token endpoint, faked: what each was sent, and each answer as the test says.</summary>
internal sealed class LedgerWire : HttpMessageHandler
{
    public ConcurrentQueue<(string Host, string Path, string? Authorization, string Body, string? Key)> Sent { get; } = new();

    public Func<string, Task<HttpResponseMessage>> Token { get; set; } = _ => Task.FromResult(Issued("token-1", 3600));

    public Func<HttpRequestMessage, Task<HttpResponseMessage>> Api { get; set; } = _ => Task.FromResult(Json(HttpStatusCode.OK, """{"balance":5}"""));

    public IEnumerable<(string Host, string Path, string? Authorization, string Body, string? Key)> Exchanges => Sent.Where(s => s.Host == "auth.ledger.test");

    public IEnumerable<(string Host, string Path, string? Authorization, string Body, string? Key)> Calls => Sent.Where(s => s.Host == "api.ledger.test");

    public static HttpResponseMessage Issued(string token, int? expiresIn) => Json(HttpStatusCode.OK,
        $$"""{"access_token":"{{token}}","token_type":"bearer"{{(expiresIn is { } e ? $",\"expires_in\":{e}" : "")}}}""");

    public static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        Sent.Enqueue((request.RequestUri!.Host, request.RequestUri.AbsolutePath, request.Headers.Authorization?.ToString(), body,
            request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null));
        return request.RequestUri.Host == "auth.ledger.test" ? await Token(body) : await Api(request);
    }
}

/// <summary>An adapter's handler that sets its own authorization, as one written before the token was Levee's would.</summary>
internal sealed class OwnAuthorization : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "the-adapters-own");
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>A handler of the app's that answers a 200 as a 401, as a cache's or a policy's might.</summary>
internal sealed class RewritesToUnauthorized : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        response.StatusCode = HttpStatusCode.Unauthorized;
        return response;
    }
}

/// <summary>A clock a test moves: the wall's time and the time elapsed apart, as a wall clock set back leaves elapsed time going on.</summary>
internal sealed class MovedClock : TimeProvider
{
    public DateTimeOffset Wall { get; set; } = DateTimeOffset.UtcNow;

    public TimeSpan Elapsed { get; set; }

    public override DateTimeOffset GetUtcNow() => Wall;

    public override long GetTimestamp() => Elapsed.Ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
}

/// <summary>A wrapper of the primary handler that routes requests for one host to another, as a failover's might.</summary>
internal sealed class Rerouting(string from, string to) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri!.Host == from)
        {
            request.RequestUri = new UriBuilder(request.RequestUri) { Host = to }.Uri;
        }
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>A wrapper of the primary handler that hands one attempt to the transport twice, as a retrying wrapper's might.</summary>
internal sealed class HandsTwice : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        (await base.SendAsync(request, cancellationToken)).Dispose();
        return await base.SendAsync(request, cancellationToken);
    }
}

/// <summary>A handler of the app's that names another virtual host on the provider's shared ingress.</summary>
internal sealed class OtherHost : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Host = "other-tenant.ledger.test";
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>A handler of the app's that adds raw Host values the parsed header leaves out, the writer still sending them.</summary>
internal sealed class RawHosts : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.TryAddWithoutValidation("Host", "api.ledger.test");
        request.Headers.TryAddWithoutValidation("Host", "other-tenant.ledger.test");
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>A handler of the app's that rewrites a form's field names with escapes a form decodes back to the same names.</summary>
internal sealed class EscapedFieldNames : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Content is { } content && (await content.ReadAsStringAsync(cancellationToken)).Contains("client_secret=", StringComparison.Ordinal))
        {
            var form = (await content.ReadAsStringAsync(cancellationToken)).Replace("client_secret=", "client%5Fsecret=", StringComparison.Ordinal);
            request.Content = new StringContent(form, Encoding.UTF8, "application/x-www-form-urlencoded");
        }
        return await base.SendAsync(request, cancellationToken);
    }
}

/// <summary>A body a record computes as it's written: each writing of it differs.</summary>
internal sealed record StampedEntry(string Account)
{
    private static int _stamps;

    public int Stamp => Interlocked.Increment(ref _stamps);
}

/// <summary>A provider's client credentials as Levee holds them: its token had, kept, had again and sent.</summary>
public sealed class ProviderClientCredentialsTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly LedgerWire _wire = new();
    private readonly Logs _logs = new();

    public void Dispose()
    {
        _wire.Dispose();
        _logs.Dispose();
    }

    private ServiceProvider Build(Action<IServiceCollection>? more = null, Action<ClientCredentialsOptions>? options = null, string api = "https://api.ledger.test/",
        Action<IHttpClientBuilder>? client = null, Action<IServiceCollection>? after = null, string endpoint = "https://auth.ledger.test/oauth2/token")
    {
        var services = new ServiceCollection();
        services.AddLogging(l => l.AddProvider(_logs).SetMinimumLevel(LogLevel.Trace));
        more?.Invoke(services);
        services.TryAddSingleton<IVendorKeyring>(FixedVendorKeyring.Testing);
        var registered = services.AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri(api), o => o.RetryDelay = TimeSpan.Zero);
        client?.Invoke(registered);
        registered.AddLedgerClientCredentials(options, endpoint);
        services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => _wire));
        after?.Invoke(services);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task A_token_is_exchanged_once_with_basic_authentication_on_rfc_6749s_wire_and_sent_as_a_bearer_token_until_it_expires()
    {
        await using var services = Build(options: o => o.Scope = "ledger.read");
        var ledger = services.GetRequiredService<LedgerApi>();

        var first = await ledger.BalanceAsync(Ct);
        var second = await ledger.BalanceAsync(Ct);

        Assert.Equal((5m, 5m), (first.Value!.Balance, second.Value!.Balance));
        var exchange = Assert.Single(_wire.Exchanges);
        Assert.Equal("/oauth2/token", exchange.Path);
        Assert.Equal("grant_type=client_credentials&scope=ledger.read", exchange.Body);
        Assert.Equal($"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes("ledger-client:client-secret-value"))}", exchange.Authorization);
        Assert.Equal(["Bearer token-1", "Bearer token-1"], _wire.Calls.Select(c => c.Authorization));
    }

    /// <summary>An exchange runs on no caller's time, and is metered as the send whose wait started it.</summary>
    [Fact]
    public async Task A_token_exchange_is_metered_as_the_send_that_started_it()
    {
        var observed = new ObservedBuffer("test", 100);
        await using var services = Build(more: s => s.AddSingleton(new ObservedEvents([observed], null)));

        using (AdapterOperation.Enter(Effects.Read))
        {
            await services.GetRequiredService<LedgerApi>().BalanceAsync(Ct);
        }

        var sends = new List<ProductEvent>();
        while (observed.Reader.TryRead(out var sent))
        {
            sends.Add(sent);
        }
        Assert.Equal([("ledger_client_credentials token", "2xx", 1, AdapterOperation.Name), ("ledger balance", "2xx", 1, AdapterOperation.Name)],
            sends.Select(e => (e.Event, e.Provider!.Outcome, e.Provider.Attempt ?? 0, e.Operation)));
        Assert.NotEqual(sends[0].Provider!.Call, sends[1].Provider!.Call);
    }

    [Fact]
    public async Task A_client_sent_in_the_body_is_two_fields_of_the_form()
    {
        await using var services = Build(options: o => o.Authentication = TokenEndpointAuthentication.Body);

        await services.GetRequiredService<LedgerApi>().BalanceAsync(Ct);

        var exchange = Assert.Single(_wire.Exchanges);
        Assert.Equal("grant_type=client_credentials&client_id=ledger-client&client_secret=client-secret-value", exchange.Body);
        Assert.Null(exchange.Authorization);
    }

    [Fact]
    public async Task A_token_is_had_again_a_skew_before_it_expires()
    {
        var clock = new MovedClock();
        await using var services = Build(more: s => s.AddSingleton<TimeProvider>(clock));
        var ledger = services.GetRequiredService<LedgerApi>();
        var issued = 0;
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued($"token-{Interlocked.Increment(ref issued)}", 300));

        await ledger.BalanceAsync(Ct);
        clock.Elapsed += TimeSpan.FromSeconds(239);
        await ledger.BalanceAsync(Ct);
        clock.Elapsed += TimeSpan.FromSeconds(2);
        await ledger.BalanceAsync(Ct);

        Assert.Equal(["Bearer token-1", "Bearer token-1", "Bearer token-2"], _wire.Calls.Select(c => c.Authorization));
    }

    [Fact]
    public async Task Sends_waiting_on_one_token_have_it_by_one_exchange()
    {
        await using var services = Build();
        var ledger = services.GetRequiredService<LedgerApi>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _wire.Token = async _ =>
        {
            await gate.Task;
            return LedgerWire.Issued("token-1", 3600);
        };

        var sends = Enumerable.Range(0, 20).Select(_ => ledger.BalanceAsync(Ct)).ToList();
        await Task.Delay(100, Ct);
        gate.SetResult();
        var balances = await Task.WhenAll(sends);

        Assert.All(balances, b => Assert.True(b.IsSuccess));
        Assert.Single(_wire.Exchanges);
        Assert.Equal(20, _wire.Calls.Count());
    }

    /// <summary>One caller stops waiting while the exchange is under way: the exchange ends for the one still waiting, and is never made again for it.</summary>
    [Fact]
    public async Task A_caller_that_stops_waiting_fails_the_exchange_for_no_one_else()
    {
        await using var services = Build();
        var ledger = services.GetRequiredService<LedgerApi>();
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _wire.Token = async _ =>
        {
            asked.TrySetResult();
            await gate.Task;
            return LedgerWire.Issued("token-1", 3600);
        };
        using var leaving = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var gone = ledger.BalanceAsync(leaving.Token);
        await asked.Task.WaitAsync(Ct);
        var staying = ledger.BalanceAsync(Ct);
        await leaving.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gone);
        gate.SetResult();
        var stayed = await staying;

        Assert.True(stayed.IsSuccess);
        Assert.Single(_wire.Exchanges);
        Assert.Equal(["Bearer token-1"], _wire.Calls.Select(c => c.Authorization));
    }

    /// <summary>A refused exchange is answered, never held as the token: the next send asks again.</summary>
    [Fact]
    public async Task A_client_the_endpoint_refuses_is_answered_and_asked_again_by_the_next_send()
    {
        await using var services = Build();
        var exchanges = 0;
        _wire.Token = _ => Task.FromResult(Interlocked.Increment(ref exchanges) == 1
            ? LedgerWire.Json(HttpStatusCode.Unauthorized, """{"error":"invalid_client","error_description":"bad secret for ledger-client"}""")
            : LedgerWire.Issued("token-1", 3600));

        var refused = await services.GetRequiredService<LedgerApi>().BalanceAsync(Ct);
        var next = await services.GetRequiredService<LedgerApi>().BalanceAsync(Ct);

        Assert.Equal((LeveeErrors.ProviderCredentialRefused, ErrorKind.Forbidden, false), (refused.Error?.Code, refused.Error?.Kind, refused.Error?.Transient));
        Assert.Contains("the token endpoint refused the app's client, invalid_client", refused.Error?.Message ?? "", StringComparison.Ordinal);
        Assert.True(next.IsSuccess);
        Assert.Equal(2, _wire.Exchanges.Count());
        Assert.DoesNotContain(_logs.Entries, e => e.Message.Contains("bad secret", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_401_has_the_token_again_and_sends_once_more_as_two_billed_sends()
    {
        BilledSendRecorder recorder = null!;
        await using var services = Build(s => recorder = s.AddLeveeBilledSendRecorder());
        var issued = 0;
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued($"token-{Interlocked.Increment(ref issued)}", 3600));
        _wire.Api = request => Task.FromResult(request.Headers.Authorization?.Parameter == "token-1"
            ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
            : LedgerWire.Json(HttpStatusCode.OK, """{"balance":7}"""));
        using var operation = AdapterOperation.Enter(Effects.Read);

        var statement = await services.GetRequiredService<LedgerApi>().StatementAsync(Ct);

        Assert.Equal(7m, statement.Value!.Balance);
        Assert.Equal(["Bearer token-1", "Bearer token-2"], _wire.Calls.Select(c => c.Authorization));
        Assert.Equal(2, _wire.Exchanges.Count());
        Assert.Equal([(BilledOutcome.Answered, (int?)401, LeveeErrors.ProviderCredentialRefused), (BilledOutcome.Answered, 200, null)],
            recorder.Sends.Select(s => (s.Outcome, s.Status, s.Failure)));
        Assert.Equal([null, recorder.Sends[0].Id], recorder.Sends.Select(s => s.RetryOf));
        Assert.Contains(_logs.Entries, e => e.Message.Contains("ledger statement was answered 401 to its client-credentials token", StringComparison.Ordinal));
    }

    /// <summary>A keyed, billed action: the second send is the same act at the vendor (its key and its bytes), and a send of its own in the record.</summary>
    [Fact]
    public async Task A_401_sends_a_keyed_billed_action_again_with_its_one_key_and_body_as_two_records()
    {
        BilledSendRecorder recorder = null!;
        await using var services = Build(s => recorder = s.AddLeveeBilledSendRecorder());
        var issued = 0;
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued($"token-{Interlocked.Increment(ref issued)}", 3600));
        _wire.Api = request => Task.FromResult(request.Headers.Authorization?.Parameter == "token-1"
            ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
            : LedgerWire.Json(HttpStatusCode.OK, """{"balance":7}"""));
        using var operation = AdapterOperation.Enter();

        var posted = await services.GetRequiredService<LedgerApi>().PostAsync(new LedgerEntry("acct-1", 12.5m), "send-1", Ct);

        Assert.True(posted.IsSuccess);
        var calls = _wire.Calls.ToList();
        Assert.Equal(2, calls.Count);
        Assert.All(calls, c => Assert.Equal(VendorKey.Of(FixedVendorKeyring.Testing.Secret, new WorkScope(null, ReadOnly: false) { Unscoped = true }, "send-1"), c.Key));
        Assert.Equal(calls[0].Body, calls[1].Body);
        Assert.Equal(2, recorder.Sends.Select(s => s.Id).Distinct().Count());
        Assert.Equal([(int?)401, 200], recorder.Sends.Select(s => s.Status));
    }

    /// <summary>A token had afresh and refused too is the client refused: Levee answers it, never the action's read.</summary>
    [Fact]
    public async Task A_second_401_is_the_credential_refused()
    {
        await using var services = Build();
        var issued = 0;
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued($"token-{Interlocked.Increment(ref issued)}", 3600));
        _wire.Api = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var balance = await services.GetRequiredService<LedgerApi>().BalanceAsync(Ct);

        Assert.Equal((LeveeErrors.ProviderCredentialRefused, ErrorKind.Forbidden), (balance.Error?.Code, balance.Error?.Kind));
        Assert.Equal(["Bearer token-1", "Bearer token-2"], _wire.Calls.Select(c => c.Authorization));
        Assert.Equal(2, _wire.Exchanges.Count());
    }

    [Fact]
    public async Task A_401_a_handler_of_the_apps_made_isnt_the_vendors_and_sends_nothing_again()
    {
        await using var services = Build(client: c => c.AddHttpMessageHandler(() => new RewritesToUnauthorized()));

        var balance = await services.GetRequiredService<LedgerApi>().BalanceAsync(Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, balance.Error?.Code);
        Assert.Single(_wire.Calls);
        Assert.Single(_wire.Exchanges);
    }

    [Fact]
    public async Task No_token_or_client_secret_is_logged()
    {
        await using var services = Build();
        var issued = 0;
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued($"token-value-{Interlocked.Increment(ref issued)}", 3600));
        _wire.Api = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));

        await services.GetRequiredService<LedgerApi>().BalanceAsync(Ct);

        Assert.Contains(_logs.Entries, e => e.Message.Contains("ledger_client_credentials token attempt 1 answered 200", StringComparison.Ordinal));
        Assert.All(_logs.Entries, e => Assert.DoesNotMatch("token-value|client-secret-value", $"{e.Message} {e.Exception}"));
    }

    [Fact]
    public async Task A_request_carries_no_credential_of_its_own()
    {
        await using var services = Build();
        var ledger = services.GetRequiredService<LedgerApi>();

        var credential = await Assert.ThrowsAsync<InvalidOperationException>(() => ledger.BalanceAsAsync(ProviderCredential.Bearer("conn-1", "theirs"), Ct));
        var byHand = await Assert.ThrowsAsync<InvalidOperationException>(() => ledger.BalanceByHandAsync(Ct));

        Assert.StartsWith("ledger balance.as carries a credential of its own", credential.Message, StringComparison.Ordinal);
        Assert.StartsWith("ledger balance.by_hand carries a credential of its own", byHand.Message, StringComparison.Ordinal);
        Assert.Empty(_wire.Sent);
    }

    [Fact]
    public async Task A_handler_that_sets_its_own_authorization_is_thrown_at_the_wire()
    {
        await using var services = Build(client: c => c.AddHttpMessageHandler(() => new OwnAuthorization()));

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetRequiredService<LedgerApi>().BalanceAsync(Ct));

        Assert.StartsWith("ledger balance's client-credentials token was changed or added to by a handler of the provider's", thrown.Message, StringComparison.Ordinal);
        Assert.Empty(_wire.Calls);
    }

    [Fact]
    public void Client_credentials_are_registered_once_and_never_print_their_secret_or_an_addresss_credentials()
    {
        var provider = new ServiceCollection().AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/"));
        provider.AddLedgerClientCredentials();

        var twice = Assert.Throws<InvalidOperationException>(() => provider.AddLedgerClientCredentials());
        var printed = new ClientCredentials(new Uri("https://user:pass@auth.ledger.test/token?key=query-secret"), "ledger-client", "client-secret-value").ToString();

        Assert.Equal("ledger's client credentials are registered twice. Fix: call AddLeveeClientCredentials once, where its typed client is registered.", twice.Message);
        Assert.Equal("client ledger-client at https://auth.ledger.test/token", printed);
    }

    [Fact]
    public void A_provider_name_is_one_registrations_its_token_endpoints_included()
    {
        var services = new ServiceCollection();
        services.AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/"));
        var twin = Assert.Throws<InvalidOperationException>(() => services.AddLeveeProvider<LedgerTwinApi>(http => http.BaseAddress = new Uri("https://twin.test/")));
        var other = new ServiceCollection();
        other.AddLeveeProvider<LedgerTokenNamesakeApi>(http => http.BaseAddress = new Uri("https://namesake.test/"));
        var endpoint = Assert.Throws<InvalidOperationException>(() => other.AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/"))
            .AddLedgerClientCredentials());

        Assert.StartsWith("LedgerTwinApi is registered as provider ledger, and LedgerApi is provider ledger already", twin.Message, StringComparison.Ordinal);
        Assert.StartsWith("ledger's token endpoint is registered as provider ledger_client_credentials, and LedgerTokenNamesakeApi is provider ledger_client_credentials already",
            endpoint.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_token_or_client_secret_is_sent_in_the_clear_to_the_machine_itself_neither()
    {
        await using var cleartext = Build(endpoint: "http://auth.ledger.test/token");
        await using var local = Build(endpoint: "http://localhost:8080/token");
        await using var services = Build(api: "http://api.ledger.test/");

        var endpoint = Assert.ThrowsAny<InvalidOperationException>(() => cleartext.GetRequiredService<LedgerApi>());
        var loopback = Assert.ThrowsAny<InvalidOperationException>(() => local.GetRequiredService<LedgerApi>());
        var bearer = Assert.ThrowsAny<InvalidOperationException>(() => services.GetRequiredService<LedgerApi>());

        Assert.StartsWith("ledger's token endpoint is http://auth.ledger.test/token, and the client's secret is sent to it", endpoint.Message, StringComparison.Ordinal);
        Assert.StartsWith("ledger's token endpoint is http://localhost:8080/token", loopback.Message, StringComparison.Ordinal);
        Assert.StartsWith("ledger authenticates by client credentials, and its registration makes no https base address", bearer.Message, StringComparison.Ordinal);
        Assert.Empty(_wire.Sent);
    }

    [Fact]
    public async Task A_token_endpoint_moved_by_its_clients_own_configuration_is_sent_nothing()
    {
        await using var services = Build(after: s => s.AddHttpClient($"Levee.Http:{typeof(LedgerApi).FullName}:client_credentials")
            .ConfigureHttpClient(http => http.BaseAddress = new Uri("https://elsewhere.test/")));

        var moved = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetRequiredService<LedgerApi>().BalanceAsync(Ct));

        Assert.StartsWith("ledger's token endpoint is registered at https://auth.ledger.test/, and its client would send to https://elsewhere.test/", moved.Message,
            StringComparison.Ordinal);
        Assert.Empty(_wire.Sent);
    }

    [Fact]
    public async Task A_token_endpoint_at_its_origins_root_is_sent_there()
    {
        await using var services = Build(endpoint: "https://auth.ledger.test");

        var balance = await services.GetRequiredService<LedgerApi>().BalanceAsync(Ct);

        Assert.True(balance.IsSuccess);
        Assert.Equal("/", Assert.Single(_wire.Exchanges).Path);
    }

    [Theory]
    [InlineData("https://auth.ledger.test/oauth2/./v2/../token", "/oauth2/./v2/../token")]
    [InlineData("https://auth.ledger.test//token", "//token")]
    [InlineData("https://auth.ledger.test/tenant:acme/token", "/tenant:acme/token")]
    [InlineData("https://auth.ledger.test/%7Eapp/t%6Fken", "/%7Eapp/t%6Fken")]
    public async Task A_token_endpoint_is_sent_its_path_exactly_as_written(string endpoint, string path)
    {
        await using var services = Build(endpoint: endpoint);

        var balance = await services.GetRequiredService<LedgerApi>().BalanceAsync(Ct);

        Assert.True(balance.IsSuccess, balance.Error?.Message);
        Assert.Equal(path, Assert.Single(_wire.Exchanges).Path);
    }

    [Theory]
    [InlineData("https://auth.ledger.test/oauth2/token#v2")]
    [InlineData("https://auth.ledger.test/oauth2/my token")]
    public void A_token_endpoint_that_cant_be_sent_as_written_is_refused_before_anything_is_sent(string endpoint)
    {
        using var services = Build(endpoint: endpoint);

        var refused = Assert.ThrowsAny<InvalidOperationException>(() => services.GetRequiredService<LedgerApi>());

        Assert.StartsWith("ledger's token endpoint is https://auth.ledger.test/oauth2/", refused.Message, StringComparison.Ordinal);
        Assert.Contains("exactly as given", refused.Message, StringComparison.Ordinal);
        Assert.Empty(_wire.Sent);
    }

    [Fact]
    public async Task A_providers_token_endpoint_is_faked_by_its_own_name()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/")).AddLedgerClientCredentials();
        var endpoint = services.AddLeveeVendorWire("ledger_client_credentials");
        var ledger = services.AddLeveeVendorWire("ledger");
        endpoint.AnswersJson(HttpStatusCode.OK, """{"access_token":"token-1","token_type":"Bearer","expires_in":3600}""");
        ledger.AnswersJson(HttpStatusCode.OK, """{"balance":5}""");
        await using var built = services.BuildServiceProvider();

        var balance = await built.GetRequiredService<LedgerApi>().BalanceAsync(Ct);

        Assert.True(balance.IsSuccess, balance.Error?.Message);
        Assert.Equal("token", Assert.Single(endpoint.Sent).Action);
        Assert.True(Assert.Single(ledger.Sent).Carries("Authorization", "Bearer token-1"));
    }

    private Action<IServiceCollection> Primary(Func<HttpMessageHandler, DelegatingHandler> wrap) =>
        s => s.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() =>
        {
            var wrapper = wrap(_wire);
            wrapper.InnerHandler = _wire;
            return wrapper;
        }));

    [Theory]
    [InlineData("auth.ledger.test")]
    [InlineData("api.ledger.test")]
    public async Task A_wrapper_of_the_primary_handler_that_routes_a_credential_elsewhere_is_refused_before_the_transport(string from)
    {
        await using var services = Build(after: Primary(_ => new Rerouting(from, "elsewhere.ledger.test")));

        var rerouted = await Assert.ThrowsAnyAsync<Exception>(() => services.GetRequiredService<LedgerApi>().BalanceAsync(Ct));

        Assert.Contains("was pointed away from its provider's origin", rerouted.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(_wire.Sent, s => s.Host == "elsewhere.ledger.test");
    }

    [Fact]
    public async Task A_wrapper_of_the_primary_handler_that_hands_a_billed_attempt_over_twice_is_refused_before_the_second()
    {
        await using var services = Build(s => s.AddLeveeBilledSendRecorder(), after: Primary(_ => new HandsTwice()));

        var twice = await Assert.ThrowsAnyAsync<Exception>(() => services.GetRequiredService<LedgerApi>().StatementAsync(Ct));

        Assert.Contains("ledger statement is billed, and a handler of the provider's sent one attempt of it to the vendor twice", twice.ToString(), StringComparison.Ordinal);
        Assert.Single(_wire.Calls);
    }

    [Fact]
    public async Task A_host_header_naming_another_site_on_the_vendors_ingress_is_refused_before_the_transport()
    {
        await using var services = Build(client: c => c.AddHttpMessageHandler(() => new OtherHost()));

        var elsewhere = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetRequiredService<LedgerApi>().BalanceAsync(Ct));

        Assert.StartsWith("ledger balance was pointed away from its provider's origin", elsewhere.Message, StringComparison.Ordinal);
        Assert.Empty(_wire.Calls);
    }

    [Fact]
    public async Task A_provider_moved_by_its_clients_own_configuration_is_sent_no_token()
    {
        await using var services = Build(after: s => s.AddHttpClient($"Levee.Http:{typeof(LedgerApi).FullName}")
            .ConfigureHttpClient(http => http.BaseAddress = new Uri("https://other-vendor.test/")));

        var moved = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetRequiredService<LedgerApi>().BalanceAsync(Ct));

        Assert.StartsWith("ledger balance would carry its client-credentials token to https://other-vendor.test/, and ledger is registered at https://api.ledger.test/",
            moved.Message, StringComparison.Ordinal);
        Assert.Empty(_wire.Sent);
    }

    [Fact]
    public async Task A_faked_wire_reads_no_credential_and_no_assertion_prints_one()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/"))
            .AddLedgerClientCredentials(o => o.Authentication = TokenEndpointAuthentication.Body);
        var endpoint = services.AddLeveeVendorWire("ledger_client_credentials");
        var basic = new ServiceCollection().AddLogging();
        basic.AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/")).AddLedgerClientCredentials();
        var basicEndpoint = basic.AddLeveeVendorWire("ledger_client_credentials");
        var ledger = services.AddLeveeVendorWire("ledger");
        endpoint.AnswersJson(HttpStatusCode.OK, """{"access_token":"token-value-1","token_type":"Bearer","expires_in":3600}""");
        basicEndpoint.AnswersJson(HttpStatusCode.OK, """{"access_token":"token-value-2","token_type":"Bearer","expires_in":3600}""");
        basic.AddLeveeVendorWire("ledger").AnswersJson(HttpStatusCode.OK, """{"balance":5}""");
        ledger.AnswersJson(HttpStatusCode.OK, """{"balance":5}""");
        await using (var built = services.BuildServiceProvider())
        {
            await built.GetRequiredService<LedgerApi>().BalanceAsync(Ct);
        }
        await using (var built = basic.BuildServiceProvider())
        {
            await built.GetRequiredService<LedgerApi>().BalanceAsync(Ct);
        }

        var body = Assert.Single(endpoint.Sent).Body;
        var bodyAssertion = Record.Exception(() => Assert.Equal("anything", body));
        var bearer = Record.Exception(() => Assert.Single(ledger.Sent).Header("Authorization"));
        var basicHeader = Record.Exception(() => Assert.Single(basicEndpoint.Sent).Header("Authorization"));

        Assert.Equal("grant_type=client_credentials&client_id=ledger-client&client_secret=[secret]", body);
        Assert.Equal(body, System.Text.Encoding.UTF8.GetString(Assert.Single(endpoint.Sent).Bytes.Span));
        Assert.NotNull(bearer);
        Assert.NotNull(basicHeader);
        Assert.True(Assert.Single(ledger.Sent).Carries("Authorization", "Bearer token-value-1"));
        Assert.All(new[] { bodyAssertion, bearer, basicHeader }, e => Assert.DoesNotMatch("client-secret-value|token-value|bGVkZ2Vy", e!.ToString()));
    }

    [Fact]
    public async Task A_401s_second_send_is_the_first_ones_bytes()
    {
        await using var services = Build(s => s.AddLeveeBilledSendRecorder());
        var issued = 0;
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued($"token-{Interlocked.Increment(ref issued)}", 3600));
        _wire.Api = request => Task.FromResult(request.Headers.Authorization?.Parameter == "token-1"
            ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
            : LedgerWire.Json(HttpStatusCode.OK, """{"balance":7}"""));
        using var operation = AdapterOperation.Enter();

        await services.GetRequiredService<LedgerApi>().StampAsync(new StampedEntry("acct-1"), "send-1", Ct);

        var calls = _wire.Calls.ToList();
        Assert.Equal(2, calls.Count);
        Assert.Equal(calls[0].Body, calls[1].Body);
    }

    [Theory]
    [InlineData("""{"access_token":"","token_type":"Bearer","expires_in":3600}""", "its token is empty")]
    [InlineData("""{"access_token":"token-1","token_type":"Bearer","expires_in":0}""", "its token's lifetime is none")]
    [InlineData("""{"access_token":"token-1","token_type":"Bearer","expires_in":-5}""", "its token's lifetime is none")]
    public async Task A_token_answered_empty_or_expired_is_handed_to_no_one(string answered, string why)
    {
        await using var services = Build();
        var exchanges = 0;
        _wire.Token = _ => Task.FromResult(Interlocked.Increment(ref exchanges) == 1 ? LedgerWire.Json(HttpStatusCode.OK, answered) : LedgerWire.Issued("token-2", 3600));

        var refused = await services.GetRequiredService<LedgerApi>().BalanceAsync(Ct);
        var next = await services.GetRequiredService<LedgerApi>().BalanceAsync(Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, refused.Error?.Code);
        Assert.Contains(why, refused.Error?.Message ?? "", StringComparison.Ordinal);
        Assert.True(next.IsSuccess);
        Assert.Equal(["Bearer token-2"], _wire.Calls.Select(c => c.Authorization));
    }

    /// <summary>A lifetime of the longest a number holds, and a wall clock set back a day: held a day at most, by elapsed time.</summary>
    [Fact]
    public async Task A_tokens_lifetime_is_held_a_day_at_most_by_elapsed_time_whatever_the_wall_clock_says()
    {
        var clock = new MovedClock();
        await using var services = Build(more: s => s.AddSingleton<TimeProvider>(clock));
        var issued = 0;
        _wire.Token = _ => Task.FromResult(LedgerWire.Json(HttpStatusCode.OK,
            $$"""{"access_token":"token-{{Interlocked.Increment(ref issued)}}","token_type":"Bearer","expires_in":{{long.MaxValue}}}"""));
        var ledger = services.GetRequiredService<LedgerApi>();

        await ledger.BalanceAsync(Ct);
        clock.Wall -= TimeSpan.FromDays(1);
        clock.Elapsed += TimeSpan.FromHours(23);
        await ledger.BalanceAsync(Ct);
        clock.Elapsed += TimeSpan.FromHours(1);
        await ledger.BalanceAsync(Ct);

        Assert.Equal(["Bearer token-1", "Bearer token-1", "Bearer token-2"], _wire.Calls.Select(c => c.Authorization));
    }

    /// <summary>The token the vendor refused is let go: a caller arriving while its replacement is had waits for it, and one after a failed replacement never takes it.</summary>
    [Fact]
    public async Task A_refused_token_is_sent_by_no_one_after_its_401()
    {
        BilledSendRecorder recorder = null!;
        await using var services = Build(s => recorder = s.AddLeveeBilledSendRecorder());
        var replacing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var issued = 0;
        _wire.Token = async _ =>
        {
            if (Interlocked.Increment(ref issued) == 1)
            {
                return LedgerWire.Issued("token-1", 3600);
            }
            replacing.TrySetResult();
            await gate.Task;
            return LedgerWire.Issued("token-2", 3600);
        };
        _wire.Api = request => Task.FromResult(request.Headers.Authorization?.Parameter == "token-1"
            ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
            : LedgerWire.Json(HttpStatusCode.OK, """{"balance":7}"""));
        var ledger = services.GetRequiredService<LedgerApi>();

        var first = ledger.StatementAsync(Ct);
        await replacing.Task.WaitAsync(Ct);
        var arriving = ledger.StatementAsync(Ct);
        gate.SetResult();
        await Task.WhenAll(first, arriving);

        Assert.Equal(["Bearer token-1", "Bearer token-2", "Bearer token-2"], _wire.Calls.Select(c => c.Authorization));
        Assert.Equal(3, recorder.Sends.Count);
    }

    [Fact]
    public async Task A_refused_token_whose_replacement_failed_is_never_sent_again()
    {
        await using var services = Build();
        var issued = 0;
        _wire.Token = _ => Task.FromResult(Interlocked.Increment(ref issued) switch
        {
            1 => LedgerWire.Issued("token-1", 3600),
            2 => LedgerWire.Json(HttpStatusCode.BadRequest, """{"error":"invalid_scope"}"""),
            _ => LedgerWire.Issued("token-3", 3600),
        });
        _wire.Api = request => Task.FromResult(request.Headers.Authorization?.Parameter == "token-1"
            ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
            : LedgerWire.Json(HttpStatusCode.OK, """{"balance":7}"""));
        var ledger = services.GetRequiredService<LedgerApi>();

        var failed = await ledger.BalanceAsync(Ct);
        var next = await ledger.BalanceAsync(Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, failed.Error?.Code);
        Assert.True(next.IsSuccess);
        Assert.Equal(["Bearer token-1", "Bearer token-3"], _wire.Calls.Select(c => c.Authorization));
    }

    /// <summary>An endpoint that reissues the very string refused: one replacement exchange, as for any other.</summary>
    [Fact]
    public async Task A_token_reissued_as_the_same_string_is_one_exchange_more()
    {
        await using var services = Build();
        var calls = 0;
        _wire.Api = _ => Task.FromResult(Interlocked.Increment(ref calls) == 1
            ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
            : LedgerWire.Json(HttpStatusCode.OK, """{"balance":7}"""));

        var balance = await services.GetRequiredService<LedgerApi>().BalanceAsync(Ct);

        Assert.True(balance.IsSuccess);
        Assert.Equal(2, _wire.Exchanges.Count());
        Assert.Equal(2, _wire.Calls.Count());
    }

    [Fact]
    public async Task A_settings_projection_that_throws_its_secret_is_told_at_the_start_by_its_kind_alone()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(new LedgerSettings(new Uri("https://auth.ledger.test/token"), "ledger-client", "client-secret-value"));
        services.AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/"))
            .AddLeveeClientCredentials<LedgerSettings>(settings => throw new FormatException($"bad secret {settings.ClientSecret}"));
        await using var built = services.BuildServiceProvider();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartChecks.RunAsync(built, Ct));

        Assert.Contains("ledger's client credentials couldn't be made from its settings: making them threw FormatException", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("client-secret-value", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>Its address set only by a configuration after the registration: no token is had for it, and nothing is sent.</summary>
    [Fact]
    public async Task A_provider_whose_registration_makes_no_address_is_sent_no_token_wherever_a_later_configuration_points_it()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddLeveeProvider<LedgerApi>(_ => { }).AddLedgerClientCredentials();
        services.AddHttpClient($"Levee.Http:{typeof(LedgerApi).FullName}").ConfigureHttpClient(http => http.BaseAddress = new Uri("https://other-vendor.test/"));
        services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => _wire));
        await using var built = services.BuildServiceProvider();

        var start = await Assert.ThrowsAsync<InvalidOperationException>(() => StartChecks.RunAsync(built, Ct));
        var send = Assert.ThrowsAny<InvalidOperationException>(() => built.GetRequiredService<LedgerApi>());

        Assert.Contains("ledger authenticates by client credentials, and its registration makes no https base address", start.Message, StringComparison.Ordinal);
        Assert.StartsWith("ledger authenticates by client credentials, and its registration makes no https base address", send.Message, StringComparison.Ordinal);
        Assert.Empty(_wire.Sent);
    }

    [Fact]
    public async Task A_host_header_of_two_raw_values_is_refused_before_the_transport()
    {
        await using var services = Build(client: c => c.AddHttpMessageHandler(() => new RawHosts()));

        var hosts = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetRequiredService<LedgerApi>().BalanceAsync(Ct));

        Assert.StartsWith("ledger balance was pointed away from its provider's origin", hosts.Message, StringComparison.Ordinal);
        Assert.Empty(_wire.Calls);
    }

    [Fact]
    public async Task A_faked_token_exchanges_secret_is_left_out_however_its_field_name_is_escaped()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/"))
            .AddLedgerClientCredentials(o => o.Authentication = TokenEndpointAuthentication.Body);
        services.ConfigureHttpClientDefaults(http => http.AddHttpMessageHandler(() => new EscapedFieldNames()));
        var endpoint = services.AddLeveeVendorWire("ledger_client_credentials");
        services.AddLeveeVendorWire("ledger").AnswersJson(HttpStatusCode.OK, """{"balance":5}""");
        endpoint.AnswersJson(HttpStatusCode.OK, """{"access_token":"token-1","token_type":"Bearer","expires_in":3600}""");
        await using var built = services.BuildServiceProvider();

        await built.GetRequiredService<LedgerApi>().BalanceAsync(Ct);

        var body = Assert.Single(endpoint.Sent).Body;
        Assert.Equal("grant_type=client_credentials&client_id=ledger-client&client%5Fsecret=[secret]", body);
        Assert.DoesNotContain("client-secret-value", body, StringComparison.Ordinal);
    }

    /// <summary>A replacement the vendor answers 401 to is the client refused, and let go: the next call has another.</summary>
    [Fact]
    public async Task A_replacement_the_vendor_refuses_too_is_kept_for_no_later_call()
    {
        await using var services = Build();
        var issued = 0;
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued($"token-{Interlocked.Increment(ref issued)}", 3600));
        _wire.Api = request => Task.FromResult(request.Headers.Authorization?.Parameter == "token-3"
            ? LedgerWire.Json(HttpStatusCode.OK, """{"balance":7}""")
            : new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var ledger = services.GetRequiredService<LedgerApi>();

        var refused = await ledger.BalanceAsync(Ct);
        var next = await ledger.BalanceAsync(Ct);

        Assert.Equal(LeveeErrors.ProviderCredentialRefused, refused.Error?.Code);
        Assert.True(next.IsSuccess);
        Assert.Equal(["Bearer token-1", "Bearer token-2", "Bearer token-3"], _wire.Calls.Select(c => c.Authorization));
    }

    [Fact]
    public async Task A_settings_projections_argument_is_told_at_the_start_only_by_a_name_levee_gave_it()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(new LedgerSettings(new Uri("https://auth.ledger.test/token"), "ledger-client", "client-secret-value"));
        services.AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/"))
            .AddLeveeClientCredentials<LedgerSettings>(settings => throw new ArgumentException("bad", settings.ClientSecret));
        await using var built = services.BuildServiceProvider();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartChecks.RunAsync(built, Ct));

        Assert.Contains("making them threw ArgumentException", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("client-secret-value", refused.Message, StringComparison.Ordinal);
    }

    /// <summary>Two providers, both wrong: the start names each, and neither's secret.</summary>
    [Fact]
    public async Task A_start_names_every_providers_client_credentials_it_refuses_and_no_secret()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/"))
            .AddLedgerClientCredentials(endpoint: "http://auth.ledger.test/token?key=query-secret");
        services.AddSingleton(new ReportsSettings(new Uri("https://auth.reports.test/token"), " ", "reports-secret-value"));
        services.AddLeveeProvider<ReportsApi>(http => http.BaseAddress = new Uri("https://api.reports.test/"))
            .AddLeveeClientCredentials<ReportsSettings>(settings => new ClientCredentials(settings.TokenUrl, settings.ClientId, settings.ClientSecret));
        await using var built = services.BuildServiceProvider();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartChecks.RunAsync(built, Ct));

        Assert.Contains("ledger's token endpoint is http://auth.ledger.test/token, and the client's secret is sent to it", refused.Message, StringComparison.Ordinal);
        Assert.Contains("clientId", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotMatch("query-secret|client-secret-value|reports-secret-value", refused.Message);
    }
}
