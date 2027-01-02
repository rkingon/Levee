using System.Security.Cryptography.X509Certificates;
using Levee.EntityFrameworkCore;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using OpenIddict.Validation.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

[assembly: Levee.LeveeModuleHost(Levee.Identity.IdentityModuleSchema.Name)]

namespace Levee.Identity;

/// <summary>
/// Sign-in, composed into the Host the same way in every app: ASP.NET Core Identity keeps the users (hashing and its rehash,
/// lockout, two-factor, passkeys, external logins), OpenIddict issues and validates the tokens (authorization code with PKCE,
/// refresh, client credentials), and their tables are a context of each library's own on the identity role, so no
/// connection of the app's reads a password's hash. An operation sees only the principal made from the token's claims.
/// </summary>
[Brief("Signing people in, in production (a password, a passkey, an external login)",
    Shape = HostComposition.SignIn + " and " + HostComposition.Mapped + " after app.UseAuthentication() and app.UseAuthorization(); the Tool runs LeveeIdentitySetup. A tenant's provider whose first sign-in makes a member: its supplied scheme .ProvisionedIn(partition) and o.SignIn.Provisions(first => ...), never a middleware or UserManager in the Host.",
    Index = "`AddLeveeHost(host => host.Identity(...))`, `MapLeveeHost` in the Host; a tenant's provider's first sign-in: `o.SignIn.Provisions(...)`",
    Doc = "docs/sign-in.md#You write")]
public static partial class LeveeIdentityServiceCollectionExtensions
{
    /// <summary>
    /// The scheme every request authenticates with by default: Identity's own pages by its cookie, everything else (an
    /// operation's caller) by the bearer token OpenIddict validates, so no operation is ever authenticated by a cookie.
    /// </summary>
    public const string Scheme = "Levee.Identity";

    /// <summary>The resource every access token is issued for, and the only one the Host's validation accepts.</summary>
    internal const string Audience = "levee";

