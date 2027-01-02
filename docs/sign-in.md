# Sign-in

## Levee decides

Sign-in is composed, not assembled: ASP.NET Core Identity keeps the users and verifies them by the methods the app
declares, none privileged (passkeys, a code by email or text, passwords, external logins), OpenIddict issues and
validates the tokens, and the Host's generated `AddLeveeHost` (`o.Identity(...)`) puts both into the Host the same way in every app, their tables a store of
their own on a role of their own, so no connection of the app's reads a password's hash, and an app that declares no
password asks for none on any page and stores no hash: the store's `PasswordHash` column, the same in every app, is
null for each account it makes. The token says who signed in and nothing of where they belong, the mapping from its claims to the app's
principal is generated, and an operation sees only that principal; who belongs to which tenant is the scope's membership
([Security](security.md#a-subject-in-many-scopes)). It's opt-in: an app that signs no one in (every caller anonymous)
references no Levee.Identity, declares no roles and marks no `[SignedIn]` record, dev makes it no role and no schema,
and its operations run as they always did.

## You write

Sign-in is a module of Levee's own ([A module of Levee's own](modules.md#a-module-of-levees-own)): `Levee.Identity`,
referenced where the app's context is, keeps what every process composing the app needs (the platform's staff, where a
supplied scheme's secret is sealed), and its Host side, `Levee.Identity.Host`, what only the Host that signs people in
serves. The Adapter project that declares the app's context, which the Tool installs it through
(`LeveeSchema.Modules(LeveeComposition.Modules)`, [A module of Levee's own](modules.md#a-module-of-levees-own)):

```xml
<PackageReference Include="Levee.Identity" />
```

and the Host, and the Tool for the store's setup (`LeveeIdentitySetup`, below), never a worker sharing the Composition:

```xml
<PackageReference Include="Levee.Identity.Host" />
```

The Host registers sign-in, on the identity role (`Postgres:Logins:identity`):

<!-- snippet: identity-host -->
```csharp
// Sign-in, composed the same way in every app: Identity's users and OpenIddict's tokens, their tables on a role of their own
// (Postgres:Logins:identity), which no connection of the app's reads; and the API keys a tenant's integrations call with. Its
// methods are the app's to declare, none assumed: here a passkey or an emailed code, no password at all, guests who keep what
// they made once they verify; who signs into which web, as what, and which tenant's clients are issued a token, the app's to
// decide, an organization's too; and the third-party clients a member lets act for them (Connectors.cs).
builder.AddLeveeHost(host => host.Identity(o => o.TakeNamedConnectors(builder).SignIn
        .Passkeys()
        // The vendor's key is made here, where a code is sent: its address and expiry, never the code.
        .EmailCodes(code => new SendSignInEmail(code.Address, code.Code, code.Expires, $"sign-in:{code.Address}:{code.Expires.ToUnixTimeMilliseconds()}"))
        .SmsCodes(code => new SendSignInText(code.Address, code.Code, code.Expires, $"sign-in:{code.Address}:{code.Expires.ToUnixTimeMilliseconds()}"))
        .Guests(guest => new KeepGuestWork(guest.Partition, guest.Member))
        .Decides(attempt => new DecideSignIn(attempt.Subject, attempt.Client, attempt.Guest, attempt.ThirdParty, attempt.Staff,
            Belongs: attempt.Memberships.Count > 0 || attempt.Invitations.Count > 0))
        .SignsOut(ended => new SignedOut(ended.Subject, ended.Session))
        .AdmitsClients(attempt => new AdmitClient(attempt.ScopeKey))
        .AdmitsParentClients(attempt => new AdmitOrganizationClient(attempt.Parent)))
    .ApiKeys()
    .Webhook<TextsInbound>("/webhooks/texts/{connection}") // kept, answered, then processed as the connection
    .Webhook<AcmeEventsInbound>("/webhooks/acme/{connection}")
    .Webhook<CmsInbound>("/webhooks/cms/{connection}")
    .Webhook<SchedulerInbound>("/webhooks/scheduler/{connection}")); // each route names its account's id
```
<!-- end-snippet -->

and calls the registration Composition holds ([Operations](operations.md#you-write)), then maps its endpoints after
`UseAuthentication` and `UseAuthorization`, the caller made from the token by generated code:

<!-- snippet: host -->
```csharp
builder.Services.AddExamples(builder.Configuration, builder.Environment); // Composition's: the operations, the unit of work, the jobs, the policy

var app = builder.Build();
app.UseAuthentication();                                    // who the request is, before the pipeline asks
app.UseAuthorization();                                     // after it, so Identity's own pages read their cookie first
app.MapLeveeHost();                                         // what it serves of Levee's modules: Identity's pages, the token endpoints, the webhooks
app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User)); // the caller, made from the token by generated code
```
<!-- end-snippet -->

Sign-in's options and its methods are Levee.Identity.Host's (namespace `Levee.Identity`), and `AddLeveeHost`, `MapLeveeHost` and `LeveeSignIn` are generated, in the
namespace `Levee.Generated`, so the Host's `Program.cs` opens with `using Levee.Identity;` and `using Levee.Generated;`.
That `LeveeSignIn` is the Host's, and a type apart from `Levee.Web.LeveeSignIn`, the web's (`AddLeveeSignIn`,
`MapLeveeSignIn`), which has no `Principal`.

The app's principals, one record of each kind a token is issued to, where the app composes; `LeveeSignIn.Principal` is
generated from them ([LEVEE044](rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)):

<!-- snippet: signed-in-principals -->
```csharp
// Who a token the Host's identity provider issued is: one record of each kind, the mapping from the token's claims to
// them generated (LeveeSignIn.Principal). Internal: Composition exposes only its registration (LEVEE014), and the Host
// and the tests see them (InternalsVisibleTo).
// A person: where they belong is their memberships, never a claim the token carries; and the provider's sign-in they came
// from (the token's sid), which a consent they give for one of the tenant's agents is held to.
[SignedIn(Caller.Person)]
internal sealed record Person(string Subject, string? SessionId = null) : Principal(Subject), IMemberPrincipal, ISessionPrincipal
{
    string ISessionPrincipal.SessionId => SessionId ?? "";
}

// A tenant's server or API key: bound to one scope key, one mode of the tenant, and to the access words it was issued; a key
// issued for one of the tenant's agents or sources, to that holder too ("" for the tenant's own).
[SignedIn(Caller.Client)]
internal sealed record TenantClient(string Subject, string ScopeKey, IReadOnlySet<string> Access, string Holder)
    : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal, IHeldPrincipal;

[SignedIn(Caller.Platform)] // the platform's own back office, limited to what it was registered for
internal sealed record BackOffice(string Subject, IReadOnlySet<string> Access) : Principal(Subject), IAccessLimitedPrincipal
{
    public override SubjectKind Kind => SubjectKind.Operator;
}

[SignedIn(Caller.Guest)] // a visitor before it verifies: its own partition, its subject, and nothing else
internal sealed record Guest(string Subject, string ScopeKey) : Principal(Subject), IGuestPrincipal;

// The platform's own staff, where the app's sign-in decision says so: no membership, granted by the policy, recorded as an
// operator; and the provider's sign-in they came from (the token's sid).
[SignedIn(Caller.Staff)]
internal sealed record Staff(string Subject, string SessionId) : Principal(Subject)
{
    public override SubjectKind Kind => SubjectKind.Operator;
}

// A third-party client (an MCP connector) acting for a member: the one tenant and the words they consented to, and the client.
[SignedIn(Caller.Delegate)]
internal sealed record ConnectedApp(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal;

// A third-party client (an MCP connector) the platform's staff connected: no membership and no tenant, the words they
// selected, and the client; recorded as an operator, as they are.
[SignedIn(Caller.StaffDelegate)]
internal sealed record StaffConnection(string Subject, string Client, IReadOnlySet<string> Access) : Principal(Subject), IStaffDelegatePrincipal
{
    public override SubjectKind Kind => SubjectKind.Operator;
}

// A third-party client (an MCP connector) a member connected to a whole organization: every project under it and its own level,
// each call held to their membership of it then, the words they consented to, and the client.
[SignedIn(Caller.ParentDelegate)]
internal sealed record ConnectedOrganizationApp(string Subject, string ParentKey, string Client, IReadOnlySet<string> Access) : Principal(Subject), IParentDelegatePrincipal;

// An organization's server: each project under it a call names, held there by the database, and the access words it was issued.
[SignedIn(Caller.ParentClient)]
internal sealed record OrganizationClient(string Subject, string ParentKey, IReadOnlySet<string> Access) : Principal(Subject), IParentScopedPrincipal, IAccessLimitedPrincipal;
```
<!-- end-snippet -->

Where each goes in the scaffold's shape (`dotnet levee new --composition`): the `[SignedIn]` records, `internal`, in
Composition, beside `AddLeveeOperations` (with its `Membership`) and the access policy, so `LeveeSignIn` is generated
there; `AddLeveeHost(host => host.Identity(...))`, `UseAuthentication`, `UseAuthorization`, `MapLeveeHost` and
`app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User))` in the Host, which sees Composition's internals
(`InternalsVisibleTo`), as above. An app with no Composition keeps all of it in the Host, the records public for its tests.

What sign-in sends is the app's own operations, internal ones, sent by Levee as the system (`levee.identity`, named
`IdentitySender.Subject`, which the access policy grants them): a code's delivery, through the app's port to its vendor, the code a secret the audit never keeps;
and, for guests, the one write that moves what a guest made to the member it became:

<!-- snippet: sign-in-operations -->
```csharp
// A sign-in code's delivery: the app's own, sent by Levee as the system: the address personal, the code a secret the
// audit never keeps, the send id made where sign-in composes.
[Operation("sign_in.send_email_code", "sign-in", Summary = "Emails a one-time sign-in code.", Internal = true, Unscoped = true,
    Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record SendSignInEmail([property: Personal] string To, [property: Secret] string Code, DateTimeOffset Expires, [property: Personal] string SendId)
    : IOperation<Unit>;

// A guest's work kept: sent once, in the guest's own partition, as it becomes a member.
[Operation("sign_in.keep_guest_work", "sign-in", Summary = "Moves what a guest made to the member it became.", Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record KeepGuestWork(string Partition, string Member) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Partition;
}
```
<!-- end-snippet -->

<!-- snippet: sign-in-handlers -->
```csharp
internal sealed class SendSignInEmailHandler(IMailer mailer) : IOperationHandler<SendSignInEmail, Unit>
{
    // Sent inline: a person is waiting at the page.
    public Task<Result<Unit>> HandleAsync(SendSignInEmail operation, OperationContext context, CancellationToken ct) =>
        mailer.SendAsync(new Mail("platform", "Your sign-in code", $"Your code is {operation.Code}. It works once, for ten minutes.", operation.To),
            operation.SendId, ct);
}

internal sealed class KeepGuestWorkHandler(IMemberships memberships) : IOperationHandler<KeepGuestWork, Unit>
{
    // What the guest made stays in its partition, which becomes the member's: its owner, in the same write.
    public async Task<Result<Unit>> HandleAsync(KeepGuestWork operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Member, ["owner"], ct);
        return Unit.Value;
    }
}
```
<!-- end-snippet -->

The Tool sets the store up as the owner, every deploy, after Levee's grants
([Setup, as the owner](postgres.md#setup-as-the-owner)), its `owner`, `connection`, `identity`, `web` and `platform`
each made as [the Tool, whole](postgres.md#the-tool-whole) shows, `LeveeIdentitySetup` from `using Levee.Identity;`:

<!-- snippet: tool-identity -->
```csharp
// Sign-in's store, every deploy, after Levee's grants: Identity's and OpenIddict's tables as this Levee release ships them,
// the identity role's grants (that schema, and nothing of the app's), the web the provider signs people in for (its
// funnel's /try starts a guest, and its /start signs people in from its own pages), and the platform's back office,
// limited to the access words it's registered for (PlatformAccess).
await LeveeIdentitySetup.MigrateAsync(owner, ct);
await using (var identityGrants = new NpgsqlCommand(LeveeIdentitySetup.Grants(identity), connection))
{
    await identityGrants.ExecuteNonQueryAsync(ct);
}
if (web is not null)
{
    await LeveeIdentitySetup.WebClientAsync(owner, web.ClientId, web.Secret, web.Redirect, web.SignedOut, guests: true, firstParty: true, ct);
}
if (platform is not null)
{
    await LeveeIdentitySetup.PlatformClientAsync(owner, platform.ClientId, platform.Secret, PlatformAccess, ct);
}
```
<!-- end-snippet -->

The back office's words, where it administers organizations ([The platform administers an
organization](security.md#the-platform-administers-an-organization)):

<!-- snippet: tool-platform-access -->
```csharp
// The back office's access words: its own operations' (platform-admin), and every word the top role grants (owner's:
// owner, member). A client grants and invites no role beyond its words (access.beyond_issuer), so without them it
// couldn't make an organization's first owner. The access policy still lets it send only what it grants the back office.
public static IReadOnlyCollection<string> PlatformAccess { get; } = ["platform-admin", "owner", "member"];
```
<!-- end-snippet -->

The web signs its user in with its cookie over OpenID Connect against the Host, and Levee.Web keeps the session's tokens
([Webs](web.md#in-production)):

<!-- snippet: web-sign-in -->
```csharp
// The session is the web's: its cookie over the identity provider (Identity:Authority, ClientId, ClientSecret), its access
// token refreshed as it goes on and revoked as it signs out, which ForwardAccessToken sends.
builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration);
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

**Held:** Identity's and OpenIddict's managers and stores anywhere but what composes fail the build
([LEVEE043](rules.md#levee043-sign-in-is-the-hosts)), and so do a signed-in record of the wrong shape, two of a kind, or
one outside where the app composes
([LEVEE044](rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)), and sign-in's
owner setup outside a Tool ([LEVEE018](rules.md#levee018-data-is-reached-only-through-the-operations-unit-of-work)); a
sign-in operation not in the catalog, not internal, unhandled or keeping its code where the audit reads it doesn't start
([startup checks](reference/startup-checks.md#security)); the identity role reaches the `identity` schema alone, and the
app's role none of it; the Host side is the Host's and its Tool's alone, activated and mapped where it's referenced
([LEVEE002](rules.md#levee002-a-role-references-only-what-it-may),
[LEVEE196](rules.md#levee196-a-host-maps-each-host-part-it-references)), its module composed
([LEVEE198](rules.md#levee198-a-host-parts-module-is-composed)), so sign-in's options are set in the Host, never a Composition
or a Host part. **You decide:** the methods declared on
`o.SignIn`, the operations that send a code and keep a guest's work, the clients the Tool registers and their secrets,
and a tenant's providers and what their first sign-in makes ([below](#a-first-sign-in-the-app-provisions)).

## What's composed

- **Identity's users:** `IdentityUser`, the same in every app (users are global; what the app keeps about a person is its
  own table, keyed by their subject), with only the methods the app declares (below). Lockout on, and every wrong password
  or code counts towards it, in one statement whether or not the browser waits for the answer, so tries at once all count;
  the count ends with the sign-in its tries were at, once every factor it asks is proved and nothing else refuses it (the app's
  decision at a first-party grant included), never at a right password a code still follows; a code that signs in alone,
  already spent, is never refused for a wrong guess counted meanwhile that doesn't lock the account; passkeys' storage
  (Identity's schema version 3); external logins, each a scheme the app adds to its authentication in `host.Identity(o => ..., auth => auth.AddGoogle(...))`. An address (an email, a phone number) is kept only once a
  code confirmed it, and one account holds a confirmed address. No Identity roles: membership's roles are the roles.
- **OpenIddict's server:** the authorization code flow with PKCE and refresh tokens for a web or a native app, client
  credentials for a server, the device authorization grant for a CLI or a TV, a guest grant for a native app's guest, ending a session, revoking a token and introspecting one.
  `connect/authorize`, `connect/token`, `connect/endsession`, `connect/revoke`, `connect/device` and `connect/introspect`
  are mapped by `MapLeveeHost`, with the sign-in pages and the device's approval page. Its certificates are the deployment's
  (`Identity:Signing:Path` and `Identity:Encryption:Path`, each with its `Password`, and more beside them while one replaces
  another, [below](#certificates)); in Development, with none set, a
  pair is made once for the app and kept in the user's own application data, so a restart signs no one out.
- **Who a request is:** an operation's caller is the bearer token OpenIddict validates, never a cookie; Identity's cookie
  is its own pages' alone (`/Identity/...` and the authorization endpoint), so no operation can be sent by a page another
  site posts. It's never renewed, and its check against the account's security stamp on each of those pages writes nothing:
  a stale one signs no one in and is left as it is, since a deletion or a renewal answered after another tab's sign-in
  would delete, or write itself back over, that sign-in's cookie. A provider sign-in lasts its cookie's lifetime. Whom
  the cookie signs in is read as the browser presented it, before the Host's claims transformation: authorizing a client,
  approving a device, answering a consent, the connected apps, staff's pages, the account's own pages, signing out and
  `MapLeveeConsent`'s session all act for that account, never for the principal a transformation returns, which may name
  anyone; each form those pages render is bound to that sign-in. An operation's caller is read the same way: the token as
  OpenIddict validated it, the app's mapping handed a view of the request whose user is that token's claims alone, and
  what it makes held to the token's subject and limits. A result Levee didn't see answered (one the Host copies or builds,
  a user it sets in the token's place, a policy merging it with another scheme's success) maps no one, and an
  authentication service, policy evaluator or (beside Levee.Identity) antiforgery data provider the Host registers after Levee's refuses its start
  ([the decision](decisions/levee-reads-what-its-own-schemes-answered.md)).
- **The token's claims:** Levee's vocabulary, set by its endpoints alone (`LeveeClaims`): `sub`, who it was issued to,
  and `levee_caller`, which kind: `person`, `staff`, `client` (with `levee_scope`, the scope key it was registered for, mode
  and all), `platform` or `guest` (with `levee_scope`, its own subject); a client's and the platform's carry a
  `levee_access` for each access word they were registered for. A person's, staff's and guest's token carries `sid`, the
  provider's sign-in it came from ([below](#staff-and-who-signs-into-which-web)). Their identity token carries
  `levee_caller` and `sid` too, so a web tells a guest, a person and staff apart from its own cookie (`User.LeveeCaller()`). A refresh is refused once its user can't sign in: removed, locked out, or their
  security stamp moved (a password changed, signed out everywhere). Revoking a session's refresh token
  revokes the session, and a guest's token is refused once it's no guest.
- **The stores:** two contexts of Levee's, Identity's and OpenIddict's, in the `identity` schema, connecting as the identity
  role. `LeveeIdentitySetup.Grants` holds that role to the schema's tables, never their migrations' history and nothing of
  the app's, and Levee's grants never give the app's role the schema, so neither role reaches the other's tables. The
  libraries' migrations ship in Levee.Identity.Host, run by the Tool as the owner: upgrading Levee brings theirs. Levee's
  core reads none of the store: what the owner's adoption of a registered client asks of it, the store answers itself.

## Sign-in methods

Each method is declared where the Host composes sign-in, on `o.SignIn`, and nothing is assumed:

- **`Passkeys()`:** WebAuthn, offered first on the sign-in page; an account made with one (its address confirmed by a code
  first, where a code is declared), and more added or removed on the Passkeys page, never the account's last way in.
- **`EmailCodes(...)`, `SmsCodes(...)`:** a six-digit code (below), sent by the app's own operation, or one
  [its vendor makes and checks](#a-code-its-vendor-makes-and-checks); signing in with one makes the account where the
  address has none, so a code is sign-up too.
- **`Passwords()`:** hashed by Identity, every wrong one counted towards lockout. `Passwords(secondFactor: true)` follows a
  correct password with a code to the account's own confirmed address, or with an authenticator app's code
  (`SecondFactorBy`, [below](#an-authenticator-app-as-the-second-factor)), so a password is never the only factor. A
  forgotten password is a code's sign-in and a new password set within ten minutes of it: there's no reset link.
- **`ExternalLogins()`:** each scheme the Host adds, offered on the sign-in page (a scheme added without it fails the
  build, [LEVEE280](rules.md#levee280-a-host-that-adds-an-external-sign-in-scheme-declares-external-logins)); with a read of the app's,
  `ExternalLogins(name => ..., answer => ...)`, also those it supplies as it runs ([below](#external-logins-the-app-supplies)). A login signs into the account it was
  linked to. One no account holds asks the person: new here (an account of its own), or an account they have, which they
  sign into as they always do and then confirm adding the login to. `NewWithoutAsking("Google")` names a scheme added at
  start whose first sign-in makes the account without asking, as "new here" does, for an app where a person can't have an
  account by another way in (one that signs in by that scheme alone): one who has would get a second, and adding the login to
  an account they have stays theirs to do, from its Logins page. An address a provider names is never matched to an
  account, since only a code (or the Tool, [below](#a-persona-the-tool-makes)) confirms one; a provider the app trusts to
  vouch for an email (`EmailVouchedBy`) has it matched by an invitation ([below](#an-invitations-first-sign-in)) and read as
  vouched by the person's own read ([Security](security.md#a-callers-own-addresses)), never by who holds an address.
- **`Guests(...)`:** below.

An undeclared method has no page, no handler and nothing written: the store is the same in every app, and what isn't
declared is never put in it. Where passwords aren't declared, the hasher refuses to hash or verify one, so no password's
hash is stored by a page or by a call of the app's, and one an adopted installation kept never signs anyone in. With no
method declared, the provider signs in no person at all: its clients alone.

## One-time codes

A code is six random digits, kept as an HMAC under a key of its own that the Host's key ring protects, in
`identity.levee_sign_in_codes`: a copy of the table reverses none. It's single use, honored ten minutes, the last issued
for an address and purpose the only one live (stamped after the one before, whatever a replica's clock reads), five
tries each, and a wrong one counts towards the account's lockout as a wrong password does. An address is sent five an
hour and a client address asks twenty times (`CodesPerAddressPerHour`, `CodesPerClientPerHour`), on every replica; a
client address is one however the connection writes it (an IPv4 address mapped into IPv6 is the IPv4 one), on the
provider's pages and at a first-party send alike. The page answers the same whether the address has an account, has had
its hour's codes, or the send failed, so it says nothing of who's signed up, and it says the hourly cap to everyone; a
failed send is logged and in the audit, and a send the cap refused is logged at Warning, naming which cap and never the
address. A client address past its own twenty is told so wherever it asks for a code on the provider's pages (the Code
page, a password's second factor, registering, which then keeps no account waiting), and a Code page it sent again from keeps its code's flow, so
the code already sent still works: its count is of its requests, each counted whatever came of it, so when it's
told says nothing of the addresses it asked for.

A code is redeemed only in the browser that asked for it (its challenge kept in a short-lived cookie of the provider's), once
(its flow ends as it's spent, so the same code entered again is no live code), and a second factor's code only for the
password it follows: bound to the account and the security stamp the password proved, each wrong one counted towards that
account's lockout (and none once its stamp has moved), spent only while the account still holds that stamp unlocked. It
signs into the account holding the address as it was written: Identity finds an account by an email's normalized form, under which two mailboxes a mail server delivers apart
(`ς` and `σ`) are one, so a code to one spelling never signs into the account holding the other. Until the code proves the mailbox, that address answers as one with no account; once it has, the page says the address
can't sign in here and links back to signing in. A case is no spelling: sign-in keeps an email lower-cased, and compares the
one an account holds so too. The operation that sends it is the app's: the code in a
`[property: Secret]` member and in no other (Levee checks, at start and on each send, that two codes make the same audit),
internal, in no one's scope. It's sent inline, since a person is waiting at the page; an app that wants retries enqueues a
job from it instead, its input sealed (`AddLeveeJobs(sealSecrets: true)`), checking `Expires` before it sends.

### A code its vendor makes and checks

A verification service (Twilio Verify, or one of the app's own) makes the code, sends it and judges what's typed, and never
says what it was. A channel declared with two operations is checked by its vendor
([the decision](decisions/a-sign-in-code-its-vendor-makes-and-checks.md)):

<!-- snippet: vendor-codes -->
```csharp
// A text's code is the vendor's, made and checked there; an email's is Levee's. Each channel says its own.
builder.AddLeveeHost(host => host.Identity(o => o.SignIn
    .EmailCodes(code => new SendSignInEmail(code.Address, code.Code, code.Expires, $"sign-in:{code.Address}:{code.Expires.ToUnixTimeMilliseconds()}"))
    .SmsCodes(ask => new SendSignInVerification(ask.Id, ask.Address),
        tried => new CheckSignInVerification(tried.Id, tried.Reference, tried.Code))));
```
<!-- end-snippet -->

The first has a code sent and answers the vendor's reference to it, its id of the verification (up to 512 characters). The
second asks about that reference and what the person typed, and answers a `SignInCodeVerdict`. Both are internal and in no
one's scope, and the typed code is a `[property: Secret]`:

<!-- snippet: vendor-code-operations -->
```csharp
// A code the vendor makes, sends and checks. The send answers the vendor's reference to it, which Levee keeps in place of a
// code; the check asks about that reference and what the person typed, a secret the audit never keeps. Levee sends both as the
// system, each Id its own act's: the send's, and each try's.
[Operation("sign_in.send_verification", "sign-in", Summary = "Has the vendor send a one-time sign-in code.", Internal = true, Unscoped = true,
    Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record SendSignInVerification(Guid Id, [property: Personal] string To) : IOperation<string>;

[Operation("sign_in.check_verification", "sign-in", Summary = "Asks the vendor whether a typed sign-in code is right.", Internal = true, Unscoped = true,
    Effects = Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record CheckSignInVerification(Guid Id, string Reference, [property: Secret] string Code) : IOperation<SignInCodeVerdict>;
```
<!-- end-snippet -->

<!-- snippet: vendor-code-port -->
```csharp
/// <summary>A vendor that makes, sends and checks a one-time code.</summary>
[Port]
public interface ICodeVerifier
{
    /// <summary>Has a code sent, answering the vendor's reference to it.</summary>
    Task<Result<string>> SendAsync(string phone, [SendId] string key, CancellationToken ct);

    Task<Result<SignInCodeVerdict>> CheckAsync(string reference, string code, [SendId] string key, CancellationToken ct);
}

internal sealed class SendSignInVerificationHandler(ICodeVerifier verifier) : IOperationHandler<SendSignInVerification, string>
{
    public Task<Result<string>> HandleAsync(SendSignInVerification operation, OperationContext context, CancellationToken ct) =>
        verifier.SendAsync(operation.To, operation.Id.ToString(), ct);
}

internal sealed class CheckSignInVerificationHandler(ICodeVerifier verifier) : IOperationHandler<CheckSignInVerification, SignInCodeVerdict>
{
    public Task<Result<SignInCodeVerdict>> HandleAsync(CheckSignInVerification operation, OperationContext context, CancellationToken ct) =>
        verifier.CheckAsync(operation.Reference, operation.Code, operation.Id.ToString(), ct);
}
```
<!-- end-snippet -->

The adapter says the vendor's answer in the app's words: `Right`, `Wrong` only where the vendor says so, `Expired` for a
verification it no longer holds, and a failure for anything else. Ask about the reference Levee hands back, never the
address alone, since a vendor may hold another code for it (Twilio Verify checks by `VerificationSid`). For a vendor that takes
no idempotency key, the action is `Acts.Once`, by the same id ([Providers](providers.md#you-write)):

<!-- snippet: vendor-code-provider -->
```csharp
// Acme Verify makes the code, sends it and checks it. The send is a delivery: under dotnet levee dev it's captured, and the
// check answered by the stand-in below.
[Provider("acme_verify", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
internal sealed class AcmeVerifyApi(ProviderClient<AcmeVerifyApi> acme)
{
    [ProviderAction("verifications.create", Acts.ByKey), Delivers(DeliveryChannel.Sms)]
    public Task<Result<AcmeVerification>> SendAsync(AcmeVerificationRequest verification, [SendId] string sendId, CancellationToken ct) =>
        acme.SendAsync<AcmeVerification>(ProviderRequest.Post("verifications", verification).WithIdempotencyKey(sendId), ct);

    // Acme answers 404 for a verification that expired, was approved already, or is out of tries.
    [ProviderAction("verifications.check", Acts.ByKey)]
    public Task<Result<AcmeVerificationCheck>> CheckAsync(string verification, string code, [SendId] string sendId, CancellationToken ct) =>
        acme.SendAsync<AcmeVerificationCheck>(
            ProviderRequest.Post($"verifications/{Uri.EscapeDataString(verification)}/check", new AcmeCheckRequest(code)).WithIdempotencyKey(sendId),
            reply => reply.Status switch
            {
                HttpStatusCode.OK => reply.Read<AcmeVerificationCheck>(),
                HttpStatusCode.NotFound => new AcmeVerificationCheck("expired"),
                _ => reply.Unexpected(),
            }, ct);
}

internal sealed record AcmeVerificationRequest(string To, string ClientReference);

internal sealed record AcmeVerification(string Id);

internal sealed record AcmeCheckRequest([property: Secret] string Code);

internal sealed record AcmeVerificationCheck(string Status);

internal sealed class AcmeCodeVerifier(AcmeVerifyApi acme) : ICodeVerifier
{
    public async Task<Result<string>> SendAsync(string phone, string key, CancellationToken ct) =>
        (await acme.SendAsync(new AcmeVerificationRequest(phone, key), key, ct)).Map(sent => sent.Id);

    // Only Acme's own word is a verdict: a status it's never documented is a failure, which is no one's wrong guess.
    public async Task<Result<SignInCodeVerdict>> CheckAsync(string reference, string code, string key, CancellationToken ct) =>
        (await acme.CheckAsync(reference, code, key, ct)).Bind<SignInCodeVerdict>(check => check.Status switch
        {
            "approved" => SignInCodeVerdict.Right,
            "pending" => SignInCodeVerdict.Wrong,
            "expired" => SignInCodeVerdict.Expired,
            _ => Error.Conflict(LeveeErrors.ProviderUnexpectedResponse, "Acme answered a check with a status it doesn't document."),
        });
}

// In Development the captured send's reference says its code, so the check, answered by another process or after a restart,
// knows it with nothing kept between them.
[StandIn(typeof(AcmeVerifyApi))]
internal sealed class AcmeVerifyStandIn : IAcmeVerifyApiStandIn
{
    public static string Code(string reference) =>
        (Convert.ToUInt32(reference.Replace("-", "", StringComparison.Ordinal)[^8..], 16) % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);

    public StandInAnswer Check(StandInRequest request) => StandInAnswer.Json(HttpStatusCode.OK,
        new AcmeVerificationCheck(request.Body<AcmeCheckRequest>().Code == Code(request.Path.Split('/')[1]) ? "approved" : "pending"));
}
```
<!-- end-snippet -->

In Development the send is captured and the code read in [the inbox](dev.md#inbox), its reference made from the body, and
the stand-in's check judges by it:

<!-- snippet: vendor-code-capture -->
```csharp
services.AddLeveeDelivery<AcmeVerifyApi, AcmeVerificationRequest, AcmeVerification>(nameof(AcmeVerifyApi.SendAsync),
    sent => new DevDelivery([sent.To]) { Text = $"Your code is {AcmeVerifyStandIn.Code(sent.ClientReference)}." },
    sent => new AcmeVerification(sent.ClientReference));
```
<!-- end-snippet -->

Everything around the code is as above, and Levee's: the hour's caps, ten minutes, five tries, single use, the browser
it's redeemed in, lockout, a second factor bound to its password's account, a first-party client's three steps. Levee keeps
the reference and no code. A try is counted before the vendor is asked, with no connection of sign-in's held while it
answers (its operation is cancelled after 30 seconds), and judged whether or not the browser waits. Only `Wrong` counts towards the account's
lockout. A wrong code, an expired one, one never sent and a vendor that couldn't be asked are told the person alike, since
each told apart would say whether the address was sent one; the operator reads which in the log, by its error's code. An
exception either operation throws is logged whole, as any operation's is, so an adapter never puts the code in one's message.

What the vendor's own rules change:

- **A code sent again may be the same one.** A vendor still holding a verification may answer its reference again, the digits
  unchanged. It's the newest request's alone, whichever browser asked before, and honored ten minutes from then. To send new
  digits each time, the adapter cancels the pending verification first.
- **Its limits are its own.** A vendor that allows fewer tries, or a shorter life, ends the code sooner: answer `Expired`, and
  the person sends another.
- **An approval whose answer is lost is spent there.** The person sends a new code.
- **Who checks is the running Host's.** A code sent before a channel changes hands, either way, signs no one in, so its
  person sends another. Declare it once every Host runs a release that has it, and sign-ins under way in the ten minutes
  around the change ask again.

**Held:** at start, both operations internal, unscoped, handled and never `[Cached]`, the check carrying the reference, and the typed code in a
`[Secret]` member alone; the caps, the tries, single use and the answers that say nothing. **You decide:** which channels
a vendor checks, the vendor and its adapter, and whether a code sent again is a new one.

## An authenticator app as the second factor

A password's second factor may be the code an authenticator app shows, Identity's own token provider
(`TokenOptions.DefaultAuthenticatorProvider`, which Levee registers) or one of the app's under the name it maps on
`o.Identity`'s `Tokens.ProviderMap` ([the decision](decisions/authenticator-app-codes-held.md)):

<!-- snippet: authenticator-second-factor -->
```csharp
// A password, then the code the person's authenticator app shows, for an account that set one up; one that hasn't is
// sent an email code instead, and setting one up is the app's own page (AuthenticatorEnrollment).
builder.AddLeveeHost(host => host.Identity(o => o.SignIn
    .EmailCodes(code => new SendSignInEmail(code.Address, code.Code, code.Expires, $"sign-in:{code.Address}:{code.Expires.ToUnixTimeMilliseconds()}"))
    .Passwords(secondFactor: true)
    .SecondFactorBy(TokenOptions.DefaultAuthenticatorProvider)));
builder.Services.AddScoped<AuthenticatorEnrollment>();
```
<!-- end-snippet -->

An account whose two-factor is enabled and which the provider can make a code for is asked for that code after its
password, and only for it: no email or text code is sent it, which would be a way round. One that hasn't set one up is
sent the declared code as before; with no code declared, its password doesn't sign it in, and the Register page makes no
account by a password. The code is checked through the same challenge a sent code's flow has: bound to the account and the
security stamp the password proved, five tries, each wrong one counted towards the account's lockout (and none once its
stamp has moved), spent once while the account still holds that stamp unlocked, so two right tries at once sign in once.
A correct password whose challenge is issued (an authenticator's, or a code sent) ends the one an earlier password left
open for the same authenticator or address: of two tabs or browsers at the code, only the later one's signs in. One whose
code the hour's limit held back leaves the earlier one live. The code that locks the account sends the person to the Lockout page,
as the password that locks it does. The app's sign-in decision is asked it as `SignInAttempt.Method` `pwd+otp`; neither the access token nor the identity token carries an `amr` claim. Identity's authenticator keeps no record of a code once used, so within its window the same code
completes another password's challenge, as it does in Identity's own pages. It's the password's second factor alone: where
codes are declared, a code to the account's address is still a sign-in of its own (`otp`), which the app's decision can
refuse a client.

Setting one up is the app's own page in the Host, over Identity's store: the key shown (and drawn as a QR code from its
`otpauth:` URI) until the first code it shows confirms it. Enabling moves the account's stamp, so every sign-in of it ends
and the person signs in again with both:

<!-- snippet: authenticator-enrollment -->
```csharp
// The app's page in the Host where a signed-in person sets up their authenticator app, over Identity's own store: the shared
// key shown (and its otpauth URI, which the page draws as a QR code), then the first code it shows confirms it.
internal sealed class AuthenticatorEnrollment(UserManager<IdentityUser> users, IUserStore<IdentityUser> store)
{
    /// <summary>The key to enter, or null once one is set up: a set-up key is never shown again, nor replaced here.</summary>
    public async Task<(string Key, Uri Uri)?> ShowAsync(IdentityUser user)
    {
        if (await users.GetTwoFactorEnabledAsync(user))
        {
            return null;
        }
        // One waiting from an earlier visit is shown again, so a page left half-way goes on. Kept through the store, which moves
        // no security stamp: Levee asks for it only once two-factor is enabled, so until then it signs no one in.
        if (await users.GetAuthenticatorKeyAsync(user) is not { Length: > 0 } key)
        {
            key = users.GenerateNewAuthenticatorKey();
            await ((IUserAuthenticatorKeyStore<IdentityUser>)store).SetAuthenticatorKeyAsync(user, key, CancellationToken.None);
        }
        // Written over the account as it was read, even with nothing new: Identity refuses it once another request has changed
        // the account since (enabled it), so a key in use is never shown.
        if (!(await users.UpdateAsync(user)).Succeeded)
        {
            return null;
        }
        // Labelled as the person knows the account, its email; its user name may be an id no one reads.
        var account = Uri.EscapeDataString(await users.GetEmailAsync(user) ?? await users.GetUserNameAsync(user) ?? user.Id);
        return (key, new Uri($"otpauth://totp/Examples:{account}?secret={key}&issuer=Examples&digits=6"));
    }

    /// <summary>
    /// Whether <paramref name="code"/>, from the app the key was entered in, set it up. Enabling it moves the account's stamp, so
    /// every sign-in of the account ends, this one too, and the person signs in again: their password, then this code.
    /// </summary>
    public async Task<bool> ConfirmAsync(IdentityUser user, string code) =>
        !await users.GetTwoFactorEnabledAsync(user)
        && await users.VerifyTwoFactorTokenAsync(user, TokenOptions.DefaultAuthenticatorProvider, code.Replace(" ", "", StringComparison.Ordinal))
        && (await users.SetTwoFactorEnabledAsync(user, true)).Succeeded;
}
```
<!-- end-snippet -->

The page's routes name `LeveeIdentitySession.Scheme`, the person signed in on the provider's pages, held as their sign-in
is. Its principal is a person's token's claims, so the account is the one its `sub` names, `UserManager.FindByIdAsync`;
Identity's `GetUserAsync(User)` reads a claim it doesn't carry, and finds no one:

<!-- snippet: authenticator-enrollment-routes -->
```csharp
// The page's two steps, as the browser's session on the provider's pages: its principal is the person's token's claims, the
// account's id its sub (Identity's GetUserAsync reads a claim it doesn't carry). The key goes out with the antiforgery token
// the confirmation carries, which keeps the response from caches itself.
internal static class AuthenticatorEnrollmentRoutes
{
    public static IEndpointRouteBuilder MapAuthenticatorEnrollment(this IEndpointRouteBuilder app, string path)
    {
        var signedIn = new AuthorizeAttribute { AuthenticationSchemes = LeveeIdentitySession.Scheme };
        app.MapGet(path, async (HttpContext http, UserManager<IdentityUser> users, AuthenticatorEnrollment enrollment, IAntiforgery antiforgery) =>
        {
            if (await AccountAsync(http, users) is { } user && await enrollment.ShowAsync(user) is { } shown)
            {
                return Results.Ok(new { shown.Key, Uri = shown.Uri.AbsoluteUri, antiforgery.GetAndStoreTokens(http).RequestToken });
            }
            // No token marks this one, and a later visit may be shown a key.
            http.Response.Headers.CacheControl = "no-store";
            return Results.NotFound();
        }).RequireAuthorization(signedIn);
        app.MapPost(path, async (HttpContext http, UserManager<IdentityUser> users, AuthenticatorEnrollment enrollment, IAntiforgery antiforgery) =>
            http.Request.HasFormContentType && await antiforgery.IsRequestValidAsync(http) && await AccountAsync(http, users) is { } user
                && await enrollment.ConfirmAsync(user, (await http.Request.ReadFormAsync(http.RequestAborted))["code"].ToString())
                ? Results.NoContent()
                : Results.BadRequest()).RequireAuthorization(signedIn);
        return app;
    }

    private static async Task<IdentityUser?> AccountAsync(HttpContext http, UserManager<IdentityUser> users) =>
        http.User.FindFirst(LeveeClaims.Subject)?.Value is { } subject ? await users.FindByIdAsync(subject) : null;
}
```
<!-- end-snippet -->

Where no code is declared, a first password is the app's to set (`UserManager.AddPasswordAsync` on its own page), since
Levee's Password page sets one only within ten minutes of a code's sign-in; the person reaches the app's page signed in
another way (a passkey, an external login). Recovery is a code's sign-in where one is declared, or the app's own provider
(one that also takes Identity's recovery codes, under its own name): Levee redeems no recovery code itself. Declare
`SecondFactorBy` once every replica runs this release: a Host before it can't check an authenticator's code, and answers
the flow as a code that didn't sign in.

## A persona the Tool makes

A stage's people and tests sign in as personas, who hold an address the way anyone does: the Tool asks for the person
holding it, made where no one does ([the decision](decisions/a-person-made-by-the-tool.md)).

<!-- snippet: tool-persona -->
```csharp
// A persona a stage's people and tests sign in as: the person holding the address confirmed, made where no one does, the same
// subject every run however the address is written. They sign in by a code to it, so the Host declares that code method
// (SmsCodes for a phone number, EmailCodes for an email); a member of the tenant they'll use, granted as any seed is.
if (args is ["persona", { } address, { } workspace])
{
    var persona = await LeveeIdentitySetup.PersonAsync(owner, address, ct);
    await using var seed = await connection.BeginTransactionAsync(ct);
    await LeveeOwner.GrantMembershipAsync(seed, workspace, persona, ["member"], ct);
    await seed.CommitAsync(ct);
}
```
<!-- end-snippet -->

`LeveeIdentitySetup.PersonAsync` answers the same subject however the address is written (`+1 (555) 010-0100` and
`+15550100100` are one person), however many Tools run at once, and beside live sign-in: whatever confirms an address takes
one claim on it, so a code's sign-in racing the Tool signs into the persona. An email another account holds spelled
otherwise (two spellings Identity normalizes alike) is refused, not answered as that account, as a code to it signs into no
one ([One-time codes](#one-time-codes)), and a Host that replaces Identity's normalizer doesn't start, so the Tool and sign-in compare alike. The address's form is its method, and
the persona signs in by a code to it, so the Host declares that method (`SmsCodes` for a phone number, `EmailCodes` for an
email): one seeded for a method the Host doesn't declare has no way in. Seed once every Host runs this release, since an
earlier one decides a guest's promotion without the claim.

A persona is reached by a code to its address alone: an external login's first sign-in makes an account of its own, never
the persona's (an address a provider vouches for is never matched to an account), and what was seeded for the persona stays
with it. Where staff sign in by an external login alone, grant them ([Staff granted by the platform](#staff-granted-by-the-platform))
rather than seeding personas.

## An external login added to an account

A person who signed up by a code and then tries a provider gets no second account: the page their provider sends them back
to asks whether they're new or have an account. Having one, they sign into it (a passkey, a code to its confirmed address,
a password, a login it has), and the next page asks "Add <the provider> (<their name there>) to this account?". The login
waits in a short-lived cookie of that browser, bound to the account and the sign-in that proved it, so it's added only by
that confirmation: on a shared browser whoever signs in next is asked, and their no, any other sign-in, or signing out ends
it. Signed in within the last ten minutes, a person adds a login on the Logins page, the provider's answer bound to their
account, and removes one there or a passkey on the Passkeys page, never the last way in that still works (a method still
declared, a scheme still added, a login whose provisioning has committed). Beside a login that isn't a way in now, the
Logins page says why: its provider isn't offered here now, or it's waiting to be admitted here
([A first sign-in the app provisions](#a-first-sign-in-the-app-provisions)). A guest manages neither: it holds none, and signing up
makes an account of its own.

Removing a login there or a passkey on the Passkeys page, or setting, resetting or changing the password on the Password
page, moves the account's security stamp: every other browser's provider cookie fails its next check, and a refresh token
issued before is refused when it's next exchanged (a refresh already answered, sent again, is answered as it was). The
browser that made the change stays signed in, its cookie written again as the same sign-in (its `sid`, when and how it was
proved, its lifetime), the stamp alone new. A change whose cookie another browser outdated meanwhile changes nothing and
shows its page again ("This page expired"); one whose sign-in it finds signed out in another tab is made, and writes no
cookie. A sign-in or sign-out another tab makes while the change's answer is on its way is written over, as a sign-in's
own answer would be. A page the app names (`o.Pages.Logins<T>()`, `o.Pages.Passkeys<T>()`, `o.Pages.Password<T>()`) posts
to Levee's handlers and holds all of this; a Razor Page of the app's at the page's area path is its own, handlers and all,
and holds none of it.

## External logins the app supplies

A scheme added at start is the composition's: one Google, one Microsoft. A tenant's own provider is the app's data, added
and withdrawn as it runs, so the app supplies it: `ExternalLogins(name => ..., answer => ...)` names its internal read of
one scheme by name, which Levee sends as the system wherever it needs that scheme (a sign-in's challenge and its
callback, a login added on the Logins page or by linking, the check that an account keeps a way in), on whichever replica
the request lands and after any restart, and never at start. The read answers the app's own record, or null for none, and
the Host makes the `ExternalScheme` from it: an OpenID Connect provider (the authorization code flow, PKCE, the browser
sent back to `/signin-external/<name>` under the Host's address, the redirect URI the tenant registers at its provider).

<!-- snippet: supplied-scheme-read -->
```csharp
// A tenant's single sign-on provider, read by its scheme's name wherever Levee needs it: its challenge, its callback, a
// login added, a way in counted. In the tenant's scope the name says, so a name saying another tenant reads nothing of
// this one's; null when there's none, or it was withdrawn.
[Operation("sign_on.provider", "sign-in", Summary = "Reads a tenant's single sign-on provider by its scheme's name.", Internal = true)]
public sealed record ReadSignOnProvider(string Scheme) : IOperation<SignOnProvider?>, IScopedOperation
{
    // A name of no tenant's has no scope, which the dispatcher refuses.
    string IScopedOperation.ScopeKey => SchemeName.PartitionOf(Scheme) ?? "";
}

// Confidential where the tenant entered its client secret, which stays sealed on the provider's row and is never answered.
public sealed record SignOnProvider(string Scheme, string Organization, string Issuer, string ClientId, bool Confidential = false);
```
<!-- end-snippet -->

<!-- snippet: supplied-scheme-handler -->
```csharp
internal sealed class ReadSignOnProviderHandler(ITenantSignOns providers) : IOperationHandler<ReadSignOnProvider, SignOnProvider?>
{
    // Read in the tenant's scope the name says, by the row's id it says: a row another tenant keeps isn't there to find.
    public async Task<Result<SignOnProvider?>> HandleAsync(ReadSignOnProvider operation, OperationContext context, CancellationToken ct) =>
        Result<SignOnProvider?>.Success(SchemeName.ProviderOf(operation.Scheme) is { } id && await providers.FindAsync(id, ct) is { } provider
            ? new SignOnProvider(provider.Scheme, provider.Tenant, provider.Issuer, provider.ClientId, provider.Client is not null)
            : null);
}
```
<!-- end-snippet -->

<!-- snippet: supplied-schemes -->
```csharp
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
```
<!-- end-snippet -->

The Login and Logins pages list the schemes added at start, and beside them only the names a second read answers,
`ExternalLogins(name => ..., answer => ..., () => new <YourListedSchemes>())`, each read again by name: a tenant's provider
isn't offered to everyone. One that isn't listed is still reached by its name, a form posting it as `Provider` to the
ExternalLogin page. Either read is internal, a read and never `[Cached]`, granted to the system principal `levee.identity`
like the other reads sign-in sends.

A tenant's own provider is the tenant's row, in a table isolated as each of the tenant's is, so its owner's write
configures it. Its scheme is named by the tenant's partition and the row's id, `SchemeName.Of(tenant, provider)`
(`<partition>.<provider>`), and the read above is scoped by the partition that name says (`SchemeName.PartitionOf`, an
`IScopedOperation`), its handler finding the row by the id it says (`SchemeName.ProviderOf`). Levee sends the read held to
that partition: one the app makes for any other scope (no one's, every one's, a parent's, another key) is refused before
its handler runs, and the scheme isn't offered; a read its handler sends, or a stream it opens or reads, runs in that
partition or in no one's scope, and any other is refused before it runs. Nothing it sends is answered from a `[Cached]`
read's kept result, nor kept: a result kept without the hold may hold what the hold refuses. A name saying another
tenant's partition beside this row's id is read in that tenant's scope, where the row isn't. A name of no partition
(`acme-sso`, a Guid) is read as the app's operation says, in no one's scope for a provider every scope shares. The
partition is lower-case letters, digits, `-` and `_`, at most 64 (`SchemeName.Of` throws for any other key, before the
tenant's write keeps anything); a scheme answered `ProvisionedIn` another partition than its name's isn't offered, logged.

A scheme's name is one provider's for good: a login is found by its scheme's name and the provider's subject, so a name
another provider answered for would sign that provider's people into the first's accounts. The name is the provider row's
own: its id (lower-case letters, digits, `-` and `_`, at most 64), or its tenant's partition and its id as `SchemeName.Of`
writes them; a provider replaced, or one deleted and added again, takes a new one, and so does a provider renamed from one
form to the other, its logins made again under the new name (added on the Logins page as any scheme's). Levee holds the dangerous half: the first login attached under a supplied name binds it to the issuer
answered (`Authority`, exactly as its tokens name it), for good, in a table the identity role can add to and never change.
A bound name the source answers with another issuer resolves to nothing: its challenge goes back to Login, its callback
too, and its logins count as no way in. A token naming another issuer than the scheme's, or a callback for a challenge
sent under another, signs no one in, and the page says the sign-in didn't finish. A name whose logins a scheme added at
start made is never the source's, and a bound one is never again a scheme added at start's. A provider withdrawn between
its callback and the person's choice (new here, or the account they confirm it on) attaches nothing.

A tenant's provider vouches for the addresses at its tenant's domains where the app trusts it to
([An invitation's first sign-in](#an-invitations-first-sign-in)).

The prefix `/signin-external/` is Levee's: a name there that resolves to nothing goes back to Login, never to another
handler. Where a source is declared, ASP.NET's scheme registry takes nothing as the app runs: a scheme added then would be
one replica's until it restarts, so it's refused.

Each supplied provider's discovery, keys and tokens are fetched as [a tenant's endpoint](connections.md#a-tenants-endpoint)
is sent to: https alone, every address its host resolves to judged as each connection is made, and no proxy, cookie or
redirect, so an authority (or an endpoint its discovery names) at a private address, the cloud's metadata or this machine
is reached by nothing, and its challenge goes back to Login, logged. A provider run beside the app as it's developed is
reached with `ReachesLocalhost(builder.Environment.IsDevelopment())`, at its own authority alone, and the Host refuses to
start with it anywhere but Development. Whatever the app configures for every OpenID Connect handler (a backchannel, a
metadata address, a configuration) reaches no supplied provider; its events do, wrapped in Levee's checks.

### A scheme 0.13.1 added as the app ran

Before 0.14 an app reached a tenant's provider by adding a scheme to ASP.NET's registry as it ran, which the pages no
longer offer. Its logins are held under its name with no issuer bound to it, and a name a login holds with no binding is
never the source's (whoever answers it now may be another provider), so supplying the old name signs no one in, logged.
Its people keep their accounts in three steps:

1. Add it at start, under the name its logins were made by, its tokens held to the issuer they were made at (checked to
   be the provider that issued them) and its claims mapped as they were then, since a login is found by the key they
   gave; called back where its provider has it registered, outside `/signin-external/`, which is Levee's once a source is
   declared. The app's other sign-in methods stay as they were. These logins bind no issuer, so a provider that came to
   name another would sign into the accounts they hold, and the issuer is held byte for byte twice: its discovery
   document is refused unless it names that issuer, before any endpoint or key it names is used (OpenID Connect Discovery
   4.3; the token endpoint is where the code and the client secret go), and a token by an `IssuerValidator`, since
   `ValidIssuer` alone takes whatever issuer the discovery names. A refresh it refuses leaves the last document that held
   in service.
2. Supply the tenant's provider under a new name, its row's own id, registering `/signin-external/<name>` at the provider
   and, for a confidential client, sealing its secret first ([Its client secret](#its-client-secret)). A person signed in
   by the old adds it on the Logins page, whose Add takes any name the source resolves posted as `Provider` (a form of the
   app's own, or the page's button where the source lists it).
3. Take the old out once each of its people has signed in by the new: a login added waits on its provisioning, where the
   scheme is provisioned, before it signs anyone in. The old's logins stay, held by no scheme and counted as no way in; a
   person who never signed in by the new signs in by another way their account has.

<!-- snippet: supplied-scheme-retiring -->
```csharp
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
```
<!-- end-snippet -->

<!-- snippet: supplied-scheme-retiring-discovery -->
```csharp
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
```
<!-- end-snippet -->

### Its client secret

A provider that issues the app a client secret makes it a confidential client: the tenant enters the secret once, and it's
sealed on the provider's own row, beside the issuer it was entered for, as [a tenant's vendor credential](connections.md)
is. The row's key is the id the scheme's name carries, and it's read where the scheme's read ran: the tenant's own row, for a
name saying its partition (`SchemeName.Of`), in a table isolated by the tenant; a row every scope shares
(`ShareAcrossScopes`, written by the platform's operations alone), for a name that's the row's Guid and a read of no one's
scope:

<!-- snippet: scheme-secret-root -->
```csharp
// A tenant's client at its own provider: the issuer it was entered for sealed beside the secret, so a provider changed
// without the secret entered again sends it nowhere.
[Credential]
public sealed partial record SignOnClient(string Issuer, [property: Secret] string Secret);

// A tenant's single sign-on provider, its own row in a table isolated as each of the tenant's is: its scheme's name is the
// tenant and this row's id (SchemeName.Of), so sign-in reads it, and its secret, in the tenant's scope. A provider replaced
// is a row of its own.
public sealed class TenantSignOn : IAggregateRoot
{
    private TenantSignOn(Guid id, string tenant, string issuer, string clientId)
    {
        Id = id;
        Tenant = tenant;
        Issuer = issuer;
        ClientId = clientId;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public string Issuer { get; private set; }

    public string ClientId { get; private set; }

    public Sealed<SignOnClient>? Client { get; private set; }

    public uint Version { get; private set; }

    public string Scheme => SchemeName.Of(Tenant, Id);

    public static TenantSignOn Add(Guid id, string tenant, string issuer, string clientId) => new(id, tenant, issuer, clientId);

    // The issuer stays: another is another provider, a row and a scheme of its own, since a name's logins are its issuer's.
    public void UseClient(string clientId) => ClientId = clientId;

    public void EnterSecret(string secret) => Client = Sealed.Of(new SignOnClient(Issuer, secret));
}
```
<!-- end-snippet -->

Its table is the tenant's, keyed by the id the tenant's write picks (`ValueGeneratedNever()`, as [a connection's](connections.md)
is: the secret is sealed to the row's key, so a key the store generates is refused as the migration holds the root), and
isolated by the tenant in the migration as each of the tenant's tables is:

<!-- snippet: tenant-sign-on-mapping -->
```csharp
// A tenant's provider, keyed by the id its scheme's name carries, which its sealed secret is bound to: picked by the
// tenant's write, never by the store. Isolated by its tenant in the migration, as each of the tenant's tables is.
public static void MapSignOn(this ModelBuilder modelBuilder) =>
    modelBuilder.Entity<TenantSignOn>(e =>
    {
        e.ToTable(ProvidersTable);
        e.HasKey(p => p.Id);
        e.Property(p => p.Id).ValueGeneratedNever();
    });
```
<!-- end-snippet -->

<!-- snippet: tenant-sign-on-migration -->
```csharp
// A tenant's provider is its own: isolated as each of the tenant's tables is, so its owner's write keeps it and
// sign-in reads it, and its secret, in the tenant's scope alone.
migrationBuilder.EnableScopeIsolation(SignOnModel.ProvidersTable, "Tenant");
migrationBuilder.HoldAggregates<AppDbContext>();
```
<!-- end-snippet -->

The tenant's first owner is the person who founded it, signed in before any provider of its own was: their founding write
declares `Joins = Join.Found` ([A tenant founded by a person](security.md#a-tenant-founded-by-a-person)). An owner
configures the provider, in the tenant's scope, and enters the secret there; the answer is the scheme's name, which the tenant
registers its redirect URI under:

<!-- snippet: tenant-sign-on-configure -->
```csharp
// A tenant's owner configures its own provider, in the tenant's scope: its row is the tenant's, isolated as the rest of it
// is. The client secret, where the provider issued one, is sealed on the row and never answered; the scheme's name is
// what the tenant registers its redirect URI under, /signin-external/<scheme>.
[Operation("sign_on.configure", "owner", Summary = "Configures the tenant's own single sign-on provider.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Errors = ["sign_on.client_invalid", "sign_on.issuer_changed", "sign_on.issuer_invalid", "sign_on.provider_taken",
        "sign_on.tenant_unnamed"])]
public sealed record ConfigureSignOn(string Tenant, Guid Provider, string Issuer, string ClientId, [property: Secret] string? ClientSecret = null)
    : IOperation<SignOnConfigured>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record SignOnConfigured(string Scheme);
```
<!-- end-snippet -->

<!-- snippet: tenant-sign-on-configure-handler -->
```csharp
internal sealed class ConfigureSignOnHandler(ITenantSignOns providers) : IOperationHandler<ConfigureSignOn, SignOnConfigured>
{
    // Its client id and secret change on its row, a secret entered again rotating it. Another issuer is another provider: a
    // row, and a name, of its own, so the logins the first made are never the second's.
    public async Task<Result<SignOnConfigured>> HandleAsync(ConfigureSignOn operation, OperationContext context, CancellationToken ct)
    {
        // Named first: a tenant key no scheme's name can carry is refused before anything's written.
        string scheme;
        try
        {
            scheme = SchemeName.Of(operation.Tenant, operation.Provider);
        }
        catch (ArgumentException)
        {
            return Error.Validation("sign_on.tenant_unnamed", "Single sign-on needs a tenant key of lower-case letters, digits, - and _, at most 64.");
        }
        // Checked before it's kept, as sign-in checks the scheme it's made into: the issuer is the row's for good, so one
        // sign-in can't reach would strand it.
        if (!Uri.TryCreate(operation.Issuer, UriKind.Absolute, out var issuer) || issuer.Scheme != Uri.UriSchemeHttps || issuer.UserInfo.Length > 0
            || issuer.Query.Length > 0 || issuer.Fragment.Length > 0)
        {
            return Error.Validation("sign_on.issuer_invalid", "The issuer is the provider's https address, exactly as its tokens name it.");
        }
        if (string.IsNullOrWhiteSpace(operation.ClientId) || operation.ClientSecret is { } entered && string.IsNullOrWhiteSpace(entered))
        {
            return Error.Validation("sign_on.client_invalid", "The client id, and a secret where one is entered, are what the provider issued the app: neither is blank.");
        }
        var found = await providers.FindConfiguringAsync(operation.Tenant, operation.Provider, ct);
        if (found is not null && found.Issuer != operation.Issuer)
        {
            return Error.Conflict("sign_on.issuer_changed", "That provider signs in at another issuer: configure the new one as a provider of its own.");
        }
        var provider = found ?? TenantSignOn.Add(operation.Provider, operation.Tenant, operation.Issuer, operation.ClientId);
        provider.UseClient(operation.ClientId);
        if (operation.ClientSecret is { } secret)
        {
            provider.EnterSecret(secret);
        }
        // Another tenant's provider is a row this tenant can't read, so its key answers, as the row is written.
        if (found is null && !await providers.TryAddAsync(provider, ct))
        {
            return Error.Conflict("sign_on.provider_taken", "Another tenant's provider has that id: configure yours under an id of its own.");
        }
        return new SignOnConfigured(scheme);
    }
}
```
<!-- end-snippet -->

The provider's id is the one the tenant's write picks, so a write may name an id another tenant's provider already
holds: a row this tenant can't read, so nothing finds it first, and the table's key refuses it as it's written. Left to
the commit's save, that's `conflict`, Levee's answer for any unique key taken, which tells the owner nothing they can act on; so the repository
writes a new provider at once, through `IFlush`, and answers whether its key refused it, and the handler answers its
declared `sign_on.provider_taken`. A save that failed fails the operation, whatever the handler does next, so nothing it
wrote commits; any other key taken is still `conflict`. A provider is found in turn with the tenant's other configurings
of its id (`FindConfiguringAsync`, a lock on the tenant and the id until the write's transaction ends), so of two first
configurings at once the second finds the first's row once it commits, never its key:

<!-- snippet: tenant-sign-on-kept -->
```csharp
internal sealed class EfTenantSignOns(AppDbContext db, IFlush flush) : ITenantSignOns
{
    public Task<TenantSignOn?> FindAsync(Guid id, CancellationToken ct) => db.Set<TenantSignOn>().SingleOrDefaultAsync(p => p.Id == id, ct);

    // Read committed, so the read after the lock sees a provider committed while it waited.
    public async Task<TenantSignOn?> FindConfiguringAsync(string tenant, Guid id, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended('sign_on_providers:' || {tenant} || ':' || {id}, 0))", ct);
        return await FindAsync(id, ct);
    }

    // Written now, so the key judges it here: refused, the operation fails, and nothing it wrote commits.
    public async Task<bool> TryAddAsync(TenantSignOn provider, CancellationToken ct)
    {
        db.Set<TenantSignOn>().Add(provider);
        try
        {
            await flush.FlushAsync(ct);
            return true;
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: SignOnModel.ProviderKey })
        {
            return false;
        }
    }
}
```
<!-- end-snippet -->

The Composition says where the secret is sealed, since it names the Domain root:

<!-- snippet: scheme-secrets-registration -->
```csharp
// Where a confidential scheme's client secret is sealed: the provider's own row, its key the scheme's name. Levee opens it
// as the code is redeemed and sends it to that issuer's token endpoint alone.
public static IServiceCollection AddTenantsSignOnSecrets(this IServiceCollection services) =>
    services.AddLeveeSchemeSecrets<TenantSignOn, SignOnClient>(p => p.Client, c => c.Issuer, c => c.Secret);
```
<!-- end-snippet -->

and the Host's answer says which schemes are confidential (`Confidential = provider.Confidential` above). The secret is
never in the read's answer ([LEVEE116](rules.md#levee116-a-read-answers-no-secret)), and nothing of the app's opens it:
Levee reads the row as the code is redeemed, in the scope the scheme's read ran in, opens it, and adds it to that one
token request (`client_secret`), sent to the token endpoint of the scheme's own issuer's discovery, through the transport
above; the app's `ICredentialOpenings` is told of each opening, its provider the scheme's name. A secret entered for another
issuer than the one the scheme answers now, copied from another row, or not there in the read's scope sends nothing: the
sign-in doesn't finish, and the log says the tenant enters it again. A secret rotated is the next sign-in's. A name saying
its partition opens a secret only in a table isolated by scope, from the row whose owner column is that partition byte for
byte, whatever its type or collation compares equal: in a table every scope shares, or a parent's, it sends nothing. A
confidential scheme's name that carries no row's key, or one with nowhere its secret is sealed, isn't offered. The provider's answer to a
refused redemption is never logged or shown, and an answer carrying the secret back (in a token's key id, say) isn't read,
since either could echo what it was sent.

**Held:** a read answering the secret fails the build ([LEVEE116](rules.md#levee116-a-read-answers-no-secret)), and so
does a credential that isn't a record of secrets
([LEVEE125](rules.md#levee125-a-sealed-credential-is-a-record-of-secrets)); secrets sealed with no scheme supplied, no
store of Levee's or no table of their own don't start, and a registration naming anything but the row's own sealed
property and the record's own members, or a secret not `[Secret]`, throws
([startup checks](reference/startup-checks.md#security), [run-time checks](reference/run-time-checks.md#security)); Levee
alone opens it, for that issuer's token request, from the row the scheme's name keys in the scope its read ran in.
**You decide:** which providers are confidential, the provider's row and its table, and the owner's write that takes the
secret.

## An address routed to its provider

A tenant whose people sign in by its provider has them type their address as anyone does. The app names a read that
answers, for that address, the scheme it signs in by, or null for none: `RoutesAddresses(address => ...)`, beside a
code and the external logins. Levee asks it wherever a code would be issued (the Code page's send, which Login's address
fields post to, registering, a password's second factor) and again where one is redeemed, for the address in the one form
sign-in keeps it (an email lower-cased, a phone number `+` and its digits).

<!-- snippet: address-route-read -->
```csharp
// The scheme an address signs in by: its tenant's provider, where the domain it's at is one a tenant verified. Read across
// every tenant's domains, a platform read; null for an address no tenant routes, which signs in by its code as any other.
[Operation("sign_on.route", "sign-in", Summary = "Answers the single sign-on scheme an address signs in by, if any.", Internal = true, Platform = true)]
public sealed record RouteSignInAddress([property: Personal] string Address) : IOperation<string?>;
```
<!-- end-snippet -->

<!-- snippet: address-route-handler -->
```csharp
internal sealed class RouteSignInAddressHandler(ISignOnProviders providers) : IOperationHandler<RouteSignInAddress, string?>
{
    // A phone number is no domain's: it signs in by its code.
    public async Task<Result<string?>> HandleAsync(RouteSignInAddress operation, OperationContext context, CancellationToken ct) =>
        Result<string?>.Success(operation.Address.Split('@') is [_, var domain] ? await providers.RoutedAsync(domain, ct) : null);
}
```
<!-- end-snippet -->

The route reads one tenant's provider for a domain, so one tenant verifies it. A tenant's claims on its domains are its
own rows, isolated as the rest of it is, so a tenant's write can't see another's verified claim to look before it writes:
the database holds it, a unique index on the domain over verified claims alone, across every tenant's rows. Many tenants
may claim a domain (each with a proof of its own to publish in the domain's DNS); the first to verify holds it. The index
compares the domain as it's kept, so every read and write takes it in one form (its ASCII form, lower case, no trailing
dot), or one domain would be two keys:

<!-- snippet: sign-on-domain-mapping -->
```csharp
// One verified claim per domain, across every tenant: the database's unique index holds it, since no tenant's write can
// see another's rows to look first. Claims stay one per tenant and domain, verified or not.
public static void MapSignOnDomains(this ModelBuilder modelBuilder) =>
    modelBuilder.Entity<SignOnDomain>(e =>
    {
        e.ToTable(DomainsTable);
        e.HasKey(d => d.Id);
        e.HasIndex(d => new { d.Tenant, d.Name }).IsUnique();
        e.HasIndex(d => d.Name).IsUnique().HasFilter("\"Verified\"").HasDatabaseName(OneVerified);
    });
```
<!-- end-snippet -->

Verifying is the owner's write, and declares the refusal a client branches on:

<!-- snippet: sign-on-domain-verify -->
```csharp
// Verifies the tenant's claim by the proof published at the domain: its addresses then sign in by the tenant's provider. One
// tenant verifies a domain; another's claim on it is refused, taken.
[Operation("sign_on.verify_domain", "owner", Summary = "Verifies a domain the tenant claimed, by the proof published in its DNS.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent, Errors = ["sign_on.domain_unclaimed", "sign_on.domain_unproven", "sign_on.domain_taken"])]
public sealed record VerifySignOnDomain(string Tenant, string Domain) : IOperation<SignOnDomainClaim>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

<!-- snippet: sign-on-domain-verify-handler -->
```csharp
internal sealed class VerifySignOnDomainHandler(ISignOnDomains domains, IDomainProofs proofs) : IOperationHandler<VerifySignOnDomain, SignOnDomainClaim>
{
    public async Task<Result<SignOnDomainClaim>> HandleAsync(VerifySignOnDomain operation, OperationContext context, CancellationToken ct)
    {
        if (SignOnDomain.Canonical(operation.Domain) is not { } name || await domains.FindAsync(name, ct) is not { } claim)
        {
            return Error.NotFound("sign_on.domain_unclaimed", "Claim the domain first.");
        }
        if (!claim.Verified)
        {
            if (!await proofs.PublishedAsync(name, claim.Proof, ct))
            {
                return Error.Validation("sign_on.domain_unproven", "The domain's DNS doesn't publish the claim's proof yet.");
            }
            claim.Verify();
            // Another tenant's verified claim is a row this tenant can't read, so the index answers, as the claim is written.
            if (!await domains.KeepVerifiedAsync(ct))
            {
                return Error.Conflict("sign_on.domain_taken", "That domain is already verified.");
            }
        }
        return SignOnDomains.View(claim);
    }
}
```
<!-- end-snippet -->

The index refuses another tenant's verified claim as the row is written. Left to the commit's save, that's `conflict`,
Levee's answer for any unique key taken, which a client can't tell from another. So the repository writes the
verification at once, through `IFlush`, and answers whether that index refused it, and the handler answers its declared
`sign_on.domain_taken`. A save that failed fails the operation, whatever the handler does next, so nothing it wrote
commits. A claim is found in turn with the tenant's other claims on the domain (`FindClaimingAsync`, a lock on the
tenant and the domain until the claim commits), so of two first claims at once the second finds the first's: its proof
again, or `sign_on.domain_claimed` for another provider, never the unique key's `conflict`:

<!-- snippet: sign-on-domain-verified -->
```csharp
internal sealed class EfSignOnDomains(AppDbContext db, IFlush flush) : ISignOnDomains
{
    public void Add(SignOnDomain domain) => db.Set<SignOnDomain>().Add(domain);

    public Task<SignOnDomain?> FindAsync(string name, CancellationToken ct) => db.Set<SignOnDomain>().SingleOrDefaultAsync(d => d.Name == name, ct);

    // Read committed, so the read after the lock sees a claim committed while it waited.
    public async Task<SignOnDomain?> FindClaimingAsync(string tenant, string name, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"select pg_advisory_xact_lock(hashtextextended('sign_on_domains:' || {tenant} || ':' || {name}, 0))", ct);
        return await FindAsync(name, ct);
    }

    // Written now, so the index judges it here: refused, the operation fails, and nothing it wrote commits.
    public async Task<bool> KeepVerifiedAsync(CancellationToken ct)
    {
        try
        {
            await flush.FlushAsync(ct);
            return true;
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: SignOnModel.OneVerified })
        {
            return false;
        }
    }
}
```
<!-- end-snippet -->

- **None:** the address signs in as any other, and Login keeps every declared method: codes, passkeys, passwords, a
  client's hint, and a linking login's message.
- **A scheme:** no code is issued; the person is sent to that provider, back to the ExternalLogin page as its own button
  sends them. A Login of the app's that posts to the Code page keeps the check, since it's asked where the code is issued.
  A password's second code goes to the account's other confirmed address whose route answers none, or to the provider.
- **A read that fails, or a scheme that isn't offered now:** no code, and the page says signing in with the address isn't
  possible just now. A code issued before the route took effect signs no one in and isn't spent; one whose route can't be
  read now waits, and the same code works once it can.

Removing a passkey or a login counts a confirmed address as a way in, or as a password's second factor, only while its
route answers none, so an account whose address is routed never removes its last way in. The route is read under the
account's lock, as the rest is counted.

The provider an address is sent to is visible to whoever types it, so the read routes by what isn't private: a domain a
tenant verified, never whether an account exists. It's internal and never `[Cached]`, since a kept answer would outlive
a route taken or withdrawn; in no one's scope (`Unscoped = true`) or, to read every tenant's verified domains, a platform
read (`Platform = true`); granted to the system principal `levee.identity`.

## A first sign-in the app provisions

A tenant's provider vouches for its people, so a person signing in by it for the first time is the tenant's member, made
as their account is. The app's source answers the scheme `ProvisionedIn(<the tenant's partition>)`, and
`o.SignIn.Provisions(first => ...)` names the app's internal, idempotent write in that partition, which Levee sends as the
system once Identity holds the account's login, before the person's cookie is written: what it makes is the app's (a
membership, in the role the tenant configured). With `newWithoutAsking: true` a login no account holds isn't asked "new
here, or add to an account?": its first sign-in makes the account, as "new here" does.
Other schemes keep the question, and adding the login to an account that's there is still the person's to do from that
account, confirmed there ([An external login added to an account](#an-external-login-added-to-an-account)).

<!-- snippet: provisioned-sign-in -->
```csharp
// A person signing in by their organization's provider made its member: sent by Levee as the system, in the organization's
// partition, once for each account and login, at the first sign-in after the login is theirs, and only once the
// organization vouches for the address its provider answered then.
[Operation("sign_on.member", "sign-in", Summary = "Makes a person signing in by their organization's provider its member.", Internal = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ProvisionSignOnMember(string Organization, string Subject) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Organization;
}
```
<!-- end-snippet -->

<!-- snippet: provisioned-sign-in-handler -->
```csharp
internal sealed class ProvisionSignOnMemberHandler(IMemberships memberships) : IOperationHandler<ProvisionSignOnMember, Unit>
{
    // Never sent again once it's granted, so a member the organization removes later stays removed.
    public async Task<Result<Unit>> HandleAsync(ProvisionSignOnMember operation, OperationContext context, CancellationToken ct)
    {
        await memberships.GrantAsync(operation.Subject, ["member"], ct);
        return Unit.Value;
    }
}
```
<!-- end-snippet -->

<!-- snippet: provisioned-schemes -->
```csharp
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
```
<!-- end-snippet -->

`FirstSignIn` carries the partition, the account's subject, the provider's key and what the provider answered at the
sign-in that attached the login (`ExternalSignIn`, its `Provider` the scheme's name), the same at every send. Its write is
done once for that account and login, for good: Levee claims it under a key of its own in the write's own transaction, kept
with no lifetime, whatever operation the app makes for it later. So two callbacks at once make one effect, a write that
committed while its answer was lost is answered done when it's sent again, and a membership the tenant revokes later
isn't granted again at the next sign-in. Identity attaching the login and the app's write are two transactions: a write
that fails leaves the person unsigned-in, the page asking them to try again, the login theirs, and it's sent again at
their next sign-in, or by [the provider's sweep](#the-providers-sweep) once it has waited five minutes. A login added on
the Logins page or confirmed on an account is provisioned too, the person already signed in. A write that fails or refuses
signs no one in and leaves a guest the browser's web holds as it was ([Guests](#guests)); a guest's own subject is never
provisioned. A login removed while
its write is in flight waits for it.
The same login attached again to the same account is provisioned where it first was, or not again.

It runs at the provider's sign-in, before any client asks the app's decision (`Decides` is asked as a client is signed
into, and may admit only members, so the membership has to be there first). So Levee judges the sign-in before the write
runs, wherever it's sent from (the sign-in, a login linked or added, the sweep): the scheme still resolves to its
provider, provisioned in the partition the login was recorded in, and where the app trusts its schemes to vouch for an
email (`EmailVouchedBy((scheme, login) => ..., (scheme, address) => ...)`, [An invitation's first
sign-in](#an-invitations-first-sign-in)), its trust read vouches now for the address the provider answered at the sign-in
that attached the login, read from that answer as it came and kept with the login's provisioning until it's done. An
address it doesn't vouch for, none answered, or a scheme provisioned elsewhere now writes nothing and signs no one in,
the page saying the sign-in isn't admitted here; the login's provisioning waits, and the organization verifying that
domain admits them at their next sign-in. A trust read that fails, or a scheme that doesn't resolve, is the "try again"
above. A write that committed before is answered done whatever the judgment says now. The write may still refuse
(`ErrorKind.Forbidden`), the same as a refusal here. Without the trust declared, the write is the only judge of whom it
grants: it reads what the provider answered (`first.Login`) itself, and that holds for a login already waiting when the
trust is taken out. A scheme's partition is the tenant's whose provider it is, for good: a provider moved to another
tenant takes a new name, as one replaced does. A name of `SchemeName.Of`'s holds this by itself: its trust read runs in
the partition it says and it's provisioned in no other, so one tenant's trust never approves a grant in another's. A name
of no partition has its trust read name the scheme alone, judged against the partition before and after it.

A login whose provisioning hasn't committed isn't a way in until it does, so taking off another credential counts it as
none ([An external login added to an account](#an-external-login-added-to-an-account)). The person sees it: adding the
login, on the Logins page or by confirming it on their account, says it was added and isn't admitted here, or that it
couldn't be finished just now, rather than going on as if it worked; and the Logins page lists it as waiting to be admitted
here, so it doesn't sign them in yet, until a sign-in with it, or the sweep, commits its provisioning.

Only a supplied scheme is provisioned: one added at start is bound to no partition. A partition holding `:` names a scope
within one, and `ProvisionedIn` throws; a scheme answered provisioned where no `Provisions` is declared resolves to nothing,
logged. What the provider answered is kept for its provisioning only until the write commits, held to what a sign-in's
cookie keeps (2 KB).

## Guests

A visitor builds something before signing in. A web makes its visitor a guest on its own server, the first time the visitor
does something that needs a caller (the funnel's first answer), never sent to the provider's pages: `await
HttpContext.SignInAsGuestAsync(ct)`, from a form carrying `<GuestKey />` ([Webs](web.md#in-production)), asks the provider for
one at its token endpoint with the web's own client credentials, and signs the browser in with the web's cookie. The provider makes an account of nothing and
issues a token whose caller is the app's `[SignedIn(Caller.Guest)]` record, an `IGuestPrincipal` held to a partition of its
own, its subject. The dispatcher refuses a guest any other partition and every scope at once (`scope.guest`), whatever the
access policy grants it, and so for the jobs and processes a guest starts, which run as the guest that started them. The
Tool registers the web for it:

<!-- snippet: tool-web-guests -->
```csharp
// A web whose visitors become guests server-to-server: its client registered for the guest grant, the rest as any web's.
await LeveeIdentitySetup.WebClientAsync(owner, "notes-web", "<from the deployment's secrets>", new Uri("https://notes.example.com/signin-oidc"),
    new Uri("https://notes.example.com/signout-callback-oidc"), guests: true, ct);
```
<!-- end-snippet -->

**Signing in keeps what it made.** The person signs in at the provider as anyone does, asked afresh, so a person the provider
already had signed in on a shared computer never takes a visitor's work: the web's challenge carries `prompt=login`, and the
provider's sign-in page, once answered, returns to the authorization bound to the sign-in made there (`levee_proved`): the
authorization goes on for that sign-in alone, never for whichever cookie the browser presents by then (another tab's sign-in,
made meanwhile), and an external login's callback signs in only for the challenge that started it. The provider signs the person
in as themselves, asks the app's decision (`Decides`) for this web at the authorization and again at the code exchange, and only
then, before the web writes their cookie, the web asks it, server-to-server (`connect/guest/merge`), to merge the guest into
them, proving both: the guest's token it alone holds, and the person's, issued to it for a sign-in proved for that very
authorization. That merge is the one way a guest's work moves: a sign-in refused before it (the decision, the login's
provisioning) moves nothing and leaves the guest, its session and its work as they were ([the
decision](decisions/a-guest-kept-when-its-sign-in-is-refused.md)). The app's operation `Guests(...)` names is sent once, in the
guest's partition, as the system, with the member's subject, and the member's cookie is written only once it commits, so what
the guest made never goes unkept. Its usual body is `IMemberships.GrantAsync(promotion.Member, "<YourTopRole>")`: the partition
the guest built becomes the member's, which it grants, never copies. It's one transaction: it declares no external effect
(enqueue a job from it instead, which commits with it), and a write its handler sends, which would commit on its own, is
refused. A guest is always merged, never promoted in place: a person who verifies for the first time is a new account, and the
guest's work moves to it by that operation, as it moves into an account that was there. Whatever the guest held ends.

A merge that can't settle now is the web's failure page, the guest's session kept, and trying again settles it; one the app's
operation refuses (`guest_refused`) is the web's refused page, the guest kept, and the transfer too (a try of it begun before
may still move the guest, and only its person recovers that): that person's next try is answered the same while the browser's
sign-in is kept, another person's asks afresh; one whose answer was lost (the provider's, or the person's cookie on its way to
the browser) is reported done to its retry, never sent twice, and to the person it moved the work to alone: another person's try
on that browser is refused (`guest_moved`), the browser as it is, until that person signs in again or the browser signs out,
and its page names both: finish signing in, or sign out, the web's own sign-out page (`/sign-out`, unless `o.Paths` moves it) whose form
posts the sign-out. The
challenge writes a reference to the guest and its transfer as it sends the browser off, so a retry from any replica carries it,
for an hour from the first try; two challenges at once carry one transfer, and a form starts no new guest while it's outstanding
(the app is answered `unauthenticated`, so the browser signs in). A guest removed lets the person sign in without it, logged,
and its retry is answered the same; one another sign-in is moving is the failure page until that move settles; a sign-in whose
guest was signed out in another tab meanwhile writes nothing and leaves the browser as it is. So does a sign-in begun with no
guest that comes back to a guest held meanwhile, or to a merge still to finish whose guest's session lapsed: its failure page's
try is a sign-in that carries the guest (the app's own start where it began one, the sign-in path where a page's own request
did). A refused or failed sign-in revokes none of the person's tokens: the provider signed them in as themselves, and that
sign-in may be another client's too.

A browser presenting no session whose guest claim holds a live guest (a first form's whose answer was lost, or one another tab
presented while a sign-in's callback was on its way) is given that guest back as its sign-in begins, so the sign-in carries it,
and a callback that finds one there writes nothing over it: its try carries it. Every challenge that can install a session, a
guest's start (the web's `/guest`) included, begun by a link from another site, which never carries the browser's antiforgery
cookie, takes one step of the web's own first (`/sign-in/continue`, the challenge protected in its address, the app's
handler not run again), so that cookie is read; a browser that still has none is given its first, and a first form another tab
sends meanwhile is the guest the sign-in's try carries. A guest's start whose browser holds a guest already is that guest,
nothing asked of the provider. A continuation is its own browser's only (the nonce its step's cookie holds): any other is the
step taken again, what the app asked kept; a browser that keeps no cookie through two steps is the page to try again, never a
session no browser can be told apart by. A challenge answered by the web itself (its step, that page, a guest given back) sets
none of OpenID Connect's correlation and nonce cookies, which only the callback of a challenge sent to the provider deletes:
a sign-in leaves none behind, and another tab's sign-in still at the provider keeps its own.

**What it takes.** The Host runs this release before the web makes guests: the web keeps only a guest whose identity token
names it as the web that made it, so against an earlier Host it answers `guest.unavailable` and holds nothing no merge could
take. So does every replica of the web that answers the sign-in's callback: an earlier one writes the person's cookie with
no merge, over the guest and its work. The web admits a person who signs in for the first time: the provider asks the
app's sign-in decision (`Decides`) at the authorization and at the code exchange, before any merge could grant a membership, so a web whose
decision admits only members refuses a first-time person carrying a guest (its work kept, the guest still usable). A rule
like "a verified person with no household isn't signed in" belongs in the web, where the sign-in lands, signing them back
out with `LeveeSignIn.SignOut(returnUrl)` ([Webs](web.md#in-production)). A guest is held by its web's session alone: no link
is made for it, and the provider writes no cookie for it. Its sign-out is the web's alone: its session ended at the provider
with the sign-out's write, its tokens revoked and cleared from its session. The provider counts the visitor's address the web names
(`GuestsPerAddressPerHour`, ten an hour), which only a confidential web registered for guests may name: the web's
`Connection.RemoteIpAddress`, so behind a proxy it runs `ForwardedHeaders` first; a web that names none is counted by its own
address. Past the count the web is answered `guest.too_many` (429, with its wait), which the app shows; an unanswered decision
is `guest.unavailable`, never 429. An `IGuestAttestation` is asked for a web's guest too, its `ClientId` the web's and no
evidence (the web checks its own, a captcha, before it asks). Two first forms at once from one browser are one guest: the web
claims it per browser (the antiforgery cookie its pages share; a form posted without its validated token, or to an endpoint
the check exempted, starts none), so the second is told to try again (`guest.unavailable`) before either writes under
another, and its retry is that guest; a form sent before the browser had the guest's cookie is told the same, never given a
second.

**Or started through the provider.** A web may start a guest from a link to its `/guest?returnUrl=/<your-path>`
(`o.Paths.Guest`), or an endpoint's `LeveeSignIn.SignInAsGuest`: the provider makes it with no page, and the web's session holds it, as one made on its server;
its sign-in merges it the same way.

**The move is the app's claim.** `Guests(...)`'s operation is sent once under a claim of the move's own, committed in its own
transaction and kept for good: that claim is the receipt. It runs in the partition holding none, as a provisioning does: one
that would hold a holder, or every holder, is refused, since its claim is read back holding none. A refusal burns the claim, committing it for nothing, so the operation
and its refusal are decided where it commits, whichever comes first, and every finisher (the merge, its retry, the sweep) reads
the same answer, however long ago the move began: moved, refused, or not yet, sent again. Nothing is ever undone or left for an
operator. Moved, the guest is marked merged with the move, then its tokens and its account go; refused, the guest is as it was.
A move begins only while the web that asked is registered to take it, read as it is then. While a move of a guest is under way
its tokens wait (its refresh answered `temporarily_unavailable`, its grant kept), so nothing it sends after the move began goes
through; and a write of the guest's already past its authentication takes a turn against the move in the app's database (a
transaction advisory lock on the guest, shared by its writes, the move's exclusive): it commits before the move reads the
guest's work, or, its turn coming after, it's refused (`unauthenticated`); a write its handler sends goes in its turn, and the
write ends only once that one has; a web's session whose token expires meanwhile is kept, its requests refused
(`session.unavailable`) until its refresh is answered. Whatever ends the guest's session (the web's sign-out, a refresh token
revoked) ends it at once, never waiting on a move: a move begins only over a session not ended.

The sweep sends again every move left under way (a Host that stopped, a failure that may pass), and cancels a recorded move
that never began within an hour. The operation is idempotent, internal, a write in an `IScopedOperation` keyed by
the guest's partition, and runs there alone: one that names another partition as it's read back from its wire is refused
before its handler. A guest unused for `GuestLifetime` (30 days) is removed with its tokens, never while a move of it is
under way, and an account a move marked merged and didn't delete is deleted by the next sweep. What it made in its partition
is the app's to keep or sweep ([the decision](decisions/a-webs-guest-made-server-to-server.md)).

**What's guaranteed.** On the web's own sign-in path, under any single lost, delayed or reordered response and any second tab of
the browser, a guest's work moves exactly once, to the person who proved themselves at the authorization whose callback moved
it, or it stays the guest's and stays usable by the browser that made it; a write the platform admitted for the guest commits
before the move reads its work, or is refused. What's out of scope, and a model-based test that drives seeded random
interleavings of it against a real web and Host, are in [the decision](decisions/a-guest-kept-when-its-sign-in-is-refused.md).

**Held:** declaring guests with no `[SignedIn(Caller.Guest)]` record fails the build
([LEVEE178](rules.md#levee178-guests-sign-in-as-a-record-the-app-marks)), and the dispatcher refuses a guest any
partition but its own and every scope at once (`scope.guest`), the jobs and processes it starts included; its work moves
only at the end of its web's sign-in, by the app's operation, sent once in one transaction, its outcome the claim it commits; and
the start refuses that operation declared with an external effect. **You decide:** the operation `Guests(...)` names and what it grants, the one action on which a web makes a
guest, and whether a guest's partition is kept or swept.

## First-party sign-in, server to server

The app's own web or native app signs a person in from its own pages, a funnel's step or its in-app assistant, with no page
of the provider's: it collects an address, has a code sent, takes the code back, and has the person signed in, a new
account or the one holding the address, the browser's guest merged into them. The Tool registers it first-party, and only
a client registered so reaches any step; a third party's client, an MCP connector, never is:

<!-- snippet: tool-web-first-party -->
```csharp
// The app's own web, which also signs people in from its own pages, server to server: a code sent to the address its page
// collected, checked, and redeemed for the person's session. A third party's client is never registered so.
await LeveeIdentitySetup.WebClientAsync(owner, "notes-web", "<from the deployment's secrets>", new Uri("https://notes.example.com/signin-oidc"),
    new Uri("https://notes.example.com/signout-callback-oidc"), guests: true, firstParty: true, ct);
```
<!-- end-snippet -->

Three steps, each callable alone: every step Levee takes is checked against the client's registration as its row is now
(never a cache), and a challenge is the registration's that began it, so a client registered again under the same
`client_id` holds none of its last registration's:

1. **Send.** `POST connect/challenge` with the client's credentials (`client_id` and `client_secret` in the body, or by
   HTTP Basic as at the token endpoint, never both, and a Basic header that can't be read is refused as that; a native
   app's `client_id` alone) and `login_hint` (an email, or a
   phone number in international form, of a kind the Host sends codes to), a web naming its visitor's address
   (`levee_address`) as its guest grant does: the code goes under the provider's caps, and the client is answered
   `auth_session`, `expires_in`, `levee_address` (as sign-in keeps it), `levee_channel` and `levee_codes_per_hour`, the
   same whether the address has an account, had its hour's codes, or the send failed. A visitor's address that asked for
   its hour's challenges at the client (`CodesPerClientPerHour`) is answered 429 `slow_down`, with its wait: its own
   rate, never the address's.
2. **Verify.** `POST connect/challenge` with `auth_session` and `code`: the code checked within the challenge's own five
   tries, and spent in the transaction that marks the challenge verified. A wrong one (one that can't be a code, empty
   or past 32 characters, among them, a try that counts towards no account's lockout; and where its vendor checks it, one the
   vendor no longer holds or couldn't be asked about) is `invalid_code`, the sixth try
   `too_many_attempts`, a challenge past its time or verified already `expired_code`, a session that isn't this client's
   `invalid_session`; a challenge whose code a cap held back, or a newer send superseded, answers as one whose code is
   live. A wrong guess at a live code counts towards the lockout of the account holding the address, as the Code page's
   does, whether or not the client waits for the answer. Verified, the client is answered `verification`, signed by the provider for it (`typ: levee-verification+jwt`,
   the address in its `levee_address`), with `expires_in` (its ten minutes), `levee_address` and `levee_channel` (the
   address proved and its kind) and `levee_verified_at` (Unix seconds); no account is made, no one is signed in. A web
   verifies a phone in onboarding, or before a credit pull, with no account ever existing; it leaves the challenge's row
   (swept a day past its deadlines), the spent code (swept once it's an hour old) and the send's audit where its
   delivery was dispatched.
3. **Sign in.** The token endpoint, `grant_type=urn:levee:params:oauth:grant-type:verification`, with
   `levee_verification_token` and `levee_session_token` (the `auth_session`; named so OpenIddict's log redacts them):
   the verification redeemed once, by its client, under the challenge it was verified in, within ten minutes of the
   verification. Only this step makes the account or signs anyone in: it finds the account holding the address or makes
   it (confirmed, as a code's sign-in on the provider's pages makes one), refuses a guest's account, one holding the
   address spelled otherwise, one locked out or unable to sign in (`access_denied`), asks the app's decision (`Decides`,
   its `SignInAttempt.FirstParty` true, and again at every refresh), and issues the person's tokens: signed in for this
   very challenge (`levee_login_here`: the first access token carries it, which a guest's merge asks of, the ID token
   omits it, and the first refresh token carries it encrypted; `auth_time` the verification's, in the access and ID
   tokens), a session (`sid`) of its own, and `levee_first_party` naming the client in the identity token through every
   refresh. Staff grants, verified addresses, invitations and the sweep hold as for any sign-in.

An address an external login holds (`RoutesAddresses`) is answered `redirect_to_web` at the send and the verification (403)
and `invalid_grant` with `levee_reason=redirect_to_web` at the grant, nothing spent: the browser goes to the web's
sign-in. Passkeys and external logins are the provider's pages, as they always were. A lost answer is a new send: the
send's (nothing to redeem), the verification's (its code spent), the grant's (its verification spent); a guest's move a
grant's sign-in began settles on the next sign-in by its kept transfer.

The web's side is Levee.Web's `SendSignInCodeAsync`, `VerifySignInCodeAsync` and `SignInWithProofAsync`, each a `Result`
([Webs](web.md#in-production)): it keeps the flow in a cookie of its own per flow, with the session the browser had as the
code was sent, so a proof is redeemed only in the browser that verified it and only while that session holds
(`sign_in.session_changed` otherwise: nothing redeemed where the change is seen before the grant; seen only as the session
is written, a sign-in or sign-out in the same moment, the verification is spent and the provider asked to revoke the tokens
it issued, so a new code either way; a request that stops where the web knows the session didn't keep them asks it
too), and signing in merges the browser's guest through `connect/guest/merge` as the sign-in callback does, then writes
the web's session. Its sign-out ends a first-party session
server-to-server, over Levee.Identity's store in the very write that clears it, recorded as the sign-out the person asked
for (the app's `SignsOut` told, by the sweep if not at once), and the browser goes straight back: it has no session at the
provider. Over a store of the web's own, the provider's end (`connect/guest/end`, which ends a first-party session too) is
asked first.

A native app is a public client: every step carries `levee_attestation` (`levee_attestation_token` at the grant), which the
Host's `IFirstPartyAttestation` judges against the digest of that very request (`FirstPartyAttempt.Request`: the issuer,
the step, the client and the step's inputs), answering the app instance it attests; a challenge sent for one instance is
verified and redeemed only by it. A public client is refused every step while no attestation is registered. Its sign-out
revokes its refresh token, which ends the session.

<!-- snippet: tool-native-first-party -->
```csharp
// The app's own native app, signing in from its own screens with no browser: each step attested by the Host's IFirstPartyAttestation.
await LeveeIdentitySetup.NativeClientAsync(owner, "notes-app", "Notes", new Uri("com.example.notes:/signed-in"), guests: true, firstParty: true, ct);
```
<!-- end-snippet -->

**What it costs.** Phishing resistance rests on the first-party check and on the app's own pages: registration keeps
third parties from using the endpoints, but no registration stops a fraudulent page from collecting a code a person types,
which no human-entered code resists; passkeys, at the provider, remain the phishing-resistant way in
([the decision](decisions/a-first-party-web-signs-a-person-in-server-to-server.md)).

**Held:** only a client registered first-party (the verification grant's permission, and no properties at all) reaches
a step, authenticated against its row as it is now, a public one only as its attested instance; a verification is redeemed
once, by its client, under its challenge, within its lifetime, the database's single update deciding; verifying makes no
account. **You decide:** which client is first-party, and, for a native app, the attestation (`IFirstPartyAttestation`) and
its refusal of replayed evidence.

## Staff, and who signs into which web

An app's own staff sign in as people do, by the methods it declares, and which web each person may sign into, as what, is
the app's to decide: Admin for its staff alone, the portal for its members and guests. The app declares an operation that
decides it, `o.SignIn.Decides(...)` where sign-in composes ([You write](#you-write)), an internal, unscoped read answering
`SignInAs`:

<!-- snippet: sign-in-decision -->
```csharp
// Who signs into which web, as what: asked by Levee as the system as someone signs into a client, and again for every token
// it issues, so what it reads is read each time, never kept. Granted: the platform's staff grant holds them; Belongs: a
// membership, or an invitation to one.
[Operation("sign_in.decide", "sign-in", Summary = "Decides who signs into which web, and as what.", Internal = true, Unscoped = true)]
public sealed record DecideSignIn(string Subject, string Client, bool Guest, bool ThirdParty, bool Granted = false, bool Belongs = false) : IOperation<SignInAs>;
```
<!-- end-snippet -->

<!-- snippet: sign-in-decision-handler -->
```csharp
internal sealed class DecideSignInHandler(IOperatorAccounts operators) : IOperationHandler<DecideSignIn, SignInAs>
{
    // Admin is the platform's staff's alone (its grant, or the operators table), the portal its people's and guests', the
    // partners' console only someone who belongs to a tenant or is invited to one, and a connector acts for whoever connects it:
    // staff under the platform's grant as staff, anyone else as a member. What it reads is read at every token, so standing taken
    // away ends a session at its next refresh.
    public async Task<Result<SignInAs>> HandleAsync(DecideSignIn operation, OperationContext context, CancellationToken ct) =>
        (operation.Client, operation.Guest, operation.Granted || await operators.HoldsAsync(operation.Subject, ct)) switch
        {
            (_, false, _) when operation.ThirdParty => operation.Granted ? SignInAs.Staff : SignInAs.Person,
            ("admin", false, true) => SignInAs.Staff,
            ("portal", false, false) => SignInAs.Person,
            ("portal", true, _) => SignInAs.Guest,
            ("partners", false, false) when operation.Belongs => SignInAs.Person,
            _ => SignInAs.Refused,
        };
}
```
<!-- end-snippet -->

Levee sends it as the system (`levee.identity`, which the access policy grants it), with a `SignInAttempt`: the account's
subject, the client (a web's or a device's client id), how the provider's sign-in was proved (`pwd`, `pwd+otp`, `otp`,
`passkey`, `external`, `guest`) and, when it was an external login, that login's scheme and the claims its handler made
(`attempt.Login?.Claims`, each its type and value, as of that sign-in), so a staff domain or group the provider names can
decide it. It carries what Levee reads as it's asked, as the person is now, memberships and invitations as of one moment,
so an acceptance committing as they're read shows its invitation or the membership it became, never neither:

- **`attempt.Memberships`:** their partitions and organizations, each with its role and `Level`, as
  `IMemberships.MineAsync` answers them.
- **`attempt.Invitations`:** the invitations pending to their verified addresses, as `IInvitations.MineAsync` answers
  them, so a web that admits only members lets in someone invited before their first membership, to accept it.
- **`attempt.Staff`:** whether the platform's grant holds them ([below](#staff-granted-by-the-platform)).
- **`attempt.Session`:** the provider's sign-in the tokens it issues carry (`sid`); null for a third-party client's.

A guest's memberships and invitations are empty: it's held to its own partition. The app's `Decides` carries what its
decision needs into its operation, `Belongs: attempt.Memberships.Count > 0 || attempt.Invitations.Count > 0`
([You write](#you-write)), since the operation is what the audit keeps. It's asked:

- **As someone signs into a client:** at `connect/authorize` (a guest's start and return included), on a device's
  approval page, at a native app's guest grant, and as a member reaches a third-party client's consent. A refusal is the
  client's `access_denied`, and the device is denied; nothing is made for a guest it refuses.
- **For every token issued:** a code exchanged, a device's code, each refresh. The token is the kind the session was issued
  as, for its client, or it isn't issued: a refusal, or another kind (staff no longer staff), revokes the session for good,
  `invalid_grant`, and the web signs in again. So taking someone's standing away ends their session at its next refresh
  (a web's within `Recheck`); what the access token they hold names lives out its lifetime, as any revocation's does.
  What can be taken away is read from the app's own data each time, as the handler above reads its operators table: the
  provider's claims are as of the sign-in. A decision that can't answer (it failed, or threw) is
  `temporarily_unavailable` and refuses nothing for good: a web keeps its session on the token it has and asks again,
  and past that token's expiry keeps the session still, refusing the request (`session.unavailable`) until it's answered.

A person is admitted as `SignInAs.Person` or `SignInAs.Staff`, a guest only as `SignInAs.Guest`, and anything else is a
refusal, the default (`Refused`) included. Someone connecting a third-party client (`attempt.ThirdParty`, its client id a
metadata document's or a registration's, never one the app lists ahead) is admitted as `SignInAs.Person`, a member's
delegate holding no more than their memberships, or, where the Host takes staff's connections, as `SignInAs.Staff` under
the platform's grant ([Staff through any MCP client](#staff-through-any-mcp-client)); any other answer, or `Staff` with no
grant, refuses it, and at a refresh revokes the consent. Undeclared, every account signs in as a person, every guest as a
guest, and no one as staff. The operation is never `[Cached]`: an answer kept would outlive the standing it read. The provider keeps
what the decision is asked with (how the sign-in was proved, the login's claims) in its cookie and in the code and the
refresh token, never in a token a client or a resource server reads; a provider's claims past 2 KB refuse that sign-in,
with the fix in the log (keep fewer, on the provider's `ClaimActions`).

Staff are their own kind, `[SignedIn(Caller.Staff)]`, never a member: no `IMemberPrincipal`, holding no membership (their
`IMemberships.MineAsync` is refused), granted what they reach by the access policy, and recorded as operators
(`Kind => SubjectKind.Operator`), so what they do is left out of a drain of what customers did
([LEVEE044](rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)). The generated mapping
makes staff's record of a staff token the Host's own validation took (or Development's token, `AddLeveeDevelopment()`,
which is staff as 0.17's mapping read staff: `levee_caller=staff` and `sub` once in any case, and no scope, parent,
client, words or holder), for the result a Levee entry point maps (`/ops`, an API's routes, MCP), never of claims. A scheme
of the app's own naming `levee_caller=staff` makes no one; and `LeveeSignIn.Principal` called in a route of the app's own,
outside those entry points, returns null for staff, so that route answers as it answers no one: Levee answers nothing
for it. A web whose staff sign in by its cookie calls the Host's operations with the access token its sign-in saved
([forwarded](#you-write)), where an entry point maps it.

`sid` is the provider's sign-in: a new one each time anyone signs in (a guest started, a person signing in,
with a guest or not), the same across a session's refreshes, and shared by the webs one sign-in reaches, as OpenID Connect means it.
Ending it ends it for every one of them ([Signing out](#signing-out)).
A device's approval is a session of its own, and so is each native app's guest grant. A delegate's token carries none: its
session is the member's consent. A person's, staff's or guest's record takes it as a positional
`string SessionId` beside the others, and is then made only from a token carrying one; one whose `SessionId` defaults to
none (`string SessionId = ""`, `string? SessionId = null`) is made from a token carrying none too, holding none, never from
one naming it blank or twice; a record without it is made as before. Declared `: ISessionPrincipal` too, it names that
sign-in to Levee, which holds to it what's begun in one sign-in and
finished in the same: a person's consent for one of the tenant's agents ([A person's consent for a holder](connections.md#a-persons-consent-for-a-holder)). A session issued before Levee kept `sid` takes its authorization's id at its first refresh, the same on every
replica, and keeps it; its access tokens until then carry none, so a record that requires it answers them 401 until that
refresh, and one whose `SessionId` defaults to none holds none. Signing out at once with an identity token's hint also
needs its `sid` to be this browser's sign-in: an earlier
sign-in's hint asks first.

## Staff granted by the platform

An app whose staff are its own people composes sign-in's module, `Levee.Identity` ([You write](#you-write)), which keeps
them, and declares that it does, `o.Staff()` beside its membership
([Operations](operations.md#you-write)), and grants staff in the platform's write, by an address or by every verified
email at a domain:

<!-- snippet: staff-grant -->
```csharp
// The platform's grants of staff: to one address, or to every verified email at a domain. Whoever one matches as they sign
// in is staff where the sign-in decision admits them, held to the grant from then on.
[Operation("staff.grant", "platform-admin", Summary = "Grants staff to an email address.", Platform = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GrantStaff([property: Personal] string Address) : IOperation<StaffGranted>;

[Operation("staff.grant_domain", "platform-admin", Summary = "Grants staff to every verified email at a domain.", Platform = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record GrantStaffDomain(string Domain) : IOperation<StaffGranted>;

public sealed record StaffGranted(Guid Grant);
```
<!-- end-snippet -->

<!-- snippet: staff-grant-handler -->
```csharp
internal sealed class GrantStaffHandler(IStaff staff) : IOperationHandler<GrantStaff, StaffGranted>
{
    public async Task<Result<StaffGranted>> HandleAsync(GrantStaff operation, OperationContext context, CancellationToken ct)
    {
        var granted = await staff.GrantAsync(operation.Address, ct);
        return granted.IsSuccess ? new StaffGranted(granted.Value.Id) : granted.Error;
    }
}

internal sealed class GrantStaffDomainHandler(IStaff staff) : IOperationHandler<GrantStaffDomain, StaffGranted>
{
    public async Task<Result<StaffGranted>> HandleAsync(GrantStaffDomain operation, OperationContext context, CancellationToken ct)
    {
        var granted = await staff.GrantDomainAsync(operation.Domain, ct);
        return granted.IsSuccess ? new StaffGranted(granted.Value.Id) : granted.Error;
    }
}
```
<!-- end-snippet -->

The first grant comes before there's any staff to send it, so it's sent by the platform's own server: a client the Tool
registers, `LeveeIdentitySetup.PlatformClientAsync(owner, "backoffice", secret, PlatformAccess, ct)`
([above](#you-write), [Clients](#clients)), asks `connect/token` by client credentials and sends `POST /ops/staff.grant` with
`{"address": "kim@corp.example"}`, or `POST /ops/staff.grant_domain` with `{"domain": "corp.example"}`
([Over HTTP](clients.md#over-http)), with its token, made the app's `[SignedIn(Caller.Platform)]` record, which the
policy grants `platform-admin` at the platform's scope. An app whose admission holds such a caller to a table of its
own admits it there first: the docs' app holds an operator to its `operators` table, so its Tool seeds the back office
as its first operator (`first-operator backoffice`, [the Tool whole](postgres.md#the-tool-whole)). Staff it matched send the next grants where the policy grants
them `platform-admin` too. There's no grant the Tool writes as the owner: a grant is the platform's write, recorded as
whoever sent it (`StaffGrant.GrantedBy`). A grant is to one target, never both: `StaffGrant.Target` says which
(`StaffTarget.Address` or `StaffTarget.Domain`) and `StaffGrant.To` holds it, canonical: an address trimmed and upper-cased, as an invitation's is, a domain
upper-cased, so a test compares it as Levee answers it.

A grant matches a person as they sign in, by the same verified addresses an invitation is matched against (a confirmed
email or phone, an email a trusted provider vouches for): an address's grant the first person to sign in with it, and no
one else after; a domain's each person with a verified email there. A sign-in records every grant it matches, whatever
grant the person already holds, so an address's grant made for someone already staff by their domain is theirs at their
next sign-in. Once matched, a person is staff by their subject, whatever becomes of the address. The sign-in decision is
told (`attempt.Staff`) and still says which web admits staff ([above](#staff-and-who-signs-into-which-web)): admitted as
`SignInAs.Staff`, the session is held to that grant, so revoking it (`IStaff.RevokeAsync`) refuses every token it issued from its next call, a code or a refresh token issued
under it included: a refresh keeps the grant it was admitted by, whatever grant matches since. Their next sign-in is
decided afresh. That holds once every Host that validates or introspects a staff token runs 0.12.0: a 0.11.0 Host knows
`Caller.Staff` but holds no token to a grant, so it honors a revoked grant's access tokens until they expire.
`IStaff.ListAsync` lists every grant with whom it matched, which a sign-in changes outside any operation, so neither it
nor a read that reaches it through others is ever kept (`[Cached]`). Undeclared, `IStaff` is refused and no one is matched; declared, the Host starts only
where the database keeps staff (an installation from before 0.12.0 runs `UpgradeLeveeSchema` and its grants first).
Staff the app decides from a table of its own are held as before, to its decision at each refresh.
Under invite-only ([Invite-only](#invite-only)) a grant admits a new account too: the first sign-in of an address a live
grant would match (an address's no one has taken, or an email at a domain's) makes its account, which the grant then
matches, so staff a domain grants need no invitation and no persona the Tool makes.

**Held:** `IStaff` outside a handler or the platform's operations, changed from an operation declaring no write, undeclared, or listed by a
`[Cached]` read throws ([run-time checks](reference/run-time-checks.md#security)); staff declared where the database
keeps none doesn't start ([startup checks](reference/startup-checks.md#postgres)); a staff record that's a member or
isn't an operator fails the build
([LEVEE044](rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)); a grant revoked
refuses every token it issued from its next call. **You decide:** the addresses and domains granted, the platform's
client that sends the first grant, and which web admits staff (`Decides`).

## An invitation's first sign-in

An owner invites an address to their tenant ([Security](security.md#an-invitation-by-address)), and the person who
proved that address accepts it. What's proved is the provider's: Levee.Identity's Host side registers `IVerifiedAddresses`, each
person's email and phone number as Identity keeps them confirmed, and an email an external login's provider vouches for
where the app trusts it to, never one given and not proved (a password's registration that never confirmed its email
matches nothing). The invitation's email links to the app's own invitations
page, plain, and the first sign-in through it lands the person in the tenant:

- **Someone new** signs in with a code sent to that address, which makes their account with it confirmed, and the page,
  now theirs, lists the invitations to it (the app's unscoped read, `IInvitations.MineAsync`) and sends the app's
  accepting write (`Joins = Join.Invited`): they're a member of the tenant, with its role, as it opens.
- **A guest** verifies with a code to that address, which makes their account, the guest merged into it (its partition
  the person's, by `Guests(...)`); then the same page, the same accept. A guest can't accept before it verifies: only a person
  joins a partition.
- **Someone with an account** signs into it as they always do; if it holds the address confirmed, the invitation is theirs.
- **Someone whose provider vouches for it** signs in with that login, where the app trusts that provider to: the
  invitation is theirs.

A provider vouches for an email only where the app says it may (per scheme added at start, once for those it supplies),
and how its answer vouches is the app's to say. The address is matched by an invitation and by the platform's staff
grants ([above](#staff-granted-by-the-platform)), an address's or its domain's, and nothing else: it never finds an
account, signs anyone in by a code or links a login, and it isn't the account's confirmed address, which only a code
makes. So a provider trusted to vouch for a domain's mailboxes makes staff of whoever it vouches for there, where the
platform grants staff that domain.

<!-- snippet: vouched-email -->
```csharp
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
```
<!-- end-snippet -->

The provider's last answer is kept with the login it came with and ends with it, and the app's delegate judges it each time an invitation is matched, so trust withdrawn or narrowed
holds at once. What the provider says is learned when the login signs in: a later answer replaces the one kept, one
issued before the login was attached never does, and one that can't be told apart from the answer kept or from the
attachment (a ticket's time is whole seconds) and disagrees vouches for nothing. A scheme
names one provider for good (Identity's logins are keyed by it), so a different provider is a new scheme. Two accounts
can each be vouched for the same address (one by a code and one by a provider, or two providers): trusting a provider is
letting it say who an invitation is for.

A tenant's own provider ([supplied as the app runs](#external-logins-the-app-supplies)) vouches as its tenant does: for
the addresses at the domains that tenant has verified, which is the app's data. One trust covers every such scheme,
`EmailVouchedBy((scheme, login) => ..., (scheme, address) => ...)`: the first reads the address the provider's last
answer says, as the per-scheme delegate does; the second makes the app's internal read, which Levee sends as the system
each time the addresses are read and which answers whether that scheme vouches for that address now:

<!-- snippet: supplied-vouch-read -->
```csharp
// Whether a tenant's provider vouches for addresses at a domain: its tenant has verified that domain. Asked by Levee as the
// system each time a person's verified addresses are read, so a domain no longer verified holds from the next read; in the
// tenant's scope its scheme's name says. The domain alone, so nothing of the mailbox is kept.
[Operation("sign_on.vouches", "sign-in", Summary = "Answers whether a tenant's provider vouches for addresses at a domain.", Internal = true)]
public sealed record SignOnVouches(string Scheme, string Domain) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => SchemeName.PartitionOf(Scheme) ?? "";
}
```
<!-- end-snippet -->

<!-- snippet: supplied-vouch-handler -->
```csharp
internal sealed class SignOnVouchesHandler(ISignOnProviders providers) : IOperationHandler<SignOnVouches, bool>
{
    public async Task<Result<bool>> HandleAsync(SignOnVouches operation, OperationContext context, CancellationToken ct) =>
        await providers.VerifiedAsync(operation.Scheme, operation.Domain, ct);
}
```
<!-- end-snippet -->

<!-- snippet: supplied-vouched-email -->
```csharp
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
```
<!-- end-snippet -->

It's judged from the login's own scheme, the provider's last answer kept with the login and the tenant's trust as the read
answers it then, so a domain no longer verified vouches for nothing from the next read, with no sign-in between. A scheme
with no tenant, a read that fails, an address outside the tenant's domains, or a name that no longer resolves to the
provider its login was made with (withdrawn, or answered by another issuer) vouches for nothing. What's vouched is
`Vouched`, never `Confirmed`, matched as any vouched address is and by nothing else. The read is internal, a read and
never `[Cached]`, granted to `levee.identity`: for a scheme naming its tenant's partition, in that partition
(`SchemeName.PartitionOf`, as above), held there as the scheme's read is, so one made for any other scope is refused
before it runs and vouches for nothing; for any other scheme, of no one's scope; it answers whether, never
the address, and one that takes the whole address rather than its domain marks it `[property: Personal]`. A write at a parent's level can't send it, so a person's
addresses read there, where a supplied login would be judged, are refused, with the fix in the log.

Vouching refuses no sign-in by a login an account holds and whose provisioning, if any, is done. A login's first sign-in by a scheme the app provisions
is judged by this trust before its write runs, the address its provider answered then, and refused if it isn't vouched
for ([A first sign-in the app provisions](#a-first-sign-in-the-app-provisions)); with `EmailVouchedBy` taken out, the
write alone judges it, waiting ones included. Refusing a sign-in whose answer is outside its tenant's domains is the app's admission: its
`Decides` ([above](#staff-and-who-signs-into-which-web)) reads the login's scheme and claims (`attempt.Login`) against that
tenant's domains and answers `SignInAs.Refused`, so the person reaches no client and is issued no token, and the web
answers its page for `access_denied`. A refusal of the provider's answer in its token's validation (`context.Fail` in the
`OnTokenValidated` of every OpenID Connect handler's `Events`) is a page as well: the sign-in didn't finish, and no one is
signed in.

An app on [an external provider](#an-external-provider) reads them from its own caller instead
([Security](security.md#verified-addresses)).

### Invite-only

A B2B app whose people arrive by invitation alone says so: `o.SignIn.InviteOnly()`. A first sign-in then makes an account
only for the address it just proved where a pending invitation names it, a partition's or a parent's, or, where the app
declares staff (`o.Staff()`), where a live staff grant would match it ([Staff granted by the platform](#staff-granted-by-the-platform)):
a code's address, as the code is redeemed, or the email an external login's provider vouches for (`EmailVouchedBy`) in the
answer the new account keeps, at its callback. Anyone
else is told who they proved they are and that no account was made, and nothing is: the provider's pages say so, the
external login's offering "Use another account" (the provider asked again, `prompt=select_account`) and, for someone with
an account, signing into it to add the login, never "I'm new here"; the app's own pages read `sign_in.uninvited`. Sending a
code answers the same either way, so no one learns which addresses are invited. An account that exists signs in as it
always did, its invitation accepted or not, and the Tool's `PersonAsync` makes a person whatever it says. A password's
registration is held as it always is, unconfirmed and signing no one in, until its code proves the address: one no
invitation names is never confirmed, and the sweep removes it an hour on. A scheme the app supplies is the tenant's to
admit by: only one provisioned in its tenant's partition (`ProvisionedIn`) makes an account, and its provisioning write,
which may refuse the sign-in, decides who's signed in, as it does without invite-only. Guests, or a way to register with no address to prove (`Passwords()` or `Passkeys()` with no code declared),
refuse the start beside it, and so does an app that doesn't compose Levee.Invitations.

<!-- snippet: invite-only -->
```csharp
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
```
<!-- end-snippet -->

The invitation's email names who it's for, twice over. Its link to the web's sign-in carries the address as `loginHint`
(`/sign-in?returnUrl=/invitations/<id>&loginHint=<address>`): the web passes it to the provider's authorization, the Login
page fills the code field with it, and an external login's provider is told it (`login_hint`, which Google, Microsoft and
OpenID Connect preselect an account by). It's only ever a prefill: whoever signs in at the provider is who comes back. And
the accepting write names the invitation the link carried (`IAcceptsInvitation`, its `Invitation` the id): accepted by an
account that doesn't hold the address it's pending to, it's refused `invitation.another_address`, its message naming the
address masked (`r***@d2.com`), so the page can say "you're signed in as `rod@d1.com`, and this invitation is for
another address" and offer to sign out, rather than `scope.uninvited`. Nothing is accepted, linked or merged: someone with
two addresses at two organizations has two accounts, each joining by its own invitation.

A staff grant admits the account and nothing more: the grant is matched as anyone's is, where the sign-in decision or the
staff pages ask, so with no decision the token a new account's first sign-in is issued is a person's, a revoked grant
taking nothing from it. An address's grant admits each account that proves its address until one of them is matched to it,
as a pending invitation does; after, it admits no one.

**Held:** under `InviteOnly()` no first sign-in makes an account for an address it didn't prove, or that neither a pending
invitation names nor a live staff grant would match, by a code, the first-party grant or an external login, whatever the
person posts; beside guests, a registration
with no address to prove, or no Levee.Invitations, it doesn't start ([startup checks](reference/startup-checks.md#sign-in));
an accept naming its invitation is told the address only where that invitation is pending in its partition, and joins no
one by it. **You decide:** whether sign-in is invite-only, which providers vouch for an address, what the invitation's
email links to, and what the page says to the wrong account.

## The pages

The sign-in pages are Levee's own Razor Pages under `/Identity/Account` (`o.Paths.Account` moves them all, `o.Paths.Pages`
one at a time, and an app's own page at a page's area path moves with it), each routed only where a declared method needs
it: Login (the declared methods, a passkey first), Code, Register, Passkeys, Password, ExternalLogin, Logins, Logout, Lockout
and AccessDenied, and SignedOut, where a sign-out lands that named nowhere to return ([Signing out](#signing-out)). Each form carries its antiforgery token, each field its label. They share one layout,
`Areas/Identity/Pages/Shared/_LeveeIdentityLayout.cshtml`, which renders `ViewData["Title"]` as the page's heading and an optional
`Head` section, and says "This page expired. Please try again." on a page shown with `?expired=1`: a form whose antiforgery
token no longer holds (another tab signed in or out since it rendered) is sent back to the page it was on, its return and
its code's flow kept, with a fresh token, never a blank 400, and a passkey's options asked with one are answered "This page
expired. Reload it and try again."; an app's own layout says it too; a page of the provider's own (a device's
verification, a consent) takes it too (a consent's answer while that consent still waits for the account signed in now:
another account's is refused to the client, and staff whose sign-in changed sign in again for the connection), and so does
`ProviderError`, the view a browser is shown for an error at the authorization or end-session endpoint that can't go
back to its client (an unknown client id, a redirect not registered): the error, its description and the request's trace
id, in `ViewData["Error"]`, `["Description"]` and `["TraceId"]`, with the status OpenIddict gave it
([the decision](decisions/a-provider-error-with-no-client-to-return-to.md)). A request that doesn't take `text/html`
is answered OpenIddict's plain text, and an error that can go back to the client still does.

A page goes on to the return address it was given only where it's root-relative and the browser reads it as this site's:
`/`, not then `/` or `\`, and no control character anywhere (a browser drops a tab or a newline, so `/`, a tab, `/` is
another host), as ASP.NET's `IsLocalUrl` refuses them, and never `~/`, which only ASP.NET reads as its root; under a
mount, only beneath it, read as the browser reads it (a `..` or a `\` that would leave it doesn't). Any other goes home,
the mount's root, never an error ([the decision](decisions/a-return-address-the-browser-reads-as-local.md)).

A client that knows who's arriving says so with the authorization's `login_hint` (an email, or a phone number its `+`
encoded as `%2B`): the Login page prefills the code field of its kind, for a code method the Host declares, and does
nothing else with it. No code is sent, no account looked up, no one signed in, and a hint that's no address, of a method
not declared, or given twice is ignored ([the decision](decisions/a-sign-in-hinted-by-its-client.md)).

### A page of the app's own

A page a person reads is the app's to render: it names a component of its own where the Host composes sign-in, and Levee
renders it in that page's place, keeping the page's handlers, its route, its authorization and the headers it sends. Each
inherits `LeveePage<TState>` (Levee.Pages, in the `Levee.Web` namespace a web's pages use): `LoginState`, `CodeState`,
`RegisterState`, `PasskeysState`, `PasswordState`, `ExternalLoginState`, `LoginsState`, `LogoutState`, `LockoutState`,
`AccessDeniedState`, `SignedOutState`, `ConsentState`, `ConsentsState`, `DeviceState` and `ProviderErrorState`. A state
holds what the page says (Levee's sentences, the page's to show or say its own way) and each form as a `PostTarget`:
`<PostForm To="...">` renders its action, its antiforgery token and the fields its handler reads back, around the inputs
a person fills in, each named as the state's member says (`Address`, `Name`, `Password`, `Code`). A form is null where
its method isn't declared. A passkey's form carries its ceremony's attributes and the field its credential is written to,
and `<PasskeyScript />` anywhere on the page runs the ceremony. A consent page of the app's own gets each word's `Group`,
whether it `Mutates`, whether its box starts `Selected` (what a staff member granted the client last time, or the reads on a
first connection) and whether it's `New`; its `Answer` carries what the page showed, so a write is granted from it too, and
`Select` posts a selection (every word, none, a group's, or the count) that answers nothing. A member's gets `Omitted`, the
words asked their roles at the chosen partition don't grant, beside `Words`, which hold what Allow grants; each of
`Partitions` with whether it's `Chosen` (first in the list), whether it's `Direct` (a membership of their own), the `Parent`
whose membership reaches it, and its `Level`; `Choose`, a form posting a partition to show its words, answering nothing;
`More`, the next page; and `Changed`, an answer that came back because what it would grant had changed. Where the Host takes
whole organizations (`t.ParentConnections()`), none is `Chosen` until the member picks one, unless they connected the client
before: `Words` and `Omitted` are empty, and an Allow comes back with its choice shown, nothing granted. A page written
before these renders the chosen partition's words and posts as it did: another radio than the chosen one comes back to
the page with that one chosen and first, unless it grants the same words.

<!-- snippet: identity-pages -->
```csharp
// The pages the app renders itself, each its own component; the rest are Levee's plain ones.
builder.AddLeveeHost(host => host.Identity(o =>
{
    o.SignIn.EmailCodes(code => new SendSignInEmail(code.Address, code.Code, code.Expires, $"sign-in:{code.Address}:{code.Expires.ToUnixTimeMilliseconds()}")).Passkeys();
    o.Pages.Login<Components.SignIn>();
}));
```
<!-- end-snippet -->

<!-- snippet: identity-sign-in-page -->
```razor
@* The provider's sign-in, in the app's own layout: Levee gives it each declared method's form, its action, its token and
   what its handler reads back; the inputs a person fills in are the page's, by the names the state gives. *@
@inherits LeveePage<LoginState>
<!DOCTYPE html>
<html lang="en">
<head><meta charset="utf-8" /><meta name="viewport" content="width=device-width, initial-scale=1" /><title>Sign in to Examples</title></head>
<body>
    <main>
        <h1>Sign in to Examples</h1>
        @if (State.Error is { } error)
        {
            <p role="alert">@error</p>
        }
        @if (State.Email is { } email)
        {
            <PostForm To="email">
                <label for="email">Email</label>
                <input id="email" name="Address" type="text" inputmode="email" autocomplete="email" value="@State.EmailHint" required />
                <button type="submit">Email me a code</button>
            </PostForm>
        }
        @if (State.Passkey is { } passkey)
        {
            <PostForm To="passkey"><button type="submit">Sign in with a passkey</button><p role="alert" aria-live="polite"></p></PostForm>
            <PasskeyScript />
        }
        @foreach (var provider in State.External)
        {
            <PostForm To="provider.Form"><button type="submit">Continue with @provider.DisplayName</button></PostForm>
        }
    </main>
</body>
</html>
```
<!-- end-snippet -->

A page the app doesn't name is Levee's plain one, and a layout of the app's at the layout's path restyles every one of
those at once. Every page, the app's or Levee's, is sent with `Referrer-Policy: no-referrer`, and the app's never kept by
a cache. A Razor Page of the app's at a page's area path (`Areas/Identity/Pages/Account/Login.cshtml`) is its own,
handlers and all, never Levee's: one is removed when its page moves to `o.Pages`
([the decision](decisions/sign-in-pages-are-the-apps-components.md)).

## The provider's sweep

Every ten minutes, on one replica at a time, as the identity role: codes past their hour, a password's registrations
whose code never came within the hour (`identity.levee_registrations`: an account with no confirmed address by design has
none, and is kept), guests unused past their lifetime, guests' moves left under way (sent again) and those never finished (cancelled), provisionings whose write didn't commit, tokens
still held by guests that are gone, webs' sessions a day past their end (`identity.levee_web_sessions`) and their
refreshes' answers once their refresh token can't be presented (`identity.levee_web_refreshes`), accounts ended whose
finisher didn't run within five minutes, and what an ended account still holds behind one that did
(`identity.levee_account_endings`, [Revoking](#revoking-and-whats-immediate)), and OpenIddict's own
expired tokens and authorizations. Sign-in's stores log the SQL they run at `Debug`
(EF's `Microsoft.EntityFrameworkCore.Database.Command`), so the sweep stays out of a Host's Information log; a command that
fails logs as any does.

## Clients

What isn't a person signing in is a client the Tool registers, its secret verified by OpenIddict:

- **A web:** `LeveeIdentitySetup.WebClientAsync`, its redirect its `/signin-oidc` and its signed-out address its
  `/signout-callback-oidc`, where `AddLeveeSignIn` answers: the authorization code flow with PKCE, refresh tokens, signing
  out.
- **A tenant's server:** `ScopedClientAsync(owner, id, secret, scopeKey, access, ct)`, client credentials, its token the
  app's `[SignedIn(Caller.Client)]` record in that scope key, limited to `access`, the operations' access words it may call.
  A key with a mode is one mode: a live credential never reaches test.
- **A tenant's server the tenant registers:** not the Tool's, but a scope's write's, `IRegisteredClients`
  ([below](#registered-clients)).
- **The platform's own server:** `PlatformClientAsync(owner, id, secret, access, ct)`, its token the
  `[SignedIn(Caller.Platform)]` record, granted what the access policy grants it among its access words. Its words are
  also the most it hands on: a role it grants or invites (an organization's member, its first owner) grants no word the
  client wasn't registered for, or it's refused `access.beyond_issuer`, so a back office that makes owners holds every
  word the top role grants ([above](#you-write)).
- **A resource server:** `ResourceServerAsync(owner, id, secret, ct)`, which checks the tokens presented to it
  ([below](#resource-servers)) and gets none of its own.
- **A device:** `DeviceClientAsync(owner, id, displayName, ct)`, a public client with no secret, signed in as the person
  who approves it ([below](#a-device)).
- **A native app:** `NativeClientAsync(owner, id, displayName, redirect, guests, ct)`, a public client with no secret, the
  authorization code flow with PKCE through the system browser ([below](#a-native-app)).
- **A third-party client** (an MCP connector) isn't the Tool's: it's known by its metadata document, or registers itself,
  and acts for a member who consents to it ([below](#third-party-clients)).

Each is made again on every run, its secret the one given, so rotating one is a deploy.

In development the Tool reads them from its own settings, `src/<App>.Tool/appsettings.Development.json`, which
`dotnet levee dev` reads as it runs the Tool from its directory ([in development](postgres.md#in-development)). The web's
client and the platform's, as the docs' Tool reads them ([the Tool, whole](postgres.md#the-tool-whole)):

```json
{
  "Identity": {
    "Web": {
      "ClientId": "portal",
      "Secret": "portal-development-secret"
    },
    "Platform": {
      "ClientId": "back-office",
      "Secret": "back-office-development-secret"
    }
  }
}
```

The web names the same client and secret as its own `Identity:ClientId` and `Identity:ClientSecret`, and the Host as
`Identity:Authority` ([Webs](web.md#in-production)). Its redirect is the web's URL at `/signin-oidc`, and its signed-out
one at `/signout-callback-oidc`: `dev` gives the Tool and each Host every web's URL as `Levee:Webs:<Web>`, by the name
it lists the web by (`Levee:Webs:Site`, [the CLI](reference/cli.md)), and a deploy sets the same key. Where `dev` knows
no URL for the web (it never ran it, and its `launchSettings.json` names no port), it sets none, and the docs' Tool
registers the web on a later run. Where every Host names a database of its own (`Postgres:Host`, or a login's own `Host`
or `Port`), `dev` runs no Tool, and `dotnet levee dev tool` refuses, since it runs as the owner of dev's database alone:
run the Tool yourself against the database the Hosts name, as a deploy does (the server, the owner's login and the
Hosts' logins, as `Postgres__...`), in Development (`DOTNET_ENVIRONMENT=Development`, for the web's client in the Tool's
own `appsettings.Development.json`), with each web's URL as `dev` lists it (`Levee__Webs__<Web>`, `Levee__Webs__Site` here). A client registered by hand (a tenant's server) is a verb of the
Tool's, run against dev's database with `dotnet levee dev tool -- <args>`.

A credential's access words are held by the dispatcher, not the policy, once the policy has granted the call: an
operation the policy grants its record but whose access its credential wasn't given is refused `access.not_granted`, and
a scope's credential runs only in its own scope key, whole, or in no scope (`scope.violation`), whatever the policy
grants. The policy is asked first, so a call it grants nothing (an access written for no record of that kind) is its own
refusal, `access.unconfigured` in the scaffold's, whatever the credential was issued. The record carries them,
`(string Subject, string ScopeKey, IReadOnlySet<string> Access)` for a client and `(string Subject, IReadOnlySet<string>
Access)` for the platform, as the positional parameter's own property, which LEVEE044 holds, so the policy may read them
and no record can widen them. A job or a process the caller enqueues keeps them, and runs held to them, whatever the
app's `IJobPrincipals` restores.

## API keys

A tenant's integration that calls with a key rather than a token: issued in the scope's own write, bound to its scope key
whole (mode and all), limited to the access words it's issued, answered once and kept as a SHA-256 hash, since a key is
256 random bits and a fast hash is the right one. The table is Levee's (`levee_api_key`), reached by the app's role through
Levee's functions alone. Keys, [registered clients](#registered-clients) and [the leads they're written with](#your-credentials-prefix)
are API access, [a module of Levee's own](modules.md#a-module-of-levees-own): composed by one reference from the Adapter
project that declares the app's context, `<PackageReference Include="Levee.ApiAccess" />`, installed by the owner's
`LeveeSchema.Modules`, its key scheme its Host side's, `<PackageReference Include="Levee.ApiAccess.Host" />` in the Host. The
contract is the app's, the issuing write's answer `[Secret]`:

<!-- snippet: security-marks -->
```csharp
[Operation("keys.issue", "member", Summary = "Issues an API key for a tenant's integration.", Effects = Effects.Write,
    Idempotency = Idempotency.Conflicts)]
public sealed record IssueKey(Guid Id, string Tenant, [property: Personal] string ContactEmail) : IOperation<IssuedKey>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record IssuedKey(Guid Id, [property: Secret] string Key); // answered once, by the write that makes it
```
<!-- end-snippet -->

<!-- snippet: api-keys-contract -->
```csharp
// Revoked at once: the next call with it is refused.
[Operation("keys.revoke", "member", Summary = "Revokes one of the tenant's API keys.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RevokeKey(Guid Id, string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// Never the key itself: what it may do, and when it was last used, to the hour.
[Operation("keys.list", "member", Summary = "The tenant's API keys.")]
public sealed record ListKeys(string Tenant) : IOperation<IReadOnlyList<KeyView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record KeyView(Guid Id, string Prefix, IReadOnlyList<string> Access, DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt);
```
<!-- end-snippet -->

and its handlers ask `IApiKeys`, in the operation's own transaction, so a key commits with the write that issues it:

<!-- snippet: api-keys-handler -->
```csharp
internal sealed class IssueKeyHandler(IApiKeys keys) : IOperationHandler<IssueKey, IssuedKey>
{
    // Bound to the scope key the write runs in, limited to what its caller may do, answered once and kept as a hash.
    public async Task<Result<IssuedKey>> HandleAsync(IssueKey operation, OperationContext context, CancellationToken ct)
    {
        var issued = await keys.IssueAsync(operation.Id, ["member"], expiresAt: null, ct);
        return issued.IsSuccess ? new IssuedKey(issued.Value.Id, issued.Value.Key) : issued.Error;
    }
}

internal sealed class RevokeKeyHandler(IApiKeys keys) : IOperationHandler<RevokeKey, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeKey operation, OperationContext context, CancellationToken ct) =>
        await keys.RevokeAsync(operation.Id, ct);
}

internal sealed class ListKeysHandler(IApiKeys keys) : IOperationHandler<ListKeys, IReadOnlyList<KeyView>>
{
    public async Task<Result<IReadOnlyList<KeyView>>> HandleAsync(ListKeys operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<KeyView>>.Success([.. (await keys.ListAsync(ct)).Select(k => new KeyView(k.Id, k.Prefix, k.Access, k.LastUsedAt, k.RevokedAt))]);
}
```
<!-- end-snippet -->

The Host takes keys with `o.ApiKeys()` beside `o.Identity(...)` in its `AddLeveeHost` ([You write](#you-write)): a bearer
token shaped as a key (the app's lead for keys, its public id, its secret: [its prefix](#your-credentials-prefix)) goes to the key scheme, any other to OpenIddict, and a key becomes
the same `[SignedIn(Caller.Client)]` record a registered client's token does, its subject the key's public id. A Host that
signs no one in with Levee.Identity takes keys alone: `builder.AddLeveeHost(o => o.ApiKeys(asDefault: true))`,
the same record marked `[SignedIn(Caller.Client)]`, and the same `LeveeSignIn.Principal(http.User)`.

- **Resolved by Levee:** the key's public id is read in a read-only unit of Levee's own, as the system subject
  `levee.keys`, never an operation of the app's; its secret's hash is compared in constant time.
- **Refused alike:** a key unknown, revoked, expired or with the wrong secret is 401, the same answer each way, on every
  route (an operation anyone may call included): a credential presented that doesn't hold is never answered as no one.
- **Issued within its issuer:** a key is issued only access words some operation declares (`access.unknown`), and only
  ones its issuer holds (`access.beyond_issuer`): a member, what its role here grants; a key or a client, its own access.
  A caller Levee knows no limit of (the platform's own, an operator) issues what the policy let it issue.
- **Repeated, not doubled:** the key's id is the write's own, so a repeat of the write conflicts, and its answer, which
  carries a `[Secret]`, is never kept to be answered again.
- **Its last use:** `last_used_at`, to the hour: written in a short unit of its own only when it's an hour old, so a busy
  key writes once an hour, and a write that fails never fails the call. `ListAsync` is never `[Cached]`, nor anything that
  sends it.
- **A stream** opened with a key is ended once the key no longer holds, as it's rechecked
  (`LeveeOptions.SubscriptionRecheck`).

**Held:** `IApiKeys` outside a handler or a scope, changed from an operation declaring no write, or listed by a `[Cached]` read throws
([run-time checks](reference/run-time-checks.md#security)); the app's role reaches the key table through Levee's
functions alone; the dispatcher holds a key's caller to its words and its scope key whatever the policy grants
(`access.not_granted`, `scope.violation`), and a record that could widen them fails the build
([LEVEE044](rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)).
**You decide:** the write that issues a key and who may send it, the access words each is issued, and its expiry.

### A key issued for a resource

What lives inside a tenant and calls in as itself, a source with its own write key or the app's agent with its own, is a
holder there ([a holder inside a scope](postgres.md#a-holder-inside-a-scope)), and its key is issued for it:
`IApiKeys.IssueForAsync(id, holder, access, expiresAt)`, the holder the app's own name for it (`agent:{id}`,
`source/{id}`), from the write that manages every holder's:

<!-- snippet: resource-keys-contract -->
```csharp
// An agent's own key: issued by the write that manages every agent's, so its caller is the agent, never the member who issued it.
[Operation("keys.issue_agent", "member", Summary = "Issues an API key for one of the tenant's agents.", Effects = Effects.Write,
    Idempotency = Idempotency.Conflicts, Holders = Holders.Any)]
public sealed record IssueAgentKey(Guid Id, string Tenant, Guid Agent) : IOperation<IssuedKey>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

<!-- snippet: resource-keys-handler -->
```csharp
internal sealed class IssueAgentKeyHandler(IApiKeys keys) : IOperationHandler<IssueAgentKey, IssuedKey>
{
    // Issued for the agent, a holder in the tenant: its caller holds it, so it reaches the agent's rows and credentials alone, and
    // what it writes takes the agent from context.Scope.Holder, never its input.
    public async Task<Result<IssuedKey>> HandleAsync(IssueAgentKey operation, OperationContext context, CancellationToken ct)
    {
        var issued = await keys.IssueForAsync(operation.Id, $"agent:{operation.Agent}", ["member"], expiresAt: null, ct);
        return issued.IsSuccess ? new IssuedKey(issued.Value.Id, issued.Value.Key) : issued.Error;
    }
}
```
<!-- end-snippet -->

Its caller is the scope's client holding that holder: the app's `[SignedIn(Caller.Client)]` record taking `string Holder`
after its access words, an `IHeldPrincipal` too, made from the key's `levee_holder` claim; a key of the scope's own makes it
holding none (`""`):

<!-- snippet: held-client -->
```csharp
// A tenant's server or API key: bound to one scope key, one mode of the tenant, and to the access words it was issued; a key
// issued for one of the tenant's agents or sources, to that holder too ("" for the tenant's own).
[SignedIn(Caller.Client)]
internal sealed record TenantClient(string Subject, string ScopeKey, IReadOnlySet<string> Access, string Holder)
    : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal, IHeldPrincipal;
```
<!-- end-snippet -->

- **The caller is the holder:** named by its key's public id, as any key is (two keys for one agent are two subjects of
  one holder), and held to its scope key, its words and its holder. Postgres keeps it to its holder's rows and the tenant's
  unheld ones, and everything the holder goes with (a kept read, an idempotency key, the audit, a job it enqueues, a
  credential sealed on its row) is its own ([the holder carried](postgres.md#a-holder-inside-a-scope)). A handler takes the
  holder where Levee carries it, `context.Scope.Holder`, never from its input; a row naming another, in a table held by
  holder, is refused `scope.violation`.
- **Issued by its manager, or itself:** a key for a holder comes from an operation reaching every holder's rows
  (`Holders = Holders.Any`), whose policy says who manages the tenant's agents, or from the holder's own call, for itself;
  any other is refused `scope.holder`. Its words are within its issuer's, as any key's (`access.beyond_issuer`).
- **A holder's keys are its own:** a held call lists and revokes its own holder's keys alone, a call holding none the
  tenant's own keys alone, and an operation reaching every holder all of them. A held call issues no key of the tenant's
  own, or a sibling's, and registers no client (a client's token holds no holder): `scope.holder`.
- **Opted into:** a client's record that doesn't take `Holder` makes no caller of a key issued for a holder, 401, never a
  caller holding none; nor does any other kind's. A Host of a release before 0.17 resolves no such key either.

**Held:** the dispatcher holds a held key's caller to its scope key, its words and its holder, and refuses it every holder's
rows, `scope.holder`; Postgres holds its rows, and a key's issue, list and revoke, to its holder; a record that could hold the
caller to another scope or holder fails the build
([LEVEE044](rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)), and so does the app's
SQL calling the key functions ([LEVEE004](rules.md#levee004-only-the-dispatcher-saves-and-commits)). **You decide:** what a
holder is and its name, the write that issues its key and who may send it, and the words each is issued.

**Not yet:** a registered client issued for a holder: its token is the identity provider's, which names none
([the decision](decisions/a-key-issued-for-a-resource.md)).

## Registered clients

A tenant's server that takes OAuth tokens, registered by the tenant itself (its console's "new integration") rather than
by the Tool: `IRegisteredClients`, issued and revoked in the scope's own write as `IApiKeys` is, bound to its scope key
whole (mode and all), or, at an organization's level, to the organization ([below](#an-organizations-own-server)),
limited to the access words it's issued and to what its issuer holds, its secret answered once and kept as a SHA-256 hash. The row is Levee's (`levee_registered_client`), reached by the app's role through Levee's functions
alone, and it is the client: the identity provider's application is a copy of it. The contract is the app's:

<!-- snippet: registered-clients-contract -->
```csharp
// A tenant's server's OAuth client, registered by the tenant: its secret answered once, by the write that registers it.
[Operation("clients.register", "member", Summary = "Registers an OAuth client for a tenant's server.", Effects = Effects.Write,
    Idempotency = Idempotency.Conflicts)]
public sealed record RegisterClient(Guid Id, string Tenant) : IOperation<RegisteredClientView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record RegisteredClientView(string ClientId, [property: Secret] string Secret);

// Revoked at once: no token is issued to it again, and the ones it holds are refused on their next call.
[Operation("clients.revoke", "member", Summary = "Revokes one of the tenant's clients.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RevokeClient(Guid Id, string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// Pending until it takes its first token, active from then.
[Operation("clients.list", "member", Summary = "The tenant's clients.")]
public sealed record ListClients(string Tenant) : IOperation<IReadOnlyList<ClientView>>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

public sealed record ClientView(Guid Id, string ClientId, bool Pending, DateTimeOffset? RevokedAt);
```
<!-- end-snippet -->

and its handlers ask `IRegisteredClients`, in the operation's own transaction, so a client exists only once the write
that registers it commits:

<!-- snippet: registered-clients-handler -->
```csharp
internal sealed class RegisterClientHandler(IRegisteredClients clients) : IOperationHandler<RegisterClient, RegisteredClientView>
{
    // Bound to the scope key the write runs in, limited to what its caller may do, its secret answered once and kept as a hash.
    public async Task<Result<RegisteredClientView>> HandleAsync(RegisterClient operation, OperationContext context, CancellationToken ct)
    {
        var issued = await clients.IssueAsync(operation.Id, ["member"], ct);
        return issued.IsSuccess ? new RegisteredClientView(issued.Value.ClientId, issued.Value.Secret) : issued.Error;
    }
}

internal sealed class RevokeClientHandler(IRegisteredClients clients) : IOperationHandler<RevokeClient, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeClient operation, OperationContext context, CancellationToken ct) =>
        await clients.RevokeAsync(operation.Id, ct);
}

internal sealed class ListClientsHandler(IRegisteredClients clients) : IOperationHandler<ListClients, IReadOnlyList<ClientView>>
{
    public async Task<Result<IReadOnlyList<ClientView>>> HandleAsync(ListClients operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<ClientView>>.Success([.. (await clients.ListAsync(ct))
            .Select(c => new ClientView(c.Id, c.ClientId, c.State == RegisteredClientState.Pending, c.RevokedAt))]);
}
```
<!-- end-snippet -->

The client asks `connect/token` by client credentials with the `client_id` and `client_secret` it was handed, and its
token makes the same `[SignedIn(Caller.Client)]` record a key or the Tool's client does, carrying every word it was
issued or the fewer it names ([below](#a-token-narrowed-to-some-of-its-words)).

- **Pending until its first token:** registering writes the row alone, nothing of the provider's, so a write rolled back
  leaves no client anywhere. Its first token request that presents its secret hands it over: the provider's copy is made
  then, with that secret (permitted the token endpoint by client credentials alone, marked with the row's id), and the row
  is recorded active as its token is issued, once the app's admission (below) admits it. A request refused (a wrong
  secret, an admission's refusal) leaves it pending; a retry with the same secret after a failure past it keeps the first
  `ActivatedAt`. A secret lost before it was handed to the server is a revoke and a new registration: it's kept nowhere.
- **Read on every call:** each token request reads the row, and the token is bound to what its activation answers, which
  locks the row, so a revoke either commits first and no token is issued, or waits and the token is refused where it's
  used; each request with one of its tokens reads the row again, so a client revoked, or one a word was taken from
  ([below](#a-clients-access-changed)), stops at once, at the Host and at
  introspection (`active: false`), and a stream it opened ends at its next recheck (`LeveeOptions.SubscriptionRecheck`).
  The Tool's clients are as they were: their tokens carry no row, and the Host validates them locally until they expire.
  Every Host that validates or introspects a registered client's token runs this release, as Levee's packages ship in
  lockstep: one from before would honor it until it expires.
- **Its own, never another's:** a copy is taken only for the row it's marked with, and the Tool refuses to make a
  registered client its own (`LeveeIdentitySetup` throws for its id); a copy of a revoked row authenticates nowhere.
- **Issued within its issuer:** as a key is: access words some operation declares (`access.unknown`) and its issuer holds
  (`access.beyond_issuer`), a member's role there and its organization's together
  ([membership at a parent's level](decisions/membership-at-a-parents-level.md)).
- **Listed:** `ListAsync`, each with its `State` (`AwaitingHandOver`, `Pending`, `Active`, `Revoked`) and when it was let in
  (`HandedOverAt`, apart from its first token, `ActivatedAt`), never its secret or its hash; never `[Cached]`, nor anything
  that sends it, since its activation is written outside any write.

A client whose secret goes somewhere first (a secrets manager, a vault its server reads) is issued for a hand-over: its
secret is answered once, as any client's, and its token requests are refused (`unauthorized_client`, after its secret is
checked) until the app's own write lets it in, once the vault holds the secret:

<!-- snippet: registered-clients-hand-over-contract -->
```csharp
// A client whose secret goes to a vault before its server takes it: answered once, let in only by the hand-over write.
[Operation("clients.register_vaulted", "member", Summary = "Registers an OAuth client let in once its secret is in the vault.",
    Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record RegisterVaultedClient(Guid Id, string Tenant) : IOperation<RegisteredClientView>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// Sent once the vault holds the secret: from then, the client may take a token.
[Operation("clients.hand_over", "member", Summary = "Lets in a client whose secret is in the vault.", Effects = Effects.Write,
    Idempotency = Idempotency.Idempotent)]
public sealed record HandOverClient(Guid Id, string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

<!-- snippet: registered-clients-hand-over -->
```csharp
internal sealed class RegisterVaultedClientHandler(IRegisteredClients clients) : IOperationHandler<RegisterVaultedClient, RegisteredClientView>
{
    // Its secret answered once, as any client's; its token requests refused until the hand-over below.
    public async Task<Result<RegisteredClientView>> HandleAsync(RegisterVaultedClient operation, OperationContext context, CancellationToken ct)
    {
        var issued = await clients.IssueForHandOverAsync(operation.Id, ["member"], ct);
        return issued.IsSuccess ? new RegisteredClientView(issued.Value.ClientId, issued.Value.Secret) : issued.Error;
    }
}

internal sealed class HandOverClientHandler(IRegisteredClients clients) : IOperationHandler<HandOverClient, bool>
{
    public async Task<Result<bool>> HandleAsync(HandOverClient operation, OperationContext context, CancellationToken ct) =>
        await clients.HandOverAsync(operation.Id, ct);
}
```
<!-- end-snippet -->

`HandOverAsync` is false for a client that isn't awaiting one here (let in already, revoked, or another scope's). A client
issued with `IssueAsync`, and every client registered before 0.12.0, was let in as it was issued.

Whether a client is issued a token now (its tenant suspended, its mode not served) is the app's: `o.SignIn.AdmitsClients(...)`
beside `Decides` ([You write](#you-write)), an internal read in the client's own scope:

<!-- snippet: client-admission -->
```csharp
// Whether a tenant's client is issued a token now: asked by Levee as the system, in the client's own scope, for every token.
[Operation("sign_in.admit_client", "sign-in", Summary = "Decides whether a tenant's client is issued a token.", Internal = true)]
public sealed record AdmitClient(string Tenant) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

<!-- snippet: client-admission-handler -->
```csharp
internal sealed class AdmitClientHandler(ITenantStanding standing) : IOperationHandler<AdmitClient, bool>
{
    // Read in the client's own scope, so the standing is the tenant's alone; a tenant's test mode isn't served in production.
    public async Task<Result<bool>> HandleAsync(AdmitClient operation, OperationContext context, CancellationToken ct) =>
        !context.Scope.Key!.EndsWith(":test", StringComparison.Ordinal) && !await standing.SuspendedAsync(ct);
}
```
<!-- end-snippet -->

Levee sends it as the system (`levee.identity`, which the access policy grants it) in the client's full scope key, so it
reads that tenant's own rows, with a `ClientAttempt`: the client id, the scope key and the access words. It's asked for
every client-credentials token of a client bound to a scope, a registered one and the Tool's `ScopedClientAsync` alike;
the platform's own client is never asked. `false` is the client's `unauthorized_client`, and the next request asks again;
one that can't answer is `temporarily_unavailable`. It's never `[Cached]`. What each call may do once a token is issued is
the operations' `IAdmission`, as for any caller.

**Held:** `IRegisteredClients` outside a handler, a scope or an organization's level, changed from an operation declaring
no write, or listed by
a `[Cached]` read throws, and so does the Tool registering a client a row holds ([run-time
checks](reference/run-time-checks.md#security)); a client's admission that writes, isn't in the client's scope or is
`[Cached]` doesn't start ([startup checks](reference/startup-checks.md#security)); the app's role reaches the clients'
table through Levee's functions alone, and every token request and every call reads the row, so a revoke stops the
client at once. **You decide:** the writes that register, hand over and revoke a client and who may send them, the words
each is issued, and whether a tenant's client is issued a token now (`AdmitsClients`).

### A token narrowed to some of its words

A token request may name some of the client's access words as its `scope`, and the token carries those alone, so the
dispatcher holds it to them; naming none, it carries every word, as before. One client serves a server's every job, each
asking for what it does (a read-only token beside the one that writes), never a second client per word:

<!-- snippet: registered-client-narrowed-token -->
```csharp
// A tenant's server's job that only reads asks for its read word alone: one client, a token of fewer words, never a
// second client per word.
public static async Task<string> AccessTokenAsync(HttpClient host, string clientId, string secret, IEnumerable<string> words,
    CancellationToken ct)
{
    using var response = await host.PostAsync("connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
    {
        ["grant_type"] = "client_credentials",
        ["client_id"] = clientId,
        ["client_secret"] = secret,
        ["scope"] = string.Join(' ', words),
    }), ct);
    response.EnsureSuccessStatusCode();
    using var token = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
    return token.RootElement.GetProperty("access_token").GetString()!;
}
```
<!-- end-snippet -->

A word that isn't one of the client's is refused by OpenIddict's own checks (`invalid_scope` for one no operation
declares, `invalid_request` for another client's), and so is OpenID Connect's own (`openid`, `offline_access`), which a
client credential never takes. Each word that's an OAuth scope token is registered with the provider and permitted to the
client's copy; discovery lists none of them, since a connector can't ask for them. The Tool's scope and platform clients
narrow the same way. While a Host from before 0.12.0 still issues tokens, one it issues carries every word: take a fresh
token once none does.

**Held:** the provider issues no word the client wasn't issued, and the dispatcher holds the token's caller to the words
it carries (`access.not_granted`), whatever the policy grants. **You decide:** which words each of the server's token
requests names; the client's own words are its registration's.

### A client's access changed

A client's words change in place, its secret and its server's configuration kept: `ChangeAccessAsync`, in the same write
that may revoke it, names the words to add and the words to remove, never a whole new set, so two changes at once never
undo each other:

<!-- snippet: registered-clients-change-access-contract -->
```csharp
// A client's words changed, its secret kept: the words to add and the words to remove, never a whole new set.
[Operation("clients.change_access", "member", Summary = "Adds and removes the access words of one of the tenant's clients.",
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ChangeClientAccess(Guid Id, string Tenant, IReadOnlyList<string> Add, IReadOnlyList<string> Remove) : IOperation<bool>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

<!-- snippet: registered-clients-change-access -->
```csharp
internal sealed class ChangeClientAccessHandler(IRegisteredClients clients) : IOperationHandler<ChangeClientAccess, bool>
{
    // A word added is held to what the caller may do; one removed stops the client's tokens at once.
    public Task<Result<bool>> HandleAsync(ChangeClientAccess operation, OperationContext context, CancellationToken ct) =>
        clients.ChangeAccessAsync(operation.Id, operation.Add, operation.Remove, ct);
}
```
<!-- end-snippet -->

- **Only what's added is held to the caller,** as an issuance is (`access.unknown`, `access.reserved`,
  `access.beyond_issuer`): a word removed may be one the caller lacks, or one no operation declares any more, so a member
  narrows a client someone with more issued.
- **A removal bites at once:** the row's generation rises, and every token issued before is refused where it's used (the
  Host, introspection, a stream at its next recheck), as a revoked client's is; the client's next token carries what's left.
  A word removed and added back never revives a token from before.
- **An addition waits for the next token:** tokens already issued go on with the words they carry.
- **Never left with none:** a change that would leave the client no word is refused (`input.invalid`): revoke it instead.
  One naming no word, or a word both ways, is refused too. `false` where the scope has no such client unrevoked, as
  `RevokeAsync` answers.
- **A token carries only what the app admitted:** a change committed while a token request is admitted makes the request
  read the row again and ask the admission again, so no token carries a word the app's `AdmitsClients` wasn't asked about.

The platform changes a client at the target it names with `ChangeAccessAsync(CredentialTarget, ...)`, and staff through
`levee.clients.change_access` ([The platform's administration](admin.md#credentials-asked-by-the-model-taken-by-the-person)).
Edit clients only once every Host runs this release: a Host from before refuses a changed client's token requests, and a
narrowed client's tokens, rather than honor a word the app took away. The owner's adoption rerun compares the words the
client was adopted with, so it keeps a change made since.

**Held:** the change runs under the client's row lock, in the caller's transaction; the database refuses one that names no
word or names one both ways, writes none that would leave the client no word, and holds every token to the generation it was
issued at, so a removed word is honored nowhere once the write commits. **You decide:** the write that changes a client's words and who may send
it.

### An organization's own server

An organization's server is one client for every project under the organization, registered by its member in a write at
its level (`Level = ScopeLevel.Parent`), within what their roles there grant, and listed and revoked there; the access
policy grants that write at the organization's level, where the scope's `Parent` is set and its `Key` null
([Security](security.md#membership-at-a-parents-level)):

<!-- snippet: organization-client-contract -->
```csharp
// An organization's server's client, registered by its owner at the organization's level: one credential for every project
// under it, each call naming its project.
[Operation("organizations.register_client", "owner", Summary = "Registers an OAuth client for an organization's server.",
    Level = ScopeLevel.Parent, Effects = Effects.Write, Idempotency = Idempotency.Conflicts)]
public sealed record RegisterOrganizationClient(Guid Id, string Organization) : IOperation<RegisteredClientView>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}

// Whether an organization's client is issued a token now: asked by Levee at that organization, for every token.
[Operation("sign_in.admit_organization_client", "sign-in", Summary = "Decides whether an organization's client is issued a token.",
    Internal = true, Level = ScopeLevel.Parent)]
public sealed record AdmitOrganizationClient(string Organization) : IOperation<bool>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}
```
<!-- end-snippet -->

<!-- snippet: organization-client-handler -->
```csharp
internal sealed class RegisterOrganizationClientHandler(IRegisteredClients clients) : IOperationHandler<RegisterOrganizationClient, RegisteredClientView>
{
    // Bound to the organization the write runs at, limited to what its owner's role there grants.
    public async Task<Result<RegisteredClientView>> HandleAsync(RegisterOrganizationClient operation, OperationContext context, CancellationToken ct)
    {
        var issued = await clients.IssueAsync(operation.Id, ["member"], ct);
        return issued.IsSuccess ? new RegisteredClientView(issued.Value.ClientId, issued.Value.Secret) : issued.Error;
    }
}

internal sealed class AdmitOrganizationClientHandler(ITenantStanding standing) : IOperationHandler<AdmitOrganizationClient, bool>
{
    // Read at the organization's level, so the standing is that organization's alone.
    public async Task<Result<bool>> HandleAsync(AdmitOrganizationClient operation, OperationContext context, CancellationToken ct) =>
        !await standing.SuspendedAsync(ct);
}
```
<!-- end-snippet -->

Its token makes the app's `[SignedIn(Caller.ParentClient)]` record, `(string Subject, string ParentKey, IReadOnlySet<string>
Access)`, an `IParentScopedPrincipal` (its token's `levee_parent`, told at introspection too): each call names its project,
and the database holds it to one under its organization as the unit of work opens (`scope.parent` otherwise), in any of
that project's modes, which one being the app's `IAdmission`'s to judge. It reads at its organization's level, writes
nothing there, and never runs across every scope, enqueues work or opens a stream, as every caller held to a parent.
`o.SignIn.AdmitsParentClients(...)` asks whether it's issued a token, an internal read at its organization's level sent as a
`ParentClientAdmitter` held to that organization, which the access policy grants by type; `Levee.Testing`'s
`SignInCallers.ParentClientAdmission(parent)` makes one for a test.

**Held:** its record is an `IParentScopedPrincipal` whose `ParentKey` and `Access` are its own positional parameters, or
the build fails ([LEVEE044](rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)); the
database holds each call to a project under its organization as the unit of work opens (`scope.parent`); it's issued
only words its member's role there grants (`access.beyond_issuer`). **You decide:** the write at the organization's level
and who may send it, the words it's issued, `AdmitsParentClients`' read, and which of a project's modes a call reaches
(`IAdmission`).

## A device

A CLI or a TV signs a person in by the device authorization grant: it asks `connect/device` for a code, shows the person
the code and `/Identity/Account/Device`, and polls `connect/token` until they answer. `Levee.Client`'s
`LeveeDeviceSignIn` is the device's side, given the provider's address (its mount included): it finds the endpoints in the
provider's discovery there, asks for `offline_access` (a refresh token; no `openid`, since the device needs no identity
token), waits at the interval the provider gives, slower when it's asked to and after a poll that didn't arrive, and
answers the person's tokens, `device.denied` or `device.expired`. It follows no redirect and sends nothing outside the
provider's mount, so a refresh token reaches the provider alone. Its transport is its own, never a handler of the
caller's (one that follows a redirect can't be told from one that doesn't); a device behind a proxy names it, the third
argument (`IWebProxy`, the system's otherwise):

<!-- snippet: device-sign-in -->
```csharp
// A CLI signing its person in: the code shown, the person's answer waited for, their token the client's bearer from then on.
public static async Task<Result<DeviceTokens>> SignInAsync(Uri host, TextWriter screen, CancellationToken ct)
{
    using var device = new LeveeDeviceSignIn(host, "notes-cli"); // the provider's address, its mount included
    var code = await device.StartAsync(ct);
    if (!code.IsSuccess)
    {
        return code.Error;
    }
    await screen.WriteLineAsync($"Open {code.Value.VerificationUri} and enter {code.Value.UserCode}.");
    return await device.WaitAsync(code.Value, ct);
}
```
<!-- end-snippet -->

The access token is the bearer of a `LeveeClient` from then on, and `RefreshAsync(tokens.RefreshToken)` the next one
before it expires. Where the app decides who signs in ([above](#staff-and-who-signs-into-which-web)), the device's token
is the kind it decides for the device's client, asked as the person approves it and at each refresh; a guest approves no
device. A decision that can't answer as they allow it denies nothing: the page says to try again, and the code stays
pending. The page is Levee's, on the sign-in
pages' one layout (`_LeveeIdentityLayout`), or the app's own (`o.Pages.Device<T>()`), as any of them
([A page of the app's own](#a-page-of-the-apps-own)). Whoever isn't signed in is sent to sign in, however the app signs people in, and back. It names the device by
the display name it was registered with, and asks the person to allow or deny it; allowed, the device's token is the
person's, with what the device asked for (`offline_access`, for a refresh token), and their memberships decide the rest.
A code answers once, and a person tries a few a minute: a code presented again after it's been answered revokes what it
was answered with, as OpenIddict holds a token replayed.

**Held:** by the provider, not the build: the device's token is the person's who approved it, of the kind the app's
decision answers at the approval and at each refresh; a guest approves none; a code answers once. **You decide:** the
device's client and the name it's shown by (`DeviceClientAsync` in the Tool), where the device keeps its refresh token,
and the approval page's look.

## A native app

A phone's or a desktop's app signs a person in through the system browser (`ASWebAuthenticationSession` on iOS, a Custom
Tab on Android), never a web view: the authorization code flow with PKCE, as a web's, sent back to an address the app owns,
a claimed `https` link or a private-use scheme named for a domain it holds (RFC 8252). The Tool registers it, and refuses
any other redirect:

<!-- snippet: tool-native-client -->
```csharp
// A native app: a public client, no secret, sent back to an address it owns; with guests, it starts one at the token endpoint.
await LeveeIdentitySetup.NativeClientAsync(owner, "notes-app", "Notes", new Uri("com.example.notes:/signed-in"), guests: true, ct);
```
<!-- end-snippet -->

Its tokens are the app's to keep: the refresh token in the platform's secure store (the Keychain, the Android Keystore),
spent by each refresh, which answers the next.

**Its guest.** With `guests: true` and `Guests(...)` declared, a person builds something in the app before signing in. The
app starts its guest at the token endpoint, no browser, and gets the guest's tokens: the same guest as a web's, its own
partition, `GuestLifetime` unused, the same sweep. It asks `offline_access`, for the refresh token that keeps the guest;
`openid` is the sign-in's, asked at the authorization request where the app wants an identity token.

```http
POST /connect/token
grant_type=urn:levee:params:oauth:grant-type:guest&client_id=notes-app&scope=offline_access&levee_attestation=<optional>
```

When the person signs in, through the system browser, they sign in as themselves: the guest stays the app's, its tokens
and its partition as they were, and nothing of it moves to the person. Only a web's guest moves, at its web's sign-in
([the decision](decisions/a-guest-moved-only-by-its-webs-sign-in.md)).

**Abuse.** A guest grant is counted by its client address, `GuestsPerAddressPerHour`, as a web's guest is, and a carrier
shares one address among many phones. An app that attests its devices (App Attest, Play Integrity) registers an
`IGuestAttestation`, `services.AddScoped<IGuestAttestation, <YourAttestation>>()`, asked on every grant with what the app
sent as `levee_attestation`: refused starts no guest (`invalid_grant`), a device it vouches for is counted on its own
(`GuestsPerDevicePerHour`, its key kept as a keyed HMAC), and unattested is counted by its address. Past either, 429 with
`Retry-After`; a sign-in decision that couldn't be answered is 400 `temporarily_unavailable`, tried again soon with backoff.
Any challenge the attestation signs is the app's own endpoint's.

<!-- snippet: guest-attestation -->
```csharp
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
```
<!-- end-snippet -->

A guest started through the provider (`levee_guest`) is a web's alone: a public client starts its guest by the grant, where
its attestation is asked.

### A native app in development

Under `dotnet levee dev`, the app signs in as it does deployed: through the system browser, to the Host's authorization
endpoint, and back to its registered redirect. The dev provider's page leads there as it leads to a web's callback
([sign in](dev.md#sign-in)); `dotnet levee dev signin <web> --as <email> --client <the-app's-client-id>` arms the next
sign-in and skips the page.

Where the app reaches the Host from:

- **The iOS simulator** shares the Mac's network, so it reaches the Host at `localhost`, as its issuer names it. It trusts
  the development certificate once added as a root:
  `dotnet dev-certs https --export-path dev.crt --format PEM`, then `xcrun simctl keychain booted add-root-cert dev.crt`.
- **An Android emulator** is another machine: `10.0.2.2` is no name the dev provider answers, nor the issuer.
  `adb reverse tcp:<port> tcp:<port>` reaches the Host at `localhost` from the emulator. Android won't take the
  development certificate as a user CA (it's a leaf, not an authority), so make a development CA and a `localhost` leaf it
  signs, serve the leaf from the Host through its user secrets (`Kestrel:Certificates:Default:Path` and `:Password`, no
  tracked file), and install the CA on the emulator. A Custom Tab's browser (the user's default, Chrome usually) trusts a
  user CA; the app's own token exchange trusts one only where a `debug-overrides` entry of its
  `network_security_config` says so, in debug builds alone. Check both: discovery in the tab, the token exchange in the app.
- **A device** reaches the Host through a tunnel, which serves it at a public https URL with a certificate the device
  already trusts:

```sh
cloudflared tunnel --url https://localhost:5443 --no-tls-verify   # prints https://<name>.trycloudflare.com
dotnet levee dev --public-url https://<name>.trycloudflare.com/
```

  The Host's issuer is the tunnel's URL this run, every web's authority with it. The dev provider then signs in only whom
  this machine approves, at localhost too, since a tunnel could reach it as localhost: its page shows a code, and
  `dotnet levee dev signin --challenge <code> --as <email>` approves that one sign-in (dev prints the code too, among the Host's lines), and the page goes on by itself. A phone's browser may hold
  the last step, into the app, until it's tapped (Android's does, for a step no tap started): the page then says so and links
  the way back, which a tap lets through. The tunnel
  must keep the Host header it was reached at (cloudflared's and ngrok's default). While it's served, the Host fetches no
  third party's document from this machine, `ThirdPartyClients(localhost: true)` or not, since anyone reaching the tunnel
  could start that fetch; the start says so.

The app's own build points at the issuer it reaches, the simulator's `localhost`, the emulator's reversed port or the
tunnel's URL, and registers nothing new: its redirect is the one the Tool registered.

## Third-party clients

An app that serves MCP lets Claude's and ChatGPT's connectors, and any MCP client, act for a member, as the [MCP
authorization specification](https://modelcontextprotocol.io/specification/2026-07-28/basic/authorization) has it. It's
opt-in, and an app that takes none has no consent page, no metadata route and no client but the Tool's. Taking them is
four pieces, each where the app already composes that part:

- **The Host's options:** `o.ThirdPartyClients()` in its `o.Identity(...)`, and the Host's public origin as its issuer: the
  `Identity:Issuer` setting, read where `o.Issuer` isn't set. With no https issuer the Host doesn't start.
- **The resource:** a mark on each endpoint a client may be issued a token for, `.LeveeResource(name, words)`, in the Host.
  A word it's marked for that no operation declares, or no line describes, doesn't start; a Host that marks none starts,
  and issues no third-party client a token.
- **The token's caller:** the app's `[SignedIn(Caller.Delegate)]` record, in the Composition beside its others. A Host
  whose mapping can make no such record doesn't build; what the record may do is its access policy's arm, as for any caller.
- **Each word's line:** `[assembly: AccessWord(...)]` beside the operations that declare it, in Contracts
  ([below](#an-access-words-line)): what the consent page tells the member they're granting.

What's left out has a default: a partition is shown by its key ([A partition's name](#a-partitions-name)), the consent
page is Levee's, on `_LeveeIdentityLayout`, until `o.Pages.Consent<T>()` names the app's, dynamic registration is off, and
no client's metadata document is fetched from this machine. Where the Host composes sign-in:

<!-- snippet: third-party-clients -->
```csharp
// Third-party clients (an MCP connector) a member lets act for them: every URL they're told is the Host's public https
// origin, Identity:Issuer (in Development, its https launch URL).
public static LeveeIdentityOptions TakeConnectors(this LeveeIdentityOptions o) => o.ThirdPartyClients();
```
<!-- end-snippet -->

Its MCP server runs over HTTP, each call as its own request's caller, made from the token as `/ops` makes it, and is
marked a resource after `UseAuthentication`:

<!-- snippet: mcp-http-server -->
```csharp
// MCP over HTTP: each call as its request's own caller, made from its token as /ops makes it (a member's consented app's
// delegate among them), through the pipeline.
var mcp = builder.Services.AddMcpServer().WithHttpTransport()
    .WithLeveeOperations(request => ValueTask.FromResult(request.User is { } user ? LeveeSignIn.Principal(user) : null));
```
<!-- end-snippet -->

Its staff words are for staff's connections ([Staff through any MCP client](#staff-through-any-mcp-client)), with `t.Staff()`;
a Host taking members' clients alone marks the resource without them (`.LeveeResource("Examples", "member")`):

<!-- snippet: mcp-http-resource -->
```csharp
// A resource third-party clients may be consented to, for what a member may do, and what staff may connect a client for: its
// metadata served, a token for it taken here alone. Staff make a role only holding every word of it (access.beyond_issuer):
// founding an organization makes its owner, of the top role, and an invitation makes the role it names, so the top role's
// words are offered beside the administration's.
app.MapMcp("/mcp").LeveeResource("Examples", "member")
    .LeveeStaffAccess("platform-admin", "levee.directory.read", "levee.directory.write", "owner", "member");
```
<!-- end-snippet -->

The token's caller is the app's `[SignedIn(Caller.Delegate)]` record, beside its others ([You write](#you-write)), named for
what it is (`ConnectedApp`): never `Delegate`, which `System`, in every file's implicit usings, already names. A Host that
takes third-party clients, and whose mapping can make no such record, doesn't build
([LEVEE180](rules.md#levee180-third-party-clients-act-as-a-record-the-app-marks)). A person's consents are theirs to list and revoke from
their own unscoped operations:

<!-- snippet: consents-contract -->
```csharp
// The apps a person has let act for them, across every tenant: theirs to list and revoke, in no one's scope.
[Operation("consents.mine", "person", Summary = "The apps the caller has let act for them.", Unscoped = true)]
public sealed record MyConnectedApps : IOperation<IReadOnlyList<ConnectedAppView>>;

[Operation("consents.revoke", "person", Summary = "Revokes an app's access, and every token it holds, at once.", Unscoped = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record RevokeConnectedApp(Guid Id) : IOperation<bool>;

public sealed record ConnectedAppView(Guid Id, string Client, string Name, string Tenant, IReadOnlyList<string> Access, DateTimeOffset GrantedAt, string? Organization = null);
```
<!-- end-snippet -->

<!-- snippet: consents-handlers -->
```csharp
internal sealed class MyConnectedAppsHandler(IConsents consents) : IOperationHandler<MyConnectedApps, IReadOnlyList<ConnectedAppView>>
{
    public async Task<Result<IReadOnlyList<ConnectedAppView>>> HandleAsync(MyConnectedApps operation, OperationContext context, CancellationToken ct) =>
        Result<IReadOnlyList<ConnectedAppView>>.Success([.. (await consents.MineAsync(ct))
            .Select(c => new ConnectedAppView(c.Id, c.Client, c.ClientName, c.Scope, c.Access, c.GrantedAt, c.Parent))]);
}

internal sealed class RevokeConnectedAppHandler(IConsents consents) : IOperationHandler<RevokeConnectedApp, bool>
{
    // The identity store's: revoked at once, its tokens with it, whether or not this write commits; repeated, it's false.
    public async Task<Result<bool>> HandleAsync(RevokeConnectedApp operation, OperationContext context, CancellationToken ct) =>
        await consents.RevokeAsync(operation.Id, ct);
}
```
<!-- end-snippet -->

- **The resource:** a request on a marked endpoint with no credential the Host takes is 401, `WWW-Authenticate` naming
  its metadata (RFC 9728, `/.well-known/oauth-protected-resource/mcp`); every URL there and in discovery (RFC 8414 and
  OpenID's) is the issuer's, never the host a request names. A token is issued for one resource (RFC 8707's `resource`,
  its URL the issuer's origin and the endpoint's path) and taken there alone, in the `Authorization` header: on `/ops`, on
  another resource, or in the address or a form, it's 401. The Host reads no bearer token from a form or the address
  anywhere, so a vendor's form-encoded callback keeps the bytes its signature is over
  ([the decision](decisions/a-bearer-token-read-from-its-header-alone.md)). A refresh that names fewer words is issued
  only those, and one naming none of them is refused.
  Levee's own tokens are taken on a marked endpoint as everywhere.
- **The client:** a client id that's an `https` URL is its metadata document, fetched as [a tenant's
  endpoint](connections.md#a-tenants-endpoint) is sent to (no private address, judged as it connects; no redirect; 5 KB at
  most) and kept while its cache allows. Its `redirect_uris` are held exactly, but for a loopback one, which matches on any
  port: `http://127.0.0.1` and `http://[::1]` as RFC 8252 has it, and `http://localhost`, which the RFC discourages, for
  the clients that register it. A local client listens wherever is free each run. It authenticates with PKCE (S256) alone.
  `t.DynamicRegistration()` lets a client register itself at `connect/register` (RFC 7591), off by default: anyone may
  then make a client named anything. New clients are a few an hour (`MetadataClientsPerHour`,
  `RegistrationsPerAddressPerHour`), and one unused for `UnusedClientLifetime` goes with its consents.
- **The consent:** the member signs in as the app signs people in, and the consent page (Levee's, on
  `_LeveeIdentityLayout`, or the app's own: `o.Pages.Consent<T>()`) names the client, its host and where it returns, the access words it asks for (the resource's own when it asks none:
  `openid`, `profile` and `offline_access` are never words, so a connector asking only those is asked for the resource's
  own; [the decision](decisions/a-connector-asking-openid-and-profile.md)),
  each by its line ([below](#an-access-words-line)), how the client became known (its metadata document at its host, or
  registering itself) and that who runs it hasn't been verified, and the member's partitions to choose from, each by its
  name ([below](#a-partitions-name)), its key where the app names none: those they hold a membership of their own in first,
  every one, then those under an organization they're a member of ("One project, through an organization", never its key), once each,
  50 to a page, "Show more" continuing after the last. The client's earlier connection is offered on every page, chosen. For the
  partition chosen, the page shows what the client would be granted, the words the member's roles there (their own and
  their organization's together, as the dispatcher holds them) grant, and, apart, the words asked that they don't: left
  out, never refused whole. "Show what it gets there" shows another's, answering nothing. Allow grants exactly what the
  page showed, read again as it's posted: where the partition no longer grants those words (a role, a membership, a move,
  a word that writes now), or the form isn't the page's, nothing is granted and the page comes back as it is now. A
  partition granting none of them has no Allow, and an answer there is refused (`access.beyond_issuer`, as
  `invalid_scope`). It's answered once ([the decision](decisions/a-consent-reaching-an-organizations-projects.md)).
- **The token:** the app's `[SignedIn(Caller.Delegate)]` record, `(string Subject, string ScopeKey, string Client,
  IReadOnlySet<string> Access) : Principal(Subject), IDelegatePrincipal`: the member, in the one partition they chose,
  held to the consented words as a key is (`access.not_granted`), never in no scope or joining one (`scope.violation`),
  and still to their membership. With `openid` granted, the client is given an ID token too, naming the member by `sub`
  alone, with `auth_time` and the consent as its `sid` (so, as a sign-out's hint, it signs no browser out unasked);
  `profile` adds nothing. Its scope key is the one the member chose, compared exactly: a delegate consented in `acme`
  reaches none of its sub-scopes (`acme:live`), whatever the member does there
  ([held](decisions/a-consent-reaching-its-partitions-subscopes.md)); one consented at `acme:live`, where the app offers it
  ([below](#a-sub-scope)), reaches only that. The audit names the member and, in `client`, the client. An MCP tool it
  wasn't consented to is 403 `insufficient_scope`, naming the word.
- **Consents:** kept and revoked at once, on the Connected apps page (`/Identity/Account/Consents`) or by the person's own
  unscoped operations through `IConsents` (`MineAsync()` from a read, `RevokeAsync(id)` from a write, `Effects.Write`): its tokens are
  refused from then on, its refresh tokens with them. The revocation is the identity store's, so it holds whether or not
  the write commits, and a second one answers false: the write is idempotent. Asked from a delegate's, a staff
  connection's, a key's or a client's call, `IConsents` refuses the whole call (`access.not_granted`, 403), whatever its
  handler makes of it: a credential manages no consents. A staff connection's consent a call in flight holds (spending
  under it) is waited on at most 5 seconds from a call, and not at all from a call another call's handler sent: then it's
  refused `conflict`, nothing revoked, for the call to send again once that one returns.
  A member removed from the partition, or from the organization that reached it, or whose project moved to an
  organization they're no member of, is refused there at once, and their consent goes as its code or refresh token is next
  presented; one who still reaches it another way keeps it, each call held to the roles they hold there then. A refresh
  never grants more than the consent did, however their roles grow.

**In development**, a connector needs the https issuer it's told: the Host's launch profile names an https URL
(`"applicationUrl": "https://localhost:5443"`, which `dotnet levee dev` serves, on ASP.NET Core's development certificate,
trusted once with `dotnet dev-certs https --trust`, apart from Identity's token certificates) and `Identity:Issuer` the same
origin. A connector developed beside the Host serves its metadata document from this machine with
`ThirdPartyClients(..., localhost: builder.Environment.IsDevelopment())`: Development's alone, with the issuer and every
address the Host listens on loopback, refused at start anywhere else. A client with no document registers itself where
`t.DynamicRegistration()` allows it.

**Held:** a Host taking third-party clients whose mapping can make no delegate's record doesn't build
([LEVEE180](rules.md#levee180-third-party-clients-act-as-a-record-the-app-marks)); no https issuer, documents on this
machine outside Development, a partition's name that isn't an internal read in it, and a resource marked for a word no
operation declares or none are taken for don't start ([startup checks](reference/startup-checks.md#security)); the
dispatcher holds a delegate to its one partition, the words consented and the member's membership there
(`access.not_granted`, `scope.violation`), and a consent grants only words the member's roles there grant, as the page
showed them.
**You decide:** whether to take them, the resources marked and their words, dynamic registration, what a partition is
called on the consent page, the sub-scopes consent offers, whether a member may connect to a whole organization
([below](#a-whole-organization)), and their limits and lifetime.

### A partition's name

A partition's key often means nothing to its member (a workspace's id, a promoted guest's subject), so the consent page and
Connected apps may show a name instead: `t.PartitionNames(...)` makes the app's internal read in that partition, sent as
the system (`levee.identity`), for each partition the member belongs to as the page shows them:

<!-- snippet: third-party-clients-named -->
```csharp
// As above, each tenant named by the app's own read where a member picks one, and in Development a connector's
// metadata document served from this machine; and the platform's staff connecting clients of their own (TakeStaffConnections).
public static LeveeIdentityOptions TakeNamedConnectors(this LeveeIdentityOptions o, WebApplicationBuilder builder) =>
    o.ThirdPartyClients(t => t.PartitionNames(tenant => new NameTenant(tenant)).TakeStaffConnections(), localhost: builder.Environment.IsDevelopment());
```
<!-- end-snippet -->

<!-- snippet: partition-name-contract -->
```csharp
// What a tenant is called where its member picks one (the consent page, Connected apps): sent by sign-in as the system, in
// the tenant it names, for each tenant the member belongs to.
[Operation("tenants.name", "sign-in", Summary = "What a tenant is called: its first team's name, as its founder named it.", Internal = true)]
public sealed record NameTenant(string Tenant) : IOperation<string>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

Left out, each partition is shown by its key. The key stands in too where the read answers blank or fails (logged), and
for a partition the member has left, which is never asked; whatever is shown, the key is what the form posts.

**Held:** a naming read that isn't an internal read in the partition it names doesn't start
([startup checks](reference/startup-checks.md#security)), and one made for another partition is never sent. **You decide:**
whether to name partitions, and what a partition is called.

### A sub-scope

Where a tenant's work runs in its sub-scopes (`acme:live`, `acme:test`), a client can act at one: `t.Subscopes(...)`
names them, and consent offers each beside the partition, the member choosing one key:

<!-- snippet: third-party-clients-subscopes -->
```csharp
// A client acting at one of a tenant's modes: consent offers acme, acme:live and acme:test, the member choosing one key.
public static LeveeIdentityOptions TakeConnectorsInModes(this LeveeIdentityOptions o) =>
    o.ThirdPartyClients(t => t.Subscopes("live", "test").PartitionNames(tenant => new NameTenant(tenant)));
```
<!-- end-snippet -->

The page shows `acme`, `acme:live` and `acme:test`, a sub-scope by its partition's name where the app names partitions,
`Acme Corporation (live)`; the partition itself stays offered, and is the one Levee's page has chosen until the member
picks another (an app's own consent page may ask for an explicit choice). Where no work runs at the partition itself, a client
connected there could do nothing, so `t.SubscopesOnly(...)`, in place of `t.Subscopes(...)`, offers its sub-scopes alone:

<!-- snippet: third-party-clients-subscopes-only -->
```csharp
// As above, where a tenant's work runs in its modes alone: consent offers acme:live and acme:test, never acme.
public static LeveeIdentityOptions TakeConnectorsInModesAlone(this LeveeIdentityOptions o) =>
    o.ThirdPartyClients(t => t.SubscopesOnly("live", "test").PartitionNames(tenant => new NameTenant(tenant)));
```
<!-- end-snippet -->

A client connected at the partition before that keeps its connection until it's revoked. Turn it on once every Host serving
sign-in runs 0.33.1: an earlier one still offers the partition.
 A partition reached through an organization offers its sub-scopes as one of the member's own does. The page shows what the member's roles in the partition grant of the words asked, and the delegate is held to the
one key chosen, compared exactly: a consent at `acme:live` reaches neither `acme` nor `acme:test`, and its consent's
`Scope` (`IConsents`) is that key. The offer is kept with each request as it's asked: a name taken out later is offered by
no request made from then on, a request already waiting still offers it until it expires (10 minutes), and a consent given
at it holds as any consent does, until it's revoked or its member leaves.

**Held:** the key is exact; a consent in `acme` reaching its sub-scopes
([held](decisions/a-consent-reaching-its-partitions-subscopes.md)). **You decide:** the sub-scopes offered, the same for every
partition, and whether the partition is offered beside them
([the decision](decisions/a-consent-offering-sub-scopes-alone.md)). Offering one says nothing of whether a tenant has that mode: at a key where it has none, now or later, the
app's access policy decides, as it does for any caller there.

### A whole organization

Where a member belongs to an organization (a parent) and works across its projects, they can connect a client once to all
of it: `t.ParentConnections()` offers each organization they're a member of as a choice of its own, by the name
`t.ParentNames(...)` reads, beside their projects:

<!-- snippet: third-party-clients-whole-organizations -->
```csharp
// A member connecting a client to a whole organization of theirs, every project in it and its own level: offered by the
// organization's name, never its key, the member picking it or a project.
public static LeveeIdentityOptions TakeWholeOrganizations(this LeveeIdentityOptions o) =>
    o.ThirdPartyClients(t => t.Subscopes("live", "test").PartitionNames(tenant => new NameTenant(tenant))
        .ParentConnections().ParentNames(organization => new NameOrganization(organization)));
```
<!-- end-snippet -->

Four pieces, beside the ones every third-party client takes:

- **The token's caller:** the app's `[SignedIn(Caller.ParentDelegate)]` record, `(string Subject, string ParentKey, string
  Client, IReadOnlySet<string> Access) : Principal(Subject), IParentDelegatePrincipal`, in the Composition beside its others
  ([You write](#you-write)); a Host calling `t.ParentConnections()` whose mapping can make no such record doesn't build
  ([LEVEE180](rules.md#levee180-third-party-clients-act-as-a-record-the-app-marks)). Its access policy's arm grants it as
  it grants a member: the database holds it to the member's membership.
- **The organization's name:** `t.ParentNames(...)` makes the app's internal read at the organization's level, sent by
  sign-in as a `ParentNamer`, held to that one organization and that one read, read-only; its policy's arm grants it by
  type, `("sign-in", ParentNamer) => null`. Left out, the page says "An organization you belong to", never the key, and a
  member of several unnamed organizations is offered none of them as a whole:

<!-- snippet: organization-name-contract -->
```csharp
// What an organization is called where its member picks it as a whole (the consent page, Connected apps): sent by sign-in at the
// organization's level, held to that one organization and this one read, for each organization the member belongs to.
[Operation("organizations.name", "sign-in", Summary = "What an organization is called, as its profile names it.", Internal = true, Level = ScopeLevel.Parent)]
public sealed record NameOrganization(string Organization) : IOperation<string>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}
```
<!-- end-snippet -->

- **The projects, for the client to name one:** a call in a project names it in its input, as any call does, so a client
  reads first which projects it may use. That's the app's read at the organization's level, its projects from a table the
  organization's members read there. The client needn't know the organization's key: `Levee.Mcp` leaves that
  input out of its tools and fills it from the connection ([MCP](clients.md#mcp)):

<!-- snippet: organization-projects-contract -->
```csharp
// The projects under the organization, at its level: what a client connected to all of it reads first, to name the project each
// call is for. Over MCP that client isn't asked for the organization: its connection's fills it. A member reads it by their
// role there, as any read at the organization's level.
[Operation("organizations.projects", "member", Summary = "The projects in the organization: name one in each call that acts in a project.",
    Level = ScopeLevel.Parent)]
public sealed record OrganizationProjects(string Organization) : IOperation<IReadOnlyList<string>>, IParentScopedOperation
{
    string IParentScopedOperation.ParentKey => Organization;
}
```
<!-- end-snippet -->

- **Rolled out:** every Host that validates, introspects, redeems or revokes tokens, and every queue worker, on 0.33 first
  ([From 0.32 to 0.33](deploying.md#from-032-to-033)).

With `t.ParentConnections()` on, the consent page chooses nothing for the member: they pick a project or an organization, and
the page shows what the client gets there before it offers Allow. Only what they last connected this client to, a project or an
organization, starts chosen when they connect it again ([the decision](decisions/a-consent-that-chooses-nothing.md)). An
organization chosen, the page says the client would
act in every project in it, those made later included, and in the organization itself, as far as their role there allows
each time, with the words their roles at the organization grant of those asked and, apart, those left out. Allow grants
exactly that, read again as it's posted, and only from the page that showed that organization chosen; its radio posts a
value sealed to the consent, never the organization's key. Connected apps lists it "across all of" the organization, by its
name, and revokes it at once.

The client then acts as the member:

- **in every project under the organization and each of its sub-scopes**, those made after the consent included, each call
  naming its project, held in that call's own unit of work to the member's membership of the organization then (a membership
  of the project alone never stands in for it, `scope.member`), the project's organization then (`scope.parent` for a
  project moved away, another organization's, or one named as the organization is), their roles there, their own and the
  organization's together, and the words consented (`access.not_granted`);
- **at the organization's level**: its own rows, its members, an invitation or a role changed through
  `IInvitations` and `IMemberships`, as the member's own call there, every guard included (`scope.last_owner`); a role or an
  invitation it grants holds no word the connection wasn't consented (`access.beyond_issuer`);
- **never** joining anything, every scope at once, no one's, a stream, or a process started; a job it enqueues runs held to
  the same as it runs, and an operation declaring a discard or carrying a secret isn't enqueued through it
  ([Jobs](jobs.md#work-a-client-connected-to-an-organization-queues)).

`tools/list` and `GET /ops` list it at the organization: every tool it may use somewhere in it, by its roles there, and
`?scope=<project>` by its roles in that project. A tool it wasn't consented to whose word the member's role at the
organization grants is a 403 `insufficient_scope` naming the word, as for any delegate; consenting again gives the word, and
the call made again is judged whole, its project included. The audit names the member and, in `client`, the client, at the
project or, in its own column, the organization.

**Held:** the kind is its own: its token names `parent_delegate` and `levee_parent`, never `levee_scope`; its consent keeps the
organization in `levee_parent`, never the partition's property, so a project and an organization of the same key never replace
or redeem as each other; a Host without `t.ParentConnections()` honors no such token and redeems none, and still lists and
revokes such a consent ([the decision](decisions/an-organization-wide-connection.md)). **You decide:** whether to take it,
what an organization is called, and the read of its projects.

### Staff through any MCP client

The platform's own staff connect a client too, any client a member could (Claude's or ChatGPT's connector, a CLI), for
the platform's work: a connection of theirs is a staff delegate, `Caller.StaffDelegate`, beside the member's. It's opt-in,
on top of third-party clients and of staff the platform grants ([Staff granted by the platform](#staff-granted-by-the-platform)):
`t.Staff()` where the Host takes third-party clients, `.LeveeStaffAccess(words)` on the resource beside its mark, the
app's `[SignedIn(Caller.StaffDelegate)]` record, and its decision answering `SignInAs.Staff` for a third-party client:

<!-- snippet: staff-connections -->
```csharp
// The platform's staff connecting a client of their own (any MCP client), for the words the resource offers staff: each
// connection begun by a sign-in of its own, under their staff grant. An hour and no refresh unless set otherwise, as here
// a working day's, kept going by refresh tokens.
public static LeveeThirdPartyClients TakeStaffConnections(this LeveeThirdPartyClients t) =>
    t.Staff(s => s.Refreshes(TimeSpan.FromHours(8)));
```
<!-- end-snippet -->

The resource offers staff its words beside its mark, as the MCP server's mark above does (`.LeveeStaffAccess(...)`): the app's
own and Levee's administration's ([The platform's administration](admin.md)), a read-only one its reads alone. A connection
makes a role only holding every word of it, or it's refused `access.beyond_issuer`, so a resource whose connections found
organizations offers every word the top role grants too (founding makes its owner), and one whose connections invite offers
every word of the roles they invite to (a member's to invite a member, the top role's to invite an owner).

- **The connection begins with a sign-in of its own.** Whatever the client asks (no `prompt=login`, no `max_age`), staff
  are signed in on the provider's pages for that very request, as their account signs in (its second factor included),
  and the request goes on only for that sign-in of that browser: a cookie from before, another tab's sign-in since, even
  their own, or a proof made for another request, asks again. That sign-in opens one consent, named by the attempt its
  protected proof carries: its way back followed again, however its proof is spelled and however many visits arrive at
  once, opens the same one, still waiting, and once it's answered, or lapsed, a fresh sign-in is asked for, never another
  consent. The app's decision is asked as for any client, and only
  `SignInAs.Staff` under the platform's grant connects them; `Staff` from a table of the app's own connects nothing, since
  nothing could hold the connection to it as it's used.
- **They select its words.** The consent page names the client, its host and where it returns, how it became known and
  that who runs it hasn't been verified, and offers the words the client asked for of those the resource offers staff,
  each a checkbox, grouped by what's before its first dot, by its line first and the word beside it, a write marked as
  changing data. On a first connection a word only reads is selected, a word any write declares never selected for them,
  to be ticked by hand. Connecting the same client to the same resource again, under the same grant, the page starts from
  what they granted it last time, a write among it only if it was one then too (a word that has since become a write is
  theirs to tick again), and marks every other word new, unticked; revoking the connection on Connected apps forgets it,
  while its expiry or a reconnection replacing it doesn't. Select all and Select none, for the page and for each group, and
  the count beside Allow work without script: the buttons post to the consent page itself, never to the authorization
  endpoint, so nothing is answered until Allow, and the count follows each box by CSS, written by the server where styles
  are blocked. A write is granted only from the page that showed it as one: the form carries what it showed, sealed to that
  consent and client, and a write that page showed as a read is refused, the request started again.
  A client that asks for none is offered the reads alone, and one asking every word the resource's metadata lists is asked
  for the staff words among them (a member, for theirs). What's ticked is all it's granted, in no partition: a code or a
  refresh token is redeemed for the words its connection keeps at most, read from the token as the provider validated it,
  never as the Host's claims transformation makes it, so a word that transformation adds is never issued.
- **How long it lasts is the app's.** A connection ends at a deadline counted from its sign-in, however it's used:
  `s.Duration`, an hour by default, with no refresh token; `s.Refreshes(lasting)` issues one, keeping the connection
  going to `lasting` from the sign-in, never past it, each access token `s.Duration` at most. Both are bound to the
  connection as it's granted, so the app shortening them or turning refresh off since ends what outlives the new terms,
  and lengthening them extends nothing already issued.
- **The token:** the app's record, `(string Subject, string Client, IReadOnlySet<string> Access) : Principal(Subject),
  IStaffDelegatePrincipal` with `Kind => SubjectKind.Operator`: no membership and no scope, granted by the access policy as
  staff are, within the words selected (`access.not_granted`, and an MCP tool it lacks, where it could be granted, is 403 `insufficient_scope`). It's
  held as each token is used, on the Host, a stream's recheck and its code's and refresh token's redemption alike, to the
  platform's grant it was issued under (revoked, it ends it, whichever grant matches the staff since) and to the
  connection, revoked on Connected apps (listed "as staff") or by the grant, or past its deadline as the app sets it now;
  an access token, to the duration the connection holds now, counted from its issue. The record is made of the token as
  the Host's validation answered it, before any claims transformation of the Host's (its subject, client and words), never
  of claims, and staff's own record alike: Levee's entry points (`/ops`, an API's routes, MCP) map the credential their
  endpoint's authentication actually used, the app's mapping handed a view whose user is that token's claims alone, and a
  Host's consent maps the session the one scheme its route names answered, whatever a group's or fallback policy merges
  beside it. A result Levee didn't see answered (one the Host copies, clones or builds, a user it sets in the token's
  place, a policy merging it with another scheme's success) maps no one at an entry point, answered 401; claims naming staff or a staff delegate that no such
  validation took are no one ([the decision](decisions/levee-reads-what-its-own-schemes-answered.md)). A stream holds the credential it opened with, asked again as
  it runs. An MCP call through it the Host can't read whole for its tool, a body over 1 MiB, is answered 413 rather than
  passed on unread. No other server is told of it at introspection. The audit names
  the staff member, as an operator, and the client; a read through it is observed with the client too, the operation's
  span's `levee.client` ([telemetry](telemetry.md#operation-spans)).
- **Its writes hold the connection.** A write through it holds the connection's standing (its row in the app's database,
  and its grant) from before its admissions to its commit, its deadline read again as its handler starts: a revocation of
  its consent or grant commits before the write reads them, and it's answered `unauthenticated`, nothing written, or after
  its write. A read is held to the connection as its token is used.
- **Its work runs as it's asked.** A staff delegate queues nothing of its own: a job enqueued, or a process started, as
  it is refused (`staff.connection_queued`), and so is the call, its write rolled back whatever its handler makes of the
  refusal, since queued work would run later, in a worker, where neither its consent nor its grant is read. The same write sent from the staff's own session queues as before, and what
  Levee's own modules queue as the platform (an invitation's email) runs as the platform, whatever becomes of the
  connection that sent the write.

**Rolling it out:** every Host that validates, introspects or revokes tokens or consents, and every queue worker, runs
0.18.1 before any Host takes staff's connections (`t.Staff()`): a 0.18.0 Host refuses a staff delegate's token, and as it
revokes a staff connection's consent it revokes its authorization and tokens alone, leaving its standing live. Then every replica that serves the provider
takes them before staff connect: a code or refresh token of a connection reaching one that doesn't is refused for good,
and the connection with it.

**Held:** a Host taking staff's connections whose mapping can make no staff delegate's record doesn't build
([LEVEE180](rules.md#levee180-third-party-clients-act-as-a-record-the-app-marks)), nor a record of the wrong shape
([LEVEE044](rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)); staff words on a
Host taking no staff connections, staff connections with no platform staff (`o.Staff()`), or staff words on an endpoint that
isn't a resource don't start ([startup checks](reference/startup-checks.md#security)); a Duration or a refresh's lasting
beyond what a connection may last is refused as it's set. **You decide:** whether staff connect clients, the words a
resource offers them, which of your staff your decision admits, and how long a connection lasts and whether it refreshes.

### A destructive call staff approve

An operation declared `Destructive = true` runs only once a person approved that very call
([LEVEE260](rules.md#levee260-a-destructive-operation-is-a-write-a-person-approves)). Where the Host composes sign-in and
declares the platform's staff (`o.Staff()`), Levee.Identity is that approval: a staff member approves what their callers
asked for, a client they connected or a session of their own, on the provider's Approvals page
(`/Identity/Account/Approvals`, moved by `o.Paths.Pages.Approvals`, the app's own page by `o.Pages.Approvals<T>()`).

- **Refused, then kept for them.** The first call is refused `approval.required`, nothing done, its message carrying the
  receipt (a caller the page couldn't serve, one who isn't staff where the app opened the operation beyond staff, or staff
  the app recognizes itself whom no live grant of the platform's holds, is refused with no receipt, nothing kept: no one
  approves it); the call is kept in the app's database for the staff member who asked (their subject, and the client and
  connection where one of theirs asked), its operation, where it runs and its whole input. The same call again answers the
  same receipt while it waits.
- **Shown and approved by them alone, freshly signed in.** The page lists what's waiting for whoever is signed in, each by
  its operation and summary, where it runs, the client that asked and its whole input, read from what was kept, never from
  the client; it shows nothing to anyone else, and shows or approves anything only for someone signed in on the provider's
  pages within the last minutes, their account still able to sign in, who is staff under a live grant (otherwise it asks
  them to sign in again), as the Credentials page holds its person. The person is the provider's cookie's own, as the
  browser presented it, its account and stamp with its freshness: never the principal the Host's claims transformation
  returns for it. The grant is matched as any sign-in matches it, by the
  addresses the Host verifies for them, so a staff member who never connected a client lands there from a password.
- **Spent once, by that very call.** Sent again unchanged (its input to the exact value of every number) by the same
  staff member, through the same connection and grant where a client of theirs asked, or from any session of their own
  where they asked themselves, the call spends the approval in its own transaction and runs: a call that fails rolls the
  approval back for its retry, two at once spend it once, and a call with any other input asks for an approval of its own.
  An approval lasts a quarter of an hour from its asking.
- **Held while it's kept and spent.** What the call stands on is held, in its own transaction, from before its approval is
  read to its commit, and from before it's kept to the keeping's commit: through a client staff connected, the
  connection's row in the app's database (its consent's terms as granted, kept as the consent is made), then its grant;
  from a session, one live grant of theirs. Every revocation Levee makes of a connection's consent (the Connected apps
  page, `IConsents`, a reconnection replacing it, its client revoking its refresh token or being forgotten) ends that row
  first, so a revocation commits before (the call is answered as its revoked credential is, or, kept, refused with no
  receipt) or after, never between, and Postgres sees every wait between them. The connection's deadline is read after the
  last of those waits, and again as the handler starts: past it, nothing runs and the approval is kept for the retry. A
  grant revoked by a call another call's handler sent never waits (`IStaff.RevokeAsync`, refused `conflict` where a call in
  flight holds it, nothing revoked), since the call holding it may be the one that sent it.

**Held:** a destructive call runs only through an approval of that call, spent in its transaction; an approval is given only
by the staff member it was asked of, signed in afresh, under a live grant. **You decide:** which operations are
destructive, and the Approvals page's look and path.

### A credential staff take

A credential a client of staff's asks for (`levee.keys.issue`, `levee.clients.issue`) is a receipt, never a secret: the
staff member who asked takes it on the provider's Credentials page (`/Identity/Account/Credentials`, moved by
`o.Paths.Pages.Credentials`, the app's own page by `o.Pages.Credentials<T>()`), and its secret is shown on that answer
alone, kept nowhere, never to the client ([Credentials: asked by the model, taken by the person](admin.md#credentials-asked-by-the-model-taken-by-the-person)).
The page lists only what's waiting for whoever is signed in (what it is, where it's bound, its words, the client that
asked), and takes or declines one only for someone signed in on the provider's pages within the last minutes, their account
still able to sign in, who is staff under a live grant, that grant held to the credential's write, so a revocation sent
meanwhile commits after it. One a client staff connected asked for is issued, and taken, only while that connection still
stands, held as a destructive call's is ([above](#a-destructive-call-staff-approve)), its deadline read after the write: past
it, nothing is issued or minted, and the receipt stays open. Levee's receipts answer that page alone: app code sending
`levee.credentials.redeem` in-process, as any staff
principal of its own, takes nothing.

**Held:** a credential's secret reaches only the staff member who asked, freshly signed in, once. **You decide:** the
Credentials page's look and path.

### A call handing out words its connection lacks

An operation that hands out access words (a key's, a client's, a role's) marks the input carrying them, so a connected
client calling it without one of them is told which to ask for:

<!-- snippet: hands-out-access -->
```csharp
// The words it hands out marked: a connected app calling it without one is asked to come back with it consented.
[Operation("roles.define", "owner", Summary = "Defines a role of the tenant's own.", Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record DefineRole(string Tenant, string Name, [property: HandsOutAccess] IReadOnlyList<string> Access) : IOperation<Guid>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

A delegate's MCP call (a member's connected app or a staff connection) whose token lacks a word it needs, the tool's own or
one the call hands out, is answered `403 insufficient_scope`, its `scope` the words its consent holds that the person may
still grant beside those it lacks: consenting again replaces the connection, so nothing it holds is lost. The client asks
for that scope, the person consents on the page (what they granted before selected, what's lacking marked new), and the
call made again goes through. Only where consenting again can give it every word: the resource offers each to that kind of
caller (a member's roles in the token's partition grant it too), none handed out is Levee's own administration's, and the
operation is one a member's delegate can run at all; otherwise the call goes on to its own refusal
(`access.beyond_issuer`, `access.reserved`). An input the MCP server binds itself is never read, nor one of the wrong shape.
Levee's own `levee.keys.issue` and `levee.clients.issue` are marked ([Credentials](admin.md#credentials-asked-by-the-model-taken-by-the-person)).

**Held:** a mark on anything but a list of strings or one string doesn't start (the MCP server's tools are made at start);
what's challenged is only ever said in HTTP's terms, the operation still deciding what its caller may hand out.
**You decide:** which of your operations' inputs carry words they hand out.

### An access word's line

Each word a resource offers is described once, in the line the consent page shows the member, beside the operations that
declare it in Contracts:

<!-- snippet: access-word -->
```csharp
// What a member lets a connected app do with each word a resource offers: the one line the consent page shows them.
[assembly: AccessWord("member", "Act as you in your tenant: anything a member can do there, its notes, bills, keys and connected services included.")]
```
<!-- end-snippet -->

A Host whose resource offers a word no line describes doesn't start. The same line is `catalog.json`'s `access` and
OpenAPI's `x-levee-access-description` ([Clients](clients.md)). MCP's `tools/list` describes tools, each by its
operation's summary: a delegate's call of a tool its token lacks is answered 403 with the scope to ask for, that word
beside what its consent holds ([above](#a-call-handing-out-words-its-connection-lacks)), and a client that asks for it
reaches the consent page, where its line is ([the decision](decisions/an-access-word-described-once.md)).

**Held:** a line anywhere but beside an operation of its word, twice, or not one line fails the build
([LEVEE154](rules.md#levee154-an-access-word-is-described-once-where-its-declared)); a word described twice or
declared by no operation doesn't start ([startup checks](reference/startup-checks.md#clients-catalog--mcp)), nor a
resource offering one no line describes ([startup checks](reference/startup-checks.md#security)). **You decide:** the
line, written to the person consenting.

## Resource servers

A service that receives Levee's tokens but isn't the Host (they're encrypted for the Host alone) checks each at
`connect/introspect`, as a resource server registered for it. It's told whether the token is active and, when it is, who
it is in Levee's terms: `sub`, `client_id`, `exp`, `iat`, `levee_caller`, `levee_scope` and `levee_access`, never a claim
of OpenIddict's own. A token that doesn't verify, one revoked or expired, a refresh token, or anything else that isn't an
access token, is `{ "active": false }` and nothing more. Each resource server asks at a bounded rate, counted once it has
authenticated (a burst of 100, then 50 a second), and is answered 429 past it.

## Revoking, and what's immediate

Removing someone is immediate where it matters: **a member removed from a partition is refused there at once**, since the
dispatcher and the database read the membership as every one of the partition's operations opens, whatever token they
hold; **an API key revoked or expired stops at once**, since every request with it reads its row; and so does **a client
a scope registered** (`IRegisteredClients`), every token of which is read against its row as it's used. A client the Tool
registered, removed or its secret rotated, gets no new token from then on.

What a token carries lives out its lifetime at the Host, which validates it locally, but for what it's held to as it's
used (below):

- **A refresh token** is spent by its refresh, and honored again for thirty seconds after its first use; presented later,
  it's a replay, and the session it kept going is revoked. A web's refresh naming the session it keeps
  (`levee_session`, as Levee.Web sends it) is answered alike however often its refresh token is presented, the redemption
  and its answer committed together in the session's turn, so two replicas at the same instant, or a request whose answer
  was lost, keep one session; a refresh token two refreshes behind is answered `levee_session_moved` before it's read,
  revoking nothing ([a web's session kept behind a credential](decisions/a-webs-session-kept-behind-a-credential.md)). One (a web's session, a device's) revoked at `connect/revoke`, by the client it was issued to, is
  refused at its next use, and so is the session or the device it kept going, every refresh token of that session with it,
  and the provider's sign-in it came from for every client it reached ([Signing out](#signing-out)); so is
  every refresh once the person's security stamp moves (a password changed, signed out everywhere) or
  they're locked out.
- **An access token** revoked on its own is `active: false` at introspection at once, and accepted by the Host until it
  expires (`AccessTokenLifetime`, 15 minutes by default): the lever for a faster cut-off is a shorter lifetime, or ending
  its sign-in. Client credentials
  issue no refresh token, so a server's access is its access token's lifetime at most once it's removed.
- **A delegate's token** is read against its consent as it's used, so a consent revoked ends it at once; a staff
  delegate's against its connection and its staff grant alike.
- **A guest's token** is read against its guest as it's used: once the guest is merged away, a token still
  claiming it's a guest is refused at once, so the partition it handed over takes no more of its writes.
- **A sign-in ended** (its web revoked it, or its person signed out) is read as each token carrying its `sid` is used, so
  every client it reached stops at once ([Signing out](#signing-out)); so is **a staff grant revoked**, for the staff
  tokens it issued ([Staff granted by the platform](#staff-granted-by-the-platform)).
- **An account ended** (its person's own write, in the app's transaction) is read as every token of the account is used,
  from that commit: an access token at the Host's next request and at introspection, a stream at its next recheck, a
  code, a refresh token or a web's recorded refresh at the token endpoint; its provider cookie signs no one in and opens
  none of its pages. A client's own token isn't an account's and goes on. The write is refused, nothing changed, unless
  the provider proves it reaches the store the app's transaction does (a fresh nonce it writes on its own login, which
  the transaction must find), so a provider pointed at another copy of the store can't miss an ending. An address staff
  grant bound to the person is revoked with it, never unbound, so the next account at that address claims nothing; a
  domain grant loses only their link. A finisher then erases the rest (the account, its authorizations and tokens, its
  consent requests, the codes and first-party verifications sent to its addresses); the provider's sweep runs it again
  until nothing is left, and a sign-up at the address runs it first and is a new account, its own subject. One code is
  kept, on purpose: one its vendor checked ([A code its vendor makes and checks](#a-code-its-vendor-makes-and-checks)) and that was spent keeps its row, and the address it
  went to, since that row is what refuses the vendor's reference again; the sweep, every ten minutes, removes it once an
  hour has passed since it was sent. A web's own
  session ticket holds no subject the provider can read, so another browser's web goes on showing pages the web renders
  on its own until its next `Recheck` (`LeveeSignInOptions.Recheck`, five minutes by default), the bound a sign-in ended
  elsewhere already has; every call it forwards to the Host is refused at once.
- **A token bound to a partition** (a scope's client, a member's delegate, a guest) is read against the partition as it's
  used: once the partition has ended, it's refused at the Host, at introspection and at its stream's recheck, and its
  refresh is refused without ending the consent it came from, which stays the member's record.

## Signing out

A provider sign-in (`sid`) ends for every client it reached: when a web revokes its refresh token, as `LeveeSignIn` does
as it signs out, and when its person signs out at `connect/endsession` (at once for the web whose ID token names this
browser's sign-in, or on the provider's sign-out page they confirm, landing back at the client's registered
`post_logout_redirect_uri` or, where it names none, the provider's signed-out page,
[the decision](decisions/signing-out-with-nowhere-to-return.md)). From then, every token carrying it is refused as
it's used, as a registered client's is: an access token at the Host's next request and at introspection, a stream at
its next recheck, a refresh token or a code at the token endpoint; and the browser's cookie signs no one in, so it
approves no device and signs into no web until its person signs in again. Another sign-in of the same person (another
browser, a device's approval) goes on. A sign-out revokes no other sign-in; signing out everywhere moves the security
stamp ([Revoking](#revoking-and-whats-immediate)).

A sign-in ends for every client from when the provider and every Host run 0.12.0. During a rolling deploy from 0.11.0, a
revocation or a sign-out a 0.11.0 provider handles records no ended `sid`, then or later: it ends what 0.11.0 did (that
web's session, the browser's cookie), and every other client the sign-in reached goes on. A 0.11.0 Host or provider
reads no ended `sid`, so it honors an ended sign-in's tokens as 0.11.0 did.

An app that keeps something per sign-in (what's open, a draft) is told once as its person signs out:
`o.SignIn.SignsOut(...)` names its internal, unscoped, idempotent write, sent as the system with the session that ended:

<!-- snippet: sign-out -->
```csharp
// A person signed out: what the app keeps for that sign-in (its sid) ends with it. Sent once by Levee, as the system.
[Operation("sign_in.signed_out", "sign-in", Summary = "Ends what the app keeps for a sign-in that signed out.", Internal = true, Unscoped = true,
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record SignedOut(string Subject, string Session) : IOperation<Unit>;
```
<!-- end-snippet -->

declared where sign-in composes, `.SignsOut(ended => new SignedOut(ended.Subject, ended.Session))` ([You write](#you-write)).
It's sent once per sign-in, under a key of its session, after a confirmed sign-out alone: a sign-in a web's revocation
ended, its cookie gone and no hint naming it, isn't one its person confirmed. A send that fails is sent again by the
provider's sweep while the dispatcher still answers a repeat from its first (`IdempotencyKeyLifetime`), and logged at
Error once past it. Each sweep tries every one waiting, once; a lifetime under 20 minutes, which leaves no sweep inside
that window, refuses the start, with `SignsOut` or `Guests` declared. An ended sign-in is kept, not swept: what bounds
every credential that could still carry it isn't recorded.

**Held:** a sign-out's operation that isn't an unscoped, idempotent write, or a dispatcher keeping a repeat's answer
less than 20 minutes, doesn't start ([startup checks](reference/startup-checks.md#security)); every token carrying an
ended sign-in is refused as it's used, 401 at the Host and `active: false` at introspection. **You decide:** whether the
app keeps anything per sign-in, and so declares `SignsOut`, and what its write ends.

## Certificates

The provider signs its tokens with one certificate and encrypts its access tokens with another, each the deployment's
(`Identity:Signing:Path`, `Identity:Encryption:Path`). A new one goes beside the old, each its own entry
(`Identity:Signing:0:Path`, `Identity:Signing:1:Path`, with their `Password`s): the newest signs and encrypts from then on,
and every one configured still validates and decrypts what it issued. The old one comes out once nothing it issued is
still honored (an access token's lifetime after the new one went in; a refresh token is its session's, re-issued under
the new one at its next refresh). No certificate configured may be valid only from later, and the newest must expire
after every other; an older one past its expiry is tolerated, as the newest outlives it and it's never the one in use.
OpenIddict picks the one it signs and encrypts with once, as the Host starts: a replacement staged ahead, valid from
later, would never be picked by a Host already running, so it refuses to start, naming it; add it once it's valid, and
restart or deploy. An older one that outlives the newest, or expires with it, would be the one in
use, so it refuses to start, naming both.

## In development

`dotnet levee dev` makes the identity role for a Host that references sign-in's Host side, `Levee.Identity.Host`, as it makes the app's
(`Postgres:Logins:identity:Username` where a Host names one, `identity` where none does), gives the Host and the Tool its
login, and grants it the store unless the Tool does (`LeveeIdentitySetup.Grants`). The Tool migrates the store on the run
dev already makes of it. The real sign-in runs in Development too, on development certificates, over the http (or https,
as the Host's launch profile names) `dev` serves the Host on, which a
web's `AddLeveeSignIn` takes in Development alone: `dev` sets it as each web's `Identity:Authority`
(`http://localhost:<port>`, the host name the provider issues its tokens as). The Host's external schemes (Google, a
tenant's single sign-on) are Levee's dev provider's under `dotnet levee dev`, nothing registered with the real provider
([sign in](dev.md#sign-in)). Anywhere else (a pipeline test's Host, one run without dev, production) a scheme's handler
reads the settings it asks for itself, and checks them as each request reaches it: `.AddGoogle(...)` with no
`Google:ClientId` or `Google:ClientSecret` answers every request of the Host 500, routes that never sign anyone in among
them, so a test's fixture sets placeholders ([Testing](testing.md#you-write)). Development's stand-in
(`AddLeveeDevelopment` on the Host, `AddLeveeDevelopmentSignIn` on the web, [Webs](web.md#signing-in)) stays for an app
whose Host doesn't run Levee.Identity, its people signing in with a provider elsewhere ([below](#an-external-provider)).
So does `dotnet levee token`, whose token only `AddLeveeDevelopment` reads: a command line signs a person in to a Host
on Levee.Identity as a device does ([A device](#a-device), its client registered by the Tool), and the platform's own
work calls as its client, by client credentials ([Clients](#clients)).

A sign-in code is delivered by the app's own operation in development too, through its mail port: Levee sends no mail of
its own ([why](decisions/a-development-mailer-for-sign-in-codes.md)). Under `dotnet levee dev` that port's adapter is the
vendor's, as in production: its provider's send, marked `[Delivers(DeliveryChannel.Email)]` with its capture registered,
is captured at the transport's edge and never sent where Development answers the provider itself (its stand-in, declared
or by default, or `DevUses.Drop`), and the code is read with `dotnet levee dev inbox --code --to <address>` or in
`dotnet levee dev ui` ([the inbox](dev.md#inbox)). Any other way captures nothing: `DevUses.Off` or `--off` refuses the
send as the vendor down; `DevUses.Sandbox`, `Local` or `Real`, or `--real`, sends it, the code with it, to the vendor
its settings name; and `--record` replays what it recorded for the request, or sends it where nothing is
([what a provider uses in development](dev.md#providers)). The port and its message, its adapter chosen by a setting:

<!-- snippet: mail-port -->
```csharp
/// <summary>A message: to <paramref name="To"/> when it's a person's (a code, an invitation), else to the tenant's own account.</summary>
public sealed record Mail(string Tenant, string Subject, string Body, string? To = null);

// The vendor's, its sends captured under dotnet levee dev; Providers:Mail names another where a run wants one (an outbox).
[Port(SelectedBy = "Providers:Mail")]
public interface IMailer
{
    /// <param name="key">What the vendor answers once: a repeat with the same key sends nothing again.</param>
    Task<Result<Unit>> SendAsync(Mail mail, [SendId] string key, CancellationToken ct);
}
```
<!-- end-snippet -->

The vendor's adapter is named (`[Adapter("acme")]`). A Host run in Development without `dotnet levee dev` only logs a
captured delivery, so a code is read nowhere; where the app runs a Host that way, an adapter of its own goes beside the
vendor's and shows the code (a console, a local mail catcher, a directory), its directory a setting and its time the
`TimeProvider`'s:

<!-- snippet: mail-outbox -->
```csharp
// Development's mail: each message a file in a directory of the developer's, a sign-in code read there. Asked for only where
// Providers:Mail chooses the outbox, so production sets none of it.
[Settings("Outbox", Adapter = typeof(OutboxMailer))]
internal sealed record OutboxSettings(string Directory);

[Adapter("outbox")]
internal sealed class OutboxMailer(OutboxSettings settings, TimeProvider time) : IMailer
{
    public async Task<Result<Unit>> SendAsync(Mail mail, string key, CancellationToken ct)
    {
        // Named by the key, as the vendor holds it: hashed, so no address is in a name and no key is too long for one.
        var name = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        var sent = Path.Combine(settings.Directory, name);
        if (File.Exists(Path.Combine(sent, "message.eml")))
        {
            return Unit.Value;
        }
        // Written whole in a directory of its own, then renamed to the key's: a rename never replaces a directory holding a
        // file, so a message is there only once it's complete, and of two sends with one key, from any process, the first
        // is kept.
        var draft = Directory.CreateDirectory(Path.Combine(settings.Directory, $"{name}.{Guid.NewGuid():N}.tmp")).FullName;
        // A code is a credential, so the file is its owner's alone.
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        try
        {
            await using (var file = new FileStream(Path.Combine(draft, "message.eml"), options))
            {
                await file.WriteAsync(Encoding.UTF8.GetBytes(
                    $"Date: {time.GetUtcNow():R}\nTo: {mail.To ?? mail.Tenant}\nSubject: {mail.Subject}\n\n{mail.Body}\n"), ct);
            }
            Directory.Move(draft, sent);
        }
        catch (IOException) when (File.Exists(Path.Combine(sent, "message.eml")))
        {
        }
        finally
        {
            if (Directory.Exists(draft))
            {
                Directory.Delete(draft, recursive: true);
            }
        }
        return Unit.Value;
    }
}
```
<!-- end-snippet -->

That run chooses it, the outbox's directory set only where it's chosen (`obj/` is ignored by git, and a code is a
credential), while every environment's settings keep the vendor's (`{ "Providers": { "Mail": "acme" } }` in
`appsettings.json`):

```sh
Providers__Mail=outbox Outbox__Directory=obj/outbox dotnet run --project src/Acme.Host
```

## From the scaffold

`dotnet levee new --sign-in` writes all of what follows that's the same in every app: the packages and their references,
the Host signing people in by an emailed code (`o.SignIn.EmailCodes(...)`), the policy's grant of sign-in's access to
`SystemPrincipal { Subject: IdentitySender.Subject }` and its tests, the fixture's store, the Tool's store and its webs'
clients (each from `Identity:Webs:<Web>`, its `ClientId` and `Secret`, once `Levee:Webs:<Web>` names its URL), and each web
that signs people in (not a `--public` one, nor one `new` writes for a Host serving no HTTP) signing in through the Host,
its Development client in its own settings and the Tool's alike (`--web`, or `generate web` after). What's the app's it writes as stubs that refuse until they're written, never a default that ships: the code's
delivery, `SendSignInCodeHandler`, which sends nothing and answers `sign_in.delivery_unwired`, and who signs into which web,
`DecideSignInHandler`, which admits no one and logs a warning saying so, with its `Fix:`. Both are tested as they refuse, so the tests change with them.
The code's email itself is a template with `--emails`, or `dotnet levee generate emails` after
([An email's templates](providers.md#an-emails-templates)).

```sh
dotnet levee new Acme.Billing --composition --sign-in --web Portal
```

Without `--sign-in`, `dotnet levee new` writes a Host that signs no one in but Development's stand-in. Moving it to
Levee.Identity is these steps, in this order, each building and its tests passing:

1. **The packages:** `Levee.Identity` and `Levee.Identity.Host` in `Directory.Packages.props`, at Levee's version; the
   module referenced by the Adapter project that declares the app's context, the Host side by the Host, the Tool and the
   tests.
2. **The records:** the app's `[SignedIn]` records in Composition ([You write](#you-write)); the scaffold's `Member` is
   already its person (`[SignedIn(Caller.Person)]`, an `IMemberPrincipal` of `sub` alone), and its roles already on
   `AddLeveeOperations` ([Operations](operations.md#you-write)).
3. **What sign-in sends, with its tests:** the operations the Host's methods will name (a code's delivery, a guest's
   work kept) and their handlers ([You write](#you-write)); the mail port a code goes out through, bound to its
   vendor's (`dotnet levee generate adapter <Vendor> --port IMailer --transport http --acts bykey --write`, its request
   mapped from the `Mail` and its generated test finished, the vendor's settings set where it's chosen,
   [Scaffolding an adapter](providers.md#scaffolding-an-adapter)), its send marked `[Delivers(DeliveryChannel.Email)]`
   with its capture (`AddLeveeDelivery<TClient, TBody, TAnswer>`, where the action reads the vendor's record) and the
   stand-in it wrote removed, since a provider whose every action delivers needs none, so under `dotnet levee dev` a code
   lands in the inbox ([In development](#in-development)); and the policy's grants: sign-in's access to the
   system that sends it (`SystemPrincipal { Subject: IdentitySender.Subject }`, [Security](security.md#you-write)) and the
   records the app adds, beside the scaffold's grants to `Member`. Their tests come with them: each operation sent
   through the dispatcher as `new SystemPrincipal(IdentitySender.Subject)`, since an operation no test sends doesn't build
   ([LEVEE127](rules.md#levee127-what-the-catalog-declares-a-test-asserts)), and the policy's own, what it grants and
   what it refuses, a member sending sign-in's among them, refused with the code the app's policy gives
   ([Testing](testing.md#the-access-policys-own-tests)). The Host is still on the stand-in, so they run on the
   scaffold's fixture as it is. `dotnet levee catalog --write` records the new operations.
4. **The tests' store:** the fixture makes the identity role, migrates sign-in's store and grants it, as the Tool will,
   and gives the Host the role's login (`Postgres:Logins:identity:Username` and `Password`)
   ([Testing](testing.md#you-write)). Nothing reads them yet; the next step's Host does, from its first test.
5. **The Host:** `AddLeveeHost(host => host.Identity(...))` with the methods it declares, naming step 3's operations, then `UseAuthentication`,
   `UseAuthorization`, `MapLeveeHost` and `MapLeveeOperations(http => LeveeSignIn.Principal(http.User))`,
   `LeveeSignIn` the generated one (`using Levee.Generated;`, [You write](#you-write)). Its MCP takes
   `request.User is { } user ? LeveeSignIn.Principal(user) : null` where it took `Authentication.Principal(request.User)`,
   since a request's user may be null. `AddLeveeDevelopment` and `Authentication.cs` go. A Host that takes third-party
   clients also serves https with an https `Identity:Issuer`, in development too; [Third-party clients](#third-party-clients)
   has both whole.
6. **The Tool:** the store migrated and granted every deploy, and each web registered as a client of the Host
   (`WebClientAsync`, its id and secret in the Tool's settings; `guests: true` for a web that makes its guests on its
   server, [Guests](#guests)) ([You write](#you-write), [Clients](#clients)), once it knows the web's URL
   (`Levee:Webs:<Web>`, which `dotnet levee dev` sets when it knows it). The
   scaffold's Tool already migrates the app, installs the queue's tables, makes the roles the Hosts connect as and grants
   them, with its [credential leads](#your-credentials-prefix); to it sign-in adds
   its role (`identity`, among `LeveeSchema.Roles`), the store's setup and grants after Levee's, and the clients, as
   [the Tool, whole](postgres.md#the-tool-whole) does, in [the owner's order](postgres.md#setup-as-the-owner). A Tool
   scaffolded before 0.17.1 migrates and writes the leads alone, leaving the rest to `dotnet levee dev`; a production
   deploy's also makes the roles, the queue's tables and the runtime roles' grants (`LeveeSchema.Roles`,
   `LeveeJobsSchema.Create`, `LeveeSchema.Grants`, `LeveeJobsSchema.Grants`; `LeveeJobsSchema` is `Levee.Oxbow`'s, which
   the Tool then references), as the Tool, whole, does.
7. **Each web:** `AddLeveeSignIn` and `MapLeveeSignIn` in every environment, in place of Development's
   `AddLeveeDevelopmentSignIn` and `MapLeveeDevelopmentSignIn`; `Identity:ClientId` and `Identity:ClientSecret` (the
   client the Tool registers) in its settings, and `Identity:Authority` (the Host's URL) in each environment's but
   Development's, where `dotnet levee dev` gives the web the Host's URL as it serves it; its test factory setting all
   three, and the stand-in's sign-in test replaced by one signing in with `LeveeWebSession.CookieAsync`
   ([Webs](web.md#in-production), the steps under "Adding Levee.Identity to an app whose web already exists"). With
   `AddLeveeDevelopment` gone the Host honors no Development token, so a web left on the stand-in signs no one in to it.
   A web `generate web` writes once the Host references Levee.Identity.Host is written this way, its client's id and secret
   still the app's to set.

`dotnet levee dev` then makes the identity role and gives the Host its login.

Sign-in's own store is migrated by the Tool and `dev`; what the app keeps for it (a tenant's provider and its sealed
client secret, [Its client secret](#its-client-secret); a module's tables, [A module](modules.md#its-parts)) is a
migration of the app's context, written by the `dotnet ef` the scaffold pins ([Migrations](postgres.md#migrations)). An
app scaffolded before 0.17.1 has no migration, no `dotnet ef` and no design-time factory: it sets up all three first, its
first migration calling `AddLeveeSchema()`.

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

Its principals, where the app composes:

<!-- snippet: principals -->
```csharp
// The callers the Host's own delegate makes (Authentication.Principal): internal, as Composition exposes only its
// registration (LEVEE014), and the Host and the tests see them (InternalsVisibleTo).
internal sealed record Member(string Subject, string Tenant) : Principal(Subject);

internal sealed record Operator(string Subject) : Principal(Subject)
{
    // The company's own staff: what their work is recorded as, and left out of a drain of what customers did.
    public override SubjectKind Kind => SubjectKind.Operator;
}
```
<!-- end-snippet -->

and the delegate that makes them, in the Host:

<!-- snippet: authentication -->
```csharp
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

This one reads a `tenant` claim, for a provider that issues each person to one tenant. A person who belongs to several
is a membership, not a claim: the delegate makes an `IMemberPrincipal` from `sub`, and the scope's membership decides. Invitations by address are matched against the addresses the provider verified,
which the delegate puts on the person's record and Levee reads from the caller ([Security](security.md#verified-addresses)).

Each web signs its user in against that provider as it would against Levee's, over OpenID Connect with the tokens saved,
`Identity:Authority` the provider's, and forwards the access token as above ([Webs](web.md#in-production)). Its sessions
are kept in a store it registers, `builder.Services.AddSingleton<IWebSessionStore, YourStore>()`, anything its replicas
share with an atomic compare-and-swap, since that provider keeps none for it:

<!-- snippet: web-sign-in -->
```csharp
// The session is the web's: its cookie over the identity provider (Identity:Authority, ClientId, ClientSecret), its access
// token refreshed as it goes on and revoked as it signs out, which ForwardAccessToken sends.
builder.Services.AddAuthentication().AddLeveeSignIn(builder.Configuration);
```
<!-- end-snippet -->

**Held:** a principal made anywhere but where the app composes fails the build
([LEVEE021](rules.md#levee021-who-an-operation-runs-as-is-decided-where-the-app-composes)), and so does an operation of
the app's carrying a secret, sent from the Host as a principal made there, unless it says it signs in
([LEVEE045](rules.md#levee045-a-links-token-is-turned-into-a-principal-where-the-app-authenticates-never-checked-by-a-handler));
Development's stand-in, on the Host or a web, doesn't start anywhere else
([startup checks](reference/startup-checks.md#security)). **You decide:** the provider, its claims' names, and the
delegate turning them into the app's principals.

## Your credentials' prefix

Every credential the app hands out starts with a lead of the app's own, never Levee's, so one that leaks names the app
that issued it and a secret scanner matches the app's and nobody else's. It's declared where the app composes, each
kind's lead it issues under, and the leads it moved off, still read:

<!-- snippet: credential-leads -->
```csharp
// Each kind's lead its credentials are issued under: an API key, a registered client's id and secret, a client a third
// party registers. One the app moves off stays retired, new("<new>_", "<old>_"), so what it issued keeps working.
private static CredentialLeads Leads { get; } = new CredentialLeads
{
    RegisteredClients = new("examples_"),
    ThirdPartyClients = new("examplesc_"),
    ApiKeys = new("examplesk_"),
};
```
<!-- end-snippet -->

`o.CredentialLeads(Leads)` beside `Membership`. That declaration is the one place the leads live. The owner writes the same
into the database API access keeps them in, after `LeveeSchema.Modules` installs it and before the grants run again; the
database registers a client under them, and the Host doesn't start where its leads differ from what's written there, nor
where it declares leads and doesn't compose API access.

`levee new --api-access` declares them once, from the app's name (`acme_`, `acmec_`, `acmek_`): `AcmeCredentials.Leads` in the
Contracts project, since a Host that composes itself reads nothing of an Adapter's. The composition passes it, the Tool
writes it after its migrations and modules on every run, `LeveeSchema.CredentialLeads(AcmeCredentials.Leads)`, and the pipeline
fixture writes it as the Tool does. Nothing else holds the leads: a second copy, in the Tool or a test, puts back what it
says on every run, and the Host doesn't start. An app may have its migrations write them instead, its Tool none (these
docs' examples do): a migration of their own, each lead written there as it is, never read from the composition, since a
migration is what the database was at its time, and a later change of the leads is a migration of its own:

<!-- snippet: credential-leads-migration -->
```csharp
// The leads written here as they are, never read from the composition: a migration is what the database was at its
// time, and a later change of the leads is a migration of its own. After Levee's schema is brought up to this release,
// which keeps them. The Host doesn't start where its leads differ.
migrationBuilder.UpgradeLeveeSchema();
migrationBuilder.Sql(LeveeSchema.CredentialLeads(new Levee.CredentialLeads
{
    RegisteredClients = new("examples_"),
    ThirdPartyClients = new("examplesc_"),
    ApiKeys = new("examplesk_"),
}));
```
<!-- end-snippet -->

`LeveeSchema.CredentialLeads` installs API access first wherever it isn't at its package's release, so a migration from
before the module, replayed on a new database, still finds its tables; the Tool's `LeveeSchema.Modules` brings it up after.
Every owner's step takes one lock first, the leads' (then the modules', then its DDL), so a migration, a module's install
and the owner's adoption of a client, in any schema of the database, take turns and never wait on each other.

`dotnet levee dev` writes the leads an app declares where neither its migrations nor its Tool do, where its Hosts compose
API access, and refuses a Host declaring them that doesn't; `dotnet levee db leads`
prints the owner's SQL that writes them. Both read the composition's declaration alone (written in the call, or in the
property it names, declared in its project or one it references, each lead a plain literal, in the lambda
`AddLeveeOperations` is passed), never a migration's, and write nothing where they can't read it whole, nor where it's
declared on a condition (`if (builder.Environment.IsDevelopment())`, `#if`, an earlier `return`): the database holds one
set of leads, the same however the Host runs. A scaffold with no Tool keeps its fixture's write only until a migration
writes the leads: then it goes, so a migration missing fails the pipeline tests as it would the Host's start.

- **What carries it:** an API key is `<keys' lead><public id>_<secret>`; a registered client's id is `<clients' lead><public id>`
  and its secret `<clients' lead><secret>`; a client a third party registers at `connect/register` is `<third parties' lead><id>`.
  A public id is 16 of `abcdefghijkmnpqrstuvwxyz23456789`; a secret 43 of base64url.
- **A lead:** 3 to 16 of `a-z`, `0-9` and `_`, a letter first and `_` last; none another kind's, nor the start of
  another's, retired ones included.
- **Moving off one:** the new lead issued, the old one retired, `new("acmenext_", "acme_")`, in the one declaration: one
  deploy, whose Tool writes it before the Hosts roll (where the app's migrations write them, the same leads in a migration
  of its own too). A Host still on the leads before isn't restarted while the deploy rolls (it doesn't start), and reads
  nothing under the new lead until it's replaced. A lead a client was made under stays retired for good:
  the owner's write refuses to drop it, the client revoked or not, so its id is never read as another's. A key is read
  under the lead it was issued under alone, kept on its row: its public id and secret under another lead the app lists
  are no key, and the owner's write refuses to drop a lead a live key was issued under (revoked or expired, it may go).
- **Subjects don't move:** a registered client's tokens name it by its id, or `lvs/<id>` where the owner adopted it, as
  its row says, never as its id is spelled; the owner's write refuses a lead an adopted client's id starts with.

A secret scanner is told each kind that's a secret, a pattern per lead, retired ones too (a public id alone is no secret).
On GitHub, a custom pattern in the repository's or organization's secret scanning settings; in GitGuardian, a custom
detector; each with the pattern as its secret format:

```text
acmek_[a-km-np-z2-9]{16}_[A-Za-z0-9_-]{43}     an API key
acme_[A-Za-z0-9_-]{43}                          a registered client's secret
```

**Held:** a lead that isn't one, or one another's or starting another's, is refused as the Host composes; a Host whose
leads aren't the database's doesn't start, nor one that reads keys (`o.ApiKeys()`) or registers clients at
`connect/register` with no lead for them ([startup checks](reference/startup-checks.md#security)); a key or a client issued
with none for its kind throws ([run-time checks](reference/run-time-checks.md#security)); the database registers a client
under the issued lead alone, and the owner's write of the leads is refused where it would strand a client or misread an
adopted one. **You decide:** each kind's lead, and when to move off one.

## Adopting an existing installation

An app that wired Identity and OpenIddict itself keeps its users by moving their tables into the `identity` schema before
the Tool's first `LeveeIdentitySetup.MigrateAsync`, and recording Levee's initial migrations as applied in
`identity.levee_identity_users_migrations` and `identity.levee_identity_server_migrations`, so they aren't made again;
Identity's roles and a tenant claim become memberships, granted once by the Tool (`LeveeOwner.GrantMembershipAsync`).

A tenant's servers keep the client ids and secrets they already send: the Tool adopts each as a registered client of its
tenant's scope key, with the SHA-256 of its secret (the one hash Levee keeps, right for a client's high-entropy secret; a
provider that kept another hands over the secret to hash, or the client is registered anew):

<!-- snippet: tool-adopt-clients -->
```csharp
// Moving from another provider: each tenant's server keeps the client id and secret it already sends. Its secret's SHA-256
// is all Levee keeps, so a rerun keeps each as it is, and a client its tenant revoked since stays revoked.
if (args is ["adopt-clients", var exported])
{
    await using var adopt = await connection.BeginTransactionAsync(ct);
    foreach (var line in await File.ReadAllLinesAsync(exported, ct))
    {
        // <row id>,<tenant's scope key>,<client id>,<hex SHA-256 of its secret>
        var (id, scope, clientId, hash) = line.Split(',') is [var i, var s, var c, var h] ? (Guid.Parse(i), s, c, Convert.FromHexString(h))
            : throw new FormatException($"Not a client: {line}");
        await LeveeOwner.AdoptClientAsync(adopt, scope, id, clientId, hash, ["member"], ct);
    }
    await adopt.CommitAsync(ct);
}
```
<!-- end-snippet -->

`LeveeOwner.AdoptClientAsync`, in a transaction at read committed, takes the id the app's own (RFC 3986's unreserved
characters, never starting with a lead of the app's credentials, of any kind: [its prefix](#your-credentials-prefix)), and the id is the row's for good: another client, the Tool's
included, is refused it where it's made, and a revoke frees nothing. A rerun with the same values keeps the row as it is. Its
tokens name it `lvs/<client id>`, so the app's own id is never a person's or another caller's subject, whatever the app's
leads are later; it's pending until its first token, as any client is, and read only by this release's Hosts.

## What holds it

- **The dispatcher:** a credential's caller (a key, a registered client, a delegate) runs only what it was given, in its own
  scope key, whatever the policy grants (`access.not_granted`, `scope.violation`); a key or a client is issued only what its
  issuer holds, and a consent only what its member's roles there grant (their own and their organization's).
- **The build:** Identity's and OpenIddict's managers and stores, wherever an operation runs
  ([LEVEE043](rules.md#levee043-sign-in-is-the-hosts)); a signed-in record of the wrong shape (staff that are members, or
  not recorded as operators, included), two of a kind, or outside where the app composes
  ([LEVEE044](rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)); guests declared
  where the app's mapping can make none ([LEVEE178](rules.md#levee178-guests-sign-in-as-a-record-the-app-marks)), and third-party
  clients the same ([LEVEE180](rules.md#levee180-third-party-clients-act-as-a-record-the-app-marks)); a principal made
  anywhere else (LEVEE021); sign-in's owner setup outside a Tool (LEVEE018); a web's I/O of its own (LEVEE012); an access
  word's line anywhere but beside an operation of its word, twice, or not one line
  ([LEVEE154](rules.md#levee154-an-access-word-is-described-once-where-its-declared)).
- **At start:** third-party clients with no https issuer, documents on this
  machine outside Development, a partition's name not an internal read in it, a resource marked for a word no operation
  declares or no line describes, or marked where none are taken ([startup checks](reference/startup-checks.md#security)); a store connecting as the app's role, or mapping anything but its library's entities
  ([startup checks](reference/startup-checks.md#postgres)); certificates unset outside Development, not yet valid, or a newer one an older
  outlives or expires with; staff declared where the database doesn't keep them; sign-in's store short of its newest
  migration, or unreadable as the identity login; a second factor with no code or token provider declared, a token
  provider named with no second factor or none Identity makes under that name, guests with no way to verify, external logins with no scheme added and none supplied, a provider trusted to vouch for an email that
  the sign-in page doesn't offer; a sign-in operation not in the catalog, not
  internal, unhandled, of the wrong scope, or keeping its code where the audit reads it; a vendor's check that carries no
  reference or no typed code, keeps it in a member not `[Secret]`, or is `[Cached]`; a sign-in decision that writes, is
  scoped or is `[Cached]`; a supplied scheme's read that writes, is caller-scoped or is `[Cached]`, or a listing's that's scoped; a provisioning declared with no supplied scheme, or that isn't an idempotent write in its partition; an address's route
  that writes, is scoped to a caller or an input, or is `[Cached]`, or is declared with no code or no external login; a sign-out's operation that isn't an unscoped, idempotent write; a client's admission that writes, isn't in the client's scope or is `[Cached]`
  ([startup checks](reference/startup-checks.md#security)).
- **The database:** the identity role reaches the `identity` schema's tables alone, and the app's and the jobs role reach
  none of them; the grants refuse to give either the store. The app's role reaches the key table through Levee's functions
  alone: a scope's keys from that scope's operations, and a key's secret only as Levee's key unit; the registered clients'
  table the same way, a client read and activated only as Levee's clients unit, and registered under the lead the owner
  wrote for clients alone.
- **At run time:** a code issued or redeemed only for an address the app's route answers none for;
  a token whose claims make no record the app marks, or make one twice, or a guest's naming a scope other
  than its own, is no one's (401); a token is issued only as the kind the app's decision answers for its client, every
  time; a credential presented that doesn't hold (a key unknown, revoked or expired, a token
  that doesn't verify, a guest's no longer one, a registered client's revoked, a sign-in ended, a staff grant revoked) is
  401 on every route, refused at introspection and ends a stream at its recheck, one rule for all of them; a registered client
  is issued a token only while its row is live, bound to what its activation answers; a guest and its jobs reach no
  partition but its own (`scope.guest`); a web's guest never reaches a browser (no link, no proof, no provider cookie) and is
  merged only by the web that made it, for a person signed in after its sign-in began; a password set where none is declared, keys or clients asked for outside a
  scope's write, and staff granted outside the platform's write or undeclared, throw ([run-time checks](reference/run-time-checks.md#security)).
- **The store:** a code and an attested device, kept as a keyed HMAC; a web's guest marked as its web's; a code spent once; a confirmed address held by one
  account; a promotion decided once, before its operation is sent; no credential ever attached to a guest, which is merged
  only once its sign-in's provisioning has committed and the app's decision admits the person to its client; a registration
  and its account made in one transaction; a last way in removed under a lock per account; a provider's answer kept on
  its login's row, attached with it in one transaction and removed with it, never older than the one it replaces; a
  supplied scheme's name bound to its issuer by its first login, under a lock per name, never moved or freed; a
  provisioning waiting from its login's attachment, in the same transaction, with the address its provider answered then,
  until the app's write is recorded; that write sent only while its scheme provisions the partition recorded and the
  tenant's trust vouches for that address, and claimed once for good in its own transaction.
- **Where it stops:** a scheme of the app's own (a table, a hash, an operation that compares them) is ordinary code to the
  build where the operation says it signs in (`SignsIn = true`); any other operation carrying a secret, sent from the Host
  as a principal made there, is refused ([LEVEE045](rules.md#levee045-a-links-token-is-turned-into-a-principal-where-the-app-authenticates-never-checked-by-a-handler)),
  so this page and the brief are what point an agent at the provider.

## Your choice

- **The provider:** Levee.Identity, or an external one with the app's own delegate.
- **The methods:** which, declared on `o.SignIn`; a password's second factor (a code, or a token provider's: an
  authenticator app, set up on the app's own page); the operations that send a code and keep a
  guest's work, and their vendor; whether Levee or that vendor makes and checks a channel's codes.
- **Which providers vouch for an email an invitation or a staff grant matches:** none unless the app says, and how each
  one's answer vouches (`EmailVouchedBy`).
- **Who signs into which web, as what:** `o.SignIn.Decides(...)`, the app's read of its own data, the platform's staff
  grants, the person's memberships and invitations, and the provider's claims, per client.
- **Who's staff:** grants by address or domain (`o.Staff()`, `IStaff`), or the app's own table read by its decision.
- **What a sign-out ends of the app's:** `o.SignIn.SignsOut(...)`, or nothing.
- **The certificates:** the deployment's, several while one replaces another.
- **Identity's rules:** password strength, lockout's thresholds, what an account confirms before it signs in
  (`LeveeIdentityOptions.Identity`); how long a token lasts (`AccessTokenLifetime`, `RefreshTokenLifetime`); the issuer.
- **Where it answers:** each endpoint and page at its default (OpenIddict's `/connect/*`, Identity's `/Identity/Account`) or
  a path of the app's (`o.Paths`), under whatever the Host is mounted at
  ([behind a proxy](deploying.md#behind-a-proxy-in-a-sub-folder)).
- **What a credential may do:** the access words each key is issued and each client registered for, and a key's expiry.
- **What a credential is written with:** each kind's lead, and the ones it moved off (`o.CredentialLeads(...)`).
- **Which tenant's clients are issued a token:** `o.SignIn.AdmitsClients(...)`, the app's read in the client's scope (a
  tenant suspended, a mode not served).
- **Third-party clients:** whether to take them, the resources marked and their words, dynamic registration, what a
  partition is called (`PartitionNames`), the sub-scopes consent offers (`Subscopes`), documents on this machine in
  Development (`localhost`), and their limits and
  lifetime (`LeveeThirdPartyClients`).
- **The quotas and lifetimes:** `CodesPerAddressPerHour`, `CodesPerClientPerHour`, `GuestsPerAddressPerHour`,
  `GuestsPerDevicePerHour`, `GuestLifetime`.
- **A native app's attestation:** an `IGuestAttestation` of the app's, its vendor its own, or none; asked for a web's guest
  too, by the address it names.
- **A web's guests:** made on its server (`SignInAsGuestAsync`, the client registered `guests: true`), or through the
  provider (`SignInAsGuest`); when the app makes one is its own, on one action that needs a caller.
- **The pages:** the app's own components, page by page (`o.Pages`), or Levee's plain ones restyled by the layout; and
  the external logins offered, and which of them make a first sign-in's account without asking (`NewWithoutAsking`).
- **The providers a tenant brings:** the app's own table, read by `ExternalLogins(name => ..., answer => ...)`; which of
  them the pages list, if any; which are provisioned in their tenant's partition, what that makes (`Provisions`), and
  whether a first sign-in by one skips "new here?".
- **Which addresses sign in by which provider:** `RoutesAddresses(address => ...)`, the app's read of its verified
  domains, or none.
- **The session:** how long the web's cookie lasts (`LeveeSignInOptions.SessionLifetime`) and how often its token is
  refreshed (`Recheck`).

## Not here

- [Production sign-in the app writes itself](decisions/sign-in-composed-by-levee.md): Levee.Identity, or an external
  provider; never a credential table of the app's.
- [Sign-in endpoints that run internal operations as a principal taken from the request](decisions/sign-in-endpoints-stay-in-the-host.md):
  in the Host, which authenticates.
- [A server-to-server API's client-credentials token endpoint](decisions/client-credentials-through-the-identity-provider.md):
  OpenIddict's, a client registered for one scope key.
- [Reading tables before there's a caller](decisions/reads-before-a-caller-are-internal-operations.md): internal
  operations.
- [An MCP server on a Host apart from the identity provider](decisions/an-mcp-server-apart-from-the-identity-provider.md):
  mark it on the Host that runs Levee.Identity.
- [A consent in a partition reaching its sub-scopes](decisions/a-consent-reaching-its-partitions-subscopes.md): consented at
  the sub-scope's own key, where the app offers it.
- [A `Levee.Testing` helper proving a staff grant matches at sign-in](decisions/a-staff-match-proved-in-a-pipeline-test.md): the
  decision's operation sent with `Staff` true and false.
- [A person signed in to a Host that declares no sign-in method](decisions/a-host-that-declares-no-sign-in-method.md):
  declined; declare one, and a command line signs its person in by the device grant.
- [A command-line sign-in as a person in development, on Levee.Identity](decisions/a-command-line-person-in-development-on-levee-identity.md):
  held; the device grant, as any command line signs a person in.
- [`AddLeveeDevelopment()` forwarding other bearers to Levee.Identity](decisions/development-authentication-beside-levee-identity.md):
  held; the provider's tokens alone, a command line's person by the device grant.
- [A known sign-in code outside production](decisions/a-known-sign-in-code-outside-production.md): the app's own delivery
  adapter, chosen in that environment, keeps its test addresses' codes.
- [Which addresses a code is sent to](decisions/an-address-admitted-before-its-code.md): the app's code delivery, and its
  sign-in decision.
- [The client on a signed-in record](decisions/the-client-on-a-signed-in-record.md): asked of the app's sign-in decision.
- [A staff connection's own role pinned in an organization](decisions/a-staff-connections-own-role-in-an-organization.md): held;
  staff hold no membership, so a platform operation reads the organization's with `IMemberships.ListAsync(parent)`.
