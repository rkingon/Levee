using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Serialization;
using Levee.Http;
using Levee.Testing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Levee.IntegrationTests;

/// <summary>A vendor whose calls are authenticated by each connection's OAuth grant: its own wire camelCase, as a provider's is unless it says.</summary>
[Provider("ledger")]
internal sealed class LedgerApi(ProviderClient<LedgerApi> ledger)
{
    [ProviderAction("balance", Acts.Reads)]
    public Task<Result<LedgerBalance>> BalanceAsync(string connection, CancellationToken ct) =>
        ledger.SendAsync<LedgerBalance>(ProviderRequest.Get("balance").WithCredential(ProviderCredential.OAuth(connection)), ct);

    [ProviderAction("statement", Acts.Reads, Billed = true)]
    public Task<Result<LedgerBalance>> StatementAsync(string connection, CancellationToken ct) =>
        ledger.SendAsync<LedgerBalance>(ProviderRequest.Get("statement").WithCredential(ProviderCredential.OAuth(connection)), ct);

    [ProviderAction("entries.post", Acts.ByKey, Billed = true)]
    public Task<Result<LedgerBalance>> PostAsync(LedgerEntry entry, string sendId, string connection, CancellationToken ct) =>
        ledger.SendAsync<LedgerBalance>(ProviderRequest.Post("entries", entry).WithIdempotencyKey(sendId).WithCredential(ProviderCredential.OAuth(connection)), ct);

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

/// <summary>The ledger's client and token endpoint as a deployment sets them: registered by hand here, bound from its section in an app.</summary>
internal sealed record LedgerSettings(Uri TokenUrl, string ClientId, string ClientSecret)
{
    public override string ToString() => $"LedgerSettings {{ TokenUrl = {TokenUrl}, ClientId = {ClientId} }}";
}

internal static class LedgerOAuth
{
    /// <summary>The ledger's OAuth, its client from <see cref="LedgerSettings"/>, as an adapter's setup registers it.</summary>
    public static IHttpClientBuilder AddLedgerOAuth(this IHttpClientBuilder ledger, Action<ProviderOAuthOptions>? oauth = null,
        string endpoint = "https://auth.ledger.test/oauth2/token")
    {
        ledger.Services.TryAddSingleton(new LedgerSettings(new Uri(endpoint), "ledger-client", "client-secret-value"));
        return ledger.AddLeveeOAuth<LedgerSettings>(settings => new OAuthClient(settings.TokenUrl, settings.ClientId, settings.ClientSecret), oauth);
    }
}

internal sealed record LedgerEntry(string Account, decimal Amount);

/// <summary>Another vendor's client that names itself as the ledger does.</summary>
[Provider("ledger")]
internal sealed class LedgerTwinApi(ProviderClient<LedgerTwinApi> twin)
{
    [ProviderAction("balance", Acts.Reads)]
    public Task<Result<LedgerBalance>> BalanceAsync(CancellationToken ct) => twin.SendAsync<LedgerBalance>(ProviderRequest.Get("balance"), ct);
}

/// <summary>A vendor whose name is what the ledger's token endpoint is registered under.</summary>
[Provider("ledger_oauth")]
internal sealed class LedgerOAuthNamesakeApi(ProviderClient<LedgerOAuthNamesakeApi> namesake)
{
    [ProviderAction("balance", Acts.Reads)]
    public Task<Result<LedgerBalance>> BalanceAsync(CancellationToken ct) => namesake.SendAsync<LedgerBalance>(ProviderRequest.Get("balance"), ct);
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

/// <summary>A store that loses one write, as one whose commit went unanswered: what a refresh's second lease recovers.</summary>
internal sealed class LosesWrite(IProviderGrantStore store, int lost, LosesWrite.Loss loss = LosesWrite.Loss.Refused, Func<Task>? meanwhile = null)
    : IProviderGrantStore, IProviderGrantRing
{
    private int _writes;

    // The key ring is the store's, as a node's wrapper of it keeps it: every node reads the grants it writes.
    IReadOnlyList<string> IProviderGrantRing.Elements() => ((IProviderGrantRing)store).Elements();

    void IProviderGrantRing.Add(string name, string element) => ((IProviderGrantRing)store).Add(name, element);

    string IProviderGrantRing.Where() => ((IProviderGrantRing)store).Where();

    Task<IAsyncDisposable> IProviderGrantRing.HoldAsync(CancellationToken ct) => ((IProviderGrantRing)store).HoldAsync(ct);

    /// <summary>How the write is lost: refused before it's written, written with its answer lost, or thrown as a store's transient failure.</summary>
    public enum Loss
    {
        Refused,
        Unacknowledged,
        Thrown,
    }

    private int Lost => lost;

    private Loss Kind => loss;

    private Func<Task>? Meanwhile => meanwhile;

    public bool Durable => store.Durable;

    public Task<byte[]?> ReadAsync(ProviderGrantKey key, CancellationToken ct) => store.ReadAsync(key, ct);

    public async Task<IProviderGrantLease> LeaseAsync(ProviderGrantKey key, TimeSpan hold, CancellationToken ct) => new Lease(this, await store.LeaseAsync(key, hold, ct));

    private sealed class Lease(LosesWrite owner, IProviderGrantLease lease) : IProviderGrantLease
    {
        private bool _lost;

        public byte[]? Grant => lease.Grant;

        public async Task<bool> WriteAsync(byte[]? grant, CancellationToken ct)
        {
            if (Interlocked.Increment(ref owner._writes) != owner.Lost)
            {
                return await lease.WriteAsync(grant, ct);
            }
            _lost = true;
            return owner.Kind switch
            {
                Loss.Unacknowledged => await lease.WriteAsync(grant, ct) && false,
                Loss.Thrown => throw new IOException("The store's connection broke."),
                _ => false,
            };
        }

        /// <summary>Let go, then what another node does before the refresh's second lease is had.</summary>
        public async ValueTask DisposeAsync()
        {
            await lease.DisposeAsync();
            if (_lost && owner.Meanwhile is { } other)
            {
                await other();
            }
        }
    }
}

/// <summary>A store whose next read, once armed, holds what it read until it's let go: a node's read in flight while another changes the grant.</summary>
internal sealed class HeldRead(IProviderGrantStore store) : IProviderGrantStore, IProviderGrantRing
{
    private TaskCompletionSource? _armed;