    /// <summary>How long a refresh token is honored again after its first use: a web shares its answer as long.</summary>
    internal static readonly TimeSpan RefreshTokenReuse = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Registers Identity's users and OpenIddict's server and validation over Levee's own stores, on the identity role
    /// (<c>Postgres:Logins:identity</c>). Answers the authentication builder, for an external login (<c>.AddGoogle()</c>).
    /// </summary>
    public static AuthenticationBuilder AddLeveeIdentity(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment,
        Action<LeveeIdentityOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        var options = new LeveeIdentityOptions();
        configure?.Invoke(options);
        // A malformed setting stays unread here, so the start's check names what an issuer must be.
        if (options.Issuer is null && configuration[LeveeIdentityOptions.IssuerSetting] is { Length: > 0 } configured
            && Uri.TryCreate(configured, UriKind.Absolute, out var issuer))
        {
            options.Issuer = issuer;
        }
        var paths = options.Paths;
        IdentityPathChecks.Check(options);
        var (signing, encryption) = Certificates(configuration, environment);

        services.AddKeyedSingleton(IdentitySchema.Login, (_, _) => LeveeDataSource.Create(configuration, environment, IdentitySchema.Login));
        StartChecks.Add(services, IdentityComposedAtStart.Instance);
        // Where the Composition says a supplied scheme's secret is sealed (AddLeveeSchemeSecrets), opened here alone.
        services.TryAddSingleton<SchemeSecretOpener>();
        StartChecks.Add(services, SchemeSecretsAtStart.Instance);
        StartChecks.Add(services, IdentityCeilingAtStart.Instance);
        StartChecks.Add(services, IdentityPoolAtStart.Instance);
        StartChecks.Add(services, SignInStoreAtStart.Instance);
        RouteClashes.Register(services);
        if (options.ThirdParty is { Registers: true })
        {
            CredentialKindUsed.Add(services, new(CredentialLeads.ThirdPartyClient, nameof(CredentialLeads.ThirdPartyClients), $"registers clients at {paths.Register} (DynamicRegistration())"));
        }
        services.AddLeveeSeparateContext<LeveeUsersDb>((provider, o) => Stores.Users(o, provider.GetRequiredKeyedService<NpgsqlDataSource>(IdentitySchema.Login)));
        services.AddLeveeSeparateContext<LeveeIdentityServerDb>((provider, o) => Stores.Server(o, provider.GetRequiredKeyedService<NpgsqlDataSource>(IdentitySchema.Login)));

        var methods = options.SignIn;
        services.AddSingleton(options);
        services.AddSingleton(methods);
        // A code's delivery captured under dotnet levee dev is shown only to the collector's /codes lookup.
        foreach (var codes in new[] { methods.Email, methods.Sms })
        {
            if (codes is not null)
            {
                services.AddSingleton(new CodeBearingOperation(codes.Operation));
            }
        }
        services.TryAddSingleton(TimeProvider.System);
        var identity = services.AddIdentityCore<IdentityUser>(o =>
            {
                o.Lockout.AllowedForNewUsers = true;
                o.User.RequireUniqueEmail = false;
                options.Identity?.Invoke(o);
                o.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
            })
            .AddEntityFrameworkStores<LeveeUsersDb>()
            .AddSignInManager<LockingSignInManager>();
        if (methods.PasswordsDeclared)
        {
            // A reset is a token Identity issues and checks itself, after a fresh code proved who asks.
            identity.AddTokenProvider<DataProtectorTokenProvider<IdentityUser>>(TokenOptions.DefaultProvider);
            if (methods.SecondFactorProvider == TokenOptions.DefaultAuthenticatorProvider)
            {
                // Identity's own, unless the app mapped one of its own under the name: its options were configured first.
                services.TryAddTransient<AuthenticatorTokenProvider<IdentityUser>>();
                services.Configure<IdentityOptions>(o => o.Tokens.ProviderMap.TryAdd(TokenOptions.DefaultAuthenticatorProvider,
                    new TokenProviderDescriptor(typeof(AuthenticatorTokenProvider<IdentityUser>))));
            }
        }
        else
        {
            // No password is declared, so none is hashed, stored, or checked: not by a page, not by a call of the app's.
            services.Replace(ServiceDescriptor.Scoped<IPasswordHasher<IdentityUser>, RefusingPasswordHasher>());
        }
        // Every request of the provider's own pages is checked against the account's stamp, so a cookie an account change
        // ended (a guest promoted, a password reset) ends on its next page, not half an hour later.
        services.Configure<SecurityStampValidatorOptions>(o => o.ValidationInterval = TimeSpan.Zero);
        services.AddScoped<SignInCodeStore>();
        services.AddScoped<GuestStore>();
        services.AddScoped<Registrations>();
        services.AddScoped<WebSessions>();
        services.TryAddSingleton<WebClients>();
        services.AddScoped<SecretComparison>();
        services.AddScoped<CodeDeliveries>();
        services.AddScoped<GuestMoveStore>();
        services.AddScoped<SignInChallengeStore>();
        services.AddScoped<FirstPartyClients>();
        services.AddScoped<GuestMoves>();
        // Every Host that revokes a consent ends a staff connection's row first, whether or not it takes third-party clients now.
        services.AddScoped<StaffConnectionEnds>();
        services.AddScoped<SignInDecisions>();
        services.TryAddSingleton<StaffUnit>();
        services.AddScoped<TokenHolds>();
        services.AddScoped<AccountEndings>();
        services.AddScoped<IProviderEndings>(sp => sp.GetRequiredService<AccountEndings>());
        services.TryAddScoped<IEndedPartitions, TombstoneEndedPartitions>();
        // Staff approve the destructive calls their callers ask for here, where they sign in.
        services.AddScoped<IApprovals, StaffApprovals>();
        services.TryAddSingleton<StaffApprovalUnit>();
        services.AddScoped<StaffOnPages>();
        services.AddScoped<StaffServed>();
        services.AddScoped<IGuestWrites, GuestWrites>();
        services.AddScoped<SessionEnds>();
        services.AddScoped<Provisionings>();
        services.AddScoped<ClientAdmissions>();
        services.AddSingleton<IPostConfigureOptions<OpenIddict.Server.OpenIddictServerOptions>, ClientScopes>();
        services.TryAddSingleton<RegisteredClientUnit>();
        services.AddHttpContextAccessor();
        services.TryAddScoped<IRequestCredential, IdentityRequestCredential>();
        services.AddScoped<Accounts>();
        services.AddScoped<InviteOnlyAdmission>();
        services.AddScoped<LoginEvidence>();
        services.AddScoped<IVerifiedAddresses, IdentityVerifiedAddresses>();
        services.AddScoped<IAddressHolders, IdentityAddressHolders>();
        services.AddScoped<ICallerAccount, IdentityCallerAccount>();
        services.AddHostedService<IdentitySweep>();
        services.TryAddSingleton<SweepTurns>();
        services.TryAddSingleton<HeldConnections>();
        LeveePostgresServiceCollectionExtensions.HostStartedAt(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckServiceOptions>, SignInHealthChecks>());
        services.AddHostedService<SignInMethodsAtStart>();
        services.AddRazorPages(o => SignInPages.Compose(o, methods, options.ThirdParty is not null, paths, options.Pages)).ConfigureApplicationPartManager(parts =>
        {
            var own = typeof(Stores).Assembly;
            if (!parts.ApplicationParts.OfType<Microsoft.AspNetCore.Mvc.ApplicationParts.CompiledRazorAssemblyPart>().Any(p => p.Assembly == own))
            {
                parts.ApplicationParts.Add(new Microsoft.AspNetCore.Mvc.ApplicationParts.CompiledRazorAssemblyPart(own));
            }
            if (!parts.ApplicationParts.OfType<Microsoft.AspNetCore.Mvc.ApplicationParts.AssemblyPart>().Any(p => p.Assembly == own))
            {
                parts.ApplicationParts.Add(new Microsoft.AspNetCore.Mvc.ApplicationParts.AssemblyPart(own));
            }
        });

        if (options.Pages.Any)
        {
            // An app's own page is a component, rendered as an endpoint's result is.
            services.AddRazorComponents();
        }

        OpenIddictServerBuilder? composedServer = null;
        services.AddOpenIddict()
            .AddCore(o =>
            {
                o.UseEntityFrameworkCore().UseDbContext<LeveeIdentityServerDb>();
                if (options.ThirdParty is not null)
                {
                    o.ReplaceApplicationManager(typeof(ThirdPartyApplications<>));
                }
            })
            .AddServer(o =>
            {
                // Relative, so each is under the issuer, or the mount the request came through.
                o.SetAuthorizationEndpointUris(paths.Authorize[1..])
                    .SetTokenEndpointUris(paths.Token[1..])
                    .SetEndSessionEndpointUris(paths.EndSession[1..])
                    .SetRevocationEndpointUris(paths.Revoke[1..])
                    .SetDeviceAuthorizationEndpointUris(paths.Device[1..])
                    .SetEndUserVerificationEndpointUris(new SignInPages(paths).Device[1..])
                    .SetJsonWebKeySetEndpointUris(paths.Keys[1..]);
                o.AllowAuthorizationCodeFlow().RequireProofKeyForCodeExchange().AllowRefreshTokenFlow().AllowClientCredentialsFlow().AllowDeviceAuthorizationFlow();
                if (methods.Guest is not null)
                {
                    // A native app's guest, offered only where guests are declared, to a client registered for it.
                    o.AllowCustomFlow(IdentityEndpoints.GuestGrant);
                    o.AddEventHandler(GuestsTooMany.Descriptor);
                }
                if (methods.Codes)
                {
                    // A first-party client's verification redeemed for a sign-in, offered only where codes are declared.
                    o.AllowCustomFlow(FirstPartyClients.Grant);
                    o.AddEventHandler(RoutedElsewhere.Descriptor);
                    o.AddEventHandler(Uninvited.Descriptor);
                }
                LeveeIntrospection.Compose(o, paths.Introspect[1..]);
                o.AddEventHandler(IssuedGrant.Descriptor);
                o.AddEventHandler(IssuedGrant.Verification);
                // Revoking a session's refresh token ends the session: its authorization, and every refresh token under it.
                o.AddEventHandler(EndSignInWithRefreshToken.Descriptor);
                o.AddEventHandler(EndStaffConnectionWithRefreshToken.Descriptor);
                o.AddEventHandler(RevokeSessionWithRefreshToken.Descriptor);
                o.AddEventHandler(EndSessionHint.Descriptor);
                o.AddEventHandler(AcceptedHint.Descriptor);
                o.AddEventHandler(WebRefreshes.Answered.Descriptor);
                o.AddEventHandler(WebRefreshes.Record.Descriptor);
                o.AddEventHandler(DeviceCodeTries.Descriptor);
                o.AddEventHandler(RegisteredClientCopies.Descriptor);
                o.AddEventHandler(HeldTokens.Introspected);
                o.AddEventHandler(ClientScopesUnlisted.Descriptor);
                o.AddEventHandler(IdentityDiscovery.Descriptor);
                o.AddEventHandler(IssuersDiscovery.Descriptor);
                o.AddEventHandler(LeveesOwnRefusal.Descriptor);
                o.AddEventHandler(ProviderErrorPage<OpenIddict.Server.OpenIddictServerEvents.ApplyAuthorizationResponseContext>.Descriptor);
                o.AddEventHandler(ProviderErrorPage<OpenIddict.Server.OpenIddictServerEvents.ApplyEndSessionResponseContext>.Descriptor);
                composedServer = o;
                o.RegisterScopes(Scopes.OpenId, Scopes.Profile, Scopes.OfflineAccess);
                o.SetAccessTokenLifetime(options.AccessTokenLifetime).SetRefreshTokenLifetime(options.RefreshTokenLifetime)
                    // A refresh token redeemed again this soon (a web's other replica, at the same moment) is honored, not taken for a replay.
                    .SetRefreshTokenReuseLeeway(RefreshTokenReuse);
                if (options.Issuer is { } issuer)
                {
                    o.SetIssuer(issuer);
                    if (issuer.AbsolutePath.TrimEnd('/') is { Length: > 0 } mount)
                    {
                        // RFC 8414's form for an issuer with a path, asked at the origin's root, which a proxy forwards here as it is.
                        o.SetConfigurationEndpointUris(".well-known/openid-configuration", ".well-known/oauth-authorization-server",
                            ".well-known/oauth-authorization-server" + mount);
                    }
                }
                // Every one validates (and decrypts); OpenIddict signs (and encrypts) with the valid one that expires last.
                foreach (var certificate in signing)
                {
                    o.AddSigningCertificate(certificate);
                }
                foreach (var certificate in encryption)
                {
                    o.AddEncryptionCertificate(certificate);
                }
                var host = o.UseAspNetCore().EnableAuthorizationEndpointPassthrough().EnableTokenEndpointPassthrough().EnableEndSessionEndpointPassthrough()
                    .EnableEndUserVerificationEndpointPassthrough();
                if (environment.IsDevelopment())
                {
                    host.DisableTransportSecurityRequirement();
                }
            })
            .AddValidation(o =>
            {
                o.UseLocalServer();
                o.AddAudiences(Audience);
                // A token is read against whatever it's held to (its guest, its registered client, its staff grant, its session) as
                // it's used, so what's revoked stops at once.
                o.AddEventHandler(HeldTokens.Validated);
                // The Authorization header alone: reading a form body for one would consume a callback's bytes its signature is over.
                o.UseAspNetCore().DisableAccessTokenExtractionFromBodyForm().DisableAccessTokenExtractionFromQueryString();
                if (options.ThirdParty is not null)
                {
                    ThirdPartyComposition.Add(services, options, composedServer!, o);
                }
            });
        if (options.ThirdParty is null)
        {
            services.AddHostedService<ResourcesUntaken>();
        }

        // The bearer token is an operation's caller; Identity's cookies are its own pages' alone.
        var authentication = services.AddAuthentication(o =>
        {
            o.DefaultScheme = Scheme;
            o.DefaultAuthenticateScheme = Scheme;
            o.DefaultChallengeScheme = Scheme;
            o.DefaultForbidScheme = Scheme;
            // An external provider's callback signs in to Identity's external cookie, which the ExternalLogin page reads.
            o.DefaultSignInScheme = IdentityConstants.ExternalScheme;
        });
        services.AddScoped<ExternalSchemes>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<OpenIdConnectOptions>, AddressRoutes.OpenIdConnectHint>());
        services.AddScoped<AddressRoutes>();
        if (methods.Source is not null)
        {
            services.Replace(ServiceDescriptor.Singleton<IAuthenticationSchemeProvider, SuppliedSchemeProvider>());
            services.TryAddSingleton<SuppliedSchemeOptions>();
            services.TryAddSingleton<IEndpointResolver, DnsEndpointResolver>();
            services.TryAddSingleton<EndpointGuard>();
            services.TryAddSingleton(provider => new SuppliedSchemeWire(localhost => GuardedTransport.Make(provider.GetRequiredService<EndpointGuard>(), localhost)));
            // What AddOpenIdConnect adds at start, for handlers whose options are built as the app runs.
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<OpenIdConnectOptions>, OpenIdConnectPostConfigureOptions>());
        }
        DevSignInComposition.Add(services, configuration, environment, methods, options.Variables);
        authentication.AddIdentityCookies(cookies =>
        {
            cookies.ApplicationCookie?.Configure(o =>
            {
                var pages = new SignInPages(paths);
                o.LoginPath = pages.Login;
                o.LogoutPath = pages.Logout;
                o.AccessDeniedPath = pages.AccessDenied;
                // Never renewed: a renewal is written whatever the browser holds when its answer arrives, so one answered after another
                // tab's sign-in (a person's, or someone else's) would write this cookie back over it. A sign-in lasts its own lifetime.
                o.SlidingExpiration = false;
                o.Events.OnValidatePrincipal = async context =>
                {
                    // A native app's guest carried into a 0.14 sign-in, a shape no sign-in writes now: no one's, its cookie left as
                    // it is, since this request may have been sent before a person's sign-in wrote over it.
                    if (context.Properties.Items.ContainsKey("levee.until"))
                    {
                        context.RejectPrincipal();
                        return;
                    }
                    var guest = Accounts.IsGuest(context.Properties);
                    // A guest moved or swept is no one's, from the moment its move is recorded done, ahead of its account's removal; its
                    // cookie left as it is, as above.
                    if (guest && (context.Principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value is not { Length: > 0 } subject
                        || await context.HttpContext.RequestServices.GetRequiredService<GuestStore>().FindAsync(subject, context.HttpContext.RequestAborted) is not { Live: true }))
                    {
                        context.RejectPrincipal();
                        return;
                    }
                    // A sign-in ended for every client (its web revoked it, it signed out elsewhere) signs no one in here either;
                    // who it was is kept for this request alone, so the sign-out it's ending in still names it. Its cookie is left,
                    // not deleted: this request may have been sent before the cookie that replaced it was written, and answered after.
                    if (context.Properties.Items.TryGetValue(Accounts.SignInId, out var session) && session is { Length: > 0 }
                        && await context.HttpContext.RequestServices.GetRequiredService<SessionEnds>().EndedAsync(session, context.HttpContext.RequestAborted))
                    {
                        EndedCookie.Keep(context.HttpContext);
                        context.RejectPrincipal();
                        return;
                    }
                    // A guest's cookie isn't checked against a stamp: a guest holds no credential to change, and its web holds it, not
                    // this cookie.
                    if (guest)
                    {
                        return;
                    }
                    // An account ended signs no one in, from its ending's commit; after its finisher, the stamp finds no account either.
                    var userId = context.HttpContext.RequestServices.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity.UserIdClaimType;
                    if (context.Principal?.FindFirst(userId)?.Value is { Length: > 0 } person
                        && await context.HttpContext.RequestServices.GetRequiredService<AccountEndings>().EndedAsync(person, context.HttpContext.RequestAborted))
                    {
                        context.RejectPrincipal();
                        return;
                    }
                    await StampAsync(context);
                };
            });
        });
        authentication.AddScheme<AuthenticationSchemeOptions, IdentitySessionHandler>(LeveeIdentitySession.Scheme, null,
            o => (o.ForwardChallenge, o.ForwardForbid) = (IdentityConstants.ApplicationScheme, IdentityConstants.ApplicationScheme));
        authentication.AddPolicyScheme(Scheme, null, o => o.ForwardDefaultSelector = http =>
            IdentityEndpoints.Pages(http.Request.Path, options) ? IdentityConstants.ApplicationScheme
            // A scheme the Host activates beside this one (an API key's, AddLeveeApiKeys) takes the bearer tokens it says are its own;
            // every other is OpenIddict's.
            : http.RequestServices.GetServices<BearerScheme>().FirstOrDefault(b => b.Takes(http.RequestServices, http.Request.Headers.Authorization))?.Scheme
                ?? OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);
        // Every answer of the provider's own schemes is evidence, taken before the Host's transformation sees it.
        LeveeEvidence.Produce(services, OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme, EvidenceKind.Credential);
        LeveeEvidence.Produce(services, IdentityConstants.ApplicationScheme, EvidenceKind.Browser);
        LeveeEvidence.Produce(services, IdentityConstants.ExternalScheme, EvidenceKind.External);
        LeveeEvidence.Produce(services, LeveeIdentitySession.Scheme, EvidenceKind.Session);
        LeveeEvidence.Own(services, Scheme);
        LeveeEvidence.Observe(services, EvidenceComposed.Identity);
        // The provider's forms bound to the sign-in its cookie presented, the app's own binding kept beside it, made and disposed
        // by the container as it registered it.
        var forms = services.LastOrDefault(d => d.ServiceType == typeof(IAntiforgeryAdditionalDataProvider) && !d.IsKeyedService);
        var own = new object();
        if (forms is not null)
        {
            services.Remove(forms);
            services.Add(LeveeEvidence.Keyed(forms, own));
        }
        var bound = new ServiceDescriptor(typeof(IAntiforgeryAdditionalDataProvider), provider => new BrowserBoundForms(provider.GetRequiredService<LeveeIdentityOptions>(),
            forms is null ? null : provider.GetRequiredKeyedService<IAntiforgeryAdditionalDataProvider>(own)), forms?.Lifetime ?? ServiceLifetime.Singleton);
        services.Add(bound);
        ((EvidenceRegistration)services.Single(d => d.ServiceType == typeof(EvidenceRegistration)).ImplementationInstance!).Forms.Add(bound);
        return authentication;
    }

    /// <summary>
    /// Identity's security stamp check, writing no cookie: a stale one is rejected and left, a good one isn't renewed. Either
    /// write is blind to what the browser holds when the answer arrives, so a request sent before another tab's sign-in and
    /// answered after it would delete that sign-in's cookie, or write this one back over it.
    /// </summary>
    private static async Task StampAsync(CookieValidatePrincipalContext context)
    {
        var services = context.HttpContext.RequestServices;
        var options = services.GetRequiredService<IOptions<SecurityStampValidatorOptions>>().Value;
        var now = (options.TimeProvider ?? services.GetRequiredService<TimeProvider>()).GetUtcNow();
        if (context.Properties.IssuedUtc is { } issued && now - issued <= options.ValidationInterval)
        {
            return;
        }
        var signIn = services.GetRequiredService<SignInManager<IdentityUser>>();
        if (await signIn.ValidateSecurityStampAsync(context.Principal) is not { } user)
        {
            context.RejectPrincipal();
            return;
        }
        var refreshed = new SecurityStampRefreshingPrincipalContext { CurrentPrincipal = context.Principal, NewPrincipal = await signIn.CreateUserPrincipalAsync(user) };
        if (options.OnRefreshingPrincipal is { } refreshing)
        {
            await refreshing(refreshed);
        }
        // The app's hook has the last word, as under Identity's own check: a principal of its own, or none.
        if (refreshed.NewPrincipal is { } principal)
        {
            context.ReplacePrincipal(principal);
        }
        else
        {
            context.RejectPrincipal();
        }
    }

    private static (IReadOnlyList<X509Certificate2> Signing, IReadOnlyList<X509Certificate2> Encryption) Certificates(IConfiguration configuration,
        IHostEnvironment environment)
    {
        if (environment.IsDevelopment() && Paths(configuration, "Signing").Count == 0)
        {
            return ([DevelopmentCertificates.Load(environment.ApplicationName, "signing", X509KeyUsageFlags.DigitalSignature)],
                [DevelopmentCertificates.Load(environment.ApplicationName, "encryption", X509KeyUsageFlags.KeyEncipherment)]);
        }
        return (Load(configuration, "Signing", environment), Load(configuration, "Encryption", environment));
    }

    /// <summary>
    /// A purpose's certificates: <c>Identity:{purpose}:Path</c>, and each of <c>Identity:{purpose}:0:Path</c>, <c>:1:Path</c>
    /// and on, so a new one is added beside the one it replaces and the old taken out once nothing it issued is still honored.
    /// </summary>
    private static IReadOnlyList<X509Certificate2> Load(IConfiguration configuration, string purpose, IHostEnvironment environment)
    {
        var paths = Paths(configuration, purpose);
        if (paths.Count == 0)
        {
            throw new InvalidOperationException(IdentityChecks.CertificateUnset.Format(purpose, environment.EnvironmentName));
        }
        var loaded = paths.Select(p => (p.Path, Certificate: Read(p.Key, p.Path, p.Password))).ToList();
        // OpenIddict orders the certificates once, as it starts, and uses the valid one that expires last (of two together, the
        // one given first): none valid only from later and the newest outliving the rest is what keeps "the newest signs" true;
        // an older one expired is never that one, so it's tolerated.
        var now = DateTime.Now;
        if (loaded.FirstOrDefault(c => c.Certificate.NotBefore > now) is { Path: not null } staged)
        {
            throw new InvalidOperationException(IdentityChecks.CertificateStaged.Format(purpose, staged.Path,
                staged.Certificate.NotBefore.ToUniversalTime().ToString("u", System.Globalization.CultureInfo.InvariantCulture)));
        }
        var newest = loaded.OrderByDescending(c => c.Certificate.NotBefore).ThenByDescending(c => c.Certificate.NotAfter).First();
        if (loaded.FirstOrDefault(c => c.Certificate != newest.Certificate && c.Certificate.NotAfter >= newest.Certificate.NotAfter) is { Path: not null } outliving)
        {
            throw new InvalidOperationException(IdentityChecks.CertificateOutlived.Format(purpose, outliving.Path, newest.Path));
        }
        return [.. loaded.Select(c => c.Certificate)];
    }

    private static X509Certificate2 Read(string key, string path, string? password)
    {
        try
        {
            return X509CertificateLoader.LoadPkcs12FromFile(path, password);
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(IdentityChecks.CertificateUnreadable.Format(key, path, e.Message), e);
        }
    }

    private static List<(string Key, string Path, string? Password)> Paths(IConfiguration configuration, string purpose)
    {
        var section = configuration.GetSection($"Identity:{purpose}");
        return [.. new[] { section }.Concat(section.GetChildren().Where(c => int.TryParse(c.Key, out _)).OrderBy(c => int.Parse(c.Key, System.Globalization.CultureInfo.InvariantCulture)))
            .Where(c => !string.IsNullOrEmpty(c["Path"]))
            .Select(c => (c.Path, c["Path"]!, c["Password"]))];
    }
}

