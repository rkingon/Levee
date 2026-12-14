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
    private readonly TokenWire _tokens = new();
    private readonly ScriptedWire _api = new();
    private readonly ServiceProvider _services;
    private readonly WorkScope _tenant = new($"t{Guid.CreateVersion7():N}", ReadOnly: false);
    private readonly Guid _row = Guid.CreateVersion7();
    private readonly Guid _grant = Guid.CreateVersion7();

    public ConsentBeginTests()
    {
        _ledger = new OAuthGrantsInMemory(_time);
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
        services.AddSingleton<IOAuthGrantLedger>(_ledger);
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

    private Task<Result<OAuthConsentRequest>> BeginAsync(Principal? caller = null, ServiceProvider? services = null) =>
        InAsync(caller ?? Ada, grant => (services ?? _services).GetRequiredService<AuthorizationCode<DriveApi>>().BeginAsync(grant, Ct), Effects.Write);

    private Task<Result<Unit>> FinishAsync(OAuthConsentRequest begun, string code, Principal? caller = null, string? state = null) =>
        InAsync(caller ?? Ada, _ => _services.GetRequiredService<AuthorizationCode<DriveApi>>().FinishAsync(new OAuthConsentCallback(begun.Scope, state ?? begun.State, code), Ct));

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
    public async Task A_begin_outside_a_write_or_with_no_authorization_endpoint_is_refused()
    {
        await using var unbegun = Compose(_ => { }, withAuthorize: false);

        var read = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InAsync(Ada, grant => _services.GetRequiredService<AuthorizationCode<DriveApi>>().BeginAsync(grant, Ct), Effects.Read));
        var unregistered = await Assert.ThrowsAsync<InvalidOperationException>(() => BeginAsync(services: unbegun));

        Assert.Contains("which doesn't declare Effects.Write", read.Message, StringComparison.Ordinal);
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

[Provider("files", Naming = System.Text.Json.Serialization.JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class FilesApi(ProviderClient<FilesApi> files)
{
    [ProviderAction("list", Acts.Reads)]
    public Task<Result<DriveFiles>> ListAsync(OAuthGrant grant, CancellationToken ct) =>
        files.SendAsync<DriveFiles>(ProviderRequest.Get("files").WithCredential(ProviderCredential.Granted(grant)), ct);
}
