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
        return Register<TClient>(services, ProviderRegistration.Of<TClient>(configured), configure);
    }

    /// <summary>
    /// <typeparamref name="TClient"/>, a typed provider client whose every send goes to a tenant's endpoint, the
    /// <see cref="TenantEndpoint"/> on the connection its operation loaded (<c>ProviderRequest.Post(connection.Endpoint,
    /// body)</c>), never to an address of its registration's. Each connection is made to an address its host resolves to as
    /// it's made, none private (loopback, private, link-local, CGNAT, the cloud's metadata, multicast, reserved, IPv6 forms of
    /// IPv4); no redirect is followed, no proxy connects for it, and nothing of the platform's goes with it (no handler of the
    /// app's, no cookie, no client certificate): a send is authenticated by a credential sealed on the endpoint's own row, or
    /// signed by one (<see cref="ProviderCredential.Signed{TCredential}"/>). <paramref name="localhost"/> lets an endpoint
    /// resolve to loopback, in Development alone: the Host doesn't start with it anywhere else. A billed action's record
    /// names the endpoint's origin (<see cref="BilledSend.Origin"/>), so each tenant's endpoint reconciles apart.
    /// </summary>
    public static IHttpClientBuilder AddLeveeEndpointProvider<TClient>(this IServiceCollection services, Action<ProviderOptions>? options = null, bool localhost = false)
        where TClient : class
    {
        ArgumentNullException.ThrowIfNull(services);
        var configured = new ProviderOptions();
        options?.Invoke(configured);
        var provider = ProviderRegistration.Of<TClient>(configured) with { Endpoint = true, Localhost = localhost };
        services.TryAddSingleton<IEndpointResolver, DnsEndpointResolver>();
        services.TryAddSingleton<EndpointGuard>();
        StartChecks.Add(services, EndpointsAtStart.Instance);
        return Register<TClient>(services, provider, _ => { })
            .ConfigurePrimaryHttpMessageHandler(s => EndpointTransport.Make(s, provider));
    }

    private static IHttpClientBuilder Register<TClient>(IServiceCollection services, ProviderRegistration provider, Action<HttpClient> configure)
        where TClient : class
    {
        if (services.Any(d => d.ImplementationInstance is ProviderRegistration { Client: var client } && client == typeof(TClient)))
        {
            throw new InvalidOperationException($"{typeof(TClient).Name} is registered as a typed provider client twice: register it once, in its adapter's registration.");
        }
        NamedOnce(services, provider.Name, typeof(TClient).Name);
        provider.Address = provider.Endpoint ? null : _ =>
        {
            using var made = new HttpClient();
            configure(made);
            return made.BaseAddress;
        };
        services.AddSingleton(provider);
        if (ProviderActions<TClient>.Billed() is { Count: > 0 } billed)
        {
            services.AddSingleton(new BilledActions(provider.Name, billed));
        }
        if (ProviderActions<TClient>.Once() is { Count: > 0 } once)
        {
            services.AddSingleton(new OnceActions(provider.Name, once));
        }
        if (!provider.Options.UnscopedKeys && ProviderActions<TClient>.Keyed() is { Count: > 0 } keyed)
        {
            services.AddSingleton(new KeyedActions(provider.Name, keyed));
        }
        // Here, not only with a capture, so a delivery declared and never mapped is refused under dev rather than sent.
        if (DeliveredActions.Of<TClient>() is { ByAction.Count: > 0 } delivered)
        {
            services.AddSingleton(delivered);
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IProviderDevWire, DevDeliveries>());
        }
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ProviderDev>();
        StartChecks.Add(services, ProviderDevAtStart.Instance);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHttpMessageHandlerBuilderFilter, ProviderPipeline>());
        services.AddTransient(s =>
        {
            var http = s.GetRequiredService<IHttpClientFactory>().CreateClient(provider.ClientName);
            // The pipeline's total timeout is the call's one deadline; the client's own (100 seconds unless set) would cut a
            // longer one short, on a clock the pipeline doesn't keep.
            http.Timeout = Timeout.InfiniteTimeSpan;
            var tokens = s.GetKeyedService<ProviderClientCredentials>(provider.ClientName);
            return new ProviderClient<TClient>(http, provider, s.GetRequiredService<ILoggerFactory>().CreateLogger("Levee.Http"), s.GetRequiredService<TimeProvider>(),
                s.GetService<IBilledSendLedger>(), tokens, s.GetService<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(),
                s.GetKeyedService<ConnectionClients>(provider.ClientName), () => provider.Address?.Invoke(s), s.GetService<CredentialOpeningsTold>(),
                ObservedEvents.In(s), once: s.GetService<IOnceLedger>(), reach: s.GetService<IJobReach>(),
                grants: s.GetKeyedService<ProviderGrants>(provider.ClientName), keyring: s.GetService<IVendorKeyring>(),
                dev: s.GetRequiredService<ProviderDev>());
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
        var builder = services.AddLeveeProvider<TClient>(_ => { }, options)
            .ConfigureHttpClient((provider, http) => http.BaseAddress = address(provider.GetRequiredService<TSettings>()));
        services.Select(d => d.ImplementationInstance).OfType<ProviderRegistration>().Single(p => p.Client == typeof(TClient)).Address =
            s => address(s.GetRequiredService<TSettings>());
        return builder;
    }

    /// <summary>
    /// The provider's calls authenticated by OAuth 2.0 client credentials (RFC 6749 §4.4), the client read from the app's
    /// <typeparamref name="TSettings"/> record (<see cref="SettingsAttribute"/>):
    /// <c>AddLeveeClientCredentials&lt;AcmeSettings&gt;(settings =&gt; new ClientCredentials(settings.TokenUrl, settings.ClientId,
    /// settings.ClientSecret))</c>, the secret marked <c>[property: Secret]</c> there. Levee exchanges the token at the
    /// client's token endpoint through a typed client of its own (its calls traced as <c>{provider}_client_credentials</c>),
    /// sends it as a bearer token on every attempt, has it again a skew before it expires, once however many sends wait on
    /// it, and, when the vendor answers a send 401, has it again and sends once more: two sends, each recorded where the
    /// action is billed. No refresh token and no authorization code: the client's own grant alone. Call it on what
    /// <c>AddLeveeProvider</c> returns, in place of an authentication handler; the client is read, and its endpoint held to
    /// https, as the Host starts.
    /// </summary>
    public static IHttpClientBuilder AddLeveeClientCredentials<TSettings>(this IHttpClientBuilder builder, Func<TSettings, ClientCredentials> client,
        Action<ClientCredentialsOptions>? configure = null)
        where TSettings : class
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(client);
        var provider = builder.Services.Select(d => d.ImplementationInstance).OfType<ProviderRegistration>().FirstOrDefault(p => p.ClientName == builder.Name)
            ?? throw new InvalidOperationException(
                $"AddLeveeClientCredentials is called on {builder.Name}, which isn't a typed provider client's. Fix: call it on what AddLeveeProvider returns, services.AddLeveeProvider<<YourApi>, <YourSettings>>(...).AddLeveeClientCredentials<<YourSettings>>(...).");
        if (builder.Services.Any(d => d.ImplementationInstance is ClientCredentialsRegistration { ClientName: var named } && named == provider.ClientName))
        {
            throw new InvalidOperationException($"{provider.Name}'s client credentials are registered twice. Fix: call AddLeveeClientCredentials once, where its typed client is registered.");
        }
        Unconnected(builder.Services, provider);
        var options = new ClientCredentialsOptions();
        configure?.Invoke(options);
        options.Checked(provider.Name);
        var endpoint = new ProviderRegistration(typeof(ClientCredentialsEndpoint), $"{provider.Name}_client_credentials", $"{provider.ClientName}:client_credentials",
            provider.Options, ClientCredentialsEndpoint.Wire()) { Owner = provider.Name };
        NamedOnce(builder.Services, endpoint.Name, $"{provider.Name}'s token endpoint");
        ClientCredentials Client(IServiceProvider services) => client(services.GetRequiredService<TSettings>());
        builder.Services.AddSingleton(endpoint);
        builder.Services.AddSingleton(new ClientCredentialsRegistration(provider.ClientName, provider.Name));
        builder.Services.AddKeyedSingleton(provider.ClientName, (s, _) => new ProviderClientCredentials(provider, options, endpoint, Client(s), s));
        StartChecks.Add(builder.Services, ClientCredentialsAtStart.Instance);
        builder.Services.AddHttpClient(endpoint.ClientName)
            .ConfigureHttpClient((services, http) => http.BaseAddress = ProviderClientCredentials.OriginOf(Client(services).TokenEndpoint))
            .RemoveAllLoggers();
        return builder;
    }

    /// <summary>
    /// The provider's calls authenticated by OAuth 2.0 client credentials (RFC 6749 §4.4) where each connection is a client
    /// of its own (a tenant's own client at the vendor), kept sealed on the app's connection as a <typeparamref name="TCredential"/>:
    /// the token endpoint is the deployment's, read from the app's <typeparamref name="TSettings"/> record, and which of the
    /// credential's members are the client's id and secret is declared here, once,
    /// <c>AddLeveeConnectionClientCredentials&lt;AcmeSettings, AcmeClient&gt;(s =&gt; s.TokenUrl, c =&gt; c.ClientId, c =&gt; c.Secret)</c>.
    /// An action sends <c>WithCredential(ProviderCredential.ClientCredentials(connection.Client))</c>; Levee exchanges the
    /// connection's client for a token, keeps the token per connection (never its secret), has it again as the provider-wide
    /// client's is, and when the vendor answers 401, once more: two sends, each recorded as the connection where the action is
    /// billed. Call it on what <c>AddLeveeProvider</c> returns, in place of an authentication handler and of
    /// <c>AddLeveeClientCredentials</c>.
    /// </summary>
    public static IHttpClientBuilder AddLeveeConnectionClientCredentials<TSettings, TCredential>(this IHttpClientBuilder builder, Func<TSettings, Uri> tokenEndpoint,
        System.Linq.Expressions.Expression<Func<TCredential, string?>> clientId, System.Linq.Expressions.Expression<Func<TCredential, string?>> secret,
        Action<ClientCredentialsOptions>? configure = null)
        where TSettings : class
        where TCredential : class
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(tokenEndpoint);
        var provider = builder.Services.Select(d => d.ImplementationInstance).OfType<ProviderRegistration>().FirstOrDefault(p => p.ClientName == builder.Name)
            ?? throw new InvalidOperationException(
                $"AddLeveeConnectionClientCredentials is called on {builder.Name}, which isn't a typed provider client's. Fix: call it on what AddLeveeProvider returns, services.AddLeveeProvider<<YourApi>, <YourSettings>>(...).AddLeveeConnectionClientCredentials<<YourSettings>, <YourClient>>(...).");
        if (builder.Services.Any(d => d.ImplementationInstance is ClientCredentialsRegistration { ClientName: var named } && named == provider.ClientName))
        {
            throw new InvalidOperationException(ProviderChecks.ClientsOfBothKinds.Format(provider.Name));
        }
        Unconnected(builder.Services, provider);
        var (id, key) = (ProviderCredential.Member(clientId), ProviderCredential.Member(secret));
        var options = new ClientCredentialsOptions();
        configure?.Invoke(options);
        options.Checked(provider.Name);
        var endpoint = new ProviderRegistration(typeof(ClientCredentialsEndpoint), $"{provider.Name}_client_credentials", $"{provider.ClientName}:client_credentials",
            provider.Options, ClientCredentialsEndpoint.Wire()) { Owner = provider.Name };
        NamedOnce(builder.Services, endpoint.Name, $"{provider.Name}'s token endpoint");
        Uri Endpoint(IServiceProvider services) => tokenEndpoint(services.GetRequiredService<TSettings>());
        builder.Services.AddSingleton(endpoint);
        builder.Services.AddSingleton(new ConnectionClientsRegistration(provider.ClientName, provider.Name));
        builder.Services.AddKeyedSingleton(provider.ClientName, (s, _) => new ConnectionClients(provider, options, endpoint, Endpoint(s), typeof(TCredential), id, key, s));
        StartChecks.Add(builder.Services, ClientCredentialsAtStart.Instance);
        builder.Services.AddHttpClient(endpoint.ClientName)
            .ConfigureHttpClient((services, http) => http.BaseAddress = ProviderClientCredentials.OriginOf(Endpoint(services)))
            .RemoveAllLoggers();
        return builder;
    }

    /// <summary>
    /// The provider's calls authenticated by each connection's OAuth grant, a user's consent (OAuth 2.0's authorization-code
    /// grant, RFC 6749 §4.1, and its refresh tokens, §6), the app's client at the vendor read from its <typeparamref name="TSettings"/>
    /// record: <c>AddLeveeAuthorizationCode&lt;AcmeSettings&gt;(s =&gt; new AuthorizationCodeClient(s.TokenUrl, s.ClientId,
    /// s.ClientSecret, s.RedirectUrl))</c>. The adapter takes <see cref="AuthorizationCode{TClient}"/> to consent and
    /// disconnect, and sends <c>WithCredential(ProviderCredential.Granted(connection.Grant))</c>; Levee keeps each grant
    /// sealed in its own store (<c>AddLeveePostgres</c>'s), refreshes it on whichever node needs it, one exchange at a time
    /// across nodes, and never sends a refresh token or code twice. Call it on what <c>AddLeveeProvider</c> returns, in place of
    /// an authentication handler.
    /// </summary>
    public static IHttpClientBuilder AddLeveeAuthorizationCode<TSettings>(this IHttpClientBuilder builder, Func<TSettings, AuthorizationCodeClient> client,
        Action<AuthorizationCodeOptions>? configure = null)
        where TSettings : class
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(client);
        var provider = builder.Services.Select(d => d.ImplementationInstance).OfType<ProviderRegistration>().FirstOrDefault(p => p.ClientName == builder.Name)
            ?? throw new InvalidOperationException(
                $"AddLeveeAuthorizationCode is called on {builder.Name}, which isn't a typed provider client's. Fix: call it on what AddLeveeProvider returns, services.AddLeveeProvider<<YourApi>, <YourSettings>>(...).AddLeveeAuthorizationCode<<YourSettings>>(...).");
        if (builder.Services.Any(d => d.ImplementationInstance is AuthorizationCodeRegistration { ClientName: var named } && named == provider.ClientName))
        {
            throw new InvalidOperationException($"{provider.Name}'s authorization code is registered twice. Fix: call AddLeveeAuthorizationCode once, where its typed client is registered.");
        }
        if (provider.Endpoint)
        {
            throw new InvalidOperationException(ProviderChecks.EndpointTokened.Format(provider.Client.Name));
        }
        if (builder.Services.Any(d => d.ImplementationInstance is ClientCredentialsRegistration { ClientName: var named } && named == provider.ClientName)
            || builder.Services.Any(d => d.ImplementationInstance is ConnectionClientsRegistration { ClientName: var connected } && connected == provider.ClientName))
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.GrantsBeside.Format(provider.Name));
        }
        var options = new AuthorizationCodeOptions();
        configure?.Invoke(options);
        options.Checked(provider.Name);
        var endpoint = new ProviderRegistration(typeof(AuthorizationCodeEndpoint), $"{provider.Name}_authorization_code", $"{provider.ClientName}:authorization_code",
            provider.Options, ClientCredentialsEndpoint.Wire()) { Grant = true };
        NamedOnce(builder.Services, endpoint.Name, $"{provider.Name}'s token endpoint");
        builder.Services.AddSingleton(endpoint);
        builder.Services.AddSingleton(new AuthorizationCodeRegistration(provider.ClientName, provider.Name));
        builder.Services.AddSingleton(new OAuthGrantUse(provider.Name));
        builder.Services.AddKeyedSingleton(provider.ClientName, (s, _) => new ProviderGrants(provider, options, endpoint, services => client(services.GetRequiredService<TSettings>()), s));
        builder.Services.TryAdd(ServiceDescriptor.Transient(typeof(AuthorizationCode<>).MakeGenericType(provider.Client), s => Activator.CreateInstance(
            typeof(AuthorizationCode<>).MakeGenericType(provider.Client), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null,
            [s.GetRequiredKeyedService<ProviderGrants>(provider.ClientName)], null)!));
        StartChecks.Add(builder.Services, AuthorizationCodeAtStart.Instance);
        StartChecks.Add(builder.Services, OAuthGrantStoreAtStart.Instance);
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, ProviderStartChecks>());
        return builder;
    }

    private static void Unconnected(IServiceCollection services, ProviderRegistration provider)
    {
        if (provider.Endpoint)
        {
            throw new InvalidOperationException(ProviderChecks.EndpointTokened.Format(provider.Client.Name));
        }
        if (services.Any(d => d.ImplementationInstance is ConnectionClientsRegistration { ClientName: var named } && named == provider.ClientName))
        {
            throw new InvalidOperationException(ProviderChecks.ClientsOfBothKinds.Format(provider.Name));
        }
        if (services.Any(d => d.ImplementationInstance is AuthorizationCodeRegistration { ClientName: var granted } && granted == provider.ClientName))
        {
            throw new InvalidOperationException(AuthorizationCodeChecks.GrantsBeside.Format(provider.Name));
        }
    }

    /// <summary>
    /// A provider's name is one registration's: its calls are logged, traced, recorded and authenticated by it, so two of one
    /// name would have a reader, a ledger or a token take one's for the other's.
    /// </summary>
    private static void NamedOnce(IServiceCollection services, string name, string registering)
    {
        if (services.Select(d => d.ImplementationInstance).OfType<ProviderRegistration>().FirstOrDefault(p => p.Name == name) is { } taken)
        {
            throw new InvalidOperationException(ProviderChecks.NamedTwice.Format(registering, name, taken.Client == typeof(ClientCredentialsEndpoint) ? "a token endpoint" : taken.Client.Name));
        }
    }
}


