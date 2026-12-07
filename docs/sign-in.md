# Sign-in

## Levee decides

Sign-in is composed, not assembled: ASP.NET Core Identity keeps the users and verifies them by the methods the app
declares, none privileged (passkeys, a code by email or text, passwords, external logins), OpenIddict issues and
validates the tokens, and `AddLeveeIdentity` puts both into the Host the same way in every app, their tables a store of
their own on a role of their own, so no connection of the app's reads a password's hash, and an app that declares no
password asks for none on any page and stores no hash: the store's `PasswordHash` column, the same in every app, is
null for each account it makes. The token says who signed in and nothing of where they belong, the mapping from its claims to the app's
principal is generated, and an operation sees only that principal; who belongs to which tenant is the scope's membership
([Security](security.md#a-subject-in-many-scopes)). It's opt-in: an app that signs no one in (every caller anonymous)
references no Levee.Identity, declares no roles and marks no `[SignedIn]` record, dev makes it no role and no schema,
and its operations run as they always did.

## You write

The Host registers sign-in, on the identity role (`Postgres:Logins:identity`):

<!-- snippet: identity-host -->
```csharp
// Sign-in, composed the same way in every app: Identity's users and OpenIddict's tokens, their tables on a role of their own
// (Postgres:Logins:identity), which no connection of the app's reads; and the API keys a tenant's integrations call with. Its
// methods are the app's to declare, none assumed: here a passkey or an emailed code, no password at all, guests who keep what
// they made once they verify; and who signs into which web, as what, and which tenant's clients are issued a token, the app's
// to decide.
builder.Services.AddLeveeIdentity(builder.Configuration, builder.Environment, o => o.SignIn
        .Passkeys()
        // The vendor's key is made here, where a code is sent: its address and expiry, never the code.
        .EmailCodes(code => new SendSignInEmail(code.Address, code.Code, code.Expires, $"sign-in:{code.Address}:{code.Expires.ToUnixTimeMilliseconds()}"))
        .Guests(guest => new KeepGuestWork(guest.Partition, guest.Member))
        .Decides(attempt => new DecideSignIn(attempt.Subject, attempt.Client, attempt.Guest))
        .AdmitsClients(attempt => new AdmitClient(attempt.ScopeKey)))
    .AddLeveeApiKeys();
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
app.MapLeveeIdentity();                                     // Identity's pages and the token endpoints
app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User)); // the caller, made from the token by generated code
```
<!-- end-snippet -->

The app's principals, one record of each kind a token is issued to, where the app composes; `LeveeSignIn.Principal` is
generated from them ([LEVEE044](rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)):

<!-- snippet: signed-in-principals -->
```csharp
// Who a token the Host's identity provider issued is: one record of each kind, the mapping from the token's claims to
// them generated (LeveeSignIn.Principal). Internal: Composition exposes only its registration (LEVEE014), and the Host
// and the tests see them (InternalsVisibleTo).
[SignedIn(Caller.Person)] // a person: where they belong is their memberships, never a claim the token carries
internal sealed record Person(string Subject) : Principal(Subject), IMemberPrincipal;

// A tenant's server or API key: bound to one scope key, one mode of the tenant, and to the access words it was issued.
[SignedIn(Caller.Client)]
internal sealed record TenantClient(string Subject, string ScopeKey, IReadOnlySet<string> Access) : Principal(Subject), IScopedPrincipal, IAccessLimitedPrincipal;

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
```
<!-- end-snippet -->

Where each goes in the scaffold's shape (`dotnet levee new --composition`): the `[SignedIn]` records, `internal`, in
Composition, beside `AddLeveeOperations` (with its `Membership`) and the access policy, so `LeveeSignIn` is generated
there; `AddLeveeIdentity`, `UseAuthentication`, `UseAuthorization`, `MapLeveeIdentity` and
`app.MapLeveeOperations(http => LeveeSignIn.Principal(http.User))` in the Host, which sees Composition's internals
(`InternalsVisibleTo`), as above. An app with no Composition keeps all of it in the Host, the records public for its tests.

What sign-in sends is the app's own operations, internal ones, sent by Levee as the system (`levee.identity`, which the
access policy grants them): a code's delivery, through the app's port to its vendor, the code a secret the audit never keeps;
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
        await memberships.GrantAsync(operation.Member, "owner", ct);
        return Unit.Value;
    }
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

