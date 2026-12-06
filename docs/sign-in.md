# Sign-in

## Levee decides

Sign-in is composed, not assembled: ASP.NET Core Identity keeps the users and checks their passwords, OpenIddict issues and
validates the tokens, and `AddLeveeIdentity` puts both into the Host the same way in every app, their tables a store of
their own on a role of their own, so no connection of the app's reads a password's hash. The token says who signed in and
nothing of where they belong, the mapping from its claims to the app's principal is generated, and an operation sees only
that principal; who belongs to which tenant is the scope's membership ([Security](security.md#a-subject-in-many-scopes)).
It's opt-in: an app that signs no one in (every caller anonymous) references no Levee.Identity, declares no roles and marks
no `[SignedIn]` record, dev makes it no role and no schema, and its operations run as they always did.

## You write

The Host registers sign-in, on the identity role (`Postgres:Logins:identity`):

<!-- snippet: identity-host -->
```csharp
// Sign-in, composed the same way in every app: Identity's users and OpenIddict's tokens, their tables on a role of their own
// (Postgres:Logins:identity), which no connection of the app's reads.
builder.Services.AddLeveeIdentity(builder.Configuration, builder.Environment);
```
<!-- end-snippet -->

and maps its endpoints after `UseAuthentication` and `UseAuthorization`, the caller made from the token by generated code:

<!-- snippet: host -->
```csharp
builder.Services.AddLeveeOperations(builder.Configuration, o => o // generated: the catalog, the dispatcher, every handler and adapter, ports bound
    .Membership(m => m.Role("owner", "owner", "member").Role("member", "member"))); // who belongs to a tenant, and what each role grants
builder.Services.AddLeveePostgres<AppDbContext>();          // the unit of work
builder.Services.AddLeveeOxbow(                            // Oxbow in the operation's transaction, enqueued as the runtime role;
        _ => LeveeDataSource.Create(builder.Configuration, builder.Environment, "jobs"), // its queue worked as the jobs role, never the app's
        o => o.Queues["default"] = new QueueOptions { MaxWorkers = 10 })
    .AddLeveeJobs()                                         // IJobs on top. A process that works no queue runs none of its jobs
    .AddDrains(builder.Configuration, builder.Environment)  // product events, to the app's drains
    .AddArgsEncryption(_ => { });                           // seals what a vendor's delivery keeps, over the key ring every node shares
builder.Services.AddTextsInbox()                            // an organization's texts, read from its line
    .AddAcmeEventsInbox()                                   // Acme's events for a tenant's account, read from its connection
    .AddCmsInbox()                                          // the platform's CMS account, as the system
    .AddSchedulerInbox();                                   // the platform's own scheduler account, as the system
builder.Services.AddSingleton<IAccessPolicy, AccessPolicy>(); // required: the app's authorization

var app = builder.Build();
app.UseAuthentication();                                    // who the request is, before the pipeline asks
app.UseAuthorization();                                     // after it, so Identity's own pages read their cookie first
app.MapLeveeIdentity();                                     // Identity's pages and the token endpoints
app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User)); // the caller, made from the token by generated code
```
<!-- end-snippet -->

The app's principals, one record of each kind a token is issued to, where the app composes; `LeveeSignIn.Principal` is
generated from them ([LEVEE044](rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)):

<!-- snippet: signed-in-principals -->
```csharp
// Who a token the Host's identity provider issued is: one record of each kind, the mapping from the token's claims to
// them generated (LeveeSignIn.Principal).
[SignedIn(Caller.Person)] // a person: where they belong is their memberships, never a claim the token carries
public sealed record Person(string Subject) : Principal(Subject), IMemberPrincipal;

[SignedIn(Caller.Client)] // a tenant's server, its client registered for one scope key, one mode of the tenant
public sealed record TenantClient(string Subject, string ScopeKey) : Principal(Subject), IScopedPrincipal;

[SignedIn(Caller.Platform)] // the platform's own back office
internal sealed record BackOffice(string Subject) : Principal(Subject)
{
    public override SubjectKind Kind => SubjectKind.Operator;
}
```
<!-- end-snippet -->