/// <summary>How each store connects: the identity role's data source, its migrations recorded in a table of its own.</summary>
internal static class Stores
{
    /// <summary>
    /// Identity's schema version (3, which keeps passkeys), which its context reads from the options of the services it's
    /// made with: the Host's set it, and the owner's migrations, made with none, are given these.
    /// </summary>
    public static IServiceProvider Versioned { get; } = new ServiceCollection()
        .Configure<IdentityOptions>(o => o.Stores.SchemaVersion = IdentitySchemaVersions.Version3).BuildServiceProvider();

    public static void Users(DbContextOptionsBuilder options, NpgsqlDataSource source) =>
        Quiet(options.UseNpgsql(source, n => n.MigrationsHistoryTable(IdentitySchema.UsersHistory, IdentitySchema.Name)));

    public static void Server(DbContextOptionsBuilder options, NpgsqlDataSource source)
    {
        Quiet(options.UseNpgsql(source, n => n.MigrationsHistoryTable(IdentitySchema.ServerHistory, IdentitySchema.Name)));
        options.UseOpenIddict();
    }

    // Sign-in's own SQL (its sweep every ten minutes, each page's reads) is Levee's, not the app's to read at Information; a
    // command that fails still logs.
    private static DbContextOptionsBuilder Quiet(DbContextOptionsBuilder options) =>
        options.ConfigureWarnings(w => w.Log((Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuted, LogLevel.Debug)));
}

