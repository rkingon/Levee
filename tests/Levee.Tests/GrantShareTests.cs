using System.Collections.Concurrent;
using System.Net;
using System.Text.Json.Serialization;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Levee.Tests;

[Provider("mail", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class MailApi(ProviderClient<MailApi> mail)
{
    [ProviderAction("messages.list", Acts.Reads)]
    public Task<Result<DriveFiles>> MessagesAsync(OAuthGrant grant, CancellationToken ct) =>
        mail.SendAsync<DriveFiles>(ProviderRequest.Get("messages").WithCredential(ProviderCredential.Granted(grant)), ct);
}

[Provider("people", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class PeopleApi(ProviderClient<PeopleApi> people)
{
    [ProviderAction("contacts.list", Acts.Reads, Billed = true)]
    public Task<Result<DriveFiles>> ContactsAsync(OAuthGrant grant, CancellationToken ct) =>
        people.SendAsync<DriveFiles>(ProviderRequest.Get("contacts").WithCredential(ProviderCredential.Granted(grant)), ct);
}

/// <summary>
/// One consent sent to a vendor's several hosts: a provider per host, one of them the grant's owner, the others sharing it
/// (<c>AddLeveeGrantOf</c>), each held to its own origin, budget and attribution, all under one grant, one refresh and one
/// generation.
/// </summary>
public sealed class GrantShareTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DriveSettings Settings = new(new Uri("https://auth.mail.test/oauth/token"), "app", "s3cret", new Uri("https://app.test/mail/callback"));

    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-07T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
    private readonly OAuthGrantsInMemory _ledger;
    private readonly TokenWire _tokens = new();
    private readonly ScriptedWire _mail = new();
    private readonly ScriptedWire _people = new();
    private readonly Recorded _billed = new();
    private readonly Openings _openings = new();
    private readonly ServiceProvider _services;
    private readonly WorkScope _tenant = new($"t{Guid.CreateVersion7():N}", ReadOnly: false);
    private readonly Guid _row = Guid.CreateVersion7();
    private readonly Guid _grant = Guid.CreateVersion7();

    public GrantShareTests()
    {
        _ledger = new OAuthGrantsInMemory(_time);
        _services = Services(people => people.ConfigurePrimaryHttpMessageHandler(() => _people).AddLeveeGrantOf<MailApi>()).BuildServiceProvider();
    }

    public void Dispose()
    {
        _services.Dispose();
        _tokens.Dispose();
        _mail.Dispose();
        _people.Dispose();
    }

    private ServiceCollection Services(Func<IHttpClientBuilder, IHttpClientBuilder> people, TimeSpan? peopleTimeout = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton(Settings);
        services.AddSingleton<IOAuthGrantLedger>(_ledger);
        services.AddSingleton<IOAuthGrantSeal, PurposeSeal>();
        services.AddSingleton(s => new OAuthGrants(s.GetRequiredService<IOAuthGrantLedger>(), s.GetRequiredService<IOAuthGrantSeal>(), _time));
        services.AddSingleton<IBilledSendLedger>(_billed);
        services.AddSingleton<ICredentialOpenings>(_openings);
        services.AddSingleton(new LeveeOptions());
        services.AddSingleton(s => new CredentialOpeningsTold(s.GetRequiredService<IServiceScopeFactory>(), s.GetService<IServiceProviderIsService>(),
            s.GetRequiredService<LeveeOptions>(), _time, NullLogger<CredentialOpeningsTold>.Instance));
        services.AddKeyedSingleton<HttpMessageHandler>(GrantTransport.FakeKey("mail_authorization_code"), _tokens);
        // Registered first: the owner is found as the sharer's client is first made, wherever it's registered.
        people(services.AddLeveeProvider<PeopleApi>(http => http.BaseAddress = new Uri("https://people.test/"), o =>
        {
            o.RetryDelay = TimeSpan.Zero;
            if (peopleTimeout is { } timeout)
            {
                o.TotalTimeout = timeout;
                o.AttemptTimeout = timeout;
            }
        }));
        services.AddLeveeProvider<MailApi>(http => http.BaseAddress = new Uri("https://mail.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _mail)
            .AddLeveeAuthorizationCode<DriveSettings>(s => new AuthorizationCodeClient(s.TokenUrl, s.ClientId, s.ClientSecret, s.RedirectUrl));
        return services;
    }

    private Task<T> InAsync<T>(Func<OAuthGrant, OperationContext, Task<T>> step) =>
        new LedgerNode(_ledger, new PurposeSeal()).InAsync(_tenant, async call =>
        {
            var grant = OAuthGrant.Read(_grant).Bind(new SealedSlot("levee", "public", "mail_connections", "grant", _row), call.Unit, typeof(MailApi));
            using (AmbientOperation.Enter(call))
            {
                return await step(grant, call);
            }
        }, Ct);

    private Task<Result<Unit>> ConsentAsync(IServiceProvider services, string code) =>
        InAsync((grant, _) => services.GetRequiredService<AuthorizationCode<MailApi>>().ConsentAsync(grant, code, Ct));

    private Task<Result<Unit>> ConsentAsync(string code = "code-1") => ConsentAsync(_services, code);

    private Task<Result<DriveFiles>> MailAsync() => InAsync((grant, _) => _services.GetRequiredService<MailApi>().MessagesAsync(grant, Ct));

    private Task<Result<DriveFiles>> PeopleAsync(IServiceProvider? services = null) =>
        InAsync((grant, _) => (services ?? _services).GetRequiredService<PeopleApi>().ContactsAsync(grant, Ct));

    private static string Count(int count) => $$"""{"count":{{count}}}""";

    [Fact]
    public async Task One_consent_is_sent_to_each_host_with_the_one_grants_token()
    {
        _tokens.Issues("a-1", "r-1");
        _mail.Json(HttpStatusCode.OK, Count(2));
        _people.Json(HttpStatusCode.OK, Count(5));

        Assert.True((await ConsentAsync()).IsSuccess);
        var mail = await MailAsync();
        var people = await PeopleAsync();

        Assert.Equal((2, 5), (mail.Value.Count, people.Value.Count));
        Assert.Equal(("/messages", "Bearer a-1"), (Assert.Single(_mail.Sent).Path, _mail.Sent.Single().Authorization));
        Assert.Equal(("/contacts", "Bearer a-1"), (Assert.Single(_people.Sent).Path, _people.Sent.Single().Authorization));
        Assert.Single(_tokens.Sent);
    }

    [Fact]
    public async Task A_refresh_one_host_made_is_the_token_the_other_sends()
    {
        _tokens.Issues("a-1", "r-1", expiresIn: 120).Issues("a-2", "r-2");
        _people.Json(HttpStatusCode.OK, Count(1));
        _mail.Json(HttpStatusCode.OK, Count(1));
        await ConsentAsync();
        _time.Advance(TimeSpan.FromMinutes(2));

        var people = await PeopleAsync();
        var mail = await MailAsync();

        Assert.True(people.IsSuccess && mail.IsSuccess);
        Assert.Equal(["Bearer a-2"], _people.Sent.Select(s => s.Authorization));
        Assert.Equal(["Bearer a-2"], _mail.Sent.Select(s => s.Authorization));
        Assert.Equal("grant_type=refresh_token&refresh_token=r-1", Assert.Single(_tokens.Sent.Skip(1)).Body);
    }

    [Fact]
    public async Task A_disconnect_through_the_owner_stops_every_host()
    {
        _tokens.Issues("a-1", "r-1");
        await ConsentAsync();

        await InAsync(async (grant, _) =>
        {
            await _services.GetRequiredService<AuthorizationCode<MailApi>>().DisconnectAsync(grant, Ct);
            return Unit.Value;
        });
        var mail = await MailAsync();
        var people = await PeopleAsync();

        Assert.Equal(LeveeErrors.ProviderConsentRequired, mail.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderConsentRequired, people.Error?.Code);
        Assert.Empty(_mail.Sent);
        Assert.Empty(_people.Sent);
    }

    [Fact]
    public async Task A_newer_consent_is_every_hosts_and_a_send_under_the_former_is_sent_nothing()
    {
        _tokens.Issues("a-1", "r-1").Issues("b-1", "rb-1");
        await ConsentAsync();
        // The member reconnects to another account while the sharer's send is answered 401: nothing of the former goes again.
        _people.Then(async _ =>
        {
            await ConsentAsync("code-2");
            return ScriptedWire.Answer(HttpStatusCode.Unauthorized, "{}");
        });
        _mail.Json(HttpStatusCode.OK, Count(1));

        var people = await PeopleAsync();
        var mail = await MailAsync();

        Assert.Equal(LeveeErrors.ProviderCredentialRefused, people.Error?.Code);
        Assert.Equal("Bearer a-1", Assert.Single(_people.Sent).Authorization);
        Assert.Equal("Bearer b-1", Assert.Single(_mail.Sent).Authorization);
    }

    [Fact]
    public async Task Each_host_refreshes_after_its_own_401_and_sends_once_more_as_a_retry_of_its_own_send()
    {
        _tokens.Issues("a-1", "r-1").Issues("a-2", "r-2");
        _people.Json(HttpStatusCode.Unauthorized, "{}");
        _people.Json(HttpStatusCode.OK, Count(4));
        _mail.Json(HttpStatusCode.OK, Count(1));
        await ConsentAsync();

        var people = await PeopleAsync();
        var mail = await MailAsync();

        Assert.Equal(4, people.Value.Count);
        Assert.Equal(["Bearer a-1", "Bearer a-2"], _people.Sent.Select(s => s.Authorization));
        Assert.Equal(["Bearer a-2"], _mail.Sent.Select(s => s.Authorization));
        // The sharer's billed sends are its own: its provider, its action, its origin, the second a retry of the first.
        Assert.Equal(2, _billed.Started.Count);
        var (first, second) = (_billed.Started.First(), _billed.Started.Last());
        Assert.All(_billed.Started, s => Assert.Equal(("people", "contacts.list", "https://people.test"), (s.Provider, s.Action, s.Origin ?? "https://people.test")));
        Assert.Equal(first.Id, second.RetryOf);
    }

    [Fact]
    public async Task A_sharers_opening_of_the_grant_is_told_as_its_own()
    {
        _tokens.Issues("a-1", "r-1");
        _people.Json(HttpStatusCode.OK, Count(1));
        await ConsentAsync();

        await PeopleAsync();
        var told = await _openings.NextAsync();

        Assert.Equal(("people", "contacts.list", CredentialOpened.Opened), (told.Provider, told.Action, told.Outcome));
    }

    [Theory]
    [InlineData("https://mail.test/")]
    [InlineData("https://elsewhere.test/")]
    public async Task A_sharer_whose_client_moved_to_a_siblings_origin_or_any_other_is_sent_nothing(string moved)
    {
        _tokens.Issues("a-1", "r-1");
        using var wire = new ScriptedWire();
        await using var services = Services(people => people.ConfigurePrimaryHttpMessageHandler(() => wire).AddLeveeGrantOf<MailApi>()
            .ConfigureHttpClient(http => http.BaseAddress = new Uri(moved))).BuildServiceProvider();
        Assert.True((await ConsentAsync(services, "code-1")).IsSuccess);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => PeopleAsync(services));

        Assert.Contains("people", refused.Message, StringComparison.Ordinal);
        Assert.Contains("https://people.test", refused.Message, StringComparison.Ordinal);
        Assert.Empty(wire.Sent);
        Assert.Empty(_mail.Sent);
    }

    [Fact]
    public async Task A_sharers_redirect_to_a_sibling_is_answered_never_followed()
    {
        _tokens.Issues("a-1", "r-1");
        _people.Then(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://mail.test/messages") } }));
        await ConsentAsync();

        var people = await PeopleAsync();

        Assert.Equal(LeveeErrors.ProviderUnexpectedResponse, people.Error?.Code);
        Assert.Single(_people.Sent);
        Assert.Empty(_mail.Sent);
    }

    [Fact]
    public async Task A_sharer_waits_on_the_grants_refresh_for_its_own_time_not_the_owners()
    {
        var refreshing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tokens.Issues("a-1", "r-1", expiresIn: 120).Next(async _ =>
        {
            refreshing.SetResult();
            await answer.Task;
            return ScriptedWire.Answer(HttpStatusCode.OK, """{"access_token":"a-2","token_type":"bearer","expires_in":3600,"refresh_token":"r-2"}""");
        });
        await using var services = Services(people => people.ConfigurePrimaryHttpMessageHandler(() => _people).AddLeveeGrantOf<MailApi>(),
            peopleTimeout: TimeSpan.FromSeconds(5)).BuildServiceProvider();
        await ConsentAsync(services, "code-1");
        _time.Advance(TimeSpan.FromMinutes(2));

        var people = PeopleAsync(services);
        await refreshing.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        // Past the sharer's five seconds, well within the owner's own total timeout.
        for (var i = 0; i < 100 && !people.IsCompleted; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(200));
            await Task.Delay(10, Ct);
        }
        var answered = await people.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        answer.SetResult();

        Assert.Equal(LeveeErrors.ProviderUnavailable, answered.Error?.Code);
        Assert.Contains("people", answered.Error!.Message, StringComparison.Ordinal);
        Assert.Empty(_people.Sent);
    }

    [Fact]
    public async Task A_sharer_of_a_provider_not_registered_with_grants_is_refused_as_the_host_starts()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLeveeProvider<PeopleApi>(http => http.BaseAddress = new Uri("https://people.test/")).AddLeveeGrantOf<MailApi>();
        services.AddLeveeProvider<MailApi>(http => http.BaseAddress = new Uri("https://mail.test/"));
        await using var built = services.BuildServiceProvider();

        var problem = Assert.Single(await GrantShareAtStart.Instance.ProblemsAsync(built, Ct));

        Assert.Contains("people sends under mail's users' grants (AddLeveeGrantOf<MailApi>), and mail isn't registered with them", problem, StringComparison.Ordinal);
        Assert.Contains("Fix:", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sharer_of_a_provider_never_registered_is_refused_as_the_host_starts()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLeveeProvider<PeopleApi>(http => http.BaseAddress = new Uri("https://people.test/")).AddLeveeGrantOf<MailApi>();
        await using var built = services.BuildServiceProvider();

        var problem = Assert.Single(await GrantShareAtStart.Instance.ProblemsAsync(built, Ct));

        Assert.Contains("people sends under MailApi's users' grants (AddLeveeGrantOf<MailApi>), and MailApi isn't a provider registered here", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sharer_of_a_sharer_is_refused_as_the_host_starts()
    {
        var services = Services(people => people.ConfigurePrimaryHttpMessageHandler(() => _people).AddLeveeGrantOf<MailApi>());
        services.AddLeveeProvider<DriveApi>(http => http.BaseAddress = new Uri("https://drive.test/")).AddLeveeGrantOf<PeopleApi>();
        await using var built = services.BuildServiceProvider();

        var problem = Assert.Single(await GrantShareAtStart.Instance.ProblemsAsync(built, Ct));

        Assert.Contains("drive sends under people's users' grants, and people sends under another provider's itself", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_sharer_on_cleartext_is_refused_as_the_host_starts()
    {
        var services = Services(people => people.ConfigureHttpClient(http => { }).AddLeveeGrantOf<MailApi>());
        services.AddLeveeProvider<DriveApi>(http => http.BaseAddress = new Uri("http://drive.test/")).AddLeveeGrantOf<MailApi>();
        await using var built = services.BuildServiceProvider();

        var problem = Assert.Single(await GrantShareAtStart.Instance.ProblemsAsync(built, Ct));

        Assert.Contains("drive authenticates by its users' grants, and its registration makes no https base address", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_sharer_with_a_credential_of_its_own_is_refused_whichever_comes_first()
    {
        var after = Assert.Throws<InvalidOperationException>(() => new ServiceCollection()
            .AddLeveeProvider<PeopleApi>(http => http.BaseAddress = new Uri("https://people.test/"))
            .AddLeveeGrantOf<MailApi>()
            .AddLeveeAuthorizationCode<DriveSettings>(s => new AuthorizationCodeClient(s.TokenUrl, s.ClientId, s.ClientSecret, s.RedirectUrl)));
        var before = Assert.Throws<InvalidOperationException>(() => new ServiceCollection()
            .AddLeveeProvider<PeopleApi>(http => http.BaseAddress = new Uri("https://people.test/"))
            .AddLeveeAuthorizationCode<DriveSettings>(s => new AuthorizationCodeClient(s.TokenUrl, s.ClientId, s.ClientSecret, s.RedirectUrl))
            .AddLeveeGrantOf<MailApi>());
        var itself = Assert.Throws<InvalidOperationException>(() => new ServiceCollection()
            .AddLeveeProvider<PeopleApi>(http => http.BaseAddress = new Uri("https://people.test/"))
            .AddLeveeGrantOf<PeopleApi>());

        Assert.Contains("people sends under another provider's users' grants (AddLeveeGrantOf) and is registered with AddLeveeAuthorizationCode too", after.Message, StringComparison.Ordinal);
        Assert.Equal(after.Message, before.Message);
        Assert.Contains("people is registered to send under its own users' grants by AddLeveeGrantOf", itself.Message, StringComparison.Ordinal);
    }

    private sealed class Recorded : IBilledSendLedger
    {
        public ConcurrentQueue<BilledSendStart> Started { get; } = new();

        public bool RecordsOutsideOperations => true;

        public Task<Error?> SendingAsync(BilledSendStart send, BilledFor? call, CancellationToken ct)
        {
            Started.Enqueue(send);
            return Task.FromResult<Error?>(null);
        }

        public Task SentAsync(Guid id, BilledSendEnd end, BilledFor? call) => Task.CompletedTask;
    }

    private sealed class Openings : ICredentialOpenings
    {
        private readonly System.Threading.Channels.Channel<CredentialOpening> _told = System.Threading.Channels.Channel.CreateUnbounded<CredentialOpening>();

        public Task OpenedAsync(CredentialOpening opening, CancellationToken ct) => _told.Writer.WriteAsync(opening, ct).AsTask();

        public async Task<CredentialOpening> NextAsync() => await _told.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
    }
}
