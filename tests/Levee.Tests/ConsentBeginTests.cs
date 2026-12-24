using System.Security.Cryptography;
using System.Text;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Levee.Tests;

internal sealed record ConsentingSettings(Uri AuthorizeUrl, Uri TokenUrl, string ClientId, string ClientSecret, Uri RedirectUrl);

/// <summary>
/// A user's consent begun by Levee, over the in-memory ledger: the authorization request it makes, the attempt it keeps, and a
/// finish that takes only that attempt, once, as the one who began it.
/// </summary>
public sealed class ConsentBeginTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-07T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
    private readonly OAuthGrantsInMemory _ledger;
    private readonly HeldLedger _held;
    private readonly TokenWire _tokens = new();
    private readonly ScriptedWire _api = new();
    private readonly ServiceProvider _services;
    private readonly WorkScope _tenant = new($"t{Guid.CreateVersion7():N}", ReadOnly: false);
    private readonly Guid _row = Guid.CreateVersion7();
    private readonly Guid _grant = Guid.CreateVersion7();

    public ConsentBeginTests()
    {
        _ledger = new OAuthGrantsInMemory(_time);
        _held = new HeldLedger(_ledger);
        _services = Compose(o =>
        {
            o.Scope = "files.read offline_access";
            o.Parameters["access_type"] = "offline";
            o.Parameters["prompt"] = "consent";
        });
    }

    public void Dispose()
    {
        _services.Dispose();
        _tokens.Dispose();
        _api.Dispose();
    }

    private string _clientId = "app";

    private ServiceProvider Compose(Action<AuthorizationCodeOptions> options, Uri? authorize = null, bool withAuthorize = true, Action<IServiceCollection>? more = null)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton(new ConsentingSettings(authorize ?? new Uri("https://auth.drive.test/oauth/authorize?tenant=common"), new Uri("https://auth.drive.test/oauth/token"),
            "app", "s3cret", new Uri("https://app.test/drive/callback")));
        services.AddSingleton<IOAuthGrantLedger>(_held);
        services.AddSingleton<IOAuthGrantSeal, PurposeSeal>();
        services.AddSingleton(s => new OAuthGrants(s.GetRequiredService<IOAuthGrantLedger>(), s.GetRequiredService<IOAuthGrantSeal>(), _time));
        services.AddKeyedSingleton<HttpMessageHandler>(GrantTransport.FakeKey("drive_authorization_code"), _tokens);
        services.AddLeveeProvider<DriveApi>(http => http.BaseAddress = new Uri("https://drive.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _api)
            .AddLeveeAuthorizationCode<ConsentingSettings>(s => withAuthorize
                ? new AuthorizationCodeClient(s.AuthorizeUrl, s.TokenUrl, _clientId, s.ClientSecret, s.RedirectUrl)
                : new AuthorizationCodeClient(s.TokenUrl, s.ClientId, s.ClientSecret, s.RedirectUrl), options);
        more?.Invoke(services);
        return services.BuildServiceProvider();
    }

    /// <summary>A step as an operation's handler, run by <paramref name="caller"/>, the connection loaded by its unit.</summary>
    private Task<T> InAsync<T>(Principal caller, Func<OAuthGrant, Task<T>> step, Effects effects = Effects.Write | Effects.External, WorkScope? scope = null)
    {
        var call = OAuthGrantConformance.Call(caller, scope ?? _tenant);
        var context = effects == (Effects.Write | Effects.External) ? call : new OperationContext(caller,
            new OperationDescriptor<IOperation<Unit>, Unit>("drive.connect", "A begin.", "test", effects, Idempotency.None, platform: false, @internal: true, metadata: [],
                errors: [], callerScoped: false, unscoped: false, resultNullable: false, ScopeLevel.Partition), call.Scope, call.Now);
        return new LedgerNode(_ledger, new PurposeSeal()).InAsync(scope ?? _tenant, async unit =>
        {
            context.Unit = unit.Unit;
            var grant = OAuthGrant.Read(_grant).Bind(new SealedSlot("levee", "public", "drive_connections", "grant", _row), unit.Unit, typeof(DriveApi));
            using (AmbientOperation.Enter(context))
            {
                return await step(grant);
            }
        }, Ct);
    }

    private static readonly Principal Ada = new Member("ada", null);

    // Well short of the store's own fifteen seconds: a lookup that answers only when they run out isn't the caller's.
    private static readonly TimeSpan Watchdog = TimeSpan.FromSeconds(5);

    private Task<Result<OAuthConsentRequest>> BeginAsync(Principal? caller = null, ServiceProvider? services = null) =>
        InAsync(caller ?? Ada, grant => (services ?? _services).GetRequiredService<AuthorizationCode<DriveApi>>().BeginAsync(grant, Ct), Effects.Write);

    private Task<Result<Unit>> FinishAsync(OAuthConsentRequest begun, string code, Principal? caller = null, string? state = null) =>
        InAsync(caller ?? Ada, _ => _services.GetRequiredService<AuthorizationCode<DriveApi>>().FinishAsync(new OAuthConsentCallback(begun.Scope, state ?? begun.State, code), Ct));

    /// <summary>A finish sent with the caller's own token, and as a job's with <paramref name="deadline"/>.</summary>
    private Task<Result<Unit>> FinishAsync(OAuthConsentRequest begun, string code, CancellationToken ct, DateTimeOffset? deadline = null) =>
        InAsync(Ada, async _ =>
        {
            var call = (OperationContext)AmbientOperation.Current!;
            using (AmbientOperation.Enter(new OperationContext(call.Principal, call.Descriptor, call.Scope, call.Now) { Unit = call.Unit, Deadline = deadline }))
            {
                return await _services.GetRequiredService<AuthorizationCode<DriveApi>>().FinishAsync(new OAuthConsentCallback(begun.Scope, begun.State, code), ct);
            }
        });

    private static Dictionary<string, string> Query(Uri uri) => uri.Query.TrimStart('?').Split('&')
        .Select(p => p.Split('=', 2)).ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1]));

    private static string Challenge(string verifier) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [Fact]
    public async Task The_authorization_request_is_levees_with_the_vendors_own_parameters_and_its_verifier_is_sent_only_to_the_exchange()
    {
        _tokens.Issues("a-1", "r-1");

        var begun = (await BeginAsync()).Value;
        var finished = await FinishAsync(begun, "code-1");

        Assert.True(finished.IsSuccess, finished.Error?.Message);
        Assert.StartsWith("https://auth.drive.test/oauth/authorize?tenant=common&response_type=code&client_id=app&redirect_uri=https%3A%2F%2Fapp.test%2Fdrive%2Fcallback"
            + "&scope=files.read%20offline_access&state=", begun.Authorize.AbsoluteUri, StringComparison.Ordinal);
        Assert.EndsWith("&code_challenge_method=S256&access_type=offline&prompt=consent", begun.Authorize.AbsoluteUri, StringComparison.Ordinal);
        var query = Query(begun.Authorize);
        Assert.Equal(begun.State, query["state"]);
        Assert.Equal(new Uri("https://app.test/drive/callback"), begun.Callback);
        Assert.Equal((_tenant.Key, _time.GetUtcNow() + TimeSpan.FromMinutes(10)), (begun.Scope, begun.Until));
        var exchange = Query(new Uri($"https://form.test/?{Assert.Single(_tokens.Sent).Body}"));
        Assert.Equal(("code-1", "https://app.test/drive/callback"), (exchange["code"], exchange["redirect_uri"]));
        Assert.Equal(query["code_challenge"], Challenge(exchange["code_verifier"]));
        Assert.DoesNotContain(exchange["code_verifier"], begun.Authorize.AbsoluteUri, StringComparison.Ordinal);
        Assert.Equal(43, exchange["code_verifier"].Length);
    }

    [Fact]
    public async Task A_replayed_callback_another_callers_or_one_begun_again_finishes_nothing_and_spends_nothing()
    {
        _tokens.Issues("a-1", "r-1");
        var first = (await BeginAsync()).Value;
        var second = (await BeginAsync()).Value;

        var superseded = await FinishAsync(first, "code-1");
        var grace = await FinishAsync(second, "code-2", new Member("grace", null));
        var wrongState = await FinishAsync(second, "code-3", state: first.State);
        var ada = await FinishAsync(second, "code-4");
        var replayed = await FinishAsync(second, "code-4");

        Assert.Equal(LeveeErrors.ProviderConsentUnknown, superseded.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderConsentUnknown, grace.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderConsentUnknown, wrongState.Error?.Code);
        Assert.True(ada.IsSuccess, ada.Error?.Message);
        Assert.Equal(LeveeErrors.ProviderConsentUnknown, replayed.Error?.Code);
        Assert.Contains("code=code-4", Assert.Single(_tokens.Sent).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_finish_its_caller_leaves_during_the_lookup_spends_nothing_and_the_same_callback_finishes_after()
    {
        _tokens.Issues("a-1", "r-1");
        var begun = (await BeginAsync()).Value;
        var read = _held.HoldRead();
        using var leaving = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var finishing = FinishAsync(begun, "code-1", leaving.Token);
        await read.Reached.Task.WaitAsync(Ct);
        await leaving.CancelAsync();

        // Answered while the store still hasn't: the lookup is the caller's, not the store's own fifteen seconds.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => finishing.WaitAsync(Watchdog, Ct));
        read.Open.TrySetResult();
        Assert.Equal(0, _held.Spends);
        Assert.Empty(_tokens.Sent);
        var again = await FinishAsync(begun, "code-1");
        Assert.True(again.IsSuccess, again.Error?.Message);
        Assert.Single(_tokens.Sent);
    }

    [Theory]
    [InlineData(5, 6, LeveeErrors.JobDeadlinePassed)]
    [InlineData(15, 16, LeveeErrors.JobDeadlinePassed)]
    [InlineData(null, 16, LeveeErrors.StoreUnavailable)]
    public async Task A_lookup_past_its_deadline_or_the_stores_time_spends_nothing_and_the_same_callback_finishes_after(int? deadline, int advance, string code)
    {
        _tokens.Issues("a-1", "r-1");
        var begun = (await BeginAsync()).Value;
        var read = _held.HoldRead();

        var finishing = FinishAsync(begun, "code-1", Ct, deadline is { } seconds ? _time.GetUtcNow().AddSeconds(seconds) : null);
        await read.Reached.Task.WaitAsync(Ct);
        _time.Advance(TimeSpan.FromSeconds(advance));
        var late = await finishing.WaitAsync(Watchdog, Ct);
        read.Open.TrySetResult();

        Assert.Equal(code, late.Error?.Code);
        Assert.Equal(0, _held.Spends);
        Assert.Empty(_tokens.Sent);
        var again = await FinishAsync(begun, "code-1");
        Assert.True(again.IsSuccess, again.Error?.Message);
        Assert.Single(_tokens.Sent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_finish_whose_caller_leaves_or_deadline_passes_after_a_lookup_that_answered_spends_nothing(bool deadline)
    {
        _tokens.Issues("a-1", "r-1");
        var begun = (await BeginAsync()).Value;
        using var leaving = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        // A store that answers regardless as the caller leaves: only the check before the spend stands between them.
        _held.AfterRead(deadline ? () => _time.Advance(TimeSpan.FromSeconds(6)) : leaving.Cancel);

        var finishing = FinishAsync(begun, "code-1", leaving.Token, deadline ? _time.GetUtcNow().AddSeconds(5) : null);

        if (deadline)
        {
            Assert.Equal(LeveeErrors.JobDeadlinePassed, (await finishing).Error?.Code);
        }
        else
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => finishing);
        }
        Assert.Equal(0, _held.Spends);
        Assert.Empty(_tokens.Sent);
        var again = await FinishAsync(begun, "code-1");
        Assert.True(again.IsSuccess, again.Error?.Message);
    }

    [Fact]
    public async Task A_consent_whose_end_the_store_never_answered_is_the_stores_and_its_code_spent()
    {
        var begun = (await BeginAsync()).Value;
        _tokens.Issues("a-1", "r-1");
        _held.EndsUnanswered = true;

        var unkept = await FinishAsync(begun, "code-1");

        Assert.Equal((ErrorKind.Unavailable, LeveeErrors.StoreUnavailable), (unkept.Error?.Kind, unkept.Error?.Code));
        Assert.Contains("its code is spent. The user consents again.", unkept.Error!.Message, StringComparison.Ordinal);
        Assert.Single(_tokens.Sent);
    }

    [Fact]
    public async Task A_spend_whose_store_didnt_answer_after_its_caller_left_is_answered_as_possibly_spent()
    {
        var begun = (await BeginAsync()).Value;
        var spend = _held.HoldFinish();
        using var leaving = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var finishing = FinishAsync(begun, "code-1", leaving.Token);
        await spend.Reached.Task.WaitAsync(Ct);
        await leaving.CancelAsync();
        spend.Open.TrySetCanceled(Ct);
        var silent = await finishing;

        Assert.Equal(LeveeErrors.StoreUnavailable, silent.Error?.Code);
        Assert.Contains("may be recorded spent", silent.Error!.Message, StringComparison.Ordinal);
        Assert.Empty(_tokens.Sent);
    }

    [Fact]
    public async Task A_finish_whose_deadline_passes_while_its_code_is_spent_sends_no_exchange_and_the_code_stays_spent()
    {
        _tokens.Issues("a-1", "r-1");
        var begun = (await BeginAsync()).Value;
        var spend = _held.HoldFinish();

        var finishing = FinishAsync(begun, "code-1", Ct, _time.GetUtcNow().AddSeconds(5));
        await spend.Reached.Task.WaitAsync(Ct);
        _time.Advance(TimeSpan.FromSeconds(6));
        spend.Open.TrySetResult();
        var late = await finishing;

        Assert.Equal(LeveeErrors.JobDeadlinePassed, late.Error?.Code);
        Assert.Empty(_tokens.Sent);
        Assert.Equal(LeveeErrors.ProviderConsentUnknown, (await FinishAsync(begun, "code-1")).Error?.Code);
    }

    [Fact]
    public async Task A_finish_its_caller_leaves_once_the_code_is_being_spent_is_exchanged_and_kept()
    {
        _tokens.Issues("a-1", "r-1");
        var begun = (await BeginAsync()).Value;
        var spend = _held.HoldFinish();
        using var leaving = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var finishing = FinishAsync(begun, "code-1", leaving.Token);
        await spend.Reached.Task.WaitAsync(Ct);
        await leaving.CancelAsync();
        spend.Open.TrySetResult();
        var finished = await finishing;
        _api.Json(System.Net.HttpStatusCode.OK, """{"count":3}""");
        var files = await InAsync(Ada, grant => _services.GetRequiredService<DriveApi>().FilesAsync(grant, Ct));

        Assert.True(finished.IsSuccess, finished.Error?.Message);
        Assert.Single(_tokens.Sent);
        Assert.Equal(3, files.Value.Count);
        Assert.Equal("Bearer a-1", Assert.Single(_api.Sent).Authorization);
        Assert.Equal(LeveeErrors.ProviderConsentUnknown, (await FinishAsync(begun, "code-1")).Error?.Code);
    }

    [Fact]
    public async Task An_ended_attempt_or_one_in_another_scope_finishes_nothing()
    {
        var begun = (await BeginAsync()).Value;

        var elsewhere = await InAsync(Ada, _ => _services.GetRequiredService<AuthorizationCode<DriveApi>>()
            .FinishAsync(new OAuthConsentCallback("another", begun.State, "code-1"), Ct));
        _time.Advance(TimeSpan.FromMinutes(11));
        var ended = await FinishAsync(begun, "code-1");

        Assert.Equal(LeveeErrors.ProviderConsentUnknown, elsewhere.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderConsentUnknown, ended.Error?.Code);
        Assert.Empty(_tokens.Sent);
    }

    [Fact]
    public async Task A_disconnect_ends_the_attempt_it_comes_after()
    {
        var begun = (await BeginAsync()).Value;

        await InAsync(Ada, async grant =>
        {
            await _services.GetRequiredService<AuthorizationCode<DriveApi>>().DisconnectAsync(grant, Ct);
            return Unit.Value;
        }, Effects.Write);
        var finished = await FinishAsync(begun, "code-1");

        Assert.Equal(LeveeErrors.ProviderConsentUnknown, finished.Error?.Code);
        Assert.Empty(_tokens.Sent);
    }

    [Fact]
    public async Task A_holders_grant_is_begun_and_finished_by_that_holder_alone()
    {
        var held = new WorkScope(_tenant.Key, ReadOnly: false) { Holder = "agent:1" };
        _tokens.Issues("a-1", "r-1");
        var agent = new Agent("agent-1", _tenant.Key!, "agent:1");
        var sibling = new Agent("agent-1", _tenant.Key!, "agent:2");
        Task<T> AsHolder<T>(Principal caller, WorkScope scope, Func<OAuthGrant, Task<T>> step, Effects effects = Effects.Write | Effects.External) =>
            new LedgerNode(_ledger, new PurposeSeal()).InAsync(scope, async unit =>
            {
                var context = new OperationContext(caller, OAuthGrantConformance.Call(caller, scope).Descriptor, scope, unit.Now) { Unit = unit.Unit };
                var grant = OAuthGrant.Read(_grant).Bind(new SealedSlot("levee", "public", "drive_connections", "grant", _row), unit.Unit, typeof(DriveApi), "agent:1");
                using (AmbientOperation.Enter(context))
                {
                    return await step(grant);
                }
            }, Ct);
        var consents = _services.GetRequiredService<AuthorizationCode<DriveApi>>();

        var begun = (await AsHolder(agent, held, grant => consents.BeginAsync(grant, Ct))).Value;
        var bySibling = await AsHolder(sibling, held with { Holder = "agent:2" }, _ => consents.FinishAsync(new OAuthConsentCallback(begun.Scope, begun.State, "code-1"), Ct));
        var everyHolder = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AsHolder(agent, held with { Holder = null, EveryHolder = true }, grant => consents.BeginAsync(grant, Ct)));
        var byHolder = await AsHolder(agent, held, _ => consents.FinishAsync(new OAuthConsentCallback(begun.Scope, begun.State, "code-1"), Ct));

        Assert.Equal(LeveeErrors.ProviderConsentUnknown, bySibling.Error?.Code);
        Assert.Contains("every holder", everyHolder.Message, StringComparison.Ordinal);
        Assert.True(byHolder.IsSuccess, byHolder.Error?.Message);
    }

    [Fact]
    public async Task A_disconnect_from_an_operation_declaring_only_a_vendors_effect_is_refused_and_ends_no_attempt()
    {
        _tokens.Issues("a-1", "r-1");
        var begun = (await BeginAsync()).Value;

        var outside = await Assert.ThrowsAsync<InvalidOperationException>(() => InAsync(Ada, async grant =>
        {
            await _services.GetRequiredService<AuthorizationCode<DriveApi>>().DisconnectAsync(grant, Ct);
            return Unit.Value;
        }, Effects.External));
        var finished = await FinishAsync(begun, "code-1");

        Assert.Contains("which doesn't declare Effects.Write", outside.Message, StringComparison.Ordinal);
        Assert.True(finished.IsSuccess, finished.Error?.Message);
    }

    [Fact]
    public async Task A_begin_outside_a_write_or_with_no_authorization_endpoint_is_refused()
    {
        await using var unbegun = Compose(_ => { }, withAuthorize: false);

        var read = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InAsync(Ada, grant => _services.GetRequiredService<AuthorizationCode<DriveApi>>().BeginAsync(grant, Ct), Effects.Read));
        var outside = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InAsync(Ada, grant => _services.GetRequiredService<AuthorizationCode<DriveApi>>().BeginAsync(grant, Ct), Effects.External));
        var unregistered = await Assert.ThrowsAsync<InvalidOperationException>(() => BeginAsync(services: unbegun));

        Assert.Contains("which doesn't declare Effects.Write", read.Message, StringComparison.Ordinal);
        Assert.Contains("which doesn't declare Effects.Write", outside.Message, StringComparison.Ordinal);
        Assert.Contains("names no authorization endpoint", unregistered.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("state")]
    [InlineData("code_challenge")]
    [InlineData("redirect_uri")]
    public void A_parameter_levee_writes_is_refused_as_the_provider_is_registered(string name) =>
        Assert.Contains($"'{name}' is one Levee writes",
            Assert.Throws<InvalidOperationException>(() => Compose(o => o.Parameters[name] = "x")).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("http://auth.drive.test/oauth/authorize")]
    [InlineData("https://auth.drive.test/oauth/authorize#top")]
    [InlineData("https://auth.drive.test/oauth/authorize?state=fixed")]
    public async Task An_authorization_endpoint_levee_cant_write_a_request_onto_is_refused_at_start(string authorize)
    {
        await using var services = Compose(_ => { }, new Uri(authorize));

        var problems = await AuthorizationCodeAtStart.Instance.ProblemsAsync(services, Ct);

        Assert.Contains(problems, p => p.Contains("authorization endpoint is", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_consent_begun_under_a_client_the_settings_no_longer_name_finishes_nothing_and_spends_nothing()
    {
        var begun = (await BeginAsync()).Value;
        _clientId = "app-2";

        var finished = await FinishAsync(begun, "code-1");

        Assert.Equal(LeveeErrors.ProviderConsentUnknown, finished.Error?.Code);
        Assert.Empty(_tokens.Sent);
    }

    [Fact]
    public async Task Two_providers_levee_begins_consents_for_with_one_callback_path_are_refused_at_start()
    {
        await using var services = Compose(_ => { }, more: s =>
        {
            s.AddKeyedSingleton<HttpMessageHandler>(GrantTransport.FakeKey("files_authorization_code"), _tokens);
            s.AddLeveeProvider<FilesApi>(http => http.BaseAddress = new Uri("https://files.test/"))
                .AddLeveeAuthorizationCode<ConsentingSettings>(c => new AuthorizationCodeClient(c.AuthorizeUrl, c.TokenUrl, c.ClientId, c.ClientSecret,
                    new Uri("https://app.test/drive/callback?provider=files")));
        });

        var problems = await AuthorizationCodeAtStart.Instance.ProblemsAsync(services, Ct);

        Assert.Contains(problems, p => p.Contains("name the same redirect URI path, /drive/callback", StringComparison.Ordinal));
    }
}

/// <summary>A ledger whose next lookup or spend waits at a gate until it's let go or its token is cancelled, as a store that's slow to answer.</summary>
internal sealed class HeldLedger(IOAuthGrantLedger ledger) : IOAuthGrantLedger
{
    private Gate? _read;
    private Gate? _finish;

    public sealed record Gate(TaskCompletionSource Reached, TaskCompletionSource Open)
    {
        public static Gate New() => new(new(TaskCreationOptions.RunContinuationsAsynchronously), new(TaskCreationOptions.RunContinuationsAsynchronously));

        public async Task PassAsync(CancellationToken ct)
        {
            Reached.TrySetResult();
            await Open.Task.WaitAsync(ct);
        }
    }

    private int _spends;

    private Action? _afterRead;

    /// <summary>How many spends reached the ledger.</summary>
    public int Spends => Volatile.Read(ref _spends);

    public Gate HoldRead() => _read = Gate.New();

    /// <summary><paramref name="then"/> run once, after the next lookup answered.</summary>
    public void AfterRead(Action then) => _afterRead = then;

    public Gate HoldFinish() => _finish = Gate.New();

    public bool Durable => ledger.Durable;

    public Task<OAuthConsentBegun> BeginConsentAsync(OAuthGrantKey key, byte[] codeDigest, OperationContext call, CancellationToken ct) =>
        ledger.BeginConsentAsync(key, codeDigest, call, ct);

    /// <summary>Every consent's end goes unanswered, as a store that doesn't answer once the code is spent.</summary>
    public bool EndsUnanswered { get; set; }

    public Task<bool> EndConsentAsync(OAuthGrantKey key, long turn, OAuthSealedTokens tokens, OperationContext call, CancellationToken ct) =>
        EndsUnanswered ? throw new TimeoutException("The store didn't answer.") : ledger.EndConsentAsync(key, turn, tokens, call, ct);

    public Task<bool> StageConsentAsync(OAuthGrantKey key, long turn, OAuthSealedTokens tokens, TimeSpan lifetime, OperationContext call, CancellationToken ct) =>
        ledger.StageConsentAsync(key, turn, tokens, lifetime, call, ct);

    public Task<OAuthConfirmed> ConfirmAsync(OAuthGrantKey key, long turn, long? continues, OperationContext call, CancellationToken ct) => ledger.ConfirmAsync(key, turn, continues, call, ct);

    public Task RejectAsync(OAuthGrantKey key, long turn, OperationContext call, CancellationToken ct) => ledger.RejectAsync(key, turn, call, ct);

    public Task<long> GenerationAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct) => ledger.GenerationAsync(key, call, ct);

    public Task<OAuthStaged?> StagedAsync(OAuthGrantKey key, long turn, OperationContext call, CancellationToken ct) => ledger.StagedAsync(key, turn, call, ct);

    public Task<bool> StagedHandAsync(OAuthGrantKey key, long turn, OperationContext call, CancellationToken ct) => ledger.StagedHandAsync(key, turn, call, ct);

    public Task<OAuthDecided> DecideAsync(OAuthGrantKey key, OAuthAsk ask, TimeSpan lease, TimeSpan skew, OperationContext call, CancellationToken ct) =>
        ledger.DecideAsync(key, ask, lease, skew, call, ct);

    public Task<OAuthHanded> HandAsync(OAuthGrantKey key, long generation, OperationContext call, CancellationToken ct) => ledger.HandAsync(key, generation, call, ct);

    public Task DisconnectAsync(OAuthGrantKey key, OperationContext call, CancellationToken ct) => ledger.DisconnectAsync(key, call, ct);

    public Task<bool> BeginAttemptAsync(OAuthGrantKey key, OAuthAttempt attempt, OperationContext call, CancellationToken ct) =>
        ledger.BeginAttemptAsync(key, attempt, call, ct);

    public async Task<OAuthAttemptFound?> ReadAttemptAsync(string provider, byte[] stateDigest, OAuthAttemptCaller caller, OperationContext call, CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _read, null) is { } gate)
        {
            await gate.PassAsync(ct);
        }
        var found = await ledger.ReadAttemptAsync(provider, stateDigest, caller, call, ct);
        Interlocked.Exchange(ref _afterRead, null)?.Invoke();
        return found;
    }

    public async Task<OAuthAttemptFinished> FinishAttemptAsync(OAuthGrantKey key, OAuthAttemptFound attempt, OAuthAttemptCaller caller, byte[] codeDigest, bool staged,
        OperationContext call, CancellationToken ct)
    {
        Interlocked.Increment(ref _spends);
        if (Interlocked.Exchange(ref _finish, null) is { } gate)
        {
            await gate.PassAsync(ct);
        }
        return await ledger.FinishAttemptAsync(key, attempt, caller, codeDigest, staged, call, ct);
    }
}

[Provider("files", Naming = System.Text.Json.Serialization.JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class FilesApi(ProviderClient<FilesApi> files)
{
    [ProviderAction("list", Acts.Reads)]
    public Task<Result<DriveFiles>> ListAsync(OAuthGrant grant, CancellationToken ct) =>
        files.SendAsync<DriveFiles>(ProviderRequest.Get("files").WithCredential(ProviderCredential.Granted(grant)), ct);
}