The Tool sets the store up as the owner, every deploy, after Levee's grants
([Setup, as the owner](postgres.md#setup-as-the-owner)):

<!-- snippet: tool-identity -->
```csharp
// Sign-in's store, every deploy, after Levee's grants: Identity's and OpenIddict's tables as this Levee release ships them,
// the identity role's grants (that schema, and nothing of the app's), and the web the provider signs people in for.
await LeveeIdentitySetup.MigrateAsync(owner, ct);
await using (var identityGrants = new NpgsqlCommand(LeveeIdentitySetup.Grants(identity), connection))
{
    await identityGrants.ExecuteNonQueryAsync(ct);
}
if (web is not null)
{
    await LeveeIdentitySetup.WebClientAsync(owner, web.ClientId, web.Secret, web.Redirect, web.SignedOut, ct);
}
```
<!-- end-snippet -->

The web signs its user in with its cookie over OpenID Connect against the Host, keeping the tokens the sign-in got:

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

and sends the access token with each platform call, only for a caller who signed in, so what anyone may do still goes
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

## What's composed

- **Identity's users:** `IdentityUser`, the same in every app (users are global; what the app keeps about a person is its
  own table, keyed by their subject). Passwords hashed, and rehashed as Identity's hasher moves on; lockout on, and every
  wrong password counts towards it, whatever a page asks; two-factor's token providers; passkeys' storage (Identity's schema
  version 3); external logins, each a scheme the app adds to the builder `AddLeveeIdentity` answers
  (`.AddGoogle(...)`). No Identity roles: membership's roles are the roles.
- **OpenIddict's server:** the authorization code flow with PKCE and refresh tokens for a web, client credentials for a
  server, ending a session and revoking a token. `connect/authorize`, `connect/token`, `connect/endsession` and
  `connect/revoke` are mapped by `MapLeveeIdentity`, with Identity's pages. Its certificates are the deployment's
  (`Identity:Signing:Path` and `Identity:Encryption:Path`, each with its `Password`); in Development, with none set, a
  pair is made once for the app and kept in the user's own application data, so a restart signs no one out.
- **Who a request is:** an operation's caller is the bearer token OpenIddict validates, never a cookie; Identity's cookie
  is its own pages' alone (`/Identity/...` and the authorization endpoint), so no operation can be sent by a page another
  site posts.
- **The token's claims:** Levee's vocabulary, set by its endpoints alone (`LeveeClaims`): `sub`, who it was issued to,
  and `levee_caller`, which kind: `person`, `client` (with `levee_scope`, the scope key it was registered for, mode and all)
  or `platform`. A refresh is refused once its user can't sign in: removed, locked out, or their security stamp moved (a
  password changed, signed out everywhere).
- **The stores:** two contexts of Levee's, Identity's and OpenIddict's, in the `identity` schema, connecting as the identity
  role. `LeveeIdentitySetup.Grants` holds that role to the schema's tables, never their migrations' history and nothing of
  the app's, and Levee's grants never give the app's role the schema, so neither role reaches the other's tables. The
  libraries' migrations ship in Levee.Identity, run by the Tool as the owner: upgrading Levee brings theirs.

## Restyling a page

The sign-in pages are Identity's default UI. An app restyles one the way Identity documents: a page of its own at the
same path in the Host (`Areas/Identity/Pages/Account/Login.cshtml`, with its model), which takes the default's place, and a
`Pages/Shared/_LoginPartial.cshtml` of its own for the links Identity's layout shows (Levee's is empty). A page of the
app's calls Identity's `SignInManager`, which counts every wrong password towards lockout as Levee composes it. Passkeys
are kept by Identity's store and verified by its `SignInManager`; the default UI has no passkey page, so a passkey sign-in
is a page of the app's own, as the Blazor template writes it.

## Clients

What isn't a person signing in is a client the Tool registers, its secret verified by OpenIddict:

- **A web:** `LeveeIdentitySetup.WebClientAsync`, its redirect its `/signin-oidc`: the authorization code flow with
  PKCE, refresh tokens, signing out.
- **A tenant's server:** `ScopedClientAsync(owner, id, secret, scopeKey, ct)`, client credentials, its token the app's
  `[SignedIn(Caller.Client)]` record in that scope key. A key with a mode is one mode: a live credential never reaches test.
  The policy grants it only where `request.Scope.Key` is its `ScopeKey`, whole.
