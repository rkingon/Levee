# Sign-in

## Levee decides

Who the caller is stays the app's: an identity provider signs people in, ASP.NET Core's authentication carries what it
issued, and the Host's one delegate turns the claims into the app's principal. Levee holds where each part goes (the
web's session, the Host's validation, a library's tables in a context of their own) and leaves each to a library, so an
app writes no credential table of its own, no token hashed by hand, no operation that checks a password.

## You write

The web signs its user in with its cookie over OpenID Connect, keeping the tokens the sign-in got:

<!-- snippet: web-sign-in -->
```csharp
// The sign-in is the app's own: its cookie over the identity provider, saving the access token ForwardAccessToken sends.
builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
    })
    .AddCookie(options => options.SlidingExpiration = false) // the session ends with its sign-in's tokens, never sliding past them
    .AddOpenIdConnect(options =>
    {
        options.Authority = builder.Configuration["Identity:Authority"];
        options.ClientId = builder.Configuration["Identity:ClientId"];
        options.ClientSecret = builder.Configuration["Identity:ClientSecret"];
        options.ResponseType = "code";
        options.SaveTokens = true;
        options.MapInboundClaims = false;
        options.UseTokenLifetime = true;
    });
```
<!-- end-snippet -->

It sends the access token with each platform call, only for a caller who signed in, so what anyone may do still goes
through as no one:

<!-- snippet: web-forward-token -->
```csharp
// The platform makes the caller from the token, so the web never decides who it is.
internal sealed class ForwardAccessToken(IHttpContextAccessor accessor) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (accessor.HttpContext is { } http && await http.GetTokenAsync("access_token") is { } token)
        {
            request.Headers.Authorization = new("Bearer", token);
        }
        return await base.SendAsync(request, cancellationToken);
    }
}
```
<!-- end-snippet -->

The Host validates the token with its own authentication, against the provider's keys:

<!-- snippet: host-sign-in -->
```csharp
// The access token a web's sign-in saved and forwards, validated against the identity provider; its claims keep their names.
builder.Services.AddAuthentication().AddJwtBearer(options =>
{
    options.Authority = builder.Configuration["Identity:Authority"];
    options.Audience = builder.Configuration["Identity:Audience"];
    options.MapInboundClaims = false;
});
```
<!-- end-snippet -->

And makes the principal from its claims, in the delegate `MapLeveeOperations` takes ([the Host](operations.md#you-write)):

<!-- snippet: principals -->
```csharp
// Public, as a principal the Host's tests send as is.
public sealed record Member(string Subject, string Tenant) : Principal(Subject);

internal sealed record Operator(string Subject) : Principal(Subject)
{
    // The company's own staff: what their work is recorded as, and left out of a drain of what customers did.
    public override SubjectKind Kind => SubjectKind.Operator;
}

internal static class Authentication
{
    // Who the request runs as, from what the Host's authentication verified; null answers 401. The subject is kept in the
    // audit as it is, so it's an opaque id (the token's sub), never an email or a name.
    public static Principal? Principal(HttpContext http)
    {
        if (http.User.Identity?.IsAuthenticated != true)
        {
            return new AnonymousPrincipal();
        }
        if (http.User.FindFirstValue("sub") is not { } subject || string.IsNullOrWhiteSpace(subject))
        {
            return null;
        }
        if (http.User.IsInRole("operator"))
        {
            return new Operator(subject);
        }
        return http.User.FindFirstValue("tenant") is { } tenant && !string.IsNullOrWhiteSpace(tenant) ? new Member(subject, tenant) : null;
    }
}
```
<!-- end-snippet -->

The two halves meet at the claims: the provider names them (`sub`, `tenant`, `role`), the token carries them, and
`Authentication.Principal` reads them. Levee names none of them. Swapping the provider, or replacing Development's
stand-in, changes the registrations at either end and nothing between.

## The provider

Which provider signs people in is the app's choice:

- **An external one** (a hosted identity service, the company's single sign-on): the web's `Identity:Authority` is its
  URL, the Host's `JwtBearer` above validates against it, and the app keeps no credential at all.
- **The app's own:** ASP.NET Core Identity keeps the users and checks their passwords, and OpenIddict issues the web its
  tokens. Both run in the Host, where sign-in stays ([held](decisions/sign-in-endpoints-stay-in-the-host.md)).

The app's own provider keeps tables, so each library's are a separate context
([Outside an operation](postgres.md#outside-an-operation)), named for its library and mapping that library's entities
alone: OpenIddict's applications and tokens in one, Identity's users in another, never the app's own context.

<!-- snippet: users-context -->
```csharp
// ASP.NET Core Identity's entities are its Stores assembly's, so that's the library this context names.
[SeparateContext("Microsoft.Extensions.Identity.Stores")]
public sealed class UsersDb(DbContextOptions<UsersDb> options) : IdentityDbContext<IdentityUser>(options)
{
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.HasDefaultSchema("identity");
    }
}
```
<!-- end-snippet -->

Both connect as the `identity` role, which the owner grants their schema and nothing of the app's:

<!-- snippet: separate-context-registration -->
```csharp
public static IServiceCollection AddIdentityStore(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment) =>
    services
        .AddKeyedSingleton("identity", (_, _) => LeveeDataSource.Create(configuration, environment, "identity")) // a role of its own
        .AddLeveeSeparateContext<IdentityDb>((provider, o) => o.UseNpgsql(provider.GetRequiredKeyedService<NpgsqlDataSource>("identity")))
        .AddLeveeSeparateContext<UsersDb>((provider, o) => o.UseNpgsql(provider.GetRequiredKeyedService<NpgsqlDataSource>("identity")));
```
<!-- end-snippet -->

OpenIddict's validation takes `JwtBearer`'s place on the Host, since it validates the tokens its own server issued:

<!-- snippet: identity-provider -->
```csharp
// Identity checks the password on its own sign-in page; OpenIddict issues the web its tokens and validates each one
// the web forwards.
public static IServiceCollection AddIdentityProvider(this IServiceCollection services, IConfiguration configuration)
{
    services.AddIdentity<IdentityUser, IdentityRole>().AddEntityFrameworkStores<UsersDb>().AddDefaultUI().AddDefaultTokenProviders();
    services.AddRazorPages();
    services.AddOpenIddict()
        .AddCore(o => o.UseEntityFrameworkCore().UseDbContext<IdentityDb>())
        .AddServer(o =>
        {
            o.SetAuthorizationEndpointUris("connect/authorize").SetTokenEndpointUris("connect/token");
            o.AllowAuthorizationCodeFlow().RequireProofKeyForCodeExchange();
            o.RegisterScopes(Scopes.Profile);
            o.AddSigningCertificate(X509CertificateLoader.LoadPkcs12FromFile(configuration["Identity:Signing:Path"]!, configuration["Identity:Signing:Password"]))
                .AddEncryptionCertificate(X509CertificateLoader.LoadPkcs12FromFile(configuration["Identity:Encryption:Path"]!, configuration["Identity:Encryption:Password"]));
            o.UseAspNetCore().EnableAuthorizationEndpointPassthrough();
        })
        .AddValidation(o =>
        {
            o.UseLocalServer();
            o.UseAspNetCore();
        });
    // AddIdentity makes its cookie the default; an operation's caller is the bearer token a web forwards, and the
    // cookie is the sign-in page's alone.
    services.AddAuthentication(o =>
    {
        o.DefaultAuthenticateScheme = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme;
        o.DefaultChallengeScheme = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme;
    });
    return services;
}
```
<!-- end-snippet -->

The one endpoint the app writes is OpenIddict's authorization endpoint: who signed in becomes the claims the access token
carries, named as the principal factory reads them. `app.MapIdentityProvider()` goes after `app.UseAuthentication()`,
beside `MapLeveeOperations`.

<!-- snippet: identity-authorize -->
```csharp
// The sign-in endpoint is the Host's: who Identity's cookie says signed in becomes the claims the access token carries,
// named as the Host's principal factory reads them.
public static void MapIdentityProvider(this WebApplication app)
{
    app.MapRazorPages();
    app.MapMethods("connect/authorize", ["GET", "POST"], async (HttpContext http, UserManager<IdentityUser> users) =>
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("Not an OpenID Connect request.");
        if ((await http.AuthenticateAsync(IdentityConstants.ApplicationScheme)).Principal is not { } signedIn
            || await users.GetUserAsync(signedIn) is not { } user)
        {
            return Results.Challenge(new() { RedirectUri = http.Request.PathBase + http.Request.Path + http.Request.QueryString },
                [IdentityConstants.ApplicationScheme]);
        }
        var identity = new ClaimsIdentity(TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role)
            .SetClaim(Claims.Subject, await users.GetUserIdAsync(user))
            .SetClaim("tenant", (await users.GetClaimsAsync(user)).FirstOrDefault(c => c.Type == "tenant")?.Value)
            .SetClaims(Claims.Role, [.. await users.GetRolesAsync(user)])
            .SetScopes(request.GetScopes())
            .SetDestinations(_ => [Destinations.AccessToken]);
        return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    });
}
```
<!-- end-snippet -->

The rest is the libraries' own, done as each documents it:

- **The web is a client of the provider,** registered once from the Tool as the owner's work
  (`IOpenIddictApplicationManager.CreateAsync`): its id and secret (the web's `Identity:ClientId` and
  `Identity:ClientSecret`), its `/signin-oidc` redirect, the authorization and token endpoints, the code flow with PKCE,
  and the profile scope.
- **The tables** are the libraries' migrations, of `UsersDb` and `IdentityDb`, run by the Tool as the owner
  ([Migrations](postgres.md#migrations)).
- **The sign-in page** is Identity's (`AddDefaultUI`), restyled by overriding its pages, and so are its lockout, its
  password rules and resetting a password.
- **A user's tenant and roles** are Identity's claims and roles (`UserManager.AddClaimAsync`, `AddToRoleAsync`), copied
  into the token by the authorization endpoint. A user who belongs to several tenants is the app's own data, checked by
  an `IAdmission` against a membership row, not a claim the token carries.
- **Adding a user** is an operation like any other write, whose handler calls a port; its adapter calls `UserManager`.
  Identity's store commits on its own, outside the operation's transaction, so it's a [job](jobs.md) when it must
  follow the operation's commit.

## Development

Before the provider is wired, Development stands in for both halves: the web's `AddLeveeDevelopmentSignIn(fields)` and
the Host's `AddLeveeDevelopment()`, each refusing to start anywhere else ([Webs](web.md#signing-in)). The stand-in's
fields are the claims the provider's token will carry, so going to production replaces the two registrations: the web's
forwarding and the Host's `Authentication.Principal` stay as they are.

## What it isn't

A sign-in the app writes itself is an identity provider without a provider's protections:

- **A credential table, its tokens hashed by hand.** A provider keeps a password hash with a cost, lockout, expiry and
  revocation, and rotates its signing keys. A table of digests keeps none of them, and a token that never expires is a
  password the web forwards with every call.
- **An operation that verifies a credential,** sent from the Host's delegate as a principal the Host makes for it. It
  runs before there's a caller, so the access policy never sees who's signing in, and every request pays a transaction
  before its own. The Host's authentication validates a token from the provider's keys, without the database.
- **A session the web makes itself,** from a credential an operation checked. The web's session is the one its
  OpenID Connect handler signs in, holding what the provider issued: no web decides who anyone is
  ([a web is a driving adapter](decisions/a-web-is-a-driving-adapter.md)).

What isn't a person signing in has a shape of its own: a server-to-server client's secret, checked at the Host's token
endpoint ([client credentials](decisions/client-credentials-token-endpoint.md)); an API key issued to a tenant, an
`IScopedPrincipal` ([Security](security.md#your-choice)); a link's token, made a principal scoped to what it opens
([LEVEE021](rules.md#levee021-who-an-operation-runs-as-is-decided-where-the-app-composes)).

## What holds it

- **At start:** Development's stand-ins refuse to start outside Development
  ([startup checks](reference/startup-checks.md#security)); a separate context connecting as the app's role, or mapping
  anything but its library's entities, is refused ([startup checks](reference/startup-checks.md#postgres)).
- **The build:** a principal is made only where the app composes (LEVEE021); a web reaches the platform only through
  `Levee.Client` and does no I/O of its own (LEVEE002, LEVEE012), so it can't read a credential, and its sign-in is
  ASP.NET Core's handlers, whose packages it may reference (LEVEE008); nothing of the app's holds a separate context
  (LEVEE018).
- **At run time:** a principal made with a blank subject is refused as it's made
  ([run-time checks](reference/run-time-checks.md#security)).
- **Where it stops:** a scheme of the app's own (a table, a hash, an operation that compares them) is ordinary code to
  the build. No rule can tell an operation that verifies a credential from one that reads a row
  ([the open decision](decisions/link-route-in-the-host.md) has why), so this page and the brief are what point an agent
  at the provider.

## Your choice

- **The provider:** an external one, or the app's own on Identity and OpenIddict.
- **The claims, and the principal made from them:** `Authentication.Principal`, the app's code; Levee names no claim.
- **The session:** how long the web's cookie lasts within its tokens, and signing out of the cookie and the provider
  both.

## Not here

- [Production sign-in the app writes itself](decisions/production-sign-in-through-an-identity-provider.md): an identity
  provider, external or Identity and OpenIddict in the Host, the principal made from its claims.
- [Sign-in endpoints that run internal operations as a principal taken from the request](decisions/sign-in-endpoints-stay-in-the-host.md):
  in the Host, which authenticates.
- [A server-to-server API's client-credentials token endpoint](decisions/client-credentials-token-endpoint.md): in the
  Host, reading its clients through one internal operation.
- [Reading tables before there's a caller](decisions/reads-before-a-caller-are-internal-operations.md): internal
  operations.
