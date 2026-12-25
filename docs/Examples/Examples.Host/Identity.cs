using System.Security.Claims;
using System.Text.Json;
using Examples.Composition;
using Examples.Contracts;
using Levee;
using Levee.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

using Levee.Generated;

namespace Examples.Host;

// begin-snippet: supplied-scheme-retiring-discovery
// A provider's discovery document taken only from the issuer it names (OpenID Connect Discovery 4.3): one naming another is
// refused before its keys are fetched, and a refresh refused leaves the last that held in service.
internal sealed class DiscoveryOf(string issuer) : IConfigurationRetriever<OpenIdConnectConfiguration>
{
    public async Task<OpenIdConnectConfiguration> GetConfigurationAsync(string address, IDocumentRetriever retriever, CancellationToken cancel)
    {
        var document = await retriever.GetDocumentAsync(address, cancel);
        // One issuer member, as the specification spells it: IdentityModel takes any casing of the name, the last one written.
        using var json = JsonDocument.Parse(document);
        var members = json.RootElement.EnumerateObject().Where(m => m.Name.Equals("issuer", StringComparison.OrdinalIgnoreCase)).ToList();
        var named = members is [{ Name: "issuer", Value.ValueKind: JsonValueKind.String } member] ? member.Value.GetString() : null;
        if (!string.Equals(named, issuer, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"The discovery document at {address} names the issuer {named ?? "ambiguously"}, not {issuer}, the one its logins were made at.");
        }
        return await OpenIdConnectConfigurationRetriever.GetAsync(address, new Read(address, document, retriever), cancel);
    }

    // The document judged is the one used, never read again.
    private sealed class Read(string address, string document, IDocumentRetriever retriever) : IDocumentRetriever
    {
        public Task<string> GetDocumentAsync(string at, CancellationToken cancel) =>
            at == address ? Task.FromResult(document) : retriever.GetDocumentAsync(at, cancel);
    }
}
// end-snippet

internal static class Identity
{
    // An app whose people sign in with an external provider validates its tokens instead of Levee.Identity's.
    public static void AddExternalProvider(this WebApplicationBuilder builder)
    {
        // begin-snippet: host-sign-in
        // The access token a web's sign-in saved and forwards, validated against the identity provider; its claims keep their names.
        builder.Services.AddAuthentication().AddJwtBearer(options =>
        {
            options.Authority = builder.Configuration["Identity:Authority"];
            options.Audience = builder.Configuration["Identity:Audience"];
            options.MapInboundClaims = false;
        });
        // end-snippet
    }

    // An app on an external provider: the addresses an invitation is matched against, read from the caller its delegate made.
    public static void AddProvidersVerifiedAddresses(this WebApplicationBuilder builder)
    {
        // begin-snippet: verified-addresses
        // Read from the caller as Levee holds it, never the request, so a send through the dispatcher (a test's, a job's) is
        // matched as a request is; a caller of another record has none.
        builder.Services.AddLeveeVerifiedAddresses<ProvidedPerson>(person => [person.VerifiedEmail]);
        // end-snippet
    }

    // An app whose people sign in on a page of its own, Levee's handlers behind it.
    public static void AddOwnSignInPage(this WebApplicationBuilder builder)
    {
        // begin-snippet: identity-pages
        // The pages the app renders itself, each its own component; the rest are Levee's plain ones.
        builder.AddLeveeHost(host => host.Identity(o =>
        {
            o.SignIn.EmailCodes(code => new SendSignInEmail(code.Address, code.Code, code.Expires, $"sign-in:{code.Address}:{code.Expires.ToUnixTimeMilliseconds()}")).Passkeys();
            o.Pages.Login<Components.SignIn>();
        }));
        // end-snippet
    }

    // An app that trusts Google to vouch for the address an invitation names.
    public static void AddGoogleVouching(this WebApplicationBuilder builder)
    {
        // begin-snippet: vouched-email
        // Google's word on an email, as Google says to take it: verified, and its own mailbox or its Workspace domain's. It
        // matches an invitation and a staff grant, nothing else: never an account's address, which only a code confirms.
        builder.AddLeveeHost(host => host.Identity(o => o.SignIn
                .ExternalLogins()
                .EmailVouchedBy("Google", google => google.FindFirstValue("email_verified") == "true"
                    && google.FindFirstValue(ClaimTypes.Email) is { } email
                    && (email.EndsWith("@gmail.com", StringComparison.OrdinalIgnoreCase)
                        || google.FindFirstValue("hd") is { Length: > 0 } domain && email.EndsWith("@" + domain, StringComparison.OrdinalIgnoreCase))
                    ? email : null),
            auth => auth.AddGoogle(google =>
            {
                google.ClientId = builder.Configuration["Google:ClientId"]!;
                google.ClientSecret = builder.Configuration["Google:ClientSecret"]!;
                // Google's handler maps neither; "true" only for a JSON true, so nothing else reads as verified.
                google.ClaimActions.MapCustomJson("email_verified",
                    user => user.TryGetProperty("email_verified", out var verified) && verified.ValueKind == JsonValueKind.True ? "true" : null);
                google.ClaimActions.MapJsonKey("hd", "hd");
            })));
        // end-snippet
    }