    // The key ring is the store's, as a node's wrapper of it keeps it: every node reads the grants it writes.
    IReadOnlyList<string> IProviderGrantRing.Elements() => ((IProviderGrantRing)store).Elements();

    void IProviderGrantRing.Add(string name, string element) => ((IProviderGrantRing)store).Add(name, element);

    string IProviderGrantRing.Where() => ((IProviderGrantRing)store).Where();

    Task<IAsyncDisposable> IProviderGrantRing.HoldAsync(CancellationToken ct) => ((IProviderGrantRing)store).HoldAsync(ct);

    public TaskCompletionSource Read { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool Durable => store.Durable;

    public void Arm() => _armed = Release;

    public async Task<byte[]?> ReadAsync(ProviderGrantKey key, CancellationToken ct)
    {
        var read = await store.ReadAsync(key, ct);
        if (Interlocked.Exchange(ref _armed, null) is { } release)
        {
            Read.SetResult();
            await release.Task;
        }
        return read;
    }

    public Task<IProviderGrantLease> LeaseAsync(ProviderGrantKey key, TimeSpan hold, CancellationToken ct) => store.LeaseAsync(key, hold, ct);
}

/// <summary>A handler of the app's that hands one attempt to the wire twice.</summary>
internal sealed class SendsTwice : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        (await base.SendAsync(request, cancellationToken)).Dispose();
        return await base.SendAsync(request, cancellationToken);
    }
}

/// <summary>The ledger's API and its token endpoint, faked: what each was sent, and each answer as the test says.</summary>
internal sealed class LedgerWire : HttpMessageHandler
{
    public ConcurrentQueue<(string Host, string Path, string? Authorization, string Body)> Sent { get; } = new();

    /// <summary>The idempotency key each request carried, in the order sent.</summary>
    public ConcurrentQueue<string?> Keys { get; } = new();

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
        Keys.Enqueue(request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null);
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

/// <summary>Data Protection as these tests reach past it: the window in which it reloads its ring for a key it doesn't know.</summary>
internal static class DataProtection
{
    /// <summary>Closes the window a node's ring is reloaded in for a key it doesn't know, as two minutes after it was made.</summary>
    public static void ReloadsForNoUnknownKey(IServiceProvider services)
    {
        var provider = services.GetRequiredService<Microsoft.AspNetCore.DataProtection.KeyManagement.Internal.IKeyRingProvider>();
        provider.GetType().GetProperty("AutoRefreshWindowEnd", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(provider, DateTime.UtcNow.AddSeconds(-1));
    }
}

/// <summary>Data Protection that stops protecting when a test says, as a ring that can't be reached would.</summary>
internal sealed class SwitchedProtection(IDataProtectionProvider inner) : IDataProtectionProvider
{
    public bool Fails { get; set; }

    public IDataProtector CreateProtector(string purpose) => new Protector(inner.CreateProtector(purpose), this);

    private sealed class Protector(IDataProtector inner, SwitchedProtection switched) : IDataProtector
    {
        public IDataProtector CreateProtector(string purpose) => new Protector(inner.CreateProtector(purpose), switched);

        public byte[] Protect(byte[] plaintext) => switched.Fails ? throw new System.Security.Cryptography.CryptographicException("The ring wasn't reached.") : inner.Protect(plaintext);

