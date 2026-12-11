using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Validation;
using OpenIddict.Validation.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Levee.Identity;

/// <summary>
/// Third-party clients composed into the provider, only where the app takes them: the clients' metadata documents, the marked
/// resources and their words registered with OpenIddict's own checks, discovery told from the issuer alone, and a delegate's
/// token held to its resource and its consent.
/// </summary>
internal static class ThirdPartyComposition
{
    public static void Add(IServiceCollection services, LeveeIdentityOptions options, OpenIddictServerBuilder server, OpenIddictValidationBuilder validation)
    {
        services.AddSingleton<ThirdPartyResources>();
        services.TryAddSingleton<IEndpointResolver, DnsEndpointResolver>();
        services.TryAddSingleton<EndpointGuard>();
        services.AddSingleton(provider => new ClientMetadataWire(() => GuardedTransport.Make(provider.GetRequiredService<EndpointGuard>(), options.ThirdParty!.Localhost)));
        services.AddScoped<ThirdPartyStore>();
        services.AddScoped<ClientMetadataDocuments>();
        services.AddScoped<Delegates>();
        services.AddScoped<ConsentList>();
        services.AddScoped<PartitionNames>();
        services.AddScoped<IConsents, IdentityConsents>();
        services.AddHostedService<ThirdPartyAtStart>();
        services.TryAddSingleton(provider => SignedInCallers.Of(provider.GetRequiredService<IHostEnvironment>().ApplicationName));
        // Once the Host has mapped its endpoints, which OpenIddict's options are first read after: the marks are the resources.
        services.AddSingleton<IPostConfigureOptions<OpenIddictServerOptions>, RegisteredResources>();
        server.AddEventHandler(ResolveClientMetadata.Descriptor);
        server.AddEventHandler(IssuersDiscovery.Descriptor);
        validation.AddEventHandler(ResourceAudience.Descriptor);
        validation.AddEventHandler(DelegateConsents.Descriptor);
        validation.AddEventHandler(ResourceChallenge.Descriptor);
    }

    private sealed class RegisteredResources(IServiceProvider services, LeveeIdentityOptions options) : IPostConfigureOptions<OpenIddictServerOptions>
    {
        public void PostConfigure(string? name, OpenIddictServerOptions server)
        {
            // S256 alone, and no client authenticates with a key: discovery says only what a connector may use.
            server.CodeChallengeMethods.Remove(CodeChallengeMethods.Plain);
            server.ClientAuthenticationMethods.Remove(ClientAuthenticationMethods.PrivateKeyJwt);
            if (options.Issuer is null)
            {
                return;
            }
            var resources = services.GetRequiredService<ThirdPartyResources>();
            server.Scopes.UnionWith(resources.Words);
            foreach (var resource in resources.All)
            {
                server.Resources.Add(resource.Uri);
            }
        }
    }
}

/// <summary>
/// Discovery, every URL in it the issuer's (never the request's host, which a client can forge), and what a third-party client
/// reads there: its metadata documents taken, where it registers, and that it authenticates with nothing but PKCE.
/// </summary>
internal sealed class IssuersDiscovery(LeveeIdentityOptions options) : IOpenIddictServerHandler<OpenIddictServerEvents.HandleConfigurationRequestContext>
{
    public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor
        .CreateBuilder<OpenIddictServerEvents.HandleConfigurationRequestContext>()
        .UseSingletonHandler<IssuersDiscovery>()
        .SetOrder(OpenIddictServerHandlers.Discovery.AttachAdditionalMetadata.Descriptor.Order + 1_000)
        .SetType(OpenIddictServerHandlerType.Custom)
        .Build();