/// <summary>
/// Identity's sign-in, every password check of which counts towards lockout: its default pages pass
/// <c>lockoutOnFailure: false</c>, which would leave a password open to guessing.
/// </summary>
internal sealed class LockingSignInManager(UserManager<IdentityUser> users, IHttpContextAccessor http, IUserClaimsPrincipalFactory<IdentityUser> claims,
    IOptions<IdentityOptions> options, ILogger<SignInManager<IdentityUser>> logger, IAuthenticationSchemeProvider schemes, IUserConfirmation<IdentityUser> confirmation,
    AccountEndings endings)
    : SignInManager<IdentityUser>(users, http, claims, options, logger, schemes, confirmation)
{
    public override Task<SignInResult> PasswordSignInAsync(IdentityUser user, string password, bool isPersistent, bool lockoutOnFailure) =>
        base.PasswordSignInAsync(user, password, isPersistent, lockoutOnFailure: true);

    public override Task<SignInResult> CheckPasswordSignInAsync(IdentityUser user, string password, bool lockoutOnFailure) =>
        base.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);

    /// <summary>An account ended signs in no way at all, from its ending's commit: every way in and every grant asks this.</summary>
    public override async Task<bool> CanSignInAsync(IdentityUser user) =>
        !await endings.EndedAsync(user.Id, CancellationToken.None) && await base.CanSignInAsync(user);
}