- **The platform's own server:** `PlatformClientAsync`, its token the `[SignedIn(Caller.Platform)]` record, granted what
  the access policy grants it.

Each is made again on every run, its secret the one given, so rotating one is a deploy.

## In development

`dotnet levee dev` makes the identity role for a Host that references Levee.Identity, as it makes the app's
(`Postgres:Logins:identity:Username` where a Host names one, `identity` where none does), gives the Host and the Tool its
login, and grants it the store unless the Tool does (`LeveeIdentitySetup.Grants`). The Tool migrates the store on the run
dev already makes of it. The real sign-in runs in Development too, on development certificates; Development's stand-in
(`AddLeveeDevelopment` on the Host, `AddLeveeDevelopmentSignIn` on the web, [Webs](web.md#signing-in)) stays for an app
whose people sign in with an external provider.

## An external provider

An app whose people sign in elsewhere (a hosted identity service, the company's single sign-on) registers no
Levee.Identity: the Host validates the provider's tokens with `JwtBearer`, and makes the principal from their claims in
a delegate of its own, since Levee doesn't name another provider's claims:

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

A person who belongs to several tenants is still a membership, not a claim: the delegate makes an `IMemberPrincipal`
from `sub`, and the scope's membership decides.

## Adopting an existing installation

An app that wired Identity and OpenIddict itself keeps its users by moving their tables into the `identity` schema before
the Tool's first `LeveeIdentitySetup.MigrateAsync`, and recording Levee's initial migrations as applied in
`identity.levee_identity_users_migrations` and `identity.levee_identity_server_migrations`, so they aren't made again;
Identity's roles and a tenant claim become memberships, granted once by the Tool (`LeveeOwner.GrantMembershipAsync`).

## What holds it

- **The build:** Identity's and OpenIddict's managers and stores, wherever an operation runs
  ([LEVEE043](rules.md#levee043-sign-in-is-the-hosts)); a signed-in record of the wrong shape, two of a kind, or outside
  where the app composes
  ([LEVEE044](rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)); a principal made
  anywhere else (LEVEE021); sign-in's owner setup outside a Tool (LEVEE018); a web's I/O of its own (LEVEE012).
- **At start:** a store connecting as the app's role, or mapping anything but its library's entities
  ([startup checks](reference/startup-checks.md#postgres)); certificates unset outside Development
  ([startup checks](reference/startup-checks.md#security)).
- **The database:** the identity role reaches the `identity` schema's tables alone, and the app's and the jobs role reach
  none of them; the grants refuse to give either the store.
- **At run time:** a token whose claims make no record the app marks, or make one twice, is no one's (401).
- **Where it stops:** a scheme of the app's own (a table, a hash, an operation that compares them) is ordinary code to the
  build. No rule can tell an operation that verifies a credential from one that reads a row
  ([the open decision](decisions/link-route-in-the-host.md) has why), so this page and the brief are what point an agent
  at the provider.

## Your choice

- **The provider:** Levee.Identity, or an external one with the app's own delegate.
- **Identity's rules:** password strength, lockout's thresholds, what an account confirms before it signs in
  (`LeveeIdentityOptions.Identity`); how long a token lasts (`AccessTokenLifetime`, `RefreshTokenLifetime`); the issuer.
- **The pages:** Identity's, restyled page by page, and the external logins offered.
- **The session:** how long the web's cookie lasts within its tokens, and signing out of the cookie and the provider both.

## Not here

- [Production sign-in the app writes itself](decisions/sign-in-composed-by-levee.md): Levee.Identity, or an external
  provider; never a credential table of the app's.
- [Sign-in endpoints that run internal operations as a principal taken from the request](decisions/sign-in-endpoints-stay-in-the-host.md):
  in the Host, which authenticates.
- [A server-to-server API's client-credentials token endpoint](decisions/client-credentials-through-the-identity-provider.md):
  OpenIddict's, a client registered for one scope key.
- [Reading tables before there's a caller](decisions/reads-before-a-caller-are-internal-operations.md): internal
  operations.