    public ValueTask HandleAsync(OpenIddictServerEvents.HandleConfigurationRequestContext context)
    {
        if (options.Issuer is not { } issuer || options.ThirdParty is not { } thirdParty)
        {
            return ValueTask.CompletedTask;
        }
        Uri? Own(Uri? endpoint) => endpoint is null ? null : new Uri(issuer, endpoint.PathAndQuery);
        context.Issuer = issuer;
        context.AuthorizationEndpoint = Own(context.AuthorizationEndpoint);
        context.TokenEndpoint = Own(context.TokenEndpoint);
        context.JsonWebKeySetEndpoint = Own(context.JsonWebKeySetEndpoint);
        context.DeviceAuthorizationEndpoint = Own(context.DeviceAuthorizationEndpoint);
        context.EndSessionEndpoint = Own(context.EndSessionEndpoint);
        context.IntrospectionEndpoint = Own(context.IntrospectionEndpoint);
        context.RevocationEndpoint = Own(context.RevocationEndpoint);
        context.UserInfoEndpoint = Own(context.UserInfoEndpoint);
        context.PushedAuthorizationEndpoint = Own(context.PushedAuthorizationEndpoint);
        context.TokenEndpointAuthenticationMethods.Add(ClientAuthenticationMethods.None);
        context.RevocationEndpointAuthenticationMethods.Add(ClientAuthenticationMethods.None);
        context.Metadata["client_id_metadata_document_supported"] = thirdParty.MetadataDocuments;
        if (thirdParty.Registers)
        {
            context.Metadata["registration_endpoint"] = new Uri(issuer, ThirdParty.Register).AbsoluteUri;
        }
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// The audience a token is taken for: Levee's own anywhere on the Host, and on a marked resource, that resource's too. A token
/// issued for a resource is refused everywhere else, and one for another resource there.
/// </summary>
internal sealed class ResourceAudience(ThirdPartyResources resources) : IOpenIddictValidationHandler<OpenIddictValidationEvents.ValidateTokenContext>
{
    public static OpenIddictValidationHandlerDescriptor Descriptor { get; } = OpenIddictValidationHandlerDescriptor
        .CreateBuilder<OpenIddictValidationEvents.ValidateTokenContext>()
        .UseSingletonHandler<ResourceAudience>()
        .SetOrder(OpenIddictValidationHandlers.Protection.ValidateAudiences.Descriptor.Order - 500)
        .SetType(OpenIddictValidationHandlerType.Custom)
        .Build();

    public ValueTask HandleAsync(OpenIddictValidationEvents.ValidateTokenContext context)
    {
        if (context.ValidAudiences.Count > 0 && context.Transaction.GetHttpRequest()?.HttpContext.GetEndpoint()?.Metadata.GetMetadata<ResourceMark>() is { } mark
            && resources.Of(mark) is { } resource)
        {
            context.ValidAudiences.Add(resource.Id);
        }
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// A challenge on a marked resource made by the Host's own authorization (an endpoint that requires it) names the resource's
/// metadata too, as the resource's own 401 does, so a client finds where to sign in either way.
/// </summary>
internal sealed class ResourceChallenge(ThirdPartyResources resources) : IOpenIddictValidationHandler<OpenIddictValidationEvents.ProcessChallengeContext>
{
    public static OpenIddictValidationHandlerDescriptor Descriptor { get; } = OpenIddictValidationHandlerDescriptor
        .CreateBuilder<OpenIddictValidationEvents.ProcessChallengeContext>()
        .UseSingletonHandler<ResourceChallenge>()
        .SetOrder(OpenIddictValidationHandlers.AttachCustomChallengeParameters.Descriptor.Order - 500)
        .SetType(OpenIddictValidationHandlerType.Custom)
        .Build();

    public ValueTask HandleAsync(OpenIddictValidationEvents.ProcessChallengeContext context)
    {
        if (context.Transaction.GetHttpRequest()?.HttpContext.GetEndpoint()?.Metadata.GetMetadata<ResourceMark>() is { } mark && resources.Of(mark) is { } resource)
        {
            context.Parameters["resource_metadata"] = resource.Metadata(resources.Issuer);
            context.Parameters[Parameters.Scope] = string.Join(' ', mark.Access);
        }
        return ValueTask.CompletedTask;
    }
}

/// <summary>A delegate's token is honored while its consent is, read from its row as it's used: a consent revoked ends it at once.</summary>
internal sealed class DelegateConsents(ThirdPartyStore store) : IOpenIddictValidationHandler<OpenIddictValidationEvents.ProcessAuthenticationContext>
{
    public static OpenIddictValidationHandlerDescriptor Descriptor { get; } = OpenIddictValidationHandlerDescriptor
        .CreateBuilder<OpenIddictValidationEvents.ProcessAuthenticationContext>()
        .UseScopedHandler<DelegateConsents>()
        .SetOrder(int.MaxValue - 100_000)
        .SetType(OpenIddictValidationHandlerType.Custom)
        .Build();

    public async ValueTask HandleAsync(OpenIddictValidationEvents.ProcessAuthenticationContext context)
    {
        if (context.IsRejected || context.AccessTokenPrincipal is not { } principal || principal.GetClaim(LeveeClaims.Caller) != LeveeClaims.Of(Caller.Delegate))
        {
            return;
        }
        if (principal.GetAuthorizationId() is not { } id || !await store.ValidAsync(id, context.CancellationToken))
        {
            context.Reject(Errors.InvalidToken, "The consent this token was issued under was revoked.");
        }
    }
}

/// <summary>Third-party clients as the Host starts: an issuer to tell them, words some operation declares, and marks only where they're taken.</summary>
internal sealed class ThirdPartyAtStart(LeveeIdentityOptions options, SignedInCallers callers, IServiceProvider services) : IHostedLifecycleService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    // Once the Host has started, its endpoints in its routes: the marks are found among them.
    public Task StartedAsync(CancellationToken cancellationToken)
    {
        if (options.Issuer is not { } issuer || issuer.Scheme != Uri.UriSchemeHttps || issuer.PathAndQuery != "/" || issuer.Fragment.Length > 0)
        {
            throw new InvalidOperationException(ThirdPartyChecks.IssuerUnset.Format());
        }
        if (options.ThirdParty is { Localhost: true })
        {
            var environment = services.GetService<IHostEnvironment>()?.EnvironmentName ?? "unknown";
            // Listening anywhere but loopback, the provider isn't this machine's alone, whatever its issuer says.
            var listens = services.GetService<Microsoft.AspNetCore.Hosting.Server.IServer>()?.Features
                .Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()?.Addresses ?? [];
            if (environment != Environments.Development || !issuer.IsLoopback || listens.Any(a => !Loopback(a)))
            {
                throw new InvalidOperationException(ThirdPartyChecks.LocalhostOutsideDevelopment.Format(environment,
                    string.Join(", ", listens.Where(a => !Loopback(a)).Prepend(issuer.AbsoluteUri))));
            }
        }
        if (!callers.Declares(Caller.Delegate))
        {
            throw new InvalidOperationException(ThirdPartyChecks.NoDelegate.Format());
        }
        if (options.ThirdParty?.Names is { } namer)
        {
            SignInMethodsAtStart.Held(services.GetService<OperationCatalog>(), services.GetService<IServiceProviderIsService>(), namer.Operation,
                "o.ThirdPartyClients(t => t.PartitionNames(...))", "an internal read in the partition it names, an IOperation<string> and IScopedOperation",
                d => !d.Platform && !d.Unscoped && !d.CallerScoped && d.Effects == Effects.Read, typeof(string));
        }
        var dispatcher = services.GetService<Dispatcher>();
        foreach (var resource in services.GetRequiredService<ThirdPartyResources>().All)
        {
            if (resource.Mark.Access.FirstOrDefault(w => dispatcher?.Declares(w) != true) is { } unknown)
            {
                throw new InvalidOperationException(ThirdPartyChecks.UnknownWord.Format(resource.Mark.Name, unknown));
            }
            // The line is all the consent page says of a word: an operation's summary says what the code does, and an internal one's is shown to no one.
            if (resource.Mark.Access.FirstOrDefault(w => dispatcher?.Line(w) is null) is { } undescribed)
            {
                throw new InvalidOperationException(ThirdPartyChecks.UndescribedWord.Format(resource.Mark.Name, undescribed));
            }
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static bool Loopback(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.IsLoopback && uri.Host is "localhost" or "127.0.0.1" or "[::1]";
}

/// <summary>A resource marked where the app takes no third-party clients: refused as the Host starts.</summary>
internal sealed class ResourcesUntaken(EndpointDataSource endpoints) : IHostedLifecycleService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) =>
        endpoints.Endpoints.FirstOrDefault(e => e.Metadata.GetMetadata<ResourceMark>() is not null) is { } marked
            ? throw new InvalidOperationException(ThirdPartyChecks.Untaken.Format(marked.Metadata.GetMetadata<ResourceMark>()!.Name))
            : Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

internal static class ThirdPartyChecks
{
    public static readonly StartupCheck IssuerUnset = new("Security",
        "AddLeveeIdentity takes third-party clients and its issuer isn't an https origin, so the URLs it tells them (its discovery, a resource's metadata, the "
        + "resource a token is for) would be whatever host a request names. Fix: set the issuer to the Host's public origin, "
        + "AddLeveeIdentity(configuration, environment, o => {{ o.Issuer = new Uri(\"https://<your-host>/\"); o.ThirdPartyClients(); }}).");

    public static readonly StartupCheck LocalhostOutsideDevelopment = new("Security",
        "AddLeveeIdentity fetches third-party clients' metadata documents from this machine (ThirdPartyClients(localhost: true)), and the environment is {0}, "
        + "its issuer and what it listens on {1}: a client's document reaches no address of the platform's own except in Development, with the provider on loopback alone. "
        + "Fix: take it in Development alone, o.ThirdPartyClients(localhost: builder.Environment.IsDevelopment()), the issuer https://localhost:<your-port>/ there.");

    public static readonly StartupCheck NoDelegate = new("Security",
        "AddLeveeIdentity takes third-party clients, and the app marks no [SignedIn(Caller.Delegate)] record, so a token a member consents to makes no "
        + "caller: a client would be listed tools and refused every call. Fix: declare it beside the app's other [SignedIn] records, "
        + "[SignedIn(Caller.Delegate)] internal sealed record <YourConnectedApp>(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) "
        + ": Principal(Subject), IDelegatePrincipal; and grant it in the access policy what a member may let a client do.");

    public static readonly StartupCheck UnknownWord = new("Security",
        "The resource {0} is marked for '{1}', which no operation declares, so a client consented to it could do nothing it names. "
        + "Fix: mark it for the access words its operations declare, .LeveeResource(\"{0}\", \"<your.access>\").");

    public static readonly StartupCheck UndescribedWord = new("Security",
        "The resource {0} offers '{1}', and no [assembly: AccessWord] describes it, so a member asked to let a client do it would be shown the word "
        + "and nothing a person reads. Fix: describe it once, in the Contracts project whose operations declare it, "
        + "[assembly: AccessWord(\"{1}\", \"<YourLine>\")], a line saying what they let an app do (LEVEE154).");

    public static readonly StartupCheck Untaken = new("Security",
        "The resource {0} is marked (.LeveeResource), and AddLeveeIdentity takes no third-party clients, so no client could be issued a token for it. "
        + "Fix: take them where sign-in composes, AddLeveeIdentity(configuration, environment, o => o.ThirdPartyClients()), or take the mark off.");
}

/// <summary>
/// The kinds of caller the app marks a <c>[SignedIn]</c> record for, read where LEVEE044 puts them: the Host's own assembly, or
/// the project it references that marks them (its Composition).
/// </summary>
internal sealed class SignedInCallers(IReadOnlySet<Caller> declared)
{
    public bool Declares(Caller caller) => declared.Contains(caller);

    public static SignedInCallers Of(string host)
    {
        var levee = typeof(SignedInAttribute).Assembly.GetName().Name;
        System.Reflection.Assembly? Load(System.Reflection.AssemblyName name)
        {
            try
            {
                return System.Reflection.Assembly.Load(name);
            }
            catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException)
            {
                return null;
            }
        }
        if (Load(new System.Reflection.AssemblyName(host)) is not { } own)
        {
            return new(new HashSet<Caller>());
        }
        // One mapping is the Host's: its own records where it marks any, else its Composition's, never another Host's it references.
        if (Declared(own).ToHashSet() is { Count: > 0 } mine)
        {
            return new(mine);
        }
        var composition = own.GetReferencedAssemblies().Where(r => r.Name != levee).Select(Load).OfType<System.Reflection.Assembly>()
            .Where(a => a.GetReferencedAssemblies().Any(r => r.Name == levee))
            .Select(a => Declared(a).ToHashSet()).FirstOrDefault(d => d.Count > 0);
        return new(composition ?? []);
    }

    internal static IEnumerable<Caller> Declared(System.Reflection.Assembly assembly)
    {
        Type?[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (System.Reflection.ReflectionTypeLoadException e)
        {
            types = e.Types;
        }
        return types.OfType<Type>().SelectMany(t => t.GetCustomAttributes(typeof(SignedInAttribute), inherit: false).Cast<SignedInAttribute>()).Select(a => a.Caller);
    }
}