        public byte[] Unprotect(byte[] protectedData) => inner.Unprotect(protectedData);
    }
}

/// <summary>A clock a test moves.</summary>
internal sealed class MovedClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>A key ring in memory, as Data Protection's repository.</summary>
internal sealed class RingInMemory : Microsoft.AspNetCore.DataProtection.Repositories.IXmlRepository
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<System.Xml.Linq.XElement> _elements = new();

    public IReadOnlyCollection<System.Xml.Linq.XElement> GetAllElements() => [.. _elements.Select(e => new System.Xml.Linq.XElement(e))];

    public void StoreElement(System.Xml.Linq.XElement element, string friendlyName) => _elements.Enqueue(new System.Xml.Linq.XElement(element));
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
        Action<ProviderOAuthOptions>? oauth = null, string api = "https://api.ledger.test/", Action<IHttpClientBuilder>? client = null,
        Action<IServiceCollection>? after = null, string endpoint = "https://auth.ledger.test/oauth2/token")
    {
        var services = new ServiceCollection();
        services.AddLogging(l => l.AddProvider(_logs).SetMinimumLevel(LogLevel.Trace));
        more?.Invoke(services);
        var registered = services.AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri(api), o => o.RetryDelay = TimeSpan.Zero);
        client?.Invoke(registered);
        registered.AddLedgerOAuth(o =>
        {
            o.Grant = grant;
            oauth?.Invoke(o);
        }, endpoint);
        services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => _wire));
        if (store is not null)
        {
            services.Replace(ServiceDescriptor.Singleton(store));
        }
        after?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private static ProviderGrantsInMemory Store()
    {
        var services = new ServiceCollection();
        return services.AddLeveeProviderGrantsInMemory();
    }

    private static readonly ProviderGrantKey Connection1 = new("ledger", "conn-1", "");

    /// <summary>What the store was handed for <paramref name="key"/>, as <paramref name="services"/> reads it: the grant as Levee wrote it, before it was protected.</summary>
    private static async Task<string> KeptAsync(IServiceProvider services, ProviderGrantsInMemory store, ProviderGrantKey key) =>
        Encoding.UTF8.GetString(services.GetRequiredService<ProviderGrantProtection>().Unprotect(key, (await store.ReadAsync(key, Ct))!));

    /// <summary>The Data Protection key a payload was protected under: the 16 bytes after its 4-byte magic header.</summary>
    private static Guid KeyOf(byte[] payload) => new(payload.AsSpan(4, 16));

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

    /// <summary>A keyed, billed action: the second send is the same act at the vendor (its key and its bytes), and a send of its own in the record.</summary>
    [Fact]
    public async Task A_401_sends_a_keyed_billed_action_again_with_its_one_key_and_body_as_two_records()
    {
        BilledSendRecorder recorder = null!;
        await using var services = Build(OAuthGrant.RefreshToken, Store(), s => recorder = s.AddLeveeBilledSendRecorder());
        var issued = 0;
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued($"token-{Interlocked.Increment(ref issued)}", 3600));
        _wire.Api = request => Task.FromResult(request.Headers.Authorization?.Parameter == "token-1"
            ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
            : LedgerWire.Json(HttpStatusCode.OK, """{"balance":7}"""));
        using var operation = AdapterOperation.Enter();
        await services.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-0", Ct);

        var posted = await services.GetRequiredService<LedgerApi>().PostAsync(new LedgerEntry("acct-1", 12.5m), "send-1", "conn-1", Ct);

        Assert.True(posted.IsSuccess);
        var calls = _wire.Sent.Select((s, i) => (s, Key: _wire.Keys.ElementAt(i))).Where(c => c.s.Host == "api.ledger.test").ToList();
        Assert.Equal(2, calls.Count);
        Assert.All(calls, c => Assert.Equal("send-1", c.Key));
        Assert.Equal(calls[0].s.Body, calls[1].s.Body);
        Assert.Equal(2, recorder.Sends.Select(s => s.Id).Distinct().Count());
        Assert.Equal([(int?)401, 200], recorder.Sends.Select(s => s.Status));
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
        Assert.Contains("refresh-1", await KeptAsync(second, store, Connection1), StringComparison.Ordinal);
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
        for (var waited = 0; waited < 100 && !(await KeptAsync(services, store, Connection1)).Contains("refresh-rotated", StringComparison.Ordinal); waited++)
        {
            await Task.Delay(20, Ct);
        }

        Assert.Contains("refresh-rotated", await KeptAsync(services, store, Connection1), StringComparison.Ordinal);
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

        Assert.Contains(_logs.Entries, e => e.Message.Contains("ledger_oauth token.spend attempt 1 answered 200", StringComparison.Ordinal));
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
            .AddLedgerOAuth()
            .AddHttpMessageHandler(() => new OwnAuthorization());
        services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => _wire));
        await using var built = services.BuildServiceProvider();

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => built.GetRequiredService<LedgerApi>().OwnBalanceAsync(Ct));

        Assert.StartsWith("ledger balance.own's OAuth token was changed or added to by a handler of the provider's", thrown.Message, StringComparison.Ordinal);
        Assert.Empty(_wire.Calls);
    }

    [Fact]
    public void OAuth_is_registered_once_and_its_client_never_prints_its_secret()
    {
        var provider = new ServiceCollection().AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/"));
        provider.AddLedgerOAuth();

        var twice = Assert.Throws<InvalidOperationException>(() => provider.AddLedgerOAuth());

        Assert.Equal("ledger's OAuth is registered twice. Fix: call AddLeveeOAuth once, where its typed client is registered.", twice.Message);
        Assert.DoesNotContain("client-secret-value", new OAuthClient(new Uri("https://auth.ledger.test/token"), "ledger-client", "client-secret-value").ToString(),
            StringComparison.Ordinal);
    }

    /// <summary>What follows runs as a platform operation's handler: its scope every tenant's.</summary>
    private static AmbientOperation.Restore Platform() => AmbientOperation.Enter(new OperationContext(new SystemPrincipal("platform-test"),
        new OperationDescriptor<ReadMeterAcross, decimal>("probe.platform", "A platform operation.", "system", Effects.Read, Idempotency.None, platform: true, @internal: true,
            metadata: [], errors: [], callerScoped: false, unscoped: false, resultNullable: false),
        new WorkScope(null, ReadOnly: true), DateTimeOffset.UtcNow));

    private static Task<HttpResponseMessage> BrokenOff() => Task.FromException<HttpResponseMessage>(new HttpRequestException(HttpRequestError.ResponseEnded));

    [Fact]
    public void A_provider_name_is_one_registrations_its_token_endpoints_included()
    {
        var services = new ServiceCollection();
        services.AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/"));
        var twin = Assert.Throws<InvalidOperationException>(() => services.AddLeveeProvider<LedgerTwinApi>(http => http.BaseAddress = new Uri("https://twin.test/")));
        var other = new ServiceCollection();
        other.AddLeveeProvider<LedgerOAuthNamesakeApi>(http => http.BaseAddress = new Uri("https://namesake.test/"));
        var endpoint = Assert.Throws<InvalidOperationException>(() => other.AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/"))
            .AddLedgerOAuth());

        Assert.StartsWith("LedgerTwinApi is registered as provider ledger, and LedgerApi is provider ledger already", twin.Message, StringComparison.Ordinal);
        Assert.StartsWith("ledger's OAuth token endpoint is registered as provider ledger_oauth, and LedgerOAuthNamesakeApi is provider ledger_oauth already",
            endpoint.Message, StringComparison.Ordinal);
    }

    /// <summary>Tokens with no lifetime, so a node that held one would send it until refused: the store is what decides.</summary>
    [Fact]
    public async Task A_disconnect_or_a_reconnect_on_one_node_holds_on_every_nodes_next_send()
    {
        var store = Store();
        _wire.Token = body => Task.FromResult(LedgerWire.Issued(body.Contains("refresh-a", StringComparison.Ordinal) ? "token-a" : "token-b", expiresIn: null));
        await using var one = Build(OAuthGrant.RefreshToken, store);
        await using var two = Build(OAuthGrant.RefreshToken, store);
        using var operation = AdapterOperation.Enter(Effects.Read);
        await one.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-a", Ct);
        await one.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);
        await two.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);

        await one.GetRequiredService<ProviderGrants<LedgerApi>>().DisconnectAsync("conn-1", Ct);
        var disconnected = await two.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);
        await one.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-b", Ct);
        var reconnected = await two.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);

        Assert.Equal(LeveeErrors.ProviderNotConnected, disconnected.Error?.Code);
        Assert.True(reconnected.IsSuccess);
        Assert.Equal(["Bearer token-a", "Bearer token-a", "Bearer token-b"], _wire.Calls.Select(c => c.Authorization));
    }

    [Fact]
    public async Task A_refresh_that_may_have_reached_the_vendor_is_never_sent_again_and_its_connection_is_consented_again()
    {
        var store = Store();
        await using var services = Build(OAuthGrant.RefreshToken, store);
        var exchanges = 0;
        _wire.Token = _ => Interlocked.Increment(ref exchanges) == 1 ? BrokenOff() : Task.FromResult(LedgerWire.Issued("token-1", 3600, "refresh-1"));
        using var operation = AdapterOperation.Enter(Effects.Read);
        await services.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-0", Ct);

        var broken = await services.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);
        await using var two = Build(OAuthGrant.RefreshToken, store);
        var next = await two.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);
        await services.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-consented", Ct);
        var consented = await services.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);

        Assert.Equal(LeveeErrors.ProviderNotConnected, broken.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderNotConnected, next.Error?.Code);
        Assert.Contains(_logs.Entries, e => e.Message.Contains("ledger connection conn-1's refresh may have reached the vendor", StringComparison.Ordinal));
        Assert.Equal(["grant_type=refresh_token&refresh_token=refresh-0", "grant_type=refresh_token&refresh_token=refresh-consented"], _wire.Exchanges.Select(e => e.Body));
        Assert.True(consented.IsSuccess);
    }

    [Fact]
    public async Task A_refresh_a_handler_of_the_apps_hands_to_the_wire_twice_is_refused_there_and_never_sent_again()
    {
        var store = Store();
        await using var services = Build(OAuthGrant.RefreshToken, store, s => s.ConfigureHttpClientDefaults(http => http.AddHttpMessageHandler(() => new SendsTwice())));
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued("token-1", 3600, "refresh-1"));
        using var operation = AdapterOperation.Enter(Effects.Read);
        await services.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-0", Ct);

        var twice = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct));
        var next = await services.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);

        Assert.StartsWith("ledger_oauth token.spend spends what it sends (a refresh token, an authorization code), and a handler of the provider's sent one attempt of it to the vendor twice",
            twice.Message, StringComparison.Ordinal);
        Assert.Single(_wire.Exchanges);
        Assert.Equal(LeveeErrors.ProviderNotConnected, next.Error?.Code);
    }

    /// <summary>B's read is in flight, holding the grant as it was, while A reconnects the connection to another account: B's next send reads it again.</summary>
    [Fact]
    public async Task A_send_started_after_a_reconnect_never_joins_a_read_from_before_it()
    {
        var memory = Store();
        var held = new HeldRead(memory);
        _wire.Token = body => Task.FromResult(LedgerWire.Issued(body.Contains("refresh-a", StringComparison.Ordinal) ? "token-a" : "token-b", 3600));
        await using var one = Build(OAuthGrant.RefreshToken, memory);
        await using var two = Build(OAuthGrant.RefreshToken, held);
        using var operation = AdapterOperation.Enter(Effects.Read);
        await one.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-a", Ct);
        await one.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);

        held.Arm();
        var before = two.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);
        await held.Read.Task.WaitAsync(Ct);
        await one.GetRequiredService<ProviderGrants<LedgerApi>>().DisconnectAsync("conn-1", Ct);
        await one.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-b", Ct);
        var after = two.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);
        var answered = await after.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        held.Release.SetResult();
        await before;

        Assert.True(answered.IsSuccess);
        Assert.Equal("Bearer token-b", _wire.Calls.Select(c => c.Authorization).ElementAt(1));
    }

    [Fact]
    public async Task A_token_endpoint_moved_by_its_clients_own_configuration_is_sent_nothing()
    {
        await using var services = Build(OAuthGrant.ClientCredentials,
            after: s => s.AddHttpClient($"Levee.Http:{typeof(LedgerApi).FullName}:oauth").ConfigureHttpClient(http => http.BaseAddress = new Uri("https://elsewhere.test/")));

        var moved = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetRequiredService<LedgerApi>().OwnBalanceAsync(Ct));

        Assert.StartsWith("ledger's OAuth token endpoint is registered at https://auth.ledger.test, and its client would send to https://elsewhere.test", moved.Message,
            StringComparison.Ordinal);
        Assert.Empty(_wire.Sent);
    }

    [Fact]
    public async Task An_authorization_code_that_may_have_reached_the_vendor_isnt_sent_again()
    {
        await using var services = Build(OAuthGrant.RefreshToken, Store());
        _wire.Token = _ => BrokenOff();
        using var operation = AdapterOperation.Enter(Effects.Read);

        var connected = await services.GetRequiredService<ProviderGrants<LedgerApi>>()
            .ConnectAsync("conn-1", "code-1", new Uri("https://app.test/connect/ledger"), null, Ct);

        Assert.Equal(LeveeErrors.ProviderNotConnected, connected.Error?.Code);
        Assert.Single(_wire.Exchanges);
    }

    [Fact]
    public async Task A_clients_own_exchange_is_sent_again_after_a_break()
    {
        await using var services = Build(OAuthGrant.ClientCredentials);
        var exchanges = 0;
        _wire.Token = _ => Interlocked.Increment(ref exchanges) == 1 ? BrokenOff() : Task.FromResult(LedgerWire.Issued("token-1", 3600));

        var balance = await services.GetRequiredService<LedgerApi>().OwnBalanceAsync(Ct);

        Assert.True(balance.IsSuccess);
        Assert.Equal(2, _wire.Exchanges.Count());
    }

    [Fact]
    public async Task A_refreshed_grant_whose_write_was_lost_is_kept_by_a_second_lease()
    {
        var memory = Store();
        await using var services = Build(OAuthGrant.RefreshToken, new LosesWrite(memory, lost: 2));
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued("token-1", 3600, "refresh-1"));
        using var operation = AdapterOperation.Enter(Effects.Read);
        await services.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-0", Ct);

        var balance = await services.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);

        Assert.True(balance.IsSuccess);
        Assert.Single(_wire.Exchanges);
        Assert.Contains("refresh-1", await KeptAsync(services, memory, Connection1), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Unacknowledged")]
    [InlineData("Thrown")]
    public async Task A_refreshed_grant_whose_write_was_lost_or_threw_is_kept_once(string loss)
    {
        var memory = Store();
        await using var services = Build(OAuthGrant.RefreshToken, new LosesWrite(memory, lost: 2, Enum.Parse<LosesWrite.Loss>(loss)));
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued("token-1", 3600, "refresh-1"));
        using var operation = AdapterOperation.Enter(Effects.Read);
        await services.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-0", Ct);

        var balance = await services.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);

        Assert.True(balance.IsSuccess, balance.Error?.Message);
        Assert.Single(_wire.Exchanges);
        Assert.Contains("refresh-1", await KeptAsync(services, memory, Connection1), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_disconnect_between_a_lost_write_and_its_recovery_stays_disconnected()
    {
        var memory = Store();
        ServiceProvider services = null!;
        var other = Build(OAuthGrant.RefreshToken, memory);
        services = Build(OAuthGrant.RefreshToken, new LosesWrite(memory, lost: 2, meanwhile: async () =>
        {
            using (AdapterOperation.Enter(Effects.Read))
            {
                await other.GetRequiredService<ProviderGrants<LedgerApi>>().DisconnectAsync("conn-1", Ct);
            }
        }));
        await using (other)
        await using (services)
        {
            _wire.Token = _ => Task.FromResult(LedgerWire.Issued("token-1", 3600, "refresh-1"));
            using var operation = AdapterOperation.Enter(Effects.Read);
            await services.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-0", Ct);

            var balance = await services.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);

            Assert.Equal(LeveeErrors.StoreUnavailable, balance.Error?.Code);
            Assert.Null(await memory.ReadAsync(new ProviderGrantKey("ledger", "conn-1", ""), Ct));
        }
    }

    [Fact]
    public async Task A_platform_operation_has_no_connections_grant()
    {
        await using var services = Build(OAuthGrant.RefreshToken, Store());
        using var platform = Platform();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct));
        var connect = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-0", Ct));

        Assert.StartsWith("ledger balance is sent with a connection's OAuth grant from probe.platform, a platform operation", refused.Message, StringComparison.Ordinal);
        Assert.StartsWith("ledger its grant is sent with a connection's OAuth grant from probe.platform", connect.Message, StringComparison.Ordinal);
        Assert.Empty(_wire.Sent);
    }

    [Fact]
    public async Task No_token_or_client_secret_is_sent_in_the_clear()
    {
        await using var cleartext = Build(OAuthGrant.ClientCredentials, endpoint: "http://auth.ledger.test/token");
        await using var local = Build(OAuthGrant.ClientCredentials, endpoint: "http://localhost:8080/token");
        var endpoint = Assert.Throws<InvalidOperationException>(() => cleartext.GetRequiredService<LedgerApi>());
        var loopback = Assert.Throws<InvalidOperationException>(() => local.GetRequiredService<LedgerApi>());
        await using var services = Build(OAuthGrant.ClientCredentials, api: "http://api.ledger.test/");

        var bearer = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetRequiredService<LedgerApi>().OwnBalanceAsync(Ct));

        Assert.StartsWith("ledger's OAuth token endpoint is http://auth.ledger.test/token, and the client's secret and every grant are sent to it", endpoint.Message,
            StringComparison.Ordinal);
        Assert.StartsWith("ledger balance.own would carry its OAuth token to http://api.ledger.test, which isn't https", bearer.Message, StringComparison.Ordinal);
        Assert.StartsWith("ledger's OAuth token endpoint is http://localhost:8080/token", loopback.Message, StringComparison.Ordinal);
        Assert.Empty(_wire.Sent);
    }

    [Fact]
    public async Task A_401_a_handler_of_the_apps_made_isnt_the_vendors_and_sends_nothing_again()
    {
        await using var services = Build(OAuthGrant.ClientCredentials, client: c => c.AddHttpMessageHandler(() => new RewritesToUnauthorized()));

        var balance = await services.GetRequiredService<LedgerApi>().OwnBalanceAsync(Ct);

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, balance.Error?.Code);
        Assert.Single(_wire.Calls);
        Assert.Single(_wire.Exchanges);
    }

    [Fact]
    public async Task A_token_endpoint_at_its_origins_root_is_sent_there()
    {
        await using var services = Build(OAuthGrant.ClientCredentials, endpoint: "https://auth.ledger.test");

        var balance = await services.GetRequiredService<LedgerApi>().OwnBalanceAsync(Ct);

        Assert.True(balance.IsSuccess);
        Assert.Equal("/", Assert.Single(_wire.Exchanges).Path);
    }

    [Fact]
    public async Task The_in_memory_store_keeps_its_own_bytes_so_a_grant_changes_only_through_a_lease()
    {
        var store = Store();
        var key = new ProviderGrantKey("ledger", "conn-1", "");
        var written = Encoding.UTF8.GetBytes("kept");
        await using (var lease = await store.LeaseAsync(key, TimeSpan.FromSeconds(30), Ct))
        {
            await lease.WriteAsync(written, Ct);
        }

        written[0] = (byte)'X';
        (await store.ReadAsync(key, Ct))![0] = (byte)'Y';

        Assert.Equal("kept", Encoding.UTF8.GetString((await store.ReadAsync(key, Ct))!));
    }

    [Fact]
    public async Task A_providers_token_endpoint_is_faked_by_its_own_name()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddLeveeProvider<LedgerApi>(http => http.BaseAddress = new Uri("https://api.ledger.test/"))
            .AddLedgerOAuth();
        var endpoint = services.AddLeveeVendorWire("ledger_oauth");
        var ledger = services.AddLeveeVendorWire("ledger");
        endpoint.AnswersJson(HttpStatusCode.OK, """{"access_token":"token-1","token_type":"Bearer","expires_in":3600}""");
        ledger.AnswersJson(HttpStatusCode.OK, """{"balance":5}""");
        await using var built = services.BuildServiceProvider();

        var balance = await built.GetRequiredService<LedgerApi>().OwnBalanceAsync(Ct);

        Assert.True(balance.IsSuccess, balance.Error?.Message);
        Assert.Equal("token", Assert.Single(endpoint.Sent).Action);
        Assert.True(Assert.Single(ledger.Sent).Carries("Authorization", "Bearer token-1"));
    }

    [Fact]
    public async Task The_in_memory_store_holds_what_every_store_holds() => await ProviderGrantStoreConformance.CheckAsync(Store(), Ct);

    [Fact]
    public async Task A_grant_is_encrypted_before_the_store_sees_it_and_reads_only_as_its_own_connections()
    {
        var store = Store();
        await using var services = Build(OAuthGrant.RefreshToken, store);
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued("token-value-1", 3600, "refresh-value-1"));
        using var operation = AdapterOperation.Enter(Effects.Read);
        await services.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-value-0", Ct);
        var connected = (await store.ReadAsync(Connection1, Ct))!;
        await services.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);
        var refreshed = (await store.ReadAsync(Connection1, Ct))!;
        var another = new ProviderGrantKey("ledger", "conn-2", "");
        await using (var lease = await store.LeaseAsync(another, TimeSpan.FromSeconds(30), Ct))
        {
            await lease.WriteAsync(refreshed, Ct);
        }

        var moved = await services.GetRequiredService<LedgerApi>().BalanceAsync("conn-2", Ct);

        Assert.All(new[] { connected, refreshed }, kept => Assert.DoesNotMatch("refresh-value|token-value|refresh_token|access|spent", Encoding.UTF8.GetString(kept)));
        Assert.Contains("refresh-value-1", await KeptAsync(services, store, Connection1), StringComparison.Ordinal);
        Assert.Equal(LeveeErrors.ProviderNotConnected, moved.Error?.Code);
        Assert.Single(_wire.Exchanges);
        Assert.Equal(refreshed, await store.ReadAsync(another, Ct));
        var said = Assert.Single(_logs.Entries, e => e.Level == LogLevel.Error);
        Assert.StartsWith("ledger's grant for connection conn-2 can't be read with this node's Data Protection key ring", said.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(refreshed), said.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_node_whose_key_ring_isnt_the_grants_answers_not_connected_says_so_and_leaves_the_grant_kept()
    {
        var store = Store();
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued("token-1", 3600, "refresh-1"));
        using var operation = AdapterOperation.Enter(Effects.Read);
        await using var first = Build(OAuthGrant.RefreshToken, store);
        await first.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-0", Ct);
        await first.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);
        var kept = await store.ReadAsync(Connection1, Ct);
        await using var stranger = Build(OAuthGrant.RefreshToken, store, s => s.AddDataProtection().UseEphemeralDataProtectionProvider());

        var unread = await stranger.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);
        var read = await first.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);

        Assert.Equal(LeveeErrors.ProviderNotConnected, unread.Error?.Code);
        Assert.Equal(5m, read.Value!.Balance);
        Assert.Single(_wire.Exchanges);
        Assert.Equal(kept, await store.ReadAsync(Connection1, Ct));
        var said = Assert.Single(_logs.Entries, e => e.Level == LogLevel.Error);
        Assert.StartsWith("ledger's grant for connection conn-1 can't be read with this node's Data Protection key ring", said.Message, StringComparison.Ordinal);
        Assert.Contains("Fix: give this node the ring and key-encryption key every node has", said.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_grant_written_before_it_could_be_spent_reads_as_not_spent()
    {
        var store = Store();
        await using var services = Build(OAuthGrant.RefreshToken, store);
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued("token-1", 3600, "refresh-1"));
        using var operation = AdapterOperation.Enter(Effects.Read);
        var earlier = services.GetRequiredService<ProviderGrantProtection>().Protect(Connection1, Encoding.UTF8.GetBytes("""{"refreshToken":"refresh-0"}"""));
        await using (var lease = await store.LeaseAsync(Connection1, TimeSpan.FromSeconds(30), Ct))
        {
            await lease.WriteAsync(earlier, Ct);
        }

        var balance = await services.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);

        Assert.True(balance.IsSuccess, balance.Error?.Message);
        Assert.Equal("grant_type=refresh_token&refresh_token=refresh-0", Assert.Single(_wire.Exchanges).Body);
        Assert.Contains("\"spent\":false", await KeptAsync(services, store, Connection1), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_ring_that_cant_protect_fails_before_a_refresh_or_a_code_is_spent()
    {
        var store = Store();
        var protection = new SwitchedProtection(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
        await using var services = Build(OAuthGrant.RefreshToken, store, s => s.AddSingleton<IDataProtectionProvider>(protection));
        using var operation = AdapterOperation.Enter(Effects.Read);
        await services.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-0", Ct);
        var kept = await store.ReadAsync(Connection1, Ct);
        protection.Fails = true;

        var refreshed = await Record.ExceptionAsync(() => services.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct));
        var coded = await Record.ExceptionAsync(() => services.GetRequiredService<ProviderGrants<LedgerApi>>()
            .ConnectAsync("conn-2", "code-1", new Uri("https://app.test/connect/ledger"), null, Ct));

        Assert.IsType<System.Security.Cryptography.CryptographicException>(refreshed);
        Assert.IsType<System.Security.Cryptography.CryptographicException>(coded);
        Assert.Empty(_wire.Exchanges);
        Assert.Equal(kept, await store.ReadAsync(Connection1, Ct));
    }

    /// <summary>
    /// What Levee's start holds against: two nodes that each made a key read each other's payloads only while Data Protection
    /// reloads its ring for a key it doesn't know, its first two minutes, and after them not until its daily reload.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Data_Protection_reloads_its_ring_for_a_key_it_doesnt_know_only_in_its_first_minutes(bool after)
    {
        var shared = new RingInMemory();
        using var reader = Node(shared);
        var protector = reader.GetRequiredService<IDataProtectionProvider>().CreateProtector("p");
        protector.Protect([1]);
        if (after)
        {
            DataProtection.ReloadsForNoUnknownKey(reader);
        }
        var own = new RingInMemory();
        using var writer = Node(own);
        var written = writer.GetRequiredService<IDataProtectionProvider>().CreateProtector("p").Protect([2]);
        foreach (var element in own.GetAllElements())
        {
            shared.StoreElement(element, "copied");
        }

        var read = Record.Exception(() => protector.Unprotect(written));

        Assert.Equal(after, read is System.Security.Cryptography.CryptographicException);

        static ServiceProvider Node(RingInMemory ring)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDataProtection().SetApplicationName("levee-tests");
            services.Configure<KeyManagementOptions>(o => o.XmlRepository = ring);
            return services.BuildServiceProvider();
        }
    }

    [Fact]
    public async Task A_grant_written_under_an_earlier_key_still_reads_and_is_protected_under_the_current_one_at_its_next_refresh()
    {
        var store = Store();
        var clock = new MovedClock();
        var issued = 0;
        _wire.Token = _ => Task.FromResult(LedgerWire.Issued($"token-{Interlocked.Increment(ref issued)}", 3600));
        using var operation = AdapterOperation.Enter(Effects.Read);
        Guid earlier;
        Guid current;
        await using (var before = Build(OAuthGrant.RefreshToken, store, s => s.AddSingleton<TimeProvider>(clock)))
        {
            await before.GetRequiredService<ProviderGrants<LedgerApi>>().ConnectWithRefreshTokenAsync("conn-1", "refresh-0", Ct);
            await before.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);
            earlier = KeyOf((await store.ReadAsync(Connection1, Ct))!);
            current = before.GetRequiredService<IKeyManager>().CreateNewKey(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(90)).KeyId;
        }
        await using var after = Build(OAuthGrant.RefreshToken, store, s => s.AddSingleton<TimeProvider>(clock));

        await after.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);
        var read = KeyOf((await store.ReadAsync(Connection1, Ct))!);
        clock.Now += TimeSpan.FromHours(1);
        await after.GetRequiredService<LedgerApi>().BalanceAsync("conn-1", Ct);

        Assert.NotEqual(earlier, current);
        Assert.Equal(earlier, read);
        Assert.Equal(current, KeyOf((await store.ReadAsync(Connection1, Ct))!));
        Assert.Equal(["Bearer token-1", "Bearer token-1", "Bearer token-2"], _wire.Calls.Select(c => c.Authorization));
    }
}
