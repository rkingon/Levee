using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Levee.Testing;

/// <summary>
/// What the app's owner grants (<see cref="LeveeOwnerPlan"/>), read from its registration over the settings the Host a pipeline
/// test runs reads: a <c>WebApplicationFactory&lt;TEntry&gt;</c>'s, which is the Host's own <c>WebApplication.CreateBuilder</c> in
/// Development (its appsettings, its user secrets, the environment's variables, <c>ASPNETCORE_</c>-prefixed ones among them). So
/// a drain the Host's settings select is the one the fixture's database grants: <see cref="LeveePostgresOptions.Plan"/>.
/// </summary>
public static class LeveeHostPlan
{
    /// <summary>
    /// The plan <paramref name="register"/>, the app's Composition registration, declares over the settings
    /// <typeparamref name="TEntry"/>'s Host reads in a pipeline test (<c>(services, configuration, environment) =&gt;
    /// services.Add&lt;YourApp&gt;(configuration, environment)</c>).
    /// </summary>
    public static LeveeOwnerPlan Of<TEntry>(Action<IServiceCollection, IConfiguration, IHostEnvironment> register)
    {
        ArgumentNullException.ThrowIfNull(register);
        var host = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development,
            ApplicationName = typeof(TEntry).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory,
        });
        // The settings' file watchers are the builder's: nothing here outlives the plan read from them.
        using var configuration = host.Configuration;
        var services = new ServiceCollection();
        register(services, configuration, host.Environment);
        return LeveeOwnerPlan.Of(services);
    }
}
