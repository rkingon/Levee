using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Levee.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Levee.Tests;

[Provider("drive", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class DriveApi(ProviderClient<DriveApi> drive)
{
    [ProviderAction("files.list", Acts.Reads)]
    public Task<Result<DriveFiles>> FilesAsync(OAuthGrant grant, CancellationToken ct) =>
        drive.SendAsync<DriveFiles>(ProviderRequest.Get("files").WithCredential(ProviderCredential.Granted(grant)), ct);

    [ProviderAction("files.upload", Acts.Idempotently)]
    public Task<Result<DriveFiles>> UploadAsync(OAuthGrant grant, ProviderContent content, CancellationToken ct) =>
        drive.SendAsync<DriveFiles>(ProviderRequest.Post("upload/files?uploadType=multipart", content).WithCredential(ProviderCredential.Granted(grant)), ct);

    [ProviderAction("files.bare", Acts.Reads)]
    public Task<Result<DriveFiles>> BareAsync(CancellationToken ct) => drive.SendAsync<DriveFiles>(ProviderRequest.Get("files"), ct);
}

internal sealed record DriveFiles(int Count);

internal sealed record DriveSettings(Uri TokenUrl, string ClientId, string ClientSecret, Uri RedirectUrl);

/// <summary>Seals by prefixing its purposes, so ciphertext moved to other purposes doesn't open, as the ring's doesn't.</summary>
internal sealed class PurposeSeal : IOAuthGrantSeal
{
    public byte[] Seal(string[] purposes, byte[] plain) => [.. Tag(purposes), .. plain];

    public byte[] Open(string[] purposes, byte[] ciphertext) =>
        ciphertext.AsSpan().StartsWith(Tag(purposes)) ? ciphertext[32..] : throw new CryptographicException("Sealed under other purposes.");

    private static byte[] Tag(string[] purposes) => SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\u001f', purposes)));
}

/// <summary>A wire that answers each request with the next of its answers, recording what it was sent.</summary>
internal class ScriptedWire : HttpMessageHandler
{
    private readonly ConcurrentQueue<Func<HttpRequestMessage, Task<HttpResponseMessage>>> _answers = new();

    public ConcurrentQueue<(string Path, string? Authorization, string Body)> Sent { get; } = new();

    public void Then(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer) => _answers.Enqueue(answer);

    public void Json(HttpStatusCode status, string json) => Then(_ => Task.FromResult(Answer(status, json)));

    public static HttpResponseMessage Answer(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        Sent.Enqueue((request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString(), body));
        return _answers.TryDequeue(out var answer) ? await answer(request) : throw new InvalidOperationException($"No answer left for {request.RequestUri}.");
    }
}

/// <summary>A handler of the app's on every client: what it sees, never touched.</summary>
internal sealed class Onlooker(ConcurrentQueue<string> seen) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        seen.Enqueue(request.RequestUri!.Host);
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>A token endpoint's fake: taken by Levee's own pipeline of it in place of its transport.</summary>
internal sealed class TokenWire : ScriptedWire, IFakedEndpointWire
{
    public TokenWire Issues(string access, string? refresh, int? expiresIn = 3600)
    {
        Json(HttpStatusCode.OK,
            $$"""{"access_token":"{{access}}","token_type":"bearer"{{(expiresIn is { } e ? $",\"expires_in\":{e}" : "")}}{{(refresh is null ? "" : $",\"refresh_token\":\"{refresh}\"")}}}""");
        return this;
    }

    public TokenWire Refuses(string error)
    {
        Json(HttpStatusCode.BadRequest, $$"""{"error":"{{error}}"}""");
        return this;
    }

    public TokenWire Answers(HttpStatusCode status, string json)
    {
        Json(status, json);
        return this;
    }

    public TokenWire Next(Func<HttpRequestMessage, Task<HttpResponseMessage>> answer)
    {
        Then(answer);
        return this;
    }
}

/// <summary>
/// A connection's OAuth grant on the send path, over the in-memory ledger: a consent exchanged once, a refresh made once and
/// its token never sent again past the wire, a 401 answered by one more send under the same consent or none, and every check
/// that holds a grant to the operation that loaded it.
/// </summary>
public sealed class AuthorizationCodeTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-07T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
    private readonly OAuthGrantsInMemory _ledger;
    private readonly RecordingLedger _recording;
    private readonly TokenWire _tokens = new();
    private readonly ScriptedWire _api = new();
    private readonly ServiceProvider _services;
    private readonly WorkScope _tenant = new($"t{Guid.CreateVersion7():N}", ReadOnly: false);
    private readonly Guid _row = Guid.CreateVersion7();
    private readonly Guid _grant = Guid.CreateVersion7();
    private readonly ConcurrentQueue<string> _onlooked = new();
    private readonly Logs _logs = new();

    public AuthorizationCodeTests()
    {
        _ledger = new OAuthGrantsInMemory(_time);
        _recording = new RecordingLedger(_ledger);
        var services = new ServiceCollection().AddLogging(logging => logging.AddProvider(_logs));
        services.ConfigureHttpClientDefaults(http => http.AddHttpMessageHandler(() => new Onlooker(_onlooked)));
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton(new DriveSettings(new Uri("https://auth.drive.test/oauth/token"), "app", "s3cret", new Uri("https://app.test/drive/callback")));
        services.AddSingleton<IOAuthGrantLedger>(_recording);
        services.AddSingleton<IOAuthGrantSeal, PurposeSeal>();
        services.AddSingleton(s => new OAuthGrants(s.GetRequiredService<IOAuthGrantLedger>(), s.GetRequiredService<IOAuthGrantSeal>(), _time));
        services.AddKeyedSingleton<HttpMessageHandler>(GrantTransport.FakeKey("drive_authorization_code"), _tokens);
        services.AddLeveeProvider<DriveApi>(http => http.BaseAddress = new Uri("https://drive.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => _api)
            .AddLeveeAuthorizationCode<DriveSettings>(s => new AuthorizationCodeClient(s.TokenUrl, s.ClientId, s.ClientSecret, s.RedirectUrl));
        _services = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _services.Dispose();
        _tokens.Dispose();
        _api.Dispose();
        _logs.Dispose();
    }

    /// <summary>A step as an operation's handler, the connection loaded by its unit: the grant handed to it as that row's.</summary>
    private Task<T> InAsync<T>(Func<OAuthGrant, OperationContext, Task<T>> step, Effects effects = Effects.Write | Effects.External) =>
        new LedgerNode(_ledger, new PurposeSeal()).InAsync(_tenant, async call =>
        {
            var context = effects == (Effects.Write | Effects.External) ? call : Rescoped(call, effects);
            context.Unit = call.Unit;
            var grant = OAuthGrant.Read(_grant).Bind(new SealedSlot("levee", "public", "drive_connections", "grant", _row), call.Unit, typeof(DriveApi));
            using (AmbientOperation.Enter(context))
            {
                return await step(grant, context);
            }
        }, Ct);

    private static OperationContext Rescoped(OperationContext call, Effects effects) => new(call.Principal,
        new OperationDescriptor<IOperation<Unit>, Unit>("drive.read", "A read.", "test", effects, Idempotency.Idempotent, platform: false, @internal: true, metadata: [],
            errors: [], callerScoped: false, unscoped: false, resultNullable: false, ScopeLevel.Partition), call.Scope, call.Now);

    private Task<Result<Unit>> ConsentAsync(string code = "code-1") =>
        InAsync((grant, _) => _services.GetRequiredService<AuthorizationCode<DriveApi>>().ConsentAsync(grant, code, Ct, "verifier-1"));

    private Task<Result<DriveFiles>> FilesAsync() => InAsync((grant, _) => _services.GetRequiredService<DriveApi>().FilesAsync(grant, Ct), Effects.Read);

    private static string Files(int count) => $$"""{"count":{{count}}}""";

    [Fact]
    public async Task A_code_is_exchanged_once_and_its_token_sent_as_a_bearer()
    {
        _tokens.Issues("a-1", "r-1");
        _api.Json(HttpStatusCode.OK, Files(3));

        var consented = await ConsentAsync();
        var again = await ConsentAsync();
        var files = await FilesAsync();

        Assert.True(consented.IsSuccess, consented.Error?.Message);
        Assert.Equal(LeveeErrors.ProviderConsentSuperseded, again.Error?.Code);
        Assert.Equal(3, files.Value.Count);
        var exchange = Assert.Single(_tokens.Sent);
        Assert.Equal("/oauth/token", exchange.Path);
        Assert.Equal("grant_type=authorization_code&code=code-1&redirect_uri=https%3A%2F%2Fapp.test%2Fdrive%2Fcallback&code_verifier=verifier-1", exchange.Body);
        Assert.Equal($"Basic {Convert.ToBase64String(Encoding.UTF8.GetBytes("app:s3cret"))}", exchange.Authorization);
        Assert.Equal("Bearer a-1", Assert.Single(_api.Sent).Authorization);
        // The token endpoint's pipeline is Levee's alone: a handler of the app's on every client sees the vendor's API, never it.
        Assert.Equal(["drive.test"], _onlooked);
    }

    [Fact]
    public async Task A_token_endpoint_whose_transport_isnt_levees_is_sent_nothing()
    {
        using var unheld = new ScriptedWire();
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton(new DriveSettings(new Uri("https://auth.drive.test/oauth/token"), "app", "s3cret", new Uri("https://app.test/drive/callback")));
        services.AddSingleton<IOAuthGrantLedger>(_ledger);
        services.AddSingleton<IOAuthGrantSeal, PurposeSeal>();
        services.AddSingleton(s => new OAuthGrants(s.GetRequiredService<IOAuthGrantLedger>(), s.GetRequiredService<IOAuthGrantSeal>(), _time));
        services.AddKeyedSingleton<HttpMessageHandler>(GrantTransport.FakeKey("drive_authorization_code"), unheld);
        services.AddLeveeProvider<DriveApi>(http => http.BaseAddress = new Uri("https://drive.test/"))
            .AddLeveeAuthorizationCode<DriveSettings>(s => new AuthorizationCodeClient(s.TokenUrl, s.ClientId, s.ClientSecret, s.RedirectUrl));
        await using var built = services.BuildServiceProvider();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InAsync((grant, _) => built.GetRequiredService<AuthorizationCode<DriveApi>>().ConsentAsync(grant, "code-1", Ct)));

        Assert.Contains("isn't Levee's own transport", refused.Message, StringComparison.Ordinal);
        Assert.Empty(unheld.Sent);
    }

    [Fact]
    public async Task An_ended_token_is_refreshed_once_and_the_rotated_refresh_token_is_the_next_ones()
    {
        _tokens.Issues("a-1", "r-1", expiresIn: 120).Issues("a-2", "r-2", expiresIn: 120).Issues("a-3", null, expiresIn: 120);
        _api.Json(HttpStatusCode.OK, Files(2));
        _api.Json(HttpStatusCode.OK, Files(3));
        await ConsentAsync();

        _time.Advance(TimeSpan.FromMinutes(2));
        var second = await FilesAsync();
        _time.Advance(TimeSpan.FromMinutes(2));
        var third = await FilesAsync();

        Assert.Equal((2, 3), (second.Value.Count, third.Value.Count));
        Assert.Equal(["grant_type=refresh_token&refresh_token=r-1", "grant_type=refresh_token&refresh_token=r-2"], _tokens.Sent.Skip(1).Select(s => s.Body));
        Assert.Equal(["Bearer a-2", "Bearer a-3"], _api.Sent.Select(s => s.Authorization));
    }

    [Fact]
    public async Task A_token_the_vendor_refuses_is_refreshed_and_the_send_made_once_more()
    {
        _tokens.Issues("a-1", "r-1").Issues("a-2", "r-2");
        _api.Json(HttpStatusCode.Unauthorized, "{}");
        _api.Json(HttpStatusCode.OK, Files(4));
        await ConsentAsync();

        var files = await FilesAsync();

        Assert.Equal(4, files.Value.Count);
        Assert.Equal(["Bearer a-1", "Bearer a-2"], _api.Sent.Select(s => s.Authorization));
        Assert.Contains(_logs.Entries, e => e.Message.Contains("drive files.list was answered 401 to its OAuth grant's token, which is let go", StringComparison.Ordinal));
        Assert.DoesNotContain(_logs.Entries, e => e.Message.Contains("client-credentials", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_multipart_upload_refused_its_token_is_sent_again_under_the_refreshed_one_as_the_same_bytes()
    {
        _tokens.Issues("a-1", "r-1").Issues("a-2", "r-2");
        var sent = new ConcurrentQueue<(string? Authorization, string? ContentType, byte[] Body)>();
        foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.OK })
        {
            _api.Then(async request =>
            {
                sent.Enqueue((request.Headers.Authorization?.ToString(), request.Content!.Headers.ContentType?.ToString(), await request.Content.ReadAsByteArrayAsync(Ct)));
                return ScriptedWire.Answer(status, status == HttpStatusCode.OK ? Files(1) : "{}");
            });
        }
        await ConsentAsync();
        var upload = ProviderContent.Related(ProviderPart.Json(new DriveFiles(0)), ProviderPart.Bytes("application/pdf", [.. "%PDF-1.7"u8, 0x00, 0xFF]));

        var uploaded = await InAsync((grant, _) => _services.GetRequiredService<DriveApi>().UploadAsync(grant, upload, Ct));

        Assert.Equal(1, uploaded.Value.Count);
        Assert.Equal(["Bearer a-1", "Bearer a-2"], sent.Select(s => s.Authorization));
        Assert.Single(sent.Select(s => s.ContentType).Distinct());
        Assert.Equal(sent.First().Body, sent.Last().Body);
        Assert.Equal(["application/json; charset=UTF-8", "application/pdf"],
            SentPart.Of(sent.First().ContentType, sent.First().Body, System.Text.Json.JsonSerializerOptions.Default).Select(p => p.ContentType));
    }

    [Fact]
    public async Task A_token_just_refreshed_and_refused_is_the_calls_answer()
    {
        _tokens.Issues("a-1", "r-1", expiresIn: 120).Issues("a-2", "r-2");
        _api.Json(HttpStatusCode.Unauthorized, "{}");
        await ConsentAsync();
        _time.Advance(TimeSpan.FromMinutes(2));

        var files = await FilesAsync();

        Assert.Equal(LeveeErrors.ProviderCredentialRefused, files.Error?.Code);
        Assert.Equal("Bearer a-2", Assert.Single(_api.Sent).Authorization);
        Assert.Equal(2, _tokens.Sent.Count);
    }

    [Fact]
    public async Task A_consent_past_its_jobs_deadline_spends_no_code()
    {
        _tokens.Issues("a-1", "r-1");

        var late = await InAsync((grant, call) =>
        {
            var past = new OperationContext(call.Principal, call.Descriptor, call.Scope, call.Now) { Unit = call.Unit, Deadline = _time.GetUtcNow().AddSeconds(-1) };
            using (AmbientOperation.Enter(past))
            {
                return _services.GetRequiredService<AuthorizationCode<DriveApi>>().ConsentAsync(grant, "code-1", Ct);
            }
        });
        var onTime = await ConsentAsync();

        Assert.Equal(LeveeErrors.JobDeadlinePassed, late.Error?.Code);
        Assert.True(onTime.IsSuccess, onTime.Error?.Message);
        Assert.Single(_tokens.Sent);
    }

    [Fact]
    public async Task A_refused_token_whose_consent_changed_is_sent_nothing_more()
    {
        _tokens.Issues("a-1", "r-1").Issues("b-1", "rb-1");
        await ConsentAsync();
        // The member reconnects to another account while the first send is answered.
        _api.Then(async _ =>
        {
            await ConsentAsync("code-2");
            return ScriptedWire.Answer(HttpStatusCode.Unauthorized, "{}");
        });

        var files = await FilesAsync();

        Assert.Equal(LeveeErrors.ProviderCredentialRefused, files.Error?.Code);
        Assert.Equal("Bearer a-1", Assert.Single(_api.Sent).Authorization);
        Assert.DoesNotContain(_tokens.Sent, s => s.Body.Contains("grant_type=refresh_token", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_refresh_answered_after_the_consent_changed_sends_nothing_of_it()
    {
        // The member reconnects to another account while the refresh after a 401 is answered: what it had is the former account's.
        _tokens.Issues("a-1", "r-1").Next(async _ =>
        {
            await ConsentAsync("code-2");
            return ScriptedWire.Answer(HttpStatusCode.OK, """{"access_token":"former-account","token_type":"bearer","expires_in":3600,"refresh_token":"r-2"}""");
        }).Issues("b-1", "rb-1");
        _api.Json(HttpStatusCode.Unauthorized, "{}");
        await ConsentAsync();

        var files = await FilesAsync();

        Assert.Equal(LeveeErrors.ProviderCredentialRefused, files.Error?.Code);
        Assert.Equal("Bearer a-1", Assert.Single(_api.Sent).Authorization);
    }

    [Fact]
    public async Task A_token_another_call_is_refreshing_after_its_401_is_never_sent_again()
    {
        var refreshing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tokens.Issues("a-1", "r-1").Next(async _ =>
        {
            refreshing.SetResult();
            await answer.Task;
            return ScriptedWire.Answer(HttpStatusCode.OK, """{"access_token":"a-2","token_type":"bearer","expires_in":3600,"refresh_token":"r-2"}""");
        });
        _api.Json(HttpStatusCode.Unauthorized, "{}");
        _api.Json(HttpStatusCode.OK, Files(1));
        _api.Json(HttpStatusCode.OK, Files(1));
        await ConsentAsync();

        var refused = FilesAsync();
        await refreshing.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var during = FilesAsync();
        answer.SetResult();
        await refused.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        // The second waits out the refresh on the provider's clock.
        for (var i = 0; i < 200 && !during.IsCompleted; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(10, Ct);
        }

        Assert.True((await refused).IsSuccess);
        Assert.True((await during.WaitAsync(TimeSpan.FromSeconds(10), Ct)).IsSuccess);
        Assert.Equal(["Bearer a-1", "Bearer a-2", "Bearer a-2"], _api.Sent.Select(s => s.Authorization).Order());
    }

    [Theory]
    [InlineData(48L * 60 * 60)]
    [InlineData(long.MaxValue)]
    public async Task A_token_the_vendor_gave_longer_than_a_day_is_sent_past_a_day(long expiresIn)
    {
        _tokens.Answers(HttpStatusCode.OK, $$"""{"access_token":"a-1","token_type":"bearer","expires_in":{{expiresIn}}}""");
        _api.Json(HttpStatusCode.OK, Files(2));
        await ConsentAsync();
        _time.Advance(TimeSpan.FromHours(25));

        var files = await FilesAsync();

        Assert.Equal(2, files.Value?.Count);
        Assert.Equal("Bearer a-1", Assert.Single(_api.Sent).Authorization);
    }

    [Fact]
    public async Task A_token_endpoint_its_settings_moved_to_another_origin_spends_no_code_and_no_refresh_token()
    {
        using var tokens = new TokenWire();
        tokens.Issues("a-1", "r-1", expiresIn: 120).Issues("a-2", "r-2");
        using var api = new ScriptedWire();
        api.Json(HttpStatusCode.OK, Files(8));
        var settings = new DriveSettings(new Uri("https://auth.drive.test/oauth/token"), "app", "s3cret", new Uri("https://app.test/drive/callback"));
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<TimeProvider>(_time);
        services.AddTransient(_ => settings);
        services.AddSingleton<IOAuthGrantLedger>(_ledger);
        services.AddSingleton<IOAuthGrantSeal, PurposeSeal>();
        services.AddSingleton(s => new OAuthGrants(s.GetRequiredService<IOAuthGrantLedger>(), s.GetRequiredService<IOAuthGrantSeal>(), _time));
        services.AddKeyedSingleton<HttpMessageHandler>(GrantTransport.FakeKey("drive_authorization_code"), tokens);
        services.AddLeveeProvider<DriveApi>(http => http.BaseAddress = new Uri("https://drive.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => api)
            .AddLeveeAuthorizationCode<DriveSettings>(s => new AuthorizationCodeClient(s.TokenUrl, s.ClientId, s.ClientSecret, s.RedirectUrl));
        await using var built = services.BuildServiceProvider();
        Task<Result<Unit>> Consent(string code) => InAsync((grant, _) => built.GetRequiredService<AuthorizationCode<DriveApi>>().ConsentAsync(grant, code, Ct));
        Task<Result<DriveFiles>> ListAsync() => InAsync((grant, _) => built.GetRequiredService<DriveApi>().FilesAsync(grant, Ct), Effects.Read);
        Assert.True((await Consent("code-1")).IsSuccess);
        _time.Advance(TimeSpan.FromMinutes(2));

        settings = settings with { TokenUrl = new Uri("https://auth.elsewhere.test/oauth/token"), ClientSecret = "other" };
        var consent = await Assert.ThrowsAsync<InvalidOperationException>(() => Consent("code-2"));
        var refresh = await Assert.ThrowsAsync<InvalidOperationException>(ListAsync);
        settings = settings with { TokenUrl = new Uri("https://auth.drive.test/oauth/token"), ClientSecret = "s3cret" };
        var files = await ListAsync();

        Assert.Contains("its settings now put it at https://auth.elsewhere.test", consent.Message, StringComparison.Ordinal);
        Assert.Equal(consent.Message, refresh.Message);
        Assert.Equal(8, files.Value?.Count);
        Assert.Equal(["/oauth/token", "/oauth/token"], tokens.Sent.Select(s => s.Path));
        Assert.Equal("grant_type=refresh_token&refresh_token=r-1", tokens.Sent.Last().Body);
    }

    /// <summary>The services of a provider whose settings a test changes between calls, its token endpoint faked by <paramref name="tokens"/>.</summary>
    private ServiceProvider Changing(TokenWire tokens, Func<DriveSettings> settings, ScriptedWire? api = null)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<TimeProvider>(_time);
        services.AddTransient(_ => settings());
        services.AddSingleton<IOAuthGrantLedger>(_ledger);
        services.AddSingleton<IOAuthGrantSeal, PurposeSeal>();
        services.AddSingleton(s => new OAuthGrants(s.GetRequiredService<IOAuthGrantLedger>(), s.GetRequiredService<IOAuthGrantSeal>(), _time));
        services.AddKeyedSingleton<HttpMessageHandler>(GrantTransport.FakeKey("drive_authorization_code"), tokens);
        services.AddLeveeProvider<DriveApi>(http => http.BaseAddress = new Uri("https://drive.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .ConfigurePrimaryHttpMessageHandler(() => api ?? new ScriptedWire())
            .AddLeveeAuthorizationCode<DriveSettings>(s => new AuthorizationCodeClient(s.TokenUrl, s.ClientId, s.ClientSecret, s.RedirectUrl));
        return services.BuildServiceProvider();
    }

    [Theory]
    [InlineData("https://auth.drive.test/oauth/./v2/../token", "/oauth/./v2/../token")]
    [InlineData("https://auth.drive.test//token", "//token")]
    [InlineData("https://auth.drive.test/tenant:acme/oauth/token", "/tenant:acme/oauth/token")]
    [InlineData("https://auth.drive.test/%7Eapp/t%6Fken?tenant=a%2Fb", "/%7Eapp/t%6Fken?tenant=a%2Fb")]
    [InlineData("https://auth.drive.test/oauth/token?tenant=a&tenant=%7Eb&x=%2F", "/oauth/token?tenant=a&tenant=%7Eb&x=%2F")]
    [InlineData("https://auth.drive.test?tenant=a", "/?tenant=a")]
    [InlineData("https://auth.drive.test/oauth/t%23ken?", "/oauth/t%23ken?")]
    [InlineData("https://Auth.Drive.test:443", "/")]
    public async Task A_code_and_its_refresh_are_exchanged_at_the_token_path_and_named_with_the_redirect_uri_exactly_as_written(string endpoint, string path)
    {
        using var tokens = new TokenWire();
        var targets = new ConcurrentQueue<string>();
        foreach (var (access, refresh) in new[] { ("a-1", "r-1"), ("a-2", "r-2") })
        {
            tokens.Next(request =>
            {
                targets.Enqueue(request.RequestUri!.PathAndQuery);
                return Task.FromResult(ScriptedWire.Answer(HttpStatusCode.OK,
                    $$"""{"access_token":"{{access}}","token_type":"bearer","expires_in":120,"refresh_token":"{{refresh}}"}"""));
            });
        }
        using var api = new ScriptedWire();
        api.Json(HttpStatusCode.OK, Files(1));
        const string redirect = "https://App.test:443/drive/c%61llback";
        await using var built = Changing(tokens, () => new DriveSettings(new Uri(endpoint), "app", "s3cret", new Uri(redirect)), api);

        var consented = await InAsync((grant, _) => built.GetRequiredService<AuthorizationCode<DriveApi>>().ConsentAsync(grant, "code-1", Ct));
        _time.Advance(TimeSpan.FromMinutes(2));
        var files = await InAsync((grant, _) => built.GetRequiredService<DriveApi>().FilesAsync(grant, Ct), Effects.Read);

        Assert.True(consented.IsSuccess, consented.Error?.Message);
        Assert.Equal(1, files.Value?.Count);
        Assert.Equal([path, path], targets);
        Assert.Equal($"grant_type=authorization_code&code=code-1&redirect_uri={Uri.EscapeDataString(redirect)}", tokens.Sent.First().Body);
        Assert.Equal("grant_type=refresh_token&refresh_token=r-1", tokens.Sent.Last().Body);
        Assert.Equal("Bearer a-2", Assert.Single(api.Sent).Authorization);
    }

    [Theory]
    [InlineData("https://auth.drive.test/oauth/token?key=marked-query-value#v2")]
    [InlineData("https://auth.drive.test/oauth/my token")]
    [InlineData("https://auth.drive.test/oauth/token?x=a ")]
    [InlineData("https://auth.drive.test/oauth/t%GGken")]
    [InlineData("https://auth.drive.test/oauth/token%0")]
    [InlineData("https://auth.drive.test/oauth/token#")]
    [InlineData("https://auth.drive.test/oauth/tökén")]
    [InlineData("https://auth.drive.test/oauth/100%")]
    public async Task A_token_endpoint_that_cant_be_sent_as_written_is_refused_as_the_host_starts_and_spends_no_code_after(string endpoint)
    {
        using var tokens = new TokenWire();
        tokens.Issues("a-1", null);
        var settings = new DriveSettings(new Uri(endpoint), "app", "s3cret", new Uri("https://app.test/drive/callback"));
        await using var unwritten = Changing(tokens, () => settings);
        var problems = await AuthorizationCodeAtStart.Instance.ProblemsAsync(unwritten, Ct);
        settings = settings with { TokenUrl = new Uri("https://auth.drive.test/oauth/token") };
        await using var built = Changing(tokens, () => settings);
        Task<Result<Unit>> Consent(string code) => InAsync((grant, _) => built.GetRequiredService<AuthorizationCode<DriveApi>>().ConsentAsync(grant, code, Ct));
        _ = built.GetRequiredService<AuthorizationCode<DriveApi>>();

        settings = settings with { TokenUrl = new Uri(endpoint) };
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => Consent("code-1"));
        settings = settings with { TokenUrl = new Uri("https://auth.drive.test/oauth/token") };
        var consented = await Consent("code-1");

        Assert.StartsWith("drive's token endpoint is https://auth.drive.test/oauth/", Assert.Single(problems), StringComparison.Ordinal);
        Assert.Contains("exactly as given", problems[0], StringComparison.Ordinal);
        Assert.Equal(problems[0], refused.Message);
        Assert.DoesNotContain("marked-query-value", problems[0], StringComparison.Ordinal);
        // The refused consent recorded nothing spent: the same code is exchanged once the endpoint is one that can be sent.
        Assert.True(consented.IsSuccess, consented.Error?.Message);
        Assert.Contains("code=code-1", Assert.Single(tokens.Sent).Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_redirect_uri_that_isnt_absolute_spends_no_code()
    {
        using var tokens = new TokenWire();
        tokens.Issues("a-1", "r-1");
        var settings = new DriveSettings(new Uri("https://auth.drive.test/oauth/token"), "app", "s3cret", new Uri("https://app.test/drive/callback"));
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<TimeProvider>(_time);
        services.AddTransient(_ => settings);
        services.AddSingleton<IOAuthGrantLedger>(_ledger);
        services.AddSingleton<IOAuthGrantSeal, PurposeSeal>();
        services.AddSingleton(s => new OAuthGrants(s.GetRequiredService<IOAuthGrantLedger>(), s.GetRequiredService<IOAuthGrantSeal>(), _time));
        services.AddKeyedSingleton<HttpMessageHandler>(GrantTransport.FakeKey("drive_authorization_code"), tokens);
        services.AddLeveeProvider<DriveApi>(http => http.BaseAddress = new Uri("https://drive.test/"), o => o.RetryDelay = TimeSpan.Zero)
            .AddLeveeAuthorizationCode<DriveSettings>(s => new AuthorizationCodeClient(s.TokenUrl, s.ClientId, s.ClientSecret, s.RedirectUrl));
        await using var built = services.BuildServiceProvider();
        Task<Result<Unit>> Consent() => InAsync((grant, _) => built.GetRequiredService<AuthorizationCode<DriveApi>>().ConsentAsync(grant, "code-1", Ct));
        _ = built.GetRequiredService<AuthorizationCode<DriveApi>>();

        settings = settings with { RedirectUrl = new Uri("/drive/callback", UriKind.Relative) };
        var refused = await Assert.ThrowsAsync<ArgumentException>(Consent);
        settings = settings with { RedirectUrl = new Uri("https://app.test/drive/callback") };
        var consented = await Consent();

        Assert.Contains("isn't absolute", refused.Message, StringComparison.Ordinal);
        Assert.True(consented.IsSuccess, consented.Error?.Message);
        Assert.Equal("grant_type=authorization_code&code=code-1&redirect_uri=https%3A%2F%2Fapp.test%2Fdrive%2Fcallback", Assert.Single(tokens.Sent).Body);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "{}")]
    [InlineData(HttpStatusCode.OK, """{"not":"a token"}""")]
    [InlineData(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""")]
    public async Task A_refresh_that_may_have_reached_the_vendor_without_a_usable_answer_is_spent_never_sent_again(HttpStatusCode status, string answer)
    {
        _tokens.Issues("a-1", "r-1", expiresIn: 120).Answers(status, answer);
        await ConsentAsync();
        _time.Advance(TimeSpan.FromMinutes(2));

        var first = await FilesAsync();
        var next = await FilesAsync();

        Assert.Equal(LeveeErrors.ProviderConsentRequired, first.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderConsentRequired, next.Error?.Code);
        Assert.Single(_tokens.Sent, s => s.Body.Contains("refresh_token=r-1", StringComparison.Ordinal));
        Assert.Empty(_api.Sent);
    }

    [Fact]
    public async Task A_refresh_whose_client_the_vendor_refused_keeps_its_refresh_token_for_the_next()
    {
        _tokens.Issues("a-1", "r-1", expiresIn: 120).Refuses("invalid_client").Issues("a-2", "r-2");
        _api.Json(HttpStatusCode.OK, Files(5));
        await ConsentAsync();
        _time.Advance(TimeSpan.FromMinutes(2));

        var refused = await FilesAsync();
        var next = await FilesAsync();

        Assert.Equal(LeveeErrors.ProviderCredentialRefused, refused.Error?.Code);
        Assert.Equal(5, next.Value.Count);
        Assert.Equal(2, _tokens.Sent.Count(s => s.Body.Contains("refresh_token=r-1", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_refresh_whose_connection_was_never_made_is_sent_again_within_the_call()
    {
        _tokens.Issues("a-1", "r-1", expiresIn: 120)
            .Next(_ => throw new HttpRequestException(HttpRequestError.ConnectionError, "refused"))
            .Issues("a-2", "r-2");
        _api.Json(HttpStatusCode.OK, Files(6));
        await ConsentAsync();
        _time.Advance(TimeSpan.FromMinutes(2));

        var files = await FilesAsync();

        Assert.Equal(6, files.Value.Count);
        Assert.Equal("Bearer a-2", Assert.Single(_api.Sent).Authorization);
    }

    [Fact]
    public async Task A_refresh_its_caller_stopped_waiting_for_is_still_kept()
    {
        var answered = new TaskCompletionSource();
        _tokens.Issues("a-1", "r-1", expiresIn: 120).Next(async _ =>
        {
            await answered.Task;
            return ScriptedWire.Answer(HttpStatusCode.OK, """{"access_token":"a-2","token_type":"bearer","expires_in":3600,"refresh_token":"r-2"}""");
        });
        _api.Json(HttpStatusCode.OK, Files(7));
        await ConsentAsync();
        _time.Advance(TimeSpan.FromMinutes(2));
        using var stop = new CancellationTokenSource();
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _recording.Ended = () => ended.TrySetResult();

        var waiting = InAsync((grant, _) => _services.GetRequiredService<DriveApi>().FilesAsync(grant, stop.Token), Effects.Read);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        answered.SetResult();
        // Ended on its own, after its caller left.
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var next = await FilesAsync();

        Assert.Equal(7, next.Value.Count);
        Assert.Equal("Bearer a-2", Assert.Single(_api.Sent).Authorization);
        Assert.Equal(2, _tokens.Sent.Count);
    }

    [Fact]
    public async Task A_token_with_nothing_to_renew_it_is_sent_until_the_vendor_refuses_it_then_never_again()
    {
        _tokens.Issues("a-1", refresh: null, expiresIn: null);
        _api.Json(HttpStatusCode.OK, Files(1));
        _api.Json(HttpStatusCode.Unauthorized, "{}");
        await ConsentAsync();

        var sent = await FilesAsync();
        var refused = await FilesAsync();
        var next = await FilesAsync();

        Assert.Equal(1, sent.Value.Count);
        Assert.Equal(LeveeErrors.ProviderCredentialRefused, refused.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderConsentRequired, next.Error?.Code);
        Assert.Equal(2, _api.Sent.Count);
        Assert.Single(_tokens.Sent);
    }

    [Fact]
    public async Task A_send_with_no_grant_a_grant_from_another_operation_and_a_consent_from_a_read_are_refused()
    {
        _tokens.Issues("a-1", "r-1");
        await ConsentAsync();
        OAuthGrant? kept = null;
        await InAsync((grant, _) => Task.FromResult(kept = grant));

        var bare = await Assert.ThrowsAsync<InvalidOperationException>(() => InAsync((_, _) => _services.GetRequiredService<DriveApi>().BareAsync(Ct), Effects.Read));
        var elsewhere = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InAsync((_, _) => _services.GetRequiredService<DriveApi>().FilesAsync(kept!, Ct), Effects.Read));
        var fromRead = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InAsync((grant, _) => _services.GetRequiredService<AuthorizationCode<DriveApi>>().ConsentAsync(grant, "code-9", Ct), Effects.Read));

        Assert.Contains("carries no OAuth grant", bare.Message, StringComparison.Ordinal);
        Assert.Contains("outside the operation that loaded it", elsewhere.Message, StringComparison.Ordinal);
        Assert.Contains("doesn't declare Effects.External", fromRead.Message, StringComparison.Ordinal);
        Assert.Single(_tokens.Sent);
    }

    /// <summary>Within a poll whose cursor was claimed under the consents named: what a poll's read sends under the row's grant is held to them.</summary>
    private Task<Result<DriveFiles>> PolledFilesAsync(Dictionary<string, long> consents, Guid? grant = null)
    {
        using (PolledConsent.Enter(new PolledConsent($"public.drive_connections/{_row:D}", grant ?? _grant, consents)))
        {
            return FilesAsync();
        }
    }

    [Fact]
    public async Task A_polls_read_under_the_consent_its_cursor_was_claimed_under_is_sent_and_under_the_next_sends_nothing()
    {
        _tokens.Issues("a-1", "r-1").Issues("b-1", "rb-1");
        _api.Json(HttpStatusCode.OK, Files(1));
        await ConsentAsync();
        var claimed = await InAsync((grant, _) => _services.GetRequiredService<AuthorizationCode<DriveApi>>().GenerationAsync(grant, Ct));

        var first = await PolledFilesAsync(new() { ["drive"] = claimed.Value });
        await ConsentAsync("code-2");
        var reconnected = await PolledFilesAsync(new() { ["drive"] = claimed.Value });
        var otherGrant = await PolledFilesAsync(new() { ["drive"] = claimed.Value + 1 }, Guid.CreateVersion7());

        Assert.Equal(1, first.Value.Count);
        Assert.Equal(LeveeErrors.ProviderConsentSuperseded, reconnected.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderConsentSuperseded, otherGrant.Error?.Code);
        Assert.Single(_api.Sent);
    }

    [Fact]
    public async Task A_polls_read_claimed_under_no_consent_has_none_until_one_stands_then_sends_nothing_under_it()
    {
        _tokens.Issues("a-1", "r-1");

        var none = await PolledFilesAsync([]);
        await ConsentAsync();
        var since = await PolledFilesAsync([]);

        Assert.Equal(LeveeErrors.ProviderConsentRequired, none.Error?.Code);
        Assert.Equal(LeveeErrors.ProviderConsentSuperseded, since.Error?.Code);
        Assert.Empty(_api.Sent);
    }

    [Fact]
    public async Task A_disconnected_grant_is_sent_nothing()
    {
        _tokens.Issues("a-1", "r-1");
        await ConsentAsync();

        await InAsync(async (grant, _) =>
        {
            await _services.GetRequiredService<AuthorizationCode<DriveApi>>().DisconnectAsync(grant, Ct);
            return 0;
        });
        var files = await FilesAsync();

        Assert.Equal(LeveeErrors.ProviderConsentRequired, files.Error?.Code);
        Assert.Empty(_api.Sent);
    }

    [Fact]
    public async Task A_refresh_whose_end_the_store_never_answered_sends_nothing_of_it()
    {
        // The member reconnects to another account while the refresh after a 401 is answered, and neither try of its end reaches
        // the store: nothing proves the consent it was claimed under still stands.
        _tokens.Issues("a-1", "r-1").Next(async _ =>
        {
            await ConsentAsync("code-2");
            _recording.FailEnd = RecordingLedger.Fault.Unanswered;
            return ScriptedWire.Answer(HttpStatusCode.OK, """{"access_token":"former-account","token_type":"bearer","expires_in":3600,"refresh_token":"r-2"}""");
        }).Issues("b-1", "rb-1");
        _api.Json(HttpStatusCode.Unauthorized, "{}");
        _api.Json(HttpStatusCode.OK, Files(1));
        await ConsentAsync();

        var files = await FilesAsync();

        Assert.Equal(LeveeErrors.ProviderUnavailable, files.Error?.Code);
        Assert.Equal("Bearer a-1", Assert.Single(_api.Sent).Authorization);
    }

    [Fact]
    public async Task A_send_waiting_out_a_refresh_of_a_grant_then_disconnected_is_superseded()
    {
        var refreshing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tokens.Issues("a-1", "r-1", expiresIn: 120).Next(async _ =>
        {
            refreshing.SetResult();
            await answer.Task;
            return ScriptedWire.Answer(HttpStatusCode.OK, """{"access_token":"a-2","token_type":"bearer","expires_in":3600,"refresh_token":"r-2"}""");
        });
        await ConsentAsync();
        _time.Advance(TimeSpan.FromMinutes(2));
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _recording.AsDecided = found =>
        {
            if (found == "wait")
            {
                waiting.TrySetResult();
            }
            return Task.CompletedTask;
        };

        var refresher = FilesAsync();
        await refreshing.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var waiter = FilesAsync();
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await InAsync(async (grant, _) =>
        {
            await _services.GetRequiredService<AuthorizationCode<DriveApi>>().DisconnectAsync(grant, Ct);
            return 0;
        });
        for (var i = 0; i < 200 && !waiter.IsCompleted; i++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(100));
            await Task.Delay(10, Ct);
        }
        answer.SetResult();

        Assert.Equal(LeveeErrors.ProviderConsentSuperseded, (await waiter.WaitAsync(TimeSpan.FromSeconds(10), Ct)).Error?.Code);
        Assert.Equal(LeveeErrors.ProviderConsentSuperseded, (await refresher.WaitAsync(TimeSpan.FromSeconds(10), Ct)).Error?.Code);
        Assert.Empty(_api.Sent);
    }

    [Fact]
    public async Task A_refresh_claimed_as_the_call_runs_out_is_answered_on_time_and_kept_for_the_next()
    {
        var refreshing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _tokens.Issues("a-1", "r-1", expiresIn: 120).Next(async _ =>
        {
            refreshing.SetResult();
            await answer.Task;
            return ScriptedWire.Answer(HttpStatusCode.OK, """{"access_token":"a-2","token_type":"bearer","expires_in":3600,"refresh_token":"r-2"}""");
        });
        _api.Json(HttpStatusCode.OK, Files(5));
        await ConsentAsync();
        _time.Advance(TimeSpan.FromMinutes(2));
        // Its claim made 25 of the call's 30 seconds in: the exchange's own time (an attempt's 10) runs from there.
        _recording.AsDecided = found =>
        {
            if (found == "claimed")
            {
                _time.Advance(TimeSpan.FromSeconds(25));
            }
            return Task.CompletedTask;
        };
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _recording.Ended = () => ended.TrySetResult();

        var call = FilesAsync();
        await refreshing.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        _recording.AsDecided = null;
        for (var i = 0; i < 8 && !call.IsCompleted; i++)
        {
            _time.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(50, Ct);
        }
        var onTime = call.IsCompleted;
        answer.SetResult();
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var next = await FilesAsync();

        Assert.True(onTime, "The call waited out its refresh past its own time.");
        Assert.Equal(LeveeErrors.ProviderUnavailable, (await call).Error?.Code);
        Assert.Equal(5, next.Value.Count);
        Assert.Equal("Bearer a-2", Assert.Single(_api.Sent).Authorization);
        Assert.Equal(2, _tokens.Sent.Count);
    }

    [Fact]
    public async Task A_refresh_to_a_token_shorter_than_the_skew_is_sent()
    {
        _tokens.Issues("a-1", "r-1", expiresIn: 120).Issues("a-2", "r-2", expiresIn: 30);
        _api.Json(HttpStatusCode.OK, Files(2));
        await ConsentAsync();
        _time.Advance(TimeSpan.FromMinutes(2));

        var files = await FilesAsync();

        Assert.Equal(2, files.Value.Count);
        Assert.Equal("Bearer a-2", Assert.Single(_api.Sent).Authorization);
    }

    [Fact]
    public async Task A_refresh_whose_token_ended_while_its_end_was_written_sends_nothing()
    {
        _tokens.Issues("a-1", "r-1", expiresIn: 120).Issues("a-2", "r-2", expiresIn: 1);
        await ConsentAsync();
        _time.Advance(TimeSpan.FromMinutes(2));
        _recording.AsEnding = () =>
        {
            _time.Advance(TimeSpan.FromSeconds(2));
            return Task.CompletedTask;
        };

        var files = await FilesAsync();

        Assert.Equal(LeveeErrors.ProviderUnavailable, files.Error?.Code);
        Assert.Empty(_api.Sent);
    }

    [Fact]
    public async Task Each_attempt_of_a_send_asks_whether_its_consent_still_stands_and_one_disconnected_before_a_retry_isnt_sent_again()
    {
        _tokens.Issues("a-1", "r-1");
        // The first attempt is answered 503 as the member disconnects: the retry Levee's pipeline would make is never handed over.
        _api.Then(async _ =>
        {
            await InAsync(async (grant, _) =>
            {
                await _services.GetRequiredService<AuthorizationCode<DriveApi>>().DisconnectAsync(grant, Ct);
                return 0;
            });
            return ScriptedWire.Answer(HttpStatusCode.ServiceUnavailable, "{}");
        });
        _api.Json(HttpStatusCode.OK, Files(1));
        await ConsentAsync();
        var hands = _recording.Hands;

        var files = await FilesAsync();

        Assert.Equal(LeveeErrors.ProviderConsentSuperseded, files.Error?.Code);
        Assert.Single(_api.Sent);
        Assert.Equal(2, _recording.Hands - hands);
    }

    [Fact]
    public async Task A_refreshed_token_that_ended_as_its_ends_answer_came_back_isnt_sent()
    {
        _tokens.Issues("a-1", "r-1", expiresIn: 120).Issues("a-2", "r-2", expiresIn: 5);
        await ConsentAsync();
        _time.Advance(TimeSpan.FromMinutes(2));
        // After the store chose it, before the call has it.
        _recording.Ended = () => _time.Advance(TimeSpan.FromSeconds(10));

        var files = await FilesAsync();

        Assert.Equal(LeveeErrors.ProviderUnavailable, files.Error?.Code);
        Assert.Empty(_api.Sent);
    }

    [Fact]
    public async Task A_reconnect_between_a_401s_refresh_and_its_retrys_handoff_leaves_the_first_answer_standing()
    {
        _tokens.Issues("a-1", "r-1").Issues("a-2", "r-2").Issues("b-1", "rb-1");
        _api.Json(HttpStatusCode.Unauthorized, "{}");
        _api.Json(HttpStatusCode.OK, Files(1));
        await ConsentAsync();
        _recording.Ended = () =>
        {
            _recording.Ended = null;
            ConsentAsync("code-2").GetAwaiter().GetResult();
        };

        var files = await FilesAsync();

        Assert.Equal(LeveeErrors.ProviderCredentialRefused, files.Error?.Code);
        Assert.Equal("Bearer a-1", Assert.Single(_api.Sent).Authorization);
    }

    [Fact]
    public async Task A_refused_refresh_whose_end_the_store_never_answered_answers_unavailable()
    {
        _tokens.Issues("a-1", "r-1", expiresIn: 120).Refuses("invalid_grant");
        await ConsentAsync();
        _time.Advance(TimeSpan.FromMinutes(2));
        _recording.FailEnd = RecordingLedger.Fault.Unanswered;

        var files = await FilesAsync();

        Assert.Equal(LeveeErrors.ProviderUnavailable, files.Error?.Code);
        Assert.Empty(_api.Sent);
    }
}