    // A B2B app whose people arrive by invitation alone.
    public static void AddInviteOnly(this WebApplicationBuilder builder)
    {
        // begin-snippet: invite-only
        // No account but for an invitation: a code's address, or the email Google vouches for (as vouched-email takes Google's
        // word), is one a pending invitation names.
        builder.AddLeveeHost(host => host.Identity(o => o.SignIn
                .EmailCodes(code => new SendSignInEmail(code.Address, code.Code, code.Expires, $"sign-in:{code.Address}:{code.Expires.ToUnixTimeMilliseconds()}"))
                .ExternalLogins()
                .EmailVouchedBy(GoogleDefaults.AuthenticationScheme, google => google.FindFirstValue("email_verified") == "true"
                    && google.FindFirstValue(ClaimTypes.Email) is { } email
                    && (email.EndsWith("@gmail.com", StringComparison.OrdinalIgnoreCase)
                        || google.FindFirstValue("hd") is { Length: > 0 } domain && email.EndsWith("@" + domain, StringComparison.OrdinalIgnoreCase))
                    ? email : null)
                .NewWithoutAsking(GoogleDefaults.AuthenticationScheme)
                .InviteOnly(),
            auth => auth.AddGoogle(google =>
            {
                google.ClientId = builder.Configuration["Google:ClientId"]!;
                google.ClientSecret = builder.Configuration["Google:ClientSecret"]!;
                google.ClaimActions.MapCustomJson("email_verified",
                    user => user.TryGetProperty("email_verified", out var verified) && verified.ValueKind == JsonValueKind.True ? "true" : null);
                google.ClaimActions.MapJsonKey("hd", "hd");
            })));
        // end-snippet
    }

    // An app whose tenants bring their own provider, read from the app's own table as it runs.
    public static void AddTenantsSignOn(this WebApplicationBuilder builder)
    {
        // begin-snippet: supplied-schemes
        // Each tenant's provider a scheme of its own, resolved by name through the app's read on any replica, after any
        // restart; listed on no page, so a person reaches theirs by an address at a domain their tenant verified, or by its
        // name. Its provider sends them back to /signin-external/<name>, the redirect URI the tenant registers there.
        builder.AddLeveeHost(host => host.Identity(o => o.SignIn
            .EmailCodes(code => new SendSignInEmail(code.Address, code.Code, code.Expires, $"sign-in:{code.Address}:{code.Expires.ToUnixTimeMilliseconds()}"))
            .ExternalLogins(name => new ReadSignOnProvider(name),
                (SignOnProvider provider) => new ExternalScheme(provider.Scheme, $"{provider.Organization}'s sign-on", new Uri(provider.Issuer), provider.ClientId)
                {
                    Confidential = provider.Confidential,
                })
            .ReachesLocalhost(builder.Environment.IsDevelopment())
            .RoutesAddresses(address => new RouteSignInAddress(address))));
        // end-snippet
    }

    // An app upgrading from 0.13.1, whose tenant's provider was a scheme it added to ASP.NET's registry as it ran.
    public static void AddTenantsSignOnRetiringItsRuntimeScheme(this WebApplicationBuilder builder)
    {
        // begin-snippet: supplied-scheme-retiring
        // The scheme 0.13.1 added as it ran, added at start under the name its logins were made by, its discovery and tokens
        // held to the issuer they were made at and its claims mapped as they were then (a login is found by the key they
        // gave), called back outside /signin-external/ as its provider has it registered. Its people sign in as before while
        // each links the tenant's provider supplied under a new name, and it's kept until each has signed in by that.
        var issuer = builder.Configuration["RetiringSignOn:Acme:Issuer"];
        builder.AddLeveeHost(host => host.Identity(o => o.SignIn
                .ExternalLogins(name => new ReadSignOnProvider(name),
                    (SignOnProvider provider) => new ExternalScheme(provider.Scheme, $"{provider.Organization}'s sign-on", new Uri(provider.Issuer), provider.ClientId)
                    {
                        Confidential = provider.Confidential,
                    }),
            auth => auth.AddOpenIdConnect("acme-sso", "Acme's sign-on", oidc =>
            {
                oidc.Authority = issuer;
                // Its logins bind no issuer, so a token is held to this one byte for byte: ValidIssuer alone also takes
                // whatever issuer the provider's discovery names.
                oidc.TokenValidationParameters.IssuerValidator = (named, _, _) => string.Equals(named, issuer, StringComparison.Ordinal)
                    ? named
                    : throw new SecurityTokenInvalidIssuerException($"The token's issuer {named} isn't {issuer}, the one its logins were made at.") { InvalidIssuer = named };
                oidc.ClientId = builder.Configuration["RetiringSignOn:Acme:ClientId"];
                oidc.ClientSecret = builder.Configuration["RetiringSignOn:Acme:ClientSecret"];
                oidc.CallbackPath = "/signin-acme-sso";
                oidc.ResponseType = "code";
            })));
        // Its discovery document held to that issuer too, before any endpoint or key it names is used: the token endpoint the
        // code and the client secret are sent to among them. After ASP.NET's own, which makes the backchannel it's read by.
        builder.Services.PostConfigure<OpenIdConnectOptions>("acme-sso", oidc => oidc.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(
            oidc.MetadataAddress, new DiscoveryOf(issuer!), new HttpDocumentRetriever(oidc.Backchannel) { RequireHttps = oidc.RequireHttpsMetadata })
        {
            RefreshInterval = oidc.RefreshInterval,
            AutomaticRefreshInterval = oidc.AutomaticRefreshInterval,
        });
        // end-snippet
    }

