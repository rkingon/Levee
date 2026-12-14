using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;
using static OpenIddict.Server.OpenIddictServerEvents;
using static OpenIddict.Server.OpenIddictServerHandlers;

namespace Levee.Identity;

/// <summary>
/// The introspection endpoint as Levee composes it: a resource server registered for it (<c>ResourceServerAsync</c>) checks
/// any access token this Host issued, answered with Levee's claims alone; anything else it presents (a refresh token, an
/// identity token, a code, a token that doesn't verify or was revoked) is only <c>active: false</c>; and each resource server
/// asks at a bounded rate, counted once it has authenticated, before its token is read.
/// </summary>
internal static class LeveeIntrospection
{
    /// <summary>What a resource server is told of a token beyond OpenIddict's own metadata (active, client_id, exp, iat, iss, sub, scope).</summary>
    private static readonly string[] Told = [LeveeClaims.Caller, LeveeClaims.Scope, LeveeClaims.Parent, LeveeClaims.Access, LeveeClaims.SessionId];

    public static void Compose(OpenIddictServerBuilder server)
    {
        server.SetIntrospectionEndpointUris(IdentityEndpoints.Introspect);
        // Levee's own: any resource server may check any access token, never a refresh token, and is told Levee's claims alone.
        server.RemoveEventHandler(Introspection.ValidateAuthorizedParty.Descriptor);
        server.RemoveEventHandler(Introspection.AttachApplicationClaims.Descriptor);
        server.AddEventHandler(OnlyResourceServers.Descriptor);
        server.AddEventHandler(OnlyAccessTokensRead.Descriptor);
        server.AddEventHandler(OnlyAccessTokens.Descriptor);
        server.AddEventHandler(LeveeClaimsTold.Descriptor);
        server.AddEventHandler(InactiveAlike.Descriptor);
        server.AddEventHandler(TooMany.Descriptor);
    }

    /// <summary>
    /// The caller, once authenticated and before its token is read: a resource server, within its rate. Counted by the client
    /// that authenticated, so a request with a wrong secret spends no one's allowance.
    /// </summary>
    private sealed class OnlyResourceServers(IOpenIddictApplicationManager applications) : IOpenIddictServerHandler<ProcessAuthenticationContext>
    {
        // Per resource server: a burst of 100, then 50 a second.
        private static readonly PartitionedRateLimiter<string> Rate = PartitionedRateLimiter.Create<string, string>(client =>
            RateLimitPartition.GetTokenBucketLimiter(client, _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = 100, TokensPerPeriod = 50, ReplenishmentPeriod = TimeSpan.FromSeconds(1), QueueLimit = 0, AutoReplenishment = true,
            }));

        public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor.CreateBuilder<ProcessAuthenticationContext>()
            .UseScopedHandler<OnlyResourceServers>()
            .SetOrder(ValidateClientCertificate.Descriptor.Order + 500)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