The web signs its user in with its cookie over OpenID Connect against the Host, and Levee.Web keeps the session's tokens
([Webs](web.md#signing-in)):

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

## What's composed

- **Identity's users:** `IdentityUser`, the same in every app (users are global; what the app keeps about a person is its
  own table, keyed by their subject), with only the methods the app declares (below). Lockout on, and every wrong password
  or code counts towards it; passkeys' storage (Identity's schema version 3); external logins, each a scheme the app adds to
  the builder `AddLeveeIdentity` answers (`.AddGoogle(...)`). An address (an email, a phone number) is kept only once a
  code confirmed it, and one account holds a confirmed address. No Identity roles: membership's roles are the roles.
- **OpenIddict's server:** the authorization code flow with PKCE and refresh tokens for a web, client credentials for a
  server, the device authorization grant for a CLI or a TV, ending a session, revoking a token and introspecting one.
  `connect/authorize`, `connect/token`, `connect/endsession`, `connect/revoke`, `connect/device` and `connect/introspect`
  are mapped by `MapLeveeIdentity`, with the sign-in pages and the device's approval page. Its certificates are the deployment's
  (`Identity:Signing:Path` and `Identity:Encryption:Path`, each with its `Password`); in Development, with none set, a
  pair is made once for the app and kept in the user's own application data, so a restart signs no one out.
- **Who a request is:** an operation's caller is the bearer token OpenIddict validates, never a cookie; Identity's cookie
  is its own pages' alone (`/Identity/...` and the authorization endpoint), so no operation can be sent by a page another
  site posts.
- **The token's claims:** Levee's vocabulary, set by its endpoints alone (`LeveeClaims`): `sub`, who it was issued to,
  and `levee_caller`, which kind: `person`, `staff`, `client` (with `levee_scope`, the scope key it was registered for, mode
  and all), `platform` or `guest` (with `levee_scope`, its own subject); a client's and the platform's carry a
  `levee_access` for each access word they were registered for. A person's, staff's and guest's token carries `sid`, the
  provider's sign-in it came from ([below](#staff-and-who-signs-into-which-web)). Their identity token carries
  `levee_caller` and `sid` too, so a web tells a guest, a person and staff apart from its own cookie (`User.LeveeCaller()`). A refresh is refused once its user can't sign in: removed, locked out, or their
  security stamp moved (a password changed, signed out everywhere, a guest promoted). Revoking a session's refresh token
  revokes the session, and a guest's token is refused once it's no guest.
- **The stores:** two contexts of Levee's, Identity's and OpenIddict's, in the `identity` schema, connecting as the identity
  role. `LeveeIdentitySetup.Grants` holds that role to the schema's tables, never their migrations' history and nothing of
  the app's, and Levee's grants never give the app's role the schema, so neither role reaches the other's tables. The
  libraries' migrations ship in Levee.Identity, run by the Tool as the owner: upgrading Levee brings theirs.

## Sign-in methods

Each method is declared where the Host composes sign-in, on `o.SignIn`, and nothing is assumed:

- **`Passkeys()`:** WebAuthn, offered first on the sign-in page; an account made with one (its address confirmed by a code
  first, where a code is declared), and more added or removed on the Passkeys page, never the account's last way in.
- **`EmailCodes(...)`, `SmsCodes(...)`:** a six-digit code (below), sent by the app's own operation; signing in with one
  makes the account where the address has none, so a code is sign-up too.
- **`Passwords()`:** hashed by Identity, every wrong one counted towards lockout. `Passwords(secondFactor: true)` follows a
  correct password with a code to the account's own confirmed address, so a password is never the only factor. A
  forgotten password is a code's sign-in and a new password set within ten minutes of it: there's no reset link.
