using System.Security.Claims;
using System.Text.Encodings.Web;
using Levee.EntityFrameworkCore;
using Levee.Fixtures.Tally;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

[assembly: Levee.LeveeModuleHost("tally")]

namespace Levee;

/// <summary>
/// The tally's Host side: a scheme that signs in whoever a request names, a header on every response, a store of its own
/// read as a role of its own, and the endpoints that greet the caller and read every partition's tally.
/// </summary>
public static class TallyHostExtensions
{
    public const string Scheme = "tally";

    public const string Header = "X-Levee-Tally";

    /// <summary>Activates the tally's Host side, its store reached through <paramref name="store"/>'s data source, as a role of its own.</summary>
    public static IServiceCollection AddLeveeTally(this IServiceCollection services, Func<IServiceProvider, NpgsqlDataSource> store)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(store);
        services.AddSingleton<TallyHostActivated>();
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TallySignIn>(Scheme, null);
        services.AddTransient<IStartupFilter, TallyHeader>();
        // One data source for the Host's life, disposed with it, however often the context's options are made.
        services.AddKeyedSingleton(Scheme, (sp, _) => store(sp));
        services.AddLeveeSeparateContext<TallyStore>((sp, o) => o.UseNpgsql(sp.GetRequiredKeyedService<NpgsqlDataSource>(Scheme)));
        return services;
    }

    /// <summary>The tally's endpoints, each request's caller as the Host makes every request's.</summary>
    public static IEndpointRouteBuilder MapLeveeTally(this IEndpointRouteBuilder endpoints, Func<HttpContext, Principal?> caller)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(caller);
        if (endpoints.ServiceProvider.GetService<TallyHostActivated>() is null)
        {
            throw new InvalidOperationException("MapLeveeTally maps what AddLeveeTally didn't activate. Fix: builder.Services.AddLeveeTally(<YourStore>) where the Host registers its services.");
        }
        endpoints.MapGet("/tally/greet", (HttpContext http, TallyGreeting greeting) =>
            caller(http) is { } principal ? Results.Text(greeting.Greet(principal.Subject)) : Results.Unauthorized());
        endpoints.MapGet("/tally/drained", async (HttpContext http, TallyStore store, CancellationToken ct) =>
            caller(http) is null ? Results.Unauthorized() : Results.Text((await store.DrainedAsync(ct)).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return endpoints;
    }
}

internal sealed class TallyHostActivated;

/// <summary>Signs in whoever the request's <c>X-Tally-User</c> names: the scheme the tally's Host side brings.</summary>
internal sealed class TallySignIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
        Task.FromResult(Request.Headers["X-Tally-User"].ToString() is { Length: > 0 } user
            ? AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, user)], Scheme.Name)), Scheme.Name))
            : AuthenticateResult.NoResult());
}

/// <summary>Marks every response the Host gives, ahead of the app's own middleware.</summary>
internal sealed class TallyHeader : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((http, after) =>
        {
            http.Response.Headers[TallyHostExtensions.Header] = "on";
            return after(http);
        });
        next(app);
    };
}

/// <summary>The tally's own store, read as a role of its own: every partition's tally, through the function granted to it.</summary>
[SeparateContext("Levee.Fixtures.Tally.Host")]
internal sealed class TallyStore(DbContextOptions<TallyStore> options) : DbContext(options)
{
    public async Task<long> DrainedAsync(CancellationToken ct) =>
        await Database.SqlQuery<long>($"select levee_tally_drained() as \"Value\"").SingleAsync(ct);
}
