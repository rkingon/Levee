using Levee.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace Levee.Tests;

/// <summary>A record whose credentials a developer may lack: unset, they're no setting's requirement.</summary>
internal sealed record UnregisteredSettings(Uri AuthorizeUrl, Uri TokenUrl, string? ClientId, string? ClientSecret, Uri RedirectUrl);

/// <summary>
/// A provider of users' grants whose client's credentials are missing: in Development the Host starts and every consent is
/// refused, its addresses still held; anywhere else the start is refused.
/// </summary>
public sealed class ConsentMissingCredentialsTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeTimeProvider _time = new(DateTimeOffset.Parse("2026-12-07T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
    private readonly TokenWire _tokens = new();

    public void Dispose() => _tokens.Dispose();

    private ServiceProvider Compose(string environment, UnregisteredSettings? settings = null, Action<IServiceCollection>? more = null)
    {
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<TimeProvider>(_time);
        services.AddSingleton<IHostEnvironment>(new Environment(environment));
        services.AddSingleton(settings ?? new UnregisteredSettings(new Uri("https://auth.drive.test/oauth/authorize"), new Uri("https://auth.drive.test/oauth/token"),
            null, null, new Uri("https://app.test/drive/callback")));
        var ledger = new OAuthGrantsInMemory(_time);
        services.AddSingleton<IOAuthGrantLedger>(ledger);
        services.AddSingleton<IOAuthGrantSeal, PurposeSeal>();
        services.AddSingleton(s => new OAuthGrants(s.GetRequiredService<IOAuthGrantLedger>(), s.GetRequiredService<IOAuthGrantSeal>(), _time));
        services.AddKeyedSingleton<HttpMessageHandler>(GrantTransport.FakeKey("drive_authorization_code"), _tokens);
        services.AddLeveeProvider<DriveApi>(http => http.BaseAddress = new Uri("https://drive.test/"))
            .AddLeveeAuthorizationCode<UnregisteredSettings>(s => new AuthorizationCodeClient(s.AuthorizeUrl, s.TokenUrl, s.ClientId, s.ClientSecret, s.RedirectUrl));
        more?.Invoke(services);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task In_development_a_client_without_its_credentials_starts_and_every_consent_is_refused_with_why_spending_nothing()
    {
        await using var services = Compose(Environments.Development);

        var problems = await AuthorizationCodeAtStart.Instance.ProblemsAsync(services, Ct);
        var grants = services.GetRequiredKeyedService<ProviderGrants>(services.GetServices<AuthorizationCodeRegistration>().Single().ClientName);
        var begun = await new LedgerNode(new OAuthGrantsInMemory(_time), new PurposeSeal()).InAsync(new WorkScope("t1", ReadOnly: false), async unit =>
        {
            var call = OAuthGrantConformance.Call(new Member("ada", null), new WorkScope("t1", ReadOnly: false));
            call.Unit = unit.Unit;
            var grant = OAuthGrant.Read(Guid.CreateVersion7()).Bind(new SealedSlot("levee", "public", "drive_connections", "grant", Guid.CreateVersion7()), unit.Unit, typeof(DriveApi));
            using (AmbientOperation.Enter(new OperationContext(call.Principal,
                new OperationDescriptor<IOperation<Unit>, Unit>("drive.connect", "A begin.", "test", Effects.Write, Idempotency.None, platform: false, @internal: true,
                    metadata: [], errors: [], callerScoped: false, unscoped: false, resultNullable: false, ScopeLevel.Partition), call.Scope, call.Now) { Unit = unit.Unit }))
            {
                return await Record.ExceptionAsync(() => services.GetRequiredService<AuthorizationCode<DriveApi>>().BeginAsync(grant, Ct));
            }
        }, Ct);

        Assert.Empty(problems);
        Assert.Equal("/drive/callback", grants.Callback);
        Assert.Contains("drive's authorization-code client couldn't be made from its settings: its clientId is empty",
            Assert.IsType<InvalidOperationException>(begun).Message, StringComparison.Ordinal);
        Assert.Empty(_tokens.Sent);
    }

    [Fact]
    public async Task Outside_development_a_client_without_its_credentials_refuses_the_start()
    {
        await using var services = Compose(Environments.Production);

        var problems = await AuthorizationCodeAtStart.Instance.ProblemsAsync(services, Ct);

        Assert.Contains(problems, p => p.Contains("its clientId is empty", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("http://auth.drive.test/oauth/token", "https://auth.drive.test/oauth/authorize", "token endpoint is http://auth.drive.test/oauth/token")]
    [InlineData("https://auth.drive.test/oauth/token", "http://auth.drive.test/oauth/authorize", "authorization endpoint is")]
    public async Task In_development_a_client_without_its_credentials_still_has_its_addresses_held(string token, string authorize, string problem)
    {
        await using var services = Compose(Environments.Development,
            new UnregisteredSettings(new Uri(authorize), new Uri(token), null, null, new Uri("https://app.test/drive/callback")));

        var problems = await AuthorizationCodeAtStart.Instance.ProblemsAsync(services, Ct);

        Assert.Contains(problems, p => p.Contains(problem, StringComparison.Ordinal));
    }

    [Fact]
    public async Task In_development_a_client_without_its_credentials_still_has_its_callback_held_to_its_own_path()
    {
        await using var services = Compose(Environments.Development, more: s =>
        {
            s.AddKeyedSingleton<HttpMessageHandler>(GrantTransport.FakeKey("files_authorization_code"), _tokens);
            s.AddLeveeProvider<FilesApi>(http => http.BaseAddress = new Uri("https://files.test/"))
                .AddLeveeAuthorizationCode<UnregisteredSettings>(c => new AuthorizationCodeClient(c.AuthorizeUrl, c.TokenUrl, "files", "s3cret",
                    new Uri("https://app.test/drive/callback?provider=files")));
        });

        var problems = await AuthorizationCodeAtStart.Instance.ProblemsAsync(services, Ct);

        Assert.Contains(problems, p => p.Contains("name the same redirect URI path, /drive/callback", StringComparison.Ordinal));
    }

    [Fact]
    public async Task In_development_an_apps_own_refusal_named_for_a_credential_still_refuses_the_start()
    {
        await using var services = Compose(Environments.Development, more: s =>
        {
            s.AddKeyedSingleton<HttpMessageHandler>(GrantTransport.FakeKey("files_authorization_code"), _tokens);
            s.AddLeveeProvider<FilesApi>(http => http.BaseAddress = new Uri("https://files.test/"))
                .AddLeveeAuthorizationCode<UnregisteredSettings>(_ => throw new ArgumentException("The app's own word.", "clientId"));
        });

        var problems = await AuthorizationCodeAtStart.Instance.ProblemsAsync(services, Ct);

        Assert.Contains(problems, p => p.Contains("files's authorization-code client couldn't be made from its settings: its clientId is empty", StringComparison.Ordinal));
    }

    [Fact]
    public void A_missing_credential_is_refused_as_it_always_was_after_the_addresses_are_checked()
    {
        var token = new Uri("https://auth.drive.test/oauth/token");
        var back = new Uri("https://app.test/drive/callback");

        var unset = Assert.Throws<ArgumentNullException>(() => new AuthorizationCodeClient(token, null, "s3cret", back));
        var blank = Assert.Throws<ArgumentException>(() => new AuthorizationCodeClient(token, "app", " ", back));
        var relative = Assert.Throws<ArgumentException>(() => new AuthorizationCodeClient(token, null, null, new Uri("/drive/callback", UriKind.Relative)));
        Assert.Throws<ArgumentNullException>(() => new AuthorizationCodeClient(null!, token, null, null, back));

        Assert.Equal(("clientId", "clientSecret", "redirectUri"), (unset.ParamName, blank.ParamName, relative.ParamName));
        Assert.Equal(token, AuthorizationCodeClient.MissingOf(unset)?.TokenEndpoint);
        Assert.Equal(back, AuthorizationCodeClient.MissingOf(blank)?.RedirectUri);
        Assert.Null(AuthorizationCodeClient.MissingOf(relative));
        Assert.Null(AuthorizationCodeClient.MissingOf(new ArgumentException("The app's own word.", "clientId")));
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "Levee.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