        public async ValueTask HandleAsync(ProcessAuthenticationContext context)
        {
            if (context.EndpointType != OpenIddictServerEndpointType.Introspection)
            {
                return;
            }
            var properties = context.ClientId is { } id && await applications.FindByClientIdAsync(id) is { } application
                ? await applications.GetPropertiesAsync(application)
                : null;
            if (properties is null || !properties.TryGetValue(IdentityEndpoints.ResourceServerProperty, out var flag) || flag.ValueKind != JsonValueKind.True)
            {
                context.Reject(Errors.UnauthorizedClient, "Only a resource server registered for it checks tokens here.");
                return;
            }
            using var lease = Rate.AttemptAcquire(context.ClientId!);
            if (!lease.IsAcquired)
            {
                context.Reject(Errors.TemporarilyUnavailable, "Too many checks: slow down.");
            }
        }
    }

    /// <summary>
    /// An access token is the only kind read here, before its entry is: a code or a refresh token presented to introspection
    /// would otherwise be processed as one redeemed again, and revoke what it was issued with.
    /// </summary>
    private sealed class OnlyAccessTokensRead : IOpenIddictServerHandler<ValidateTokenContext>
    {
        public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor.CreateBuilder<ValidateTokenContext>()
            .UseSingletonHandler<OnlyAccessTokensRead>()
            .SetOrder(int.MinValue + 1_000)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

        public ValueTask HandleAsync(ValidateTokenContext context)
        {
            if (context.EndpointType == OpenIddictServerEndpointType.Introspection)
            {
                context.ValidTokenTypes.Clear();
                context.ValidTokenTypes.Add(TokenTypeIdentifiers.AccessToken);
            }
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>An access token only: a refresh token is its own client's, and nothing else is a token a resource server is shown.</summary>
    private sealed class OnlyAccessTokens : IOpenIddictServerHandler<ValidateIntrospectionRequestContext>
    {
        public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor.CreateBuilder<ValidateIntrospectionRequestContext>()
            .UseSingletonHandler<OnlyAccessTokens>()
            .SetOrder(Introspection.ValidateAuthorizedParty.Descriptor.Order)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

        public ValueTask HandleAsync(ValidateIntrospectionRequestContext context)
        {
            if (context.GenericTokenPrincipal?.HasTokenType(TokenTypeIdentifiers.AccessToken) != true)
            {
                context.Reject(Errors.InvalidToken, "Not an access token.");
            }
            // A delegate's token is for its one resource, on the Host: no other server is told of it.
            else if (context.GenericTokenPrincipal.GetClaim(LeveeClaims.Caller) == LeveeClaims.Of(Caller.Delegate))
            {
                context.Reject(Errors.InvalidToken, "A delegate's token is its resource's alone.");
            }
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>Levee's claims, and nothing of the token's private ones.</summary>
    private sealed class LeveeClaimsTold : IOpenIddictServerHandler<HandleIntrospectionRequestContext>
    {
        public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor.CreateBuilder<HandleIntrospectionRequestContext>()
            .UseSingletonHandler<LeveeClaimsTold>()
            .SetOrder(Introspection.AttachApplicationClaims.Descriptor.Order)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

        public ValueTask HandleAsync(HandleIntrospectionRequestContext context)
        {
            if (context.GenericTokenPrincipal is not { } token)
            {
                return ValueTask.CompletedTask;
            }
            context.Scopes.UnionWith(token.GetScopes());
            foreach (var type in Told)
            {
                string?[] values = [.. token.FindAll(type).Select(c => c.Value)];
                if (values.Length > 0)
                {
                    context.Claims[type] = type == LeveeClaims.Access ? new OpenIddictParameter(System.Collections.Immutable.ImmutableArray.Create<string?>(values)) : values[0];
                }
            }
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>A token of a kind no one introspects answers as one that doesn't verify: <c>active: false</c>, and nothing else.</summary>
    private sealed class InactiveAlike : IOpenIddictServerHandler<ApplyIntrospectionResponseContext>
    {
        public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor.CreateBuilder<ApplyIntrospectionResponseContext>()
            .UseSingletonHandler<InactiveAlike>()
            .SetOrder(Introspection.NormalizeErrorResponse.Descriptor.Order - 1_000)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

        public ValueTask HandleAsync(ApplyIntrospectionResponseContext context)
        {
            if (context.Error is Errors.UnsupportedTokenType)
            {
                context.Response.Error = Errors.InvalidToken;
            }
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>A resource server over its rate is told so as HTTP says it: 429.</summary>
    private sealed class TooMany : IOpenIddictServerHandler<ApplyIntrospectionResponseContext>
    {
        public static OpenIddictServerHandlerDescriptor Descriptor { get; } = OpenIddictServerHandlerDescriptor.CreateBuilder<ApplyIntrospectionResponseContext>()
            .UseSingletonHandler<TooMany>()
            .SetOrder(OpenIddictServerAspNetCoreHandlers.AttachHttpResponseCode<ApplyIntrospectionResponseContext>.Descriptor.Order + 500)
            .SetType(OpenIddictServerHandlerType.Custom)
            .Build();

        public ValueTask HandleAsync(ApplyIntrospectionResponseContext context)
        {
            if (context.Error is Errors.TemporarilyUnavailable && context.Transaction.GetHttpRequest()?.HttpContext.Response is { } response)
            {
                response.StatusCode = 429;
                response.Headers.RetryAfter = "1";
            }
            return ValueTask.CompletedTask;
        }
    }
}