/// <summary>
/// The hasher where no password is declared: it hashes none and verifies none, so no password's hash is stored, and one
/// stored before (an installation adopted) never signs anyone in.
/// </summary>
internal sealed class RefusingPasswordHasher : IPasswordHasher<IdentityUser>
{
    public string HashPassword(IdentityUser user, string password) =>
        throw new InvalidOperationException(IdentityChecks.PasswordUndeclared.Format());

    public PasswordVerificationResult VerifyHashedPassword(IdentityUser user, string hashedPassword, string providedPassword) =>
        PasswordVerificationResult.Failed;
}

internal static class IdentityChecks
{
    public static readonly RunTimeCheck PasswordUndeclared = new("Security",
        "A password was set, and the Host's sign-in declares no passwords, so none is hashed or stored. "
        + "Fix: declare them where the Host composes sign-in, " + HostComposition.SignInWith("o.SignIn.Passwords()") + ", or sign people in "
        + "the ways it declares (a passkey, a code).");

    public static readonly RunTimeCheck UnfinishedMerges = new("Sign-in",
        "A guest's merge 0.14 decided isn't finished ({0}), and this release finishes none, so the upgrade stops before anything is migrated. "
        + "Fix: run 0.14 until its sweep has finished them (select subject, member, decided_at from identity.levee_guests where member is not null "
        + "and promoted_at is null and deleted_at is null returns none), then deploy again; one 0.14 logged at Error as too old to send is an "
        + "operator's to settle under 0.14 first.");