- **`ExternalLogins()`:** each scheme the Host adds, offered on the sign-in page. A login signs into the account it was
  linked to. One no account holds asks the person: new here (an account of its own), or an account they have, which they
  sign into as they always do and then confirm adding the login to. An address a provider names is never matched to an
  account, since only a code confirms one (below); a provider the app trusts to vouch for an email
  (`EmailVouchedBy`) has it matched by an invitation alone ([below](#an-invitations-first-sign-in)).
- **`Guests(...)`:** below.

An undeclared method has no page, no handler and nothing written: the store is the same in every app, and what isn't
declared is never put in it. Where passwords aren't declared, the hasher refuses to hash or verify one, so no password's
hash is stored by a page or by a call of the app's, and one an adopted installation kept never signs anyone in. With no
method declared, the provider signs in no person at all: its clients alone.

## One-time codes

A code is six random digits, kept as an HMAC under a key of its own that the Host's key ring protects, in
`identity.levee_sign_in_codes`: a copy of the table reverses none. It's single use, honored ten minutes, the newest sent for
an address the only one live, five tries each, and a wrong one counts towards the account's lockout as a wrong password
does. An address is sent five an hour and a client address twenty (`CodesPerAddressPerHour`, `CodesPerClientPerHour`), on
every replica. The page answers the same whether the address has an account, has had its hour's codes, or the send failed,
so it says nothing of who's signed up; a failed send is logged and in the audit.

A code is redeemed only in the browser that asked for it (its challenge kept in a short-lived cookie of the provider's), and
a second factor's code only for the password it follows. The operation that sends it is the app's: the code in a
`[property: Secret]` member and in no other (Levee checks, at start and on each send, that two codes make the same audit),
internal, in no one's scope. It's sent inline, since a person is waiting at the page; an app that wants retries enqueues a
job from it instead, its input sealed (`AddLeveeJobs(sealSecrets: true)`), checking `Expires` before it sends.

## An external login added to an account

A person who signed up by a code and then tries a provider gets no second account: the page their provider sends them back
to asks whether they're new or have an account. Having one, they sign into it (a passkey, a code to its confirmed address,
a password, a login it has), and the next page asks "Add <the provider> (<their name there>) to this account?". The login
waits in a short-lived cookie of that browser, bound to the account and the sign-in that proved it, so it's added only by
that confirmation: on a shared browser whoever signs in next is asked, and their no, any other sign-in, or signing out ends
it. Signed in within the last ten minutes, a person adds a login on the Logins page, the provider's answer bound to their
account, and removes one there or a passkey on the Passkeys page, never the last way in that still works (a method still
declared, a scheme still added). A guest manages neither: its credentials come from verifying.

## Guests

A visitor builds something before signing in. A web starts a guest with no page, from a link to
`/_levee/guest?returnUrl=/<your-path>` ([Webs](web.md#signing-in)):
the provider makes an account of nothing, signs this browser in as it, and issues a token whose caller is the app's
`[SignedIn(Caller.Guest)]` record, an `IGuestPrincipal` held to a partition of its own, its subject. The dispatcher refuses
a guest any other partition and every scope at once (`scope.guest`), whatever the access policy grants it, and so for the
jobs and processes a guest starts, which run as the guest that started them.

Verifying makes it a member, through the provider: a code to an address no account holds, or a passkey or a password made
for it, and the guest becomes that account, keeping its subject; a code to an address an account already holds, or a
sign-in to one, and the guest is merged into it. Either way the app's operation `Guests(...)` names is sent once, in the
guest's partition, as the system, with the member's subject, and the member's cookie is issued only once it commits, so
what the guest made never goes unkept. Its usual body is `IMemberships.GrantAsync(promotion.Member, "<YourTopRole>")`: the
partition the guest built becomes the member's. Whatever the guest held ends (its tokens, its cookie on another browser).

The promotion is decided before the operation is sent and finished after, so a Host that stops between the two finishes it
on its sweep, the operation's answer replayed rather than sent again. Its operation is idempotent, internal, a write in an
`IScopedOperation` keyed by the guest's partition. A client address starts ten guests an hour (`GuestsPerAddressPerHour`;
the address is what the Host sees, so behind a proxy it's `ForwardedHeaders`'); a guest unused for `GuestLifetime` (30
days) is removed with its tokens. What it made in its partition is the app's to keep or sweep.

A guest isn't held to one browser. A web links its guest to `/_levee/guest/link?returnUrl=/<your-path>`, and the provider's
page makes a link back to it, on request. Opened on another device, or here after the cookie is cleared, the link signs
that browser in as the same guest and returns it to the web, which takes that guest (`/_levee/guest?resume=1`) and never
starts another. Its key rides after the `#`, which no server, proxy, log or referrer sees: the page's script posts it and
takes it out of the address and the history. A new link ends the last, and the link ends with the guest. Using it is using
the guest, so it lasts another `GuestLifetime`. A browser a person is signed into is refused the link. Anyone holding it
is that guest, just as anyone holding its cookie is, so the page tells the guest to keep it to themselves. A credential one
browser's attempt attached to the guest (a password set before its code) ends when the guest becomes a person by another.

## Staff, and who signs into which web

An app's own staff sign in as people do, by the methods it declares, and which web each person may sign into, as what, is
the app's to decide: Admin for its staff alone, the portal for its members and guests. The app declares an operation that
decides it, `o.SignIn.Decides(...)` where sign-in composes ([You write](#you-write)), an internal, unscoped read answering
`SignInAs`:

<!-- snippet: sign-in-decision -->
```csharp
// Who signs into which web, as what: asked by Levee as the system as someone signs into a client, and again for every token
// it issues, so what it reads is read each time, never kept.
[Operation("sign_in.decide", "sign-in", Summary = "Decides who signs into which web, and as what.", Internal = true, Unscoped = true)]
public sealed record DecideSignIn(string Subject, string Client, bool Guest) : IOperation<SignInAs>;
```
<!-- end-snippet -->

<!-- snippet: sign-in-decision-handler -->
```csharp
internal sealed class DecideSignInHandler(IOperatorAccounts operators) : IOperationHandler<DecideSignIn, SignInAs>
{
    // Admin is the platform's operators' alone, the portal its members' and guests'. The operators table is read at every
    // token, so taking someone off it ends their Admin session at its next refresh.
    public async Task<Result<SignInAs>> HandleAsync(DecideSignIn operation, OperationContext context, CancellationToken ct) =>
        (operation.Client, operation.Guest, await operators.HoldsAsync(operation.Subject, ct)) switch
        {
            ("admin", false, true) => SignInAs.Staff,
            ("portal", false, false) => SignInAs.Person,
            ("portal", true, _) => SignInAs.Guest,
            _ => SignInAs.Refused,
        };
}
```
<!-- end-snippet -->

Levee sends it as the system (`levee.identity`, which the access policy grants it), with a `SignInAttempt`: the account's
subject, the client (a web's or a device's client id), how the provider's sign-in was proved (`pwd`, `pwd+otp`, `otp`,
`passkey`, `external`, `guest`) and, when it was an external login, that login's scheme and the claims its handler made
(`attempt.Login?.Claims`, each its type and value, as of that sign-in), so a staff domain or group the provider names can
decide it. It's asked:

- **As someone signs into a client:** at `connect/authorize` (a guest's start and return included) and on a device's
  approval page. A refusal is the client's `access_denied`, and the device is denied; nothing is made for a guest it
  refuses.
- **For every token issued:** a code exchanged, a device's code, each refresh. The token is the kind the session was issued
  as, for its client, or it isn't issued: a refusal, or another kind (staff no longer staff), revokes the session for good,
  `invalid_grant`, and the web signs in again. So taking someone's standing away ends their session at its next refresh
  (a web's within `Recheck`); what the access token they hold names lives out its lifetime, as any revocation's does.
  What can be taken away is read from the app's own data each time, as the handler above reads its operators table: the
  provider's claims are as of the sign-in. A decision that can't answer (it failed, or threw) is
  `temporarily_unavailable` and refuses nothing for good: a web keeps its session on the token it has and asks again.

A person is admitted as `SignInAs.Person` or `SignInAs.Staff`, a guest only as `SignInAs.Guest`, and anything else is a
refusal, the default (`Refused`) included. Undeclared, every account signs in as a person, every guest as a guest, and no
one as staff. The operation is never `[Cached]`: an answer kept would outlive the standing it read. The provider keeps
what the decision is asked with (how the sign-in was proved, the login's claims) in its cookie and in the code and the
refresh token, never in a token a client or a resource server reads; a provider's claims past 2 KB refuse that sign-in,
with the fix in the log (keep fewer, on the provider's `ClaimActions`).

Staff are their own kind, `[SignedIn(Caller.Staff)]`, never a member: no `IMemberPrincipal`, holding no membership (their
`IMemberships.MineAsync` is refused), granted what they reach by the access policy, and recorded as operators
(`Kind => SubjectKind.Operator`), so what they do is left out of a drain of what customers did
([LEVEE044](rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)).

`sid` is the provider's sign-in: a new one each time anyone signs in (a guest started, a guest promoted, a person signing
in again), the same across a session's refreshes, and shared by the webs one sign-in reaches, as OpenID Connect means it.
A device's approval is a session of its own. A person's, staff's or guest's record takes it as a positional
`string SessionId` beside the others, and is then made only from a token carrying one; a record without it is made as
before. A session issued before Levee kept `sid` takes its authorization's id at its first refresh, the same on every
replica, and keeps it; its access tokens until then carry none, so a record that takes it answers them 401 until that
refresh. Signing out at once with an identity token's hint also needs its `sid` to be this browser's sign-in: an earlier
sign-in's hint asks first.

## An invitation's first sign-in

An owner invites an address to their tenant ([Security](security.md#an-invitation-by-address)), and the person who
proved that address accepts it. What's proved is the provider's: `AddLeveeIdentity` registers `IVerifiedAddresses`, each
person's email and phone number as Identity keeps them confirmed, and an email an external login's provider vouches for
where the app trusts it to, never one given and not proved (a password's registration that never confirmed its email
matches nothing). The invitation's email links to the app's own invitations
page, plain, and the first sign-in through it lands the person in the tenant:

- **Someone new** signs in with a code sent to that address, which makes their account with it confirmed, and the page,
  now theirs, lists the invitations to it (the app's unscoped read, `IInvitations.MineAsync`) and sends the app's
  accepting write (`Joins = Join.Invited`): they're a member of the tenant, with its role, as it opens.
- **A guest** verifies with a code to that address, and becomes a person keeping its subject (and its own partition, which
  `Guests(...)` keeps for it); then the same page, the same accept. A guest can't accept before it verifies: only a person
  joins a partition.
- **Someone with an account** signs into it as they always do; if it holds the address confirmed, the invitation is theirs.
- **Someone whose provider vouches for it** signs in with that login, where the app trusts that provider to: the
  invitation is theirs.

A provider vouches for an email only where the app says it may, per scheme, and how its answer vouches is the app's to
say. The address is matched by an invitation and nothing else: it never finds an account, signs anyone in by a code or
links a login, and it isn't the account's confirmed address, which only a code makes.

<!-- snippet: vouched-email -->
```csharp
// Google's word on an email, as Google says to take it: verified, and its own mailbox or its Workspace domain's. It
// matches an invitation and nothing else: never an account's address, which only a code confirms.
builder.Services.AddLeveeIdentity(builder.Configuration, builder.Environment, o => o.SignIn
        .ExternalLogins()
        .EmailVouchedBy("Google", google => google.FindFirstValue("email_verified") == "true"
            && google.FindFirstValue(ClaimTypes.Email) is { } email
            && (email.EndsWith("@gmail.com", StringComparison.OrdinalIgnoreCase)
                || google.FindFirstValue("hd") is { Length: > 0 } domain && email.EndsWith("@" + domain, StringComparison.OrdinalIgnoreCase))
            ? email : null))
    .AddGoogle(google =>
    {
        google.ClientId = builder.Configuration["Google:ClientId"]!;
        google.ClientSecret = builder.Configuration["Google:ClientSecret"]!;
        // Google's handler maps neither; "true" only for a JSON true, so nothing else reads as verified.
        google.ClaimActions.MapCustomJson("email_verified",
            user => user.TryGetProperty("email_verified", out var verified) && verified.ValueKind == JsonValueKind.True ? "true" : null);
        google.ClaimActions.MapJsonKey("hd", "hd");
    });
```
<!-- end-snippet -->

The provider's last answer is kept with the login it came with and ends with it (removed, or stripped from a guest that
became someone else), and the app's delegate judges it each time an invitation is matched, so trust withdrawn or narrowed
holds at once. What the provider says is learned when the login signs in: a later answer replaces the one kept, one
issued before the login was attached never does, and one that can't be told apart from the answer kept or from the
attachment (a ticket's time is whole seconds) and disagrees vouches for nothing. A scheme
names one provider for good (Identity's logins are keyed by it), so a different provider is a new scheme. Two accounts
can each be vouched for the same address (one by a code and one by a provider, or two providers): trusting a provider is
letting it say who an invitation is for.

An app on [an external provider](#an-external-provider) registers its own `IVerifiedAddresses`, answering only the
addresses that provider confirmed.

## The pages

The sign-in pages are Levee's own Razor Pages under `/Identity/Account`, each routed only where a declared method needs
it: Login (the declared methods, a passkey first), Code, Register, Passkeys, Password, ExternalLogin, Logins, Guest and
GuestReturn (a guest's link, its script `GuestReturn.js` a file of its own), Logout, Lockout and AccessDenied. Each form carries its antiforgery token, each field its label. They share one layout,
`Areas/Identity/Pages/Shared/_LeveeIdentityLayout.cshtml`, which renders `ViewData["Title"]` as the page's heading and an optional
`Head` section; a page of the provider's own (a device's verification, a consent) takes it too.

An app restyles them the way Identity documents: a page of its own at the same path in the Host
(`Areas/Identity/Pages/Account/Login.cshtml`) takes the default's place, held to the same declarations, and a layout of its
own at the layout's path restyles every page at once. A restyled Login posts its code forms to the Code page's `Send`
handler (`Via` and `Address`) and its passkey to Login's `Passkey` handler, as the default does.

## The provider's sweep

Every ten minutes, on one replica at a time, as the identity role: codes past their hour, a password's registrations
whose code never came within the hour (`identity.levee_registrations`: an account with no confirmed address by design has
none, and is kept), guests unused past their lifetime, promotions decided and not finished, tokens still held by guests that
are gone, and OpenIddict's own expired tokens and authorizations. Sign-in's stores log the SQL they run at `Debug`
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
  `[SignedIn(Caller.Platform)]` record, granted what the access policy grants it among its access words.
- **A resource server:** `ResourceServerAsync(owner, id, secret, ct)`, which checks the tokens presented to it
  ([below](#resource-servers)) and gets none of its own.
- **A device:** `DeviceClientAsync(owner, id, displayName, ct)`, a public client with no secret, signed in as the person
  who approves it ([below](#a-device)).

Each is made again on every run, its secret the one given, so rotating one is a deploy.

In development the Tool reads them from its own settings, `src/Acme.Billing.Tool/appsettings.Development.json`, which
`dotnet levee dev` reads as it runs the Tool from its directory ([in development](postgres.md#in-development)). The web's
client, as the docs' Tool reads it:

```json
{
  "Identity": {
    "Web": {
      "ClientId": "portal",
      "Secret": "portal-development-secret",
      "Redirect": "http://localhost:5101/signin-oidc",
      "SignedOut": "http://localhost:5101/signout-callback-oidc"
    }
  }
}
```

The web names the same client and secret as its own `Identity:ClientId` and `Identity:ClientSecret`, and the Host as
`Identity:Authority` ([Webs](web.md#signing-in)); its redirect is the web's URL, as `dev` lists it, at `/signin-oidc`,
and its signed-out one at `/signout-callback-oidc`. A client registered by hand (a tenant's server) is a verb of the
Tool's, run against dev's database with `dotnet levee dev tool -- <args>`.

A credential's access words are held by the dispatcher, not the policy: an operation whose access its caller's credential
wasn't given is refused `access.not_granted`, and a scope's credential runs only in its own scope key, whole, or in no
scope (`scope.violation`), whatever the policy grants. The record carries them, `(string Subject, string ScopeKey,
IReadOnlySet<string> Access)` for a client and `(string Subject, IReadOnlySet<string> Access)` for the platform, as the
positional parameter's own property, which LEVEE044 holds, so the policy may read them and no record can widen them. A
job or a process the caller enqueues keeps them, and runs held to them, whatever the app's `IJobPrincipals` restores.

## API keys

A tenant's integration that calls with a key rather than a token: issued in the scope's own write, bound to its scope key
whole (mode and all), limited to the access words it's issued, answered once and kept as a SHA-256 hash, since a key is
256 random bits and a fast hash is the right one. The table is Levee's (`levee_api_key`), reached by the app's role through
Levee's functions alone. The contract is the app's:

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

The Host takes keys with `.AddLeveeApiKeys()` on the builder `AddLeveeIdentity` answers ([You write](#you-write)): a bearer
token shaped as a key (`lvk_`, its public id, its secret) goes to the key scheme, any other to OpenIddict, and a key becomes
the same `[SignedIn(Caller.Client)]` record a registered client's token does, its subject the key's public id. A Host that
signs no one in with Levee.Identity takes keys alone: `builder.Services.AddAuthentication(LeveeApiKeys.Scheme).AddLeveeApiKeys()`,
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

## Registered clients

A tenant's server that takes OAuth tokens, registered by the tenant itself (its console's "new integration") rather than
by the Tool: `IRegisteredClients`, issued and revoked in the scope's own write as `IApiKeys` is, bound to its scope key
whole (mode and all), limited to the access words it's issued and to what its issuer holds, its secret answered once and
kept as a SHA-256 hash. The row is Levee's (`levee_registered_client`), reached by the app's role through Levee's functions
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
token makes the same `[SignedIn(Caller.Client)]` record a key or the Tool's client does.

- **Pending until its first token:** registering writes the row alone, nothing of the provider's, so a write rolled back
  leaves no client anywhere. Its first token request that presents its secret hands it over: the provider's copy is made
  then, with that secret (permitted the token endpoint by client credentials alone, marked with the row's id), and the row
  is recorded active as its token is issued, once the app's admission (below) admits it. A request refused (a wrong
  secret, an admission's refusal) leaves it pending; a retry with the same secret after a failure past it keeps the first
  `ActivatedAt`. A secret lost before it was handed to the server is a revoke and a new registration: it's kept nowhere.
- **Read on every call:** each token request reads the row, and the token is bound to what its activation answers, which
  locks the row, so a revoke either commits first and no token is issued, or waits and the token is refused where it's
  used; each request with one of its tokens reads the row again, so a client revoked stops at once, at the Host and at
  introspection (`active: false`), and a stream it opened ends at its next recheck (`LeveeOptions.SubscriptionRecheck`).
  The Tool's clients are as they were: their tokens carry no row, and the Host validates them locally until they expire.
  Every Host that validates or introspects a registered client's token runs this release, as Levee's packages ship in
  lockstep: one from before would honor it until it expires.
- **Its own, never another's:** a copy is taken only for the row it's marked with, and the Tool refuses to make a
  registered client its own (`LeveeIdentitySetup` throws for its id); a copy of a revoked row authenticates nowhere.
- **Issued within its issuer:** as a key is: access words some operation declares (`access.unknown`) and its issuer holds
  (`access.beyond_issuer`), a member's role there and its organization's together
  ([membership at a parent's level](decisions/membership-at-a-parents-level.md)); a client is a partition's, so it's
  registered in a scope key's write, never at an organization's level.
- **Listed:** `ListAsync`, each with its `State` (`Pending`, `Active`, `Revoked`), never its secret or its hash; never
  `[Cached]`, nor anything that sends it, since its activation is written outside any write.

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

## A device

A CLI or a TV signs a person in by the device authorization grant: it asks `connect/device` for a code, shows the person
the code and `/Identity/Account/Device`, and polls `connect/token` until they answer. `Levee.Client`'s
`LeveeDeviceSignIn` is the device's side: it asks for `offline_access` (a refresh token; no `openid`, since the device
needs no identity token), waits at the interval the provider gives, slower when it's asked to and after a poll that
didn't arrive, and answers the person's tokens, `device.denied` or `device.expired`:

<!-- snippet: device-sign-in -->
```csharp
// A CLI signing its person in: the code shown, the person's answer waited for, their token the client's bearer from then on.
public static async Task<Result<DeviceTokens>> SignInAsync(HttpClient host, TextWriter screen, CancellationToken ct)
{
    var device = new LeveeDeviceSignIn(host, "notes-cli");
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
device. The page is Levee's, on the sign-in
pages' one layout (`_LeveeIdentityLayout`), and an app restyles it as any of them, with a page of its own at the same path
in the Host. Whoever isn't signed in is sent to sign in, however the app signs people in, and back. It names the device by
the display name it was registered with, and asks the person to allow or deny it; allowed, the device's token is the
person's, with what the device asked for (`offline_access`, for a refresh token), and their memberships decide the rest.
A code answers once, and a person tries a few a minute: a code presented again after it's been answered revokes what it
was answered with, as OpenIddict holds a token replayed.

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

What a token carries lives out its lifetime at the Host, which validates it locally, with no store read per request:

- **A refresh token** is spent by its refresh, and honored again for thirty seconds after its first use, so two of a web's
  replicas refreshing one session at the same instant both keep it; presented later, it's a replay, and the session it
  kept going is revoked. One (a web's session, a device's) revoked at `connect/revoke`, by the client it was issued to, is
  refused at its next use, and so is the session or the device it kept going, every refresh token of that session with it; so is
  every refresh once the person's security stamp moves (a password changed, signed out everywhere, a guest promoted) or
  they're locked out.
- **An access token** revoked is `active: false` at introspection at once, and accepted by the Host until it expires
  (`AccessTokenLifetime`, 15 minutes by default): the lever for a faster cut-off is a shorter lifetime. Client credentials
  issue no refresh token, so a server's access is its access token's lifetime at most once it's removed.
- **A guest's token** is the exception, read against its guest as it's used: once the guest is promoted or merged away, a
  token still claiming it's a guest is refused at once, so the partition it handed over takes no more of its writes.

## In development

`dotnet levee dev` makes the identity role for a Host that references Levee.Identity, as it makes the app's
(`Postgres:Logins:identity:Username` where a Host names one, `identity` where none does), gives the Host and the Tool its
login, and grants it the store unless the Tool does (`LeveeIdentitySetup.Grants`). The Tool migrates the store on the run
dev already makes of it. The real sign-in runs in Development too, on development certificates, over the http `dev` serves the Host on, which a
web's `AddLeveeSignIn` takes in Development alone; Development's stand-in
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

A person who belongs to several tenants is still a membership, not a claim: the delegate makes an `IMemberPrincipal`
from `sub`, and the scope's membership decides. Invitations by address are matched against the addresses the provider confirmed: the app registers
`IVerifiedAddresses` answering them for a subject, `services.AddScoped<IVerifiedAddresses, <YourVerifiedAddresses>>()`.

## Adopting an existing installation

An app that wired Identity and OpenIddict itself keeps its users by moving their tables into the `identity` schema before
the Tool's first `LeveeIdentitySetup.MigrateAsync`, and recording Levee's initial migrations as applied in
`identity.levee_identity_users_migrations` and `identity.levee_identity_server_migrations`, so they aren't made again;
Identity's roles and a tenant claim become memberships, granted once by the Tool (`LeveeOwner.GrantMembershipAsync`).

## What holds it

- **The dispatcher:** a credential's caller (a key, a registered client) runs only what it was given, in its own scope key,
  whatever the policy grants (`access.not_granted`, `scope.violation`); a key or a client is issued only what its issuer
  holds.
- **The build:** Identity's and OpenIddict's managers and stores, wherever an operation runs
  ([LEVEE043](rules.md#levee043-sign-in-is-the-hosts)); a signed-in record of the wrong shape (staff that are members, or
  not recorded as operators, included), two of a kind, or outside where the app composes
  ([LEVEE044](rules.md#levee044-a-signed-in-caller-is-one-record-of-each-kind-where-the-app-composes)); a principal made
  anywhere else (LEVEE021); sign-in's owner setup outside a Tool (LEVEE018); a web's I/O of its own (LEVEE012).
- **At start:** a store connecting as the app's role, or mapping anything but its library's entities
  ([startup checks](reference/startup-checks.md#postgres)); certificates unset outside Development; a second factor with no
  code declared, guests with no way to verify, external logins with no scheme, a provider trusted to vouch for an email that
  the sign-in page doesn't offer; a sign-in operation not in the catalog, not
  internal, unhandled, of the wrong scope, or keeping its code where the audit reads it; a sign-in decision that writes, is
  scoped or is `[Cached]`; a client's admission that writes, isn't in the client's scope or is `[Cached]`
  ([startup checks](reference/startup-checks.md#security)).
- **The database:** the identity role reaches the `identity` schema's tables alone, and the app's and the jobs role reach
  none of them; the grants refuse to give either the store. The app's role reaches the key table through Levee's functions
  alone: a scope's keys from that scope's operations, and a key's secret only as Levee's key unit; the registered clients'
  table the same way, a client read and activated only as Levee's clients unit.
- **At run time:** a token whose claims make no record the app marks, or make one twice, or a guest's naming a scope other
  than its own, is no one's (401); a token is issued only as the kind the app's decision answers for its client, every
  time; a credential presented that doesn't hold (a key unknown, revoked or expired, a token
  that doesn't verify, a guest's no longer one, a registered client's revoked) is 401 on every route; a registered client
  is issued a token only while its row is live, bound to what its activation answers; a guest and its jobs reach no
  partition but its own (`scope.guest`); a password set where none is declared, and keys or clients asked for outside a
  scope's write, throw ([run-time checks](reference/run-time-checks.md#security)).
- **The store:** a code, and a guest's link, kept as a keyed HMAC; a code spent once; a confirmed address held by one
  account; a promotion decided once, before its operation is sent, keeping only the credential that won it; a registration
  and its account made in one transaction; a last way in removed under a lock per account; a provider's answer kept on
  its login's row, attached with it in one transaction and removed with it, never older than the one it replaces.
- **Where it stops:** a scheme of the app's own (a table, a hash, an operation that compares them) is ordinary code to the
  build where the operation says it signs in (`SignsIn = true`); any other operation carrying a secret, sent from the Host
  as a principal made there, is refused ([LEVEE045](rules.md#levee045-a-links-token-is-turned-into-a-principal-where-the-app-authenticates-never-checked-by-a-handler)),
  so this page and the brief are what point an agent at the provider.

## Your choice

- **The provider:** Levee.Identity, or an external one with the app's own delegate.
- **The methods:** which, declared on `o.SignIn`; a password's second factor; the operations that send a code and keep a
  guest's work, and their vendor.
- **Which providers vouch for an email an invitation matches:** none unless the app says, and how each one's answer
  vouches (`EmailVouchedBy`).
- **Who signs into which web, as what:** `o.SignIn.Decides(...)`, the app's read of its own data (who's staff) and of the
  provider's claims, per client.
- **Identity's rules:** password strength, lockout's thresholds, what an account confirms before it signs in
  (`LeveeIdentityOptions.Identity`); how long a token lasts (`AccessTokenLifetime`, `RefreshTokenLifetime`); the issuer.
- **What a credential may do:** the access words each key is issued and each client registered for, and a key's expiry.
- **Which tenant's clients are issued a token:** `o.SignIn.AdmitsClients(...)`, the app's read in the client's scope (a
  tenant suspended, a mode not served).
- **The quotas and lifetimes:** `CodesPerAddressPerHour`, `CodesPerClientPerHour`, `GuestsPerAddressPerHour`,
  `GuestLifetime`.
- **The pages:** Levee's, restyled page by page or all at once by the layout, and the external logins offered.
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
- [Authenticator-app codes as a second factor](decisions/authenticator-app-codes-held.md): a declared code after the
  password, or a passkey.
