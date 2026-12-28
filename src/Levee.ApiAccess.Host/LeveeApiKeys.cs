using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

[assembly: Levee.LeveeModuleHost("api_access")]

namespace Levee.AspNetCore;

/// <summary>
/// API keys, resolved where the Host authenticates: a key presented as <c>Authorization: Bearer</c>, under the app's lead for keys, is read by its
/// public id and the lead it was issued under in Levee's own read-only unit, its secret's hash compared in constant time, and becomes Levee's claims for the
/// scope's client (<c>sub</c> its public id, <c>levee_caller</c> client, <c>levee_scope</c> its full scope key, a
/// <c>levee_access</c> for each word it was issued, and <c>levee_holder</c> for a key issued for a holder), so <c>LeveeSignIn.Principal</c> makes the app's
/// <c>[SignedIn(Caller.Client)]</c> record from it as from a registered client's token.
/// </summary>
[Brief("A caller bound to one tenant by its credentials (an API key, an OAuth client)",
    Shape = "builder.AddLeveeHost(host => host.ApiKeys()) in the Host, beside host.Identity(o => <YourOptions>) or, without Levee.Identity, host.ApiKeys(asDefault: true); app.UseAuthentication() before MapLeveeOperations(http => LeveeSignIn.Principal(http.User)).",
    Index = "`o.ApiKeys()` in the Host's `AddLeveeHost`",
    Doc = "docs/sign-in.md#API keys")]
public static class LeveeApiKeys
{
    /// <summary>The scheme a presented API key authenticates with.</summary>
    public const string Scheme = ApiKeyText.Scheme;

    /// <summary>
    /// Resolves an API key presented as a bearer token. With Levee.Identity's scheme the default, a key is sent here and any
    /// other bearer token to OpenIddict, with nothing more to wire.
    /// </summary>
    public static AuthenticationBuilder AddLeveeApiKeys(this AuthenticationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        BearerScheme.Add(builder.Services, new(Scheme, (services, authorization) =>
            ApiKeyText.Bearer(authorization, services.GetRequiredService<LeveeOptions>().Leads.ApiKeys, out _, out _, out _)));
        CredentialKindUsed.Add(builder.Services, new(CredentialLeads.ApiKey, nameof(CredentialLeads.ApiKeys), "reads API keys (o.ApiKeys() in AddLeveeHost)"));
        builder.Services.TryAddSingleton(services => new ApiKeyResolver(services.GetRequiredService<Dispatcher>(),
            services.GetService<TimeProvider>() ?? TimeProvider.System, services.GetRequiredService<ILogger<ApiKeyResolver>>()));
        builder.Services.AddHttpContextAccessor();
        builder.Services.TryAddScoped<IRequestCredential, HttpRequestCredential>();
        builder.AddScheme<AuthenticationSchemeOptions, ApiKeyHandler>(Scheme, null, _ => { });
        LeveeEvidence.Produce(builder.Services, Scheme, EvidenceKind.Credential);
        LeveeEvidence.Observe(builder.Services, EvidenceComposed.ApiKeys);
        return builder;
    }
}

/// <summary>
/// A presented key's resolution and its record of use, each in a unit of Levee's own as the system subject that resolves keys:
/// the read read-only, the record a write only when the key's last use is an hour old.
/// </summary>
internal sealed partial class ApiKeyResolver(Dispatcher dispatcher, TimeProvider time, ILogger<ApiKeyResolver> log)
{
    private static readonly SystemPrincipal Resolver = new(ApiKeyText.Resolver);

    // Compared against when no key is found, so a refusal takes as long whether or not the public id exists.
    private static readonly byte[] Nobody = SHA256.HashData("levee:no-key"u8);

    public async Task<StoredApiKey?> ResolveAsync(string lead, string prefix, string secret, bool touch, CancellationToken ct)
    {
        var stored = await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: true), Resolver, "an API key",
            (unit, token) => unit.GetRequiredService<IApiKeyStore>().ResolveAsync(lead, prefix, token), ct);
        var matches = CryptographicOperations.FixedTimeEquals(ApiKeyText.Hash(secret), stored?.Hash ?? Nobody) && stored is not null;
        if (!matches)
        {
            return null;
        }
        if (touch && (stored!.LastUsedAt is not { } used || time.GetUtcNow() - used >= TimeSpan.FromHours(1)))
        {
            try
            {
                await dispatcher.InUnitAsync(new WorkScope(null, ReadOnly: false), Resolver, "an API key's use", async (unit, token) =>
                {
                    await unit.GetRequiredService<IApiKeyStore>().TouchAsync(stored.Id, token);
                    return true;
                }, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                LogTouchFailed(log, e);
            }
        }
        return stored;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "An API key's last use couldn't be recorded; the key still authenticated")]
    private static partial void LogTouchFailed(ILogger logger, Exception exception);
}

/// <summary>
/// The scheme's handler: no key presented is no result (another scheme may read the request); a key that isn't one, revoked,
/// expired or with the wrong secret fails alike, so the projections answer it 401, never as no one.
/// </summary>
internal sealed class ApiKeyHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, ApiKeyResolver resolver, LeveeOptions levee)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!ApiKeyText.Bearer(Request.Headers.Authorization, levee.Leads.ApiKeys, out var lead, out var prefix, out var secret))
        {
            return AuthenticateResult.NoResult();
        }
        if (await resolver.ResolveAsync(lead, prefix, secret, touch: true, Context.RequestAborted) is not { } key)
        {
            return AuthenticateResult.Fail("The API key isn't one this platform accepts.");
        }
        var identity = new ClaimsIdentity(Scheme.Name, LeveeClaims.Subject, null);
        identity.AddClaim(new Claim(LeveeClaims.Subject, prefix));
        identity.AddClaim(new Claim(LeveeClaims.Caller, LeveeClaims.Of(Caller.Client)));
        identity.AddClaim(new Claim(LeveeClaims.Scope, key.ScopeKey));
        if (key.Holder is { } holder)
        {
            identity.AddClaim(new Claim(LeveeClaims.Holder, holder));
        }
        foreach (var word in key.Access)
        {
            identity.AddClaim(new Claim(LeveeClaims.Access, word));
        }
        var properties = new AuthenticationProperties();
        // A stream rechecks the key it opened with, so one revoked or expired since ends it.
        properties.Parameters[LeveeEvidence.Validated] = new ValidatedCredential(Scheme.Name, Caller.Client, prefix, null, null,
            System.Collections.Frozen.FrozenSet.ToFrozenSet(key.Access, StringComparer.Ordinal), new RecheckedKey(resolver, lead, prefix, secret));
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), properties, Scheme.Name));
    }

    private sealed class RecheckedKey(ApiKeyResolver resolver, string lead, string prefix, string secret) : IRecheckedCredential
    {
        public async Task<CredentialHold> HoldsAsync(CancellationToken ct) =>
            await resolver.ResolveAsync(lead, prefix, secret, touch: false, ct) is not null ? CredentialHold.Holds : CredentialHold.Gone;
    }
}