    // An app whose tenants' providers vouch for the addresses at the domains each tenant has verified.
    public static void AddTenantsVouching(this WebApplicationBuilder builder)
    {
        // begin-snippet: supplied-vouched-email
        // One trust for every tenant's provider: the address its answer says is verified (the flag and the email of one
        // identity), at a domain its own tenant has verified, judged each time an invitation or a staff grant is matched.
        // It never finds or confirms an account.
        builder.AddLeveeHost(host => host.Identity(o => o.SignIn
            .EmailCodes(code => new SendSignInEmail(code.Address, code.Code, code.Expires, $"sign-in:{code.Address}:{code.Expires.ToUnixTimeMilliseconds()}"))
            .ExternalLogins(name => new ReadSignOnProvider(name),
                (SignOnProvider provider) => new ExternalScheme(provider.Scheme, $"{provider.Organization}'s sign-on", new Uri(provider.Issuer), provider.ClientId)
                {
                    Confidential = provider.Confidential,
                })
            .EmailVouchedBy((scheme, login) => login.Identities.FirstOrDefault(i => i.FindFirst("email_verified")?.Value == "true")?.FindFirst(ClaimTypes.Email)?.Value,
                (scheme, address) => new SignOnVouches(scheme, address[(address.LastIndexOf('@') + 1)..]))));
        // end-snippet
    }

    // An app whose tenants' providers vouch for their people: a first sign-in is a member of the tenant, with no question asked.
    public static void AddTenantsProvisionedSignOn(this WebApplicationBuilder builder)
    {
        // begin-snippet: provisioned-schemes
        // Each tenant's provider provisioned in the tenant's own partition: a login's first sign-in makes the account, never
        // asking "new here, or add to an account?", and the app's write makes it the tenant's member before the cookie, once
        // the tenant vouches for the address its provider answered (at a domain it verified).
        builder.AddLeveeHost(host => host.Identity(o => o.SignIn
            .EmailCodes(code => new SendSignInEmail(code.Address, code.Code, code.Expires, $"sign-in:{code.Address}:{code.Expires.ToUnixTimeMilliseconds()}"))
            .ExternalLogins(name => new ReadSignOnProvider(name),
                (SignOnProvider provider) => new ExternalScheme(provider.Scheme, $"{provider.Organization}'s sign-on", new Uri(provider.Issuer), provider.ClientId)
                {
                    Confidential = provider.Confidential,
                }.ProvisionedIn(provider.Organization, newWithoutAsking: true))
            .EmailVouchedBy((scheme, login) => login.Identities.FirstOrDefault(i => i.FindFirst("email_verified")?.Value == "true")?.FindFirst(ClaimTypes.Email)?.Value,
                (scheme, address) => new SignOnVouches(scheme, address[(address.LastIndexOf('@') + 1)..]))
            .Provisions(first => new ProvisionSignOnMember(first.Partition, first.Subject))));
        // end-snippet
    }
}

// begin-snippet: guest-attestation
// A native app's guest, checked by the app's own vendor (App Attest, Play Integrity) before it's started: a device it vouches
// for is counted on its own, a grant with no evidence is counted by its address, and evidence that doesn't hold starts none.
internal sealed class DeviceAttestation(IDeviceVerifier verifier) : IGuestAttestation
{
    public async Task<GuestAttestation> AttestAsync(GuestAttempt attempt, CancellationToken ct)
    {
        if (attempt.Evidence is not { } evidence)
        {
            return GuestAttestation.Unattested;
        }
        return await verifier.DeviceAsync(attempt.ClientId, evidence, ct) is { } device ? GuestAttestation.Attested(device) : GuestAttestation.Refused;
    }
}
// end-snippet

/// <summary>The app's client of its attestation vendor: the device's stable key when the evidence holds, null when it doesn't.</summary>
internal interface IDeviceVerifier
{
    Task<string?> DeviceAsync(string clientId, string evidence, CancellationToken ct);
}
