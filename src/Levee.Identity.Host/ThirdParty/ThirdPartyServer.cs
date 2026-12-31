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
        services.AddSingleton(provider => new ClientMetadataWire(() => GuardedTransport.Make(provider.GetRequiredService<EndpointGuard>(), ThirdParty.FetchesLocalhost(options, provider))));
        services.AddScoped<ThirdPartyStore>();
        services.AddScoped<ClientMetadataDocuments>();
        services.AddScoped<Delegates>();
        services.AddScoped<ConsentList>();
        services.AddScoped<PartitionNames>();
        services.AddScoped<ParentNames>();
        services.AddSingleton<ConsentChoices>();
        services.AddScoped<IConsents, IdentityConsents>();
        if (options.ThirdParty?.StaffConnections is not null)
        {
            services.AddScoped<StaffStanding>();
            services.AddScoped<IStaffStanding>(provider => provider.GetRequiredService<StaffStanding>());
        }
        services.AddHostedService<ThirdPartyAtStart>();
        // Once the Host has mapped its endpoints, which OpenIddict's options are first read after: the marks are the resources.
        services.AddSingleton<IPostConfigureOptions<OpenIddictServerOptions>, RegisteredResources>();
        server.AddEventHandler(ResolveClientMetadata.Descriptor);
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
/// Discovery, where the Host names its issuer: every URL in it the issuer's, under the issuer's path (never the request's host,
/// which a client can forge, nor the address a proxy forwarded the document from); and where it takes third-party clients,
/// what one reads there: its metadata documents taken, where it registers, and that it authenticates with nothing but PKCE.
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
        if (options.Issuer is not { } issuer)
        {
            return ValueTask.CompletedTask;
        }
        var directory = IssuerUri.Directory(issuer);
        var requested = context.BaseUri is { } reached ? IssuerUri.Directory(reached) : null;
        // OpenIddict made each from the address the request came to; it's the same endpoint beneath the issuer.
        Uri? Own(Uri? endpoint) => endpoint is null ? null
            : new Uri(directory, requested is not null && requested.IsBaseOf(endpoint) ? requested.MakeRelativeUri(endpoint).OriginalString : endpoint.PathAndQuery.TrimStart('/'));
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
        if (options.ThirdParty is not { } thirdParty)
        {
            return ValueTask.CompletedTask;
        }
        context.TokenEndpointAuthenticationMethods.Add(ClientAuthenticationMethods.None);
        context.RevocationEndpointAuthenticationMethods.Add(ClientAuthenticationMethods.None);
        context.Metadata["client_id_metadata_document_supported"] = thirdParty.MetadataDocuments;
        if (thirdParty.Registers)
        {
            context.Metadata["registration_endpoint"] = new Uri(directory, options.Paths.Register[1..]).AbsoluteUri;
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
            context.Parameters["resource_metadata"] = resource.Metadata;
            // Every word a client may be issued there, a member's and staff's: each is asked for the words of their own kind.
            context.Parameters[Parameters.Scope] = string.Join(' ', resource.Offered);
        }
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// A member's delegate's token, at a partition or a parent, is honored while its consent is, read from its row as it's used: a
/// consent revoked ends it at once.
/// </summary>
internal sealed class DelegateConsents(ThirdPartyStore store, LeveeIdentityOptions options) : IOpenIddictValidationHandler<OpenIddictValidationEvents.ProcessAuthenticationContext>
{
    public static OpenIddictValidationHandlerDescriptor Descriptor { get; } = OpenIddictValidationHandlerDescriptor
        .CreateBuilder<OpenIddictValidationEvents.ProcessAuthenticationContext>()
        .UseScopedHandler<DelegateConsents>()
        .SetOrder(int.MaxValue - 100_000)
        .SetType(OpenIddictValidationHandlerType.Custom)
        .Build();