    public static readonly StartupCheck CertificateOutlived = new("Security",
        "Sign-in's {0} certificate {1} expires no sooner than {2}, the one valid from last, so {1} would be the one in use. "
        + "Fix: replace {2} with one that expires after every other, or take {1} out of Identity:{0} once nothing it issued is still honored.");

    public static readonly StartupCheck CertificateStaged = new("Security",
        "Sign-in's {0} certificate {1} isn't valid until {2}, and OpenIddict chooses the certificate it uses once, as the Host starts, "
        + "so a Host started before then would never move to it. "
        + "Fix: add {1} to Identity:{0} once it's valid, and restart or deploy the Host; the ones beside it keep validating what they issued.");

    public static readonly StartupCheck CertificateUnreadable = new("Security",
        "Sign-in couldn't read the certificate {1} that {0}:Path names: {2} "
        + "Fix: a PKCS#12 file the Host can read at {0}:Path, its password at {0}:Password.");

    public static readonly StartupCheck CertificateUnset = new("Security",
        "Sign-in has no {0} certificate (Identity:{0}:Path) in {1}, so it can't issue or read a token. "
        + "Fix: a PKCS#12 file the Host can read, Identity:{0}:Path and Identity:{0}:Password among its settings, its password a secret of the deployment's "
        + "(several, Identity:{0}:0:Path and on, while one replaces another); "
        + "in Development, leave both certificates unset and a development pair is made and kept for the app.");

