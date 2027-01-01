using Levee.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Levee.IntegrationTests;

/// <summary>
/// What dev's sign-in composes over the app's own registrations, in the container alone: each kept as the app registered
/// it, and a stood-in scheme's options reaching the dev provider whichever factory answers for them. No database is reached.
/// </summary>
public sealed class DevSignInCompositionTests
{
    private static string? Handed(string name) => name switch
    {
        "LEVEE_DEV_COLLECTOR" => "http://127.0.0.1:9/",
        "LEVEE_DEV_TOKEN" => "run-token",
        _ => null,
    };

    /// <summary>Composed as AddLeveeIdentity composes dev: <paramref name="before"/>, the authentication, dev's sign-in, then <paramref name="after"/>.</summary>
    private static ServiceProvider Composed(Action<IServiceCollection> before, Action<IServiceCollection>? after = null, string environment = "Development")
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        var identity = new LeveeIdentityOptions();
        identity.SignIn.ExternalLogins();
        services.AddSingleton(identity);
        before(services);
        services.AddAuthentication().AddGoogle(google => (google.ClientId, google.ClientSecret) = ("app-client", "app-secret"));
        DevSignInComposition.Add(services, new ConfigurationBuilder().Build(),
            new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = environment }, identity.SignIn, Handed);
        after?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private static GoogleOptions Google(IServiceProvider services) => services.GetRequiredService<IOptionsMonitor<GoogleOptions>>().Get(GoogleDefaults.AuthenticationScheme);

    private static bool StoodIn(IServiceProvider services, string scheme, RemoteAuthenticationOptions options) =>
        services.GetRequiredService<DevSignIn>().StoodIn(scheme, options);

    private static Task<IReadOnlyList<string>> StartAsync(IServiceProvider services) =>
        DevSignInAtStart.Instance.ProblemsAsync(services, TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_closed_options_factory_of_the_apps_registered_before_or_after_builds_a_stood_in_schemes_options_that_reach_the_dev_provider(bool first)
    {
        var saw = new AppSaw();
        void Factory(IServiceCollection s) => s.AddTransient<IOptionsFactory<GoogleOptions>, GoogleOptionsFactory>();
        using var services = Composed(s =>
        {
            s.AddSingleton(saw);
            if (first)
            {
                Factory(s);
            }
        }, first ? null : Factory);

        var google = Google(services);

        Assert.True(saw.ClosedGoogle);
        Assert.True(StoodIn(services, GoogleDefaults.AuthenticationScheme, google));
        Assert.Empty(await StartAsync(services));
    }

    [Fact]
    public async Task An_options_factory_instance_the_app_made_is_kept_as_it_is_and_one_that_skips_the_post_configuration_refuses_the_start()
    {
        var made = new OptionsFactory<GoogleOptions>([], [], []);
        using var services = Composed(_ => { }, s => s.AddSingleton<IOptionsFactory<GoogleOptions>>(made));

        var problems = await StartAsync(services);

        Assert.Same(made, services.GetRequiredService<IOptionsFactory<GoogleOptions>>());
        Assert.Contains(problems, p => p.Contains("Levee's dev provider stands in for Google, and the GoogleOptions its handler is handed don't reach it alone", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_monitor_of_the_apps_that_implements_its_interface_explicitly_is_read_through_it()
    {
        using var services = Composed(_ => { }, s => s.AddSingleton<IOptionsMonitor<GoogleOptions>, ExplicitGoogleMonitor>());

        Assert.Empty(await StartAsync(services));
    }

    [Fact]
    public async Task An_openid_connect_scheme_whose_discovery_the_app_replaces_after_sign_in_refuses_the_start()
    {
        using var services = Composed(_ => { }, s =>
        {
            s.AddAuthentication().AddOpenIdConnect("Acme", "Acme", o => (o.Authority, o.ClientId) = ("https://login.acme.test", "acme-client"));
            s.PostConfigure<Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions>("Acme", o =>
                o.ConfigurationManager = new Microsoft.IdentityModel.Protocols.ConfigurationManager<Microsoft.IdentityModel.Protocols.OpenIdConnect.OpenIdConnectConfiguration>(
                    "https://login.acme.test/.well-known/openid-configuration", new Microsoft.IdentityModel.Protocols.OpenIdConnect.OpenIdConnectConfigurationRetriever()));
        });

        var problems = await StartAsync(services);

        Assert.Contains(problems, p => p.Contains("stands in for Acme, and the OpenIdConnectOptions its handler is handed don't reach it alone", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, p => p.Contains("stands in for Google", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_schemes_options_built_again_for_a_request_leave_the_monitors_held_stood_in()
    {
        using var services = Composed(_ => { });
        var held = Google(services);

        using (var request = services.CreateScope())
        {
            var snapshot = request.ServiceProvider.GetRequiredService<IOptionsSnapshot<GoogleOptions>>().Get(GoogleDefaults.AuthenticationScheme);
            Assert.NotSame(held, snapshot);
            Assert.True(StoodIn(services, GoogleDefaults.AuthenticationScheme, snapshot));
        }

        Assert.True(StoodIn(services, GoogleDefaults.AuthenticationScheme, held));
        Assert.Empty(await StartAsync(services));
    }

    [Fact]
    public async Task A_callback_the_app_moves_after_sign_in_is_the_one_the_picker_holds_a_challenge_to()
    {
        using var services = Composed(_ => { }, s => s.PostConfigure<GoogleOptions>(GoogleDefaults.AuthenticationScheme, o => o.CallbackPath = "/signin-elsewhere"));

        Assert.Empty(await StartAsync(services));
        Assert.Equal(new DevExpected("app-client", "/signin-elsewhere", DevSignIn.Marker(GoogleDefaults.AuthenticationScheme, "")),
            services.GetRequiredService<DevSignIn>().Expected(GoogleDefaults.AuthenticationScheme));
    }

    [Fact]
    public async Task An_openid_connect_flow_the_app_changes_after_sign_in_refuses_the_start()
    {
        using var services = Composed(_ => { }, s =>
        {
            s.AddAuthentication().AddOpenIdConnect("Acme", "Acme", o => (o.Authority, o.ClientId) = ("https://login.acme.test", "acme-client"));
            s.PostConfigure<Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions>("Acme", o => o.ResponseMode = "form_post");
        });

        var problems = await StartAsync(services);

        Assert.Contains(problems, p => p.Contains("stands in for Acme, and the OpenIdConnectOptions its handler is handed don't reach it alone", StringComparison.Ordinal));
        Assert.Null(services.GetRequiredService<DevSignIn>().Expected("Acme"));
    }

    [Theory]
    [InlineData("client", "the tokens it issues to their client (second) fail their audience check (IDX10214")]
    [InlineData("form post", "they send the authorization request by FormPost, where it's asked by a redirect (RedirectGet)")]
    [InlineData("pushed", "they require pushed authorization, which it doesn't offer")]
    [InlineData("validator", "the tokens it issues to their client (acme-client) fail their audience check (IDX10231")]
    public async Task An_openid_connect_scheme_the_app_changes_after_sign_in_so_the_provider_cant_answer_it_refuses_the_start(string change, string unlike)
    {
        using var services = Composed(_ => { }, s =>
        {
            s.AddAuthentication().AddOpenIdConnect("Acme", "Acme", o => (o.Authority, o.ClientId) = ("https://login.acme.test", "acme-client"));
            s.PostConfigure<Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions>("Acme", o =>
            {
                switch (change)
                {
                    case "client":
                        o.ClientId = "second";
                        break;
                    case "form post":
                        o.AuthenticationMethod = Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectRedirectBehavior.FormPost;
                        break;
                    case "validator":
                        o.TokenValidationParameters.AudienceValidator = (_, token, _) => token is Microsoft.IdentityModel.JsonWebTokens.JsonWebToken { Subject: "ada" };
                        break;
                    default:
                        o.PushedAuthorizationBehavior = Microsoft.AspNetCore.Authentication.OpenIdConnect.PushedAuthorizationBehavior.Require;
                        break;
                }
            });
        });

        var problem = Assert.Single(await StartAsync(services));

        Assert.Contains($"stands in for Acme, and the OpenIdConnectOptions its handler is handed don't reach it alone, as it answers: {unlike}", problem, StringComparison.Ordinal);
        Assert.Contains("Fix: ", problem, StringComparison.Ordinal);
        Assert.Null(services.GetRequiredService<DevSignIn>().Expected("Acme"));
    }

    [Theory]
    [InlineData("trailing slash")]
    [InlineData("validator")]
    [InlineData("validator reading the token")]
    [InlineData("validator reading the token, by the security token validator")]
    // Each takes the check without a token and judges a real one by who signs in, which the issued one can't say.
    [InlineData("validator reading a claim of the person's")]
    [InlineData("validator taking no token alone")]
    public async Task An_openid_connect_audience_the_handlers_own_check_takes_starts(string audience)
    {
        using var services = Composed(_ => { }, s =>
        {
            s.AddAuthentication().AddOpenIdConnect("Acme", "Acme", o => (o.Authority, o.ClientId) = ("https://login.acme.test", "acme-client"));
            s.PostConfigure<Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions>("Acme", o =>
            {
                if (audience == "trailing slash")
                {
                    o.TokenValidationParameters.ValidAudience = "acme-client/";
                }
                else if (audience == "validator")
                {
                    (o.ClientId, o.TokenValidationParameters.ValidAudience) = ("second", "first");
                    o.TokenValidationParameters.AudienceValidator = (_, _, _) => true;
                }
                else if (audience == "validator reading a claim of the person's")
                {
                    o.TokenValidationParameters.AudienceValidator = (_, token, _) =>
                        token is null || ((Microsoft.IdentityModel.JsonWebTokens.JsonWebToken)token).Claims.Single(c => c.Type == "tenant").Value == "acme";
                }
                else if (audience == "validator taking no token alone")
                {
                    o.TokenValidationParameters.AudienceValidator = (_, token, _) => token is null;
                }
                else
                {
                    // As the provider issues it to the client: its issuer the app's authority, its audience the client.
                    o.UseSecurityTokenValidator = audience.Contains("security token validator", StringComparison.Ordinal);
                    o.TokenValidationParameters.AudienceValidator = (audiences, token, _) => token switch
                    {
                        Microsoft.IdentityModel.JsonWebTokens.JsonWebToken jwt => !o.UseSecurityTokenValidator && jwt.Issuer == "https://login.acme.test"
                            && jwt.Audiences.SequenceEqual(["acme-client"]) && audiences.SequenceEqual(["acme-client"]),
                        System.IdentityModel.Tokens.Jwt.JwtSecurityToken jwt => o.UseSecurityTokenValidator && jwt.Issuer == "https://login.acme.test"
                            && jwt.Audiences.SequenceEqual(["acme-client"]),
                        _ => false,
                    };
                }
            });
        });

        Assert.Empty(await StartAsync(services));
    }

    [Fact]
    public async Task An_audience_validator_that_changes_what_its_handed_changes_nothing_of_the_schemes()
    {
        using var services = Composed(_ => { }, s =>
        {
            s.AddAuthentication().AddOpenIdConnect("Acme", "Acme", o => (o.Authority, o.ClientId) = ("https://login.acme.test", "acme-client"));
            s.PostConfigure<Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions>("Acme", o =>
                o.TokenValidationParameters.AudienceValidator = (_, _, parameters) =>
                {
                    parameters.ValidAudience = "changed";
                    return true;
                });
        });

        Assert.Empty(await StartAsync(services));
        Assert.Equal("acme-client", services.GetRequiredService<IOptionsMonitor<Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions>>()
            .Get("Acme").TokenValidationParameters.ValidAudience);
    }

    [Fact]
    public void A_staging_Host_handed_the_collector_composes_no_dev_provider()
    {
        using var services = Composed(_ => { }, environment: "Staging");

        Assert.Null(services.GetService<DevSignIn>());
        Assert.Null(services.GetService<DevSink>());
    }

    [Fact]
    public void One_registration_of_the_authentication_service_in_the_collection_twice_is_decorated_where_it_answers()
    {
        var once = ServiceDescriptor.Scoped<IAuthenticationService, AuthenticationService>();
        using var services = Composed(s =>
        {
            s.Add(once);
            s.Add(once);
        });
        using var request = services.CreateScope();

        Assert.IsType<DevChallenges>(request.ServiceProvider.GetRequiredService<IAuthenticationService>());
    }

    [Fact]
    public void An_apps_own_authentication_service_is_decorated_as_it_was_registered_one_for_the_process_disposed_with_it_and_none_beside_it_dropped()
    {
        var saw = new AppSaw();
        var services = Composed(s => s.AddSingleton(saw).AddScoped<IAuthenticationService, AuthenticationService>().AddSingleton<IAuthenticationService, AppAuthentication>());

        using (var one = services.CreateScope())
        using (var another = services.CreateScope())
        {
            Assert.IsType<DevChallenges>(one.ServiceProvider.GetRequiredService<IAuthenticationService>());
            Assert.Same(one.ServiceProvider.GetRequiredService<IAuthenticationService>(), another.ServiceProvider.GetRequiredService<IAuthenticationService>());
            Assert.Equal([typeof(AuthenticationService), typeof(DevChallenges)], one.ServiceProvider.GetServices<IAuthenticationService>().Select(a => a.GetType()));
        }
        Assert.Equal((1, 0), (saw.Made, saw.Disposed));
        services.Dispose();

        Assert.Equal(1, saw.Disposed);
    }
}

/// <summary>An app's own monitor for Google's options, its interface implemented explicitly: built by the container's factory, each name once.</summary>
internal sealed class ExplicitGoogleMonitor(IOptionsFactory<GoogleOptions> factory) : IOptionsMonitor<GoogleOptions>
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, GoogleOptions> _built = new(StringComparer.Ordinal);

    GoogleOptions IOptionsMonitor<GoogleOptions>.CurrentValue => ((IOptionsMonitor<GoogleOptions>)this).Get(Options.DefaultName);

    GoogleOptions IOptionsMonitor<GoogleOptions>.Get(string? name) => _built.GetOrAdd(name ?? Options.DefaultName, factory.Create);

    IDisposable? IOptionsMonitor<GoogleOptions>.OnChange(Action<GoogleOptions, string?> listener) => null;
}
