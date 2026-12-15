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
    private static ServiceProvider Composed(Action<IServiceCollection> before, Action<IServiceCollection>? after = null)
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
            new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = "Development" }, identity.SignIn, Handed);
        after?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private static GoogleOptions Google(IServiceProvider services) => services.GetRequiredService<IOptionsMonitor<GoogleOptions>>().Get(GoogleDefaults.AuthenticationScheme);

    [Fact]
    public void A_closed_options_factory_the_app_registered_first_still_builds_a_stood_in_schemes_options_and_they_reach_the_dev_provider()
    {
        var saw = new AppSaw();
        using var services = Composed(s => s.AddSingleton(saw).AddTransient<IOptionsFactory<GoogleOptions>, GoogleOptionsFactory>());

        var google = Google(services);

        Assert.True(saw.ClosedGoogle);
        Assert.True(DevSignIn.StoodIn(GoogleDefaults.AuthenticationScheme, google));
    }

    [Fact]
    public async Task A_closed_options_factory_registered_after_answers_for_the_scheme_unstood_and_the_start_check_refuses_it()
    {
        var saw = new AppSaw();
        using var services = Composed(s => s.AddSingleton(saw), s => s.AddTransient<IOptionsFactory<GoogleOptions>, GoogleOptionsFactory>());

        var problems = await DevSignInAtStart.Instance.ProblemsAsync(services, TestContext.Current.CancellationToken);

        Assert.False(DevSignIn.StoodIn(GoogleDefaults.AuthenticationScheme, Google(services)));
        Assert.Contains(problems, p => p.Contains("Levee's dev provider stands in for Google, and the GoogleOptions its handler is handed still reach its real provider", StringComparison.Ordinal));
    }

    [Fact]
    public void An_apps_own_authentication_service_is_decorated_as_it_was_registered_one_for_the_process_and_disposed_with_it()
    {
        var saw = new AppSaw();
        var services = Composed(s => s.AddSingleton(saw).AddSingleton<IAuthenticationService, AppAuthentication>());

        using (var one = services.CreateScope())
        using (var another = services.CreateScope())
        {
            Assert.IsType<DevChallenges>(one.ServiceProvider.GetRequiredService<IAuthenticationService>());
            Assert.Same(one.ServiceProvider.GetRequiredService<IAuthenticationService>(), another.ServiceProvider.GetRequiredService<IAuthenticationService>());
        }
        Assert.Equal((1, 0), (saw.Made, saw.Disposed));
        services.Dispose();

        Assert.Equal(1, saw.Disposed);
    }
}