    public static readonly StartupCheck PoolUnderTwo = new("Postgres connections",
        "The {0} login's data source pools {1} connection for sign-in, and a web's refresh holds one in its session's turn while "
        + "its checks take another, so every refresh would wait out Npgsql's timeout and fail. Fix: a Maximum Pool Size of 2 or more "
        + "on the data source registered for it (its builder's ConnectionStringBuilder.MaxPoolSize, or Maximum Pool Size in its "
        + "connection string); where Postgres:Logins:{0}:MaxConnections holds it, 3 or more, one kept beside an operation's.");

    public static readonly StartupCheck CeilingUnderLeast = new("Postgres connections",
        "The {0} login's data source pools {1} connections for sign-in, and with third-party clients or guests it needs {3} at least: "
        + "one its sweep holds for its whole run while it takes another, one a consent holds for its "
        + "turn while it takes another, and one the two take in turn; what holds one while it takes another is admitted one fewer at once "
        + "than the pool, so under that a consent's turn waits out the sweep's whole run. Fix: Postgres:Logins:{0}:MaxConnections={2} or more (Postgres__Logins__{0}__MaxConnections), one kept "
        + "beside an operation's and {3} for sign-in, and one more for each consent or web refresh to run at once beyond the first; a data source "
        + "registered in the default's place leaves its Maximum Pool Size at {3} or more.");
}