    public async ValueTask HandleAsync(OpenIddictValidationEvents.ProcessAuthenticationContext context)
    {
        // A staff delegate's connection is read with the rest of what holds it (TokenHolds).
        if (context.IsRejected || context.AccessTokenPrincipal is not { } principal || !ThirdParty.Member(principal))
        {
            return;
        }
        // A Host that stops taking consents at a parent honors none it issued, whatever its mapping could make of one.
        if (ThirdParty.AtParent(principal) && options.ThirdParty?.Parents != true)
        {
            context.Reject(Errors.InvalidToken, "This Host doesn't take clients connected to a whole organization.");
            return;
        }
        if (principal.GetAuthorizationId() is not { } id || !await store.ValidAsync(id, context.CancellationToken))
        {
            context.Reject(Errors.InvalidToken, "The consent this token was issued under was revoked.");
        }
    }
}

/// <summary>Third-party clients as the Host starts: an issuer to tell them, words some operation declares, and marks only where they're taken.</summary>
internal sealed class ThirdPartyAtStart(LeveeIdentityOptions options, IServiceProvider services) : IHostedLifecycleService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    // Once the Host has started, its endpoints in its routes: the marks are found among them.
    public Task StartedAsync(CancellationToken cancellationToken)
    {
        if (options.Issuer is not { } issuer || issuer.Scheme != Uri.UriSchemeHttps || issuer.Query.Length > 0 || issuer.Fragment.Length > 0)
        {
            throw new InvalidOperationException(ThirdPartyChecks.IssuerUnset.Format());
        }
        if (ThirdParty.FetchesLocalhost(options, services))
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
        if (options.ThirdParty?.Names is { } namer)
        {
            SignInMethodsAtStart.Held(services.GetService<OperationCatalog>(), services.GetService<IServiceProviderIsService>(), namer.Operation,
                "o.ThirdPartyClients(t => t.PartitionNames(...))", "an internal read in the partition it names, an IOperation<string> and IScopedOperation",
                d => !d.Platform && !d.Unscoped && !d.CallerScoped && d.Effects == Effects.Read, typeof(string));
        }
        if (options.ThirdParty?.ParentNamer is { } parentNamer)
        {
            SignInMethodsAtStart.Held(services.GetService<OperationCatalog>(), services.GetService<IServiceProviderIsService>(), parentNamer.Operation,
                "o.ThirdPartyClients(t => t.ParentNames(...))", "an internal read at the parent's level it names, Level = ScopeLevel.Parent, an IOperation<string> and IParentScopedOperation",
                d => d.Level == ScopeLevel.Parent && !d.Platform && !d.Unscoped && !d.CallerScoped && d.Effects == Effects.Read, typeof(string));
        }
        var dispatcher = services.GetService<Dispatcher>();
        var all = services.GetRequiredService<ThirdPartyResources>().All;
        foreach (var resource in all)
        {
            if (resource.Offered.FirstOrDefault(w => dispatcher?.Declares(w) != true) is { } unknown)
            {
                throw new InvalidOperationException(ThirdPartyChecks.UnknownWord.Format(resource.Mark.Name, unknown));
            }
            // The line is all the consent page says of a word: an operation's summary says what the code does, and an internal one's is shown to no one.
            if (resource.Offered.FirstOrDefault(w => dispatcher?.Line(w) is null) is { } undescribed)
            {
                throw new InvalidOperationException(ThirdPartyChecks.UndescribedWord.Format(resource.Mark.Name, undescribed));
            }
        }
        if (options.ThirdParty?.StaffConnections is null && all.FirstOrDefault(r => r.Staff.Length > 0) is { } offering)
        {
            throw new InvalidOperationException(ThirdPartyChecks.StaffUntaken.Format(offering.Mark.Name));
        }
        // A connection is held to the platform's staff grant as it's used: staff an app decides from a table of its own hold none.
        if (options.ThirdParty?.StaffConnections is not null && services.GetService<StaffOptions>() is not { Declared: true })
        {
            throw new InvalidOperationException(ThirdPartyChecks.StaffUngranted.Format());
        }
        if (services.GetService<EndpointDataSource>()?.Endpoints
            .FirstOrDefault(e => e.Metadata.GetMetadata<StaffAccessMark>() is not null && e.Metadata.GetMetadata<ResourceMark>() is null) is { } unmarked)
        {
            throw new InvalidOperationException(ThirdPartyChecks.StaffAccessUnmarked.Format(unmarked.DisplayName ?? "An endpoint"));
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
            : endpoints.Endpoints.FirstOrDefault(e => e.Metadata.GetMetadata<StaffAccessMark>() is not null) is { } staff
            ? throw new InvalidOperationException(ThirdPartyChecks.StaffAccessUnmarked.Format(staff.DisplayName ?? "An endpoint"))
            : Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

internal static class ThirdPartyChecks
{
    public static readonly StartupCheck IssuerUnset = new("Security",
        "The Host's sign-in takes third-party clients and its issuer isn't an https address with no query, so the URLs it tells them (its discovery, a resource's metadata, the "
        + "resource a token is for) would be whatever host a request names. Fix: set Identity:Issuer to the Host's public https address, under the path a proxy mounts it at if it does "
        + "(\"Identity\": {{ \"Issuer\": \"https://<your-host>/<your-mount>/\" }}), or where the Host composes sign-in, " + HostComposition.SignInWith("o.Issuer = new Uri(\"https://<your-host>/<your-mount>/\")") + ".");

    public static readonly StartupCheck LocalhostOutsideDevelopment = new("Security",
        "The Host's sign-in fetches third-party clients' metadata documents from this machine (ThirdPartyClients(localhost: true)), and the environment is {0}, "
        + "its issuer and what it listens on {1}: a client's document reaches no address of the platform's own except in Development, with the provider on loopback alone. "
        + "Fix: take it in Development alone, o.ThirdPartyClients(localhost: builder.Environment.IsDevelopment()), the issuer https://localhost:<your-port>/ there.");

    public static readonly StartupCheck UnknownWord = new("Security",
        "The resource {0} is marked for '{1}', which no operation declares, so a client consented to it could do nothing it names. "
        + "Fix: mark it for the access words its operations declare, .LeveeResource(\"{0}\", \"<your.access>\").");

    public static readonly StartupCheck UndescribedWord = new("Security",
        "The resource {0} offers '{1}', and no [assembly: AccessWord] describes it, so a member asked to let a client do it would be shown the word "
        + "and nothing a person reads. Fix: describe it once, in the project whose own operations declare it, "
        + "[assembly: AccessWord(\"{1}\", \"<YourLine>\")], a line saying what they let an app do (LEVEE154).");

    public static readonly StartupCheck StaffUntaken = new("Security",
        "The resource {0} offers staff access words (.LeveeStaffAccess), and the Host's sign-in takes no connections of staff's, so no staff member could connect a client to it. "
        + "Fix: take them where sign-in composes, o.ThirdPartyClients(t => t.Staff()), or take .LeveeStaffAccess off.");

    public static readonly StartupCheck StaffUngranted = new("Security",
        "The Host's sign-in takes connections of staff's (t.Staff()), and the app doesn't declare that Levee keeps the platform's staff, so no grant could hold a connection "
        + "as it's used. Fix: declare staff where the app composes, services.AddLeveeOperations(configuration, o => o.Staff()), and grant them in the platform's write (IStaff.GrantAsync).");

    public static readonly StartupCheck StaffAccessUnmarked = new("Security",
        "{0} offers staff access words (.LeveeStaffAccess) and isn't a resource, so no client could be issued a token for it. "
        + "Fix: mark it a resource first, .LeveeResource(\"<YourName>\", \"<your.access>\").LeveeStaffAccess(\"<your.staff.access>\").");

    public static readonly StartupCheck Untaken = new("Security",
        "The resource {0} is marked (.LeveeResource), and the Host's sign-in takes no third-party clients, so no client could be issued a token for it. "
        + "Fix: take them where the Host composes sign-in, " + HostComposition.SignInWith("o.ThirdPartyClients()") + ", or take the mark off.");
}
