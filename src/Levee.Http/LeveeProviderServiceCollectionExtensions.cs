using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;

namespace Levee.Http;

public static class LeveeProviderServiceCollectionExtensions
{
    /// <summary>
    /// <typeparamref name="TClient"/>, a typed provider client, and the <see cref="ProviderClient{TClient}"/> it sends through,
    /// over a named client of <c>IHttpClientFactory</c>: set the vendor's base address in <paramref name="configure"/> (ending
    /// in <c>/</c>, so an action's path goes under it), and add its authentication to what this returns, as a
    /// <see cref="DelegatingHandler"/> (<c>.AddHttpMessageHandler&lt;T&gt;()</c>), which runs for every attempt. The
    /// factory's own request logs are off for it, since they'd write each address whole: its calls are logged by Levee, by
    /// their shape alone, never a body. Its <c>HttpClient.Timeout</c> is off, whatever is set here: a call's one deadline is
    /// <see cref="ProviderOptions.TotalTimeout"/>.
    /// </summary>
    public static IHttpClientBuilder AddLeveeProvider<TClient>(this IServiceCollection services, Action<HttpClient> configure,
        Action<ProviderOptions>? options = null)
        where TClient : class
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        var configured = new ProviderOptions();
        options?.Invoke(configured);
        var provider = ProviderRegistration.Of<TClient>(configured);
        if (services.Any(d => d.ImplementationInstance is ProviderRegistration { Client: var client } && client == typeof(TClient)))
        {
            throw new InvalidOperationException($"{typeof(TClient).Name} is registered as a typed provider client twice: register it once, in its adapter's registration.");
        }
        NamedOnce(services, provider.Name, typeof(TClient).Name);
        services.AddSingleton(provider);
        if (ProviderActions<TClient>.Billed() is { Count: > 0 } billed)
        {
            services.AddSingleton(new BilledActions(provider.Name, billed));
        }
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHttpMessageHandlerBuilderFilter, ProviderPipeline>());
        services.AddTransient(s =>
        {
            var http = s.GetRequiredService<IHttpClientFactory>().CreateClient(provider.ClientName);
            // The pipeline's total timeout is the call's one deadline; the client's own (100 seconds unless set) would cut a
            // longer one short, on a clock the pipeline doesn't keep.
            http.Timeout = Timeout.InfiniteTimeSpan;
            return new ProviderClient<TClient>(http, provider, s.GetRequiredService<ILoggerFactory>().CreateLogger("Levee.Http"), s.GetRequiredService<TimeProvider>(),
                s.GetService<IBilledSendLedger>(), s.GetServices<ProviderOAuth>().FirstOrDefault(o => o.ClientName == provider.ClientName));
        });
        services.TryAddTransient<TClient>();
        return services.AddHttpClient(provider.ClientName, configure).RemoveAllLoggers();
    }

    /// <summary>
    /// As <see cref="AddLeveeProvider{TClient}(IServiceCollection, Action{HttpClient}, Action{ProviderOptions}?)"/>, its base
    /// address read from the app's <typeparamref name="TSettings"/> record (<see cref="SettingsAttribute"/>) as the client is
    /// first made: <c>AddLeveeProvider&lt;AcmeApi, AcmeSettings&gt;(settings =&gt; settings.Url)</c>. The record is checked as the
    /// Host starts, with every other, so a missing address stops the start rather than the first call.
    /// </summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("ApiDesign", "RS0026", Justification = "Told apart by their type arguments, which every call names: no call binds to both.")]
    public static IHttpClientBuilder AddLeveeProvider<TClient, TSettings>(this IServiceCollection services, Func<TSettings, Uri> address,
        Action<ProviderOptions>? options = null)
        where TClient : class
        where TSettings : class
    {
        ArgumentNullException.ThrowIfNull(address);
        return services.AddLeveeProvider<TClient>(_ => { }, options)
            .ConfigureHttpClient((provider, http) => http.BaseAddress = address(provider.GetRequiredService<TSettings>()));
    }

    /// <summary>
    /// The provider's calls authenticated by OAuth 2.0: Levee exchanges each token at <see cref="ProviderOAuthOptions.TokenEndpoint"/>
    /// through a typed client of its own (its calls traced as <c>{provider}_oauth</c>), sends it as a bearer token on every
    /// attempt, keeps it until a skew before it expires, has it once per grant however many sends wait on it, and, when the
    /// vendor answers a send 401, has it again and sends once more: two sends, each recorded where the action is billed. For
    /// <see cref="OAuthGrant.RefreshToken"/>, each request names its connection (<c>ProviderCredential.OAuth</c>), whose grant is
    /// handed in through <see cref="ProviderGrants{TClient}"/> and kept in the <see cref="IProviderGrantStore"/>, where one node
    /// refreshes it at a time. Call it on what <c>AddLeveeProvider</c> returns, in place of an authentication handler.
    /// </summary>
    public static IHttpClientBuilder AddLeveeOAuth(this IHttpClientBuilder builder, Action<ProviderOAuthOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        var provider = builder.Services.Select(d => d.ImplementationInstance).OfType<ProviderRegistration>().FirstOrDefault(p => p.ClientName == builder.Name)
            ?? throw new InvalidOperationException(
                $"AddLeveeOAuth is called on what AddLeveeProvider<TClient> returns, and {builder.Name} isn't a typed provider client's: services.AddLeveeProvider<<YourApi>>(...).AddLeveeOAuth(...).");
        if (builder.Services.Any(d => d.ImplementationInstance is ProviderOAuthRegistration { ClientName: var named } && named == provider.ClientName))
        {
            throw new InvalidOperationException($"{provider.Name}'s OAuth is registered twice. Fix: call AddLeveeOAuth once, where its typed client is registered.");
        }
        var options = new ProviderOAuthOptions();
        configure(options);
        options.Checked(provider.Name);
        var endpoint = new ProviderRegistration(typeof(OAuthTokenEndpoint), $"{provider.Name}_oauth", $"{provider.ClientName}:oauth", provider.Options,
            OAuthTokenEndpoint.Wire());
        NamedOnce(builder.Services, endpoint.Name, $"{provider.Name}'s OAuth token endpoint");
        var origin = new Uri(options.TokenEndpoint!.GetLeftPart(UriPartial.Authority) + "/");
        builder.Services.AddSingleton(endpoint);
        builder.Services.AddSingleton(new ProviderOAuthRegistration(provider.ClientName));
        builder.Services.AddSingleton(s => new ProviderOAuth(provider, options, endpoint, s));
        builder.Services.AddTransient(typeof(ProviderGrants<>).MakeGenericType(provider.Client), s =>
            Activator.CreateInstance(typeof(ProviderGrants<>).MakeGenericType(provider.Client), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                null, [s.GetServices<ProviderOAuth>().First(o => o.ClientName == provider.ClientName)], null)!);
        if (options.Grant == OAuthGrant.RefreshToken)
        {
            builder.Services.AddSingleton(new ProviderGrantUse(provider.Name));
            StartChecks.Add(builder.Services, GrantStoreAtStart.Instance);
        }
        builder.Services.AddHttpClient(endpoint.ClientName, http => http.BaseAddress = origin).RemoveAllLoggers();
        return builder;
    }

    /// <summary>
    /// A provider's name is one registration's: its calls are logged, traced, recorded and authenticated by it, so two of one
    /// name would have a reader, a ledger or an OAuth token take one's for the other's.
    /// </summary>
    private static void NamedOnce(IServiceCollection services, string name, string registering)
    {
        if (services.Select(d => d.ImplementationInstance).OfType<ProviderRegistration>().FirstOrDefault(p => p.Name == name) is { } taken)
        {
            throw new InvalidOperationException(ProviderChecks.NamedTwice.Format(registering, name, taken.Client == typeof(OAuthTokenEndpoint) ? "an OAuth token endpoint" : taken.Client.Name));
        }
    }
}

/// <summary>That a provider authenticates by OAuth, by its registration's client: what refuses a second registration of it.</summary>
internal sealed record ProviderOAuthRegistration(string ClientName);
