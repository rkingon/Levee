# A tenant's vendor connection

## Levee decides

A vendor account a tenant brings (its own API key, its own OAuth client) is the app's aggregate, and its credential is a
value on that aggregate Levee seals: encrypted as the unit of work saves it, under the app's Data Protection key ring, bound
to the row and column it's saved in, opened only by the adapter that sends it, in the operation that loaded it, and named
on every send as that row. So no credential sits in a column anything with the app's role can read, no send can name a
connection other than the one whose secret it carried, and no app writes its own token cache for a tenant's OAuth client.
What the connection is otherwise (its owner, whether it's on, which one a call uses) stays the app's.

## You write

What the credential is, as the vendor issued it: a record of text, its secrets marked, which the build prints with them
left out ([LEVEE125](rules.md#levee125-a-sealed-credential-is-a-record-of-secrets)):

<!-- snippet: credential-record -->
```csharp
// What a tenant's Acme account is, as Acme issued it: text alone, its key a secret the build leaves out of how it prints.
[Credential]
public sealed partial record AcmeAccount(string Account, [property: Secret] string Key);
```
<!-- end-snippet -->

The connection, an aggregate of the app's: its credential a `Sealed<TCredential>`, set by its own methods with
`Sealed.Of(credential)`:

<!-- snippet: connection-root -->
```csharp
// A tenant's own Acme account: its key sealed on this row, opened only by the adapter that sends it, named on every send as
// this connection. Moved to another tenant, it'd keep its key, so a connection is never moved: the other tenant connects its own.
public sealed partial class TenantConnection : IAggregateRoot
{
    private TenantConnection(Guid id, string tenant, Sealed<AcmeAccount> account)
    {
        Id = id;
        Tenant = tenant;
        Account = account;
        Enabled = true;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public Sealed<AcmeAccount> Account { get; private set; }

    public Sealed<AcmeLedgerClient>? LedgerClient { get; private set; }

    public bool Enabled { get; private set; }

    public uint Version { get; private set; }

    public static TenantConnection Connect(Guid id, string tenant, AcmeAccount account) => new(id, tenant, Sealed.Of(account));

    // Acme issued another key: the old one is gone with this write.
    public void Rotate(AcmeAccount account) => Account = Sealed.Of(account);

    public void UseLedgerClient(AcmeLedgerClient client) => LedgerClient = Sealed.Of(client);

    public void Disable() => Enabled = false;
}
```
<!-- end-snippet -->

Mapped as any root, keyed by an id the app picks, which the ciphertext is bound to; `AddLeveeConventions()` maps the
sealed value to a `bytea` column of its ciphertext:

<!-- snippet: connection-mapping -->
```csharp
// A sealed credential is a column of its own, its ciphertext (AddLeveeConventions maps it); the row keyed by an id the app
// picks, which the ciphertext is bound to.
public static void MapConnections(this ModelBuilder modelBuilder) =>
    modelBuilder.Entity<TenantConnection>(e =>
    {
        e.ToTable(ConnectionsTable);
        e.HasKey(c => c.Id);
        e.Property(c => c.Id).ValueGeneratedNever();
    });
```
<!-- end-snippet -->

<!-- snippet: connection-migration -->
```csharp
// A tenant's connections are its own: isolated as every table of the tenant's is.
migrationBuilder.EnableScopeIsolation(ConnectionModel.ConnectionsTable, "Tenant");
```
<!-- end-snippet -->

The credential is taken in by an operation whose input carries it `[property: Secret]`: written, never answered back, kept
out of the audit and every log, and sealed in a job's input ([Security](security.md#redaction)):

<!-- snippet: connection-intake-contract -->
```csharp
// The tenant's key, taken in once: written, never answered back, kept out of the audit, and sealed where it's kept.
[Operation("acme.connect", "member", Summary = "Connects the tenant's own Acme account, or takes the new key Acme issued it.",
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent)]
public sealed record ConnectAcme(Guid Connection, string Tenant, string Account, [property: Secret] string Key) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

Its handler sets it on the aggregate, and checks it once the write has committed, in a job: a credential sealed by an
operation isn't sent by that operation, since it may still roll back.

<!-- snippet: connection-intake -->
```csharp
// Connected, or its key rotated, and checked once that commits: the key just taken in is never sent by the operation that sealed it.
internal sealed class ConnectAcmeHandler(ITenantConnections connections, IJobs jobs) : IOperationHandler<ConnectAcme, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ConnectAcme operation, OperationContext context, CancellationToken ct)
    {
        var account = new AcmeAccount(operation.Account, operation.Key);
        if (await connections.FindAsync(operation.Connection, ct) is { } connected)
        {
            connected.Rotate(account);
        }
        else
        {
            connections.Add(TenantConnection.Connect(operation.Connection, operation.Tenant, account));
        }
        var queued = await jobs.EnqueueAsync(new CheckAcmeConnection(operation.Connection, operation.Tenant), null, ct);
        return queued.IsSuccess ? Unit.Value : queued.Error;
    }
}
```
<!-- end-snippet -->

<!-- snippet: connection-first-send -->
```csharp
// The first send with a key just taken in: a job, run once the connection has committed, as the tenant's member who connected it.
[Operation("acme.check", "member", Summary = "Checks the tenant's Acme account answers with its key.", Internal = true,
    Errors = ["acme.unknown_connection"])]
public sealed record CheckAcmeConnection(Guid Connection, string Tenant) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

The port takes the sealed credential as it is, and a handler loads the connection and hands it down, in the operation that
sends:

<!-- snippet: connection-port -->
```csharp
// What's needed from the tenant's own account: the port takes its sealed credential, which only the adapter opens.
[Port]
public interface IAccountRates
{
    Task<Result<decimal>> RateAsync(Zip3 area, Sealed<AcmeAccount> account, CancellationToken ct);

    Task<Result<decimal>> BalanceAsync(string ledgerAccount, Sealed<AcmeLedgerClient> client, CancellationToken ct);
}
```
<!-- end-snippet -->

<!-- snippet: connection-read -->
```csharp
// The connection loaded in the operation that sends: its credential goes down the port as it is, opened by the adapter.
internal sealed class FindAccountRateHandler(ITenantConnections connections, IAccountRates rates) : IOperationHandler<FindAccountRate, decimal>
{
    public async Task<Result<decimal>> HandleAsync(FindAccountRate operation, OperationContext context, CancellationToken ct) =>
        await connections.FindAsync(operation.Connection, ct) is { Enabled: true } connection
            ? await rates.RateAsync(new Zip3(operation.Zip3), connection.Account, ct)
            : Error.NotFound("acme.unknown_connection", "The tenant has no such Acme account connected.");
}
```
<!-- end-snippet -->

The adapter puts it where the vendor reads it: the header or query parameter's name is the adapter's code, and what goes
there is a member of the credential, by name, which Levee reads from the opened record as it's sent:

<!-- snippet: connection-send -->
```csharp
// The tenant's account goes where Acme reads it, opened as it's sent: what goes in each header is a member of the account, by name,
// and the send is recorded as this connection.
internal sealed class AcmeAccountRates(AcmeLookupsApi lookups, AcmeTenantLedgerApi ledger) : IAccountRates
{
    public async Task<Result<decimal>> RateAsync(Zip3 area, Sealed<AcmeAccount> account, CancellationToken ct) =>
        (await lookups.LookupAsync(area.Value, ProviderCredential.Headers(account, ("X-Acme-Account", a => a.Account), ("X-Acme-Key", a => a.Key)), ct))
            .Map(rate => rate.Cost);

    public async Task<Result<decimal>> BalanceAsync(string ledgerAccount, Sealed<AcmeLedgerClient> client, CancellationToken ct) =>
        (await ledger.BalanceAsync(ledgerAccount, ProviderCredential.ClientCredentials(client), ct)).Map(b => b.Available);
}
```
<!-- end-snippet -->

`ProviderCredential.Bearer(sealed, c => c.Token)`, `.Basic(sealed, c => c.Username, c => c.Password)`,
`.Header(sealed, name, c => c.Key)`, `.Headers(sealed, (name, c => ...), ...)`, `.Query(sealed, name, c => c.Key)` and
`.Path(sealed, c => c.Key)` are the sealed forms of [the per-call credentials](providers.md#which-connection-it-was-made-with),
held the same way at the wire. HTTP Basic is built from two members as it's sent, never kept encoded:

<!-- snippet: connection-basic -->
```csharp
// A vendor that takes HTTP Basic: the username and password are two of the account's members, encoded as it's sent and
// never kept encoded.
internal static class AcmeArchiveCredential
{
    public static ProviderCredential Of(Sealed<AcmeAccount> account) => ProviderCredential.Basic(account, a => a.Account, a => a.Key);
}
```
<!-- end-snippet -->

**Held:** a credential record is a sealed partial record of text with a secret, printed without it
([LEVEE125](rules.md#levee125-a-sealed-credential-is-a-record-of-secrets)), and a read answers no `[Secret]`
([LEVEE116](rules.md#levee116-a-read-answers-no-secret)); the column holds ciphertext alone, bound to its row and column;
a credential is opened only from a row loaded in the operation that sends it, once committed, to its provider's https
origin ([run-time checks](reference/run-time-checks.md#connections)); no key ring that seals and opens, no start
([startup checks](reference/startup-checks.md#connections)). **You decide:** the connection's aggregate (its owner,
whether it's on, which one a call uses), the credential's members and where each goes on the wire, and what's kept of
each opening ([Who opened it](#who-opened-it)).

## A tenant's own OAuth client

A vendor that authenticates each tenant's own client (client credentials, RFC 6749 §4.4) is registered once with the
deployment's token endpoint and which of the credential's members are the client's id and secret; an action sends
`ProviderCredential.ClientCredentials(sealed)`:

<!-- snippet: connection-client-credentials -->
```csharp
// Acme's ledger, through each tenant's own client there: the token endpoint is the deployment's, which members are the
// client's is declared once, and Levee has each connection's token, keeps it for that connection, and has it again.
[Provider("acme_tenant_ledger", Naming = JsonKnownNamingPolicy.SnakeCaseLower, Dev = DevUses.Sandbox)]
internal sealed class AcmeTenantLedgerApi(ProviderClient<AcmeTenantLedgerApi> ledger)
{
    [ProviderAction("balances.find", Acts.Reads)]
    public Task<Result<AcmeBalance>> BalanceAsync(string account, ProviderCredential client, CancellationToken ct) =>
        ledger.SendAsync<AcmeBalance>(ProviderRequest.Get($"accounts/{Uri.EscapeDataString(account)}/balance").WithCredential(client), ct);
}

internal static class AcmeTenantLedgerSetup
{
    [AdapterSetup]
    internal static void AddAcmeTenantLedger(IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeProvider<AcmeTenantLedgerApi, AcmeLedgerSettings>(settings => settings.Url)
            .AddLeveeConnectionClientCredentials<AcmeLedgerSettings, AcmeLedgerClient>(settings => settings.TokenUrl, c => c.ClientId, c => c.Secret,
                options => options.Scope = "balances.read");
}
```
<!-- end-snippet -->

Levee exchanges each connection's client for a token at that endpoint, as it does
[the provider's own client](providers.md#oauth-20-client-credentials): one exchange at a time however many sends wait,
the token had again a skew before it expires, and when the vendor answers 401, had again and sent once more, the second
send recorded as a retry of the first. The token is kept per connection and per credential, so a rotated secret is
another client, never served the old one's token. Every send opens the connection's credential first, a token held fresh
included, so one that no longer opens is never sent; the client's id and secret go to an exchange only as one starts, and
aren't kept with the token. `ClientCredentialsOptions.Connections` bounds how many connections' tokens a process
keeps. A provider authenticates by its own client or by each connection's, never both.

## A user's consent

A vendor that acts for each of the app's users by their consent (their mail, their drive: OAuth 2.0's authorization code,
RFC 6749 §4.1) is registered with `AddLeveeAuthorizationCode`, the app's client there read from its settings. Levee holds
both halves of it: the authorization request and its callback, and the code exchanged and the grant kept. The connection
keeps an `OAuthGrant`, made with the row; its tokens, and each consent begun for it, are Levee's, sealed in Levee's own
store under the row and the grant, never on the row:

<!-- snippet: consent-root -->
```csharp
// A tenant member's Acme Drive, by their consent: the grant is Levee's, and so are its tokens and each consent begun, kept
// sealed in Levee's store, never on this row. It's the member's alone.
public sealed class DriveConnection : IAggregateRoot
{
    private DriveConnection(Guid id, string tenant, string member)
    {
        Id = id;
        Tenant = tenant;
        Member = member;
        Grant = OAuthGrant.New();
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public string Member { get; private set; }

    public OAuthGrant Grant { get; private set; }

    public uint Version { get; private set; }

    public static DriveConnection Start(Guid id, string tenant, string member) => new(id, tenant, member);

    public bool Belongs(string member) => Member == member;
}
```
<!-- end-snippet -->

<!-- snippet: consent-setup -->
```csharp
// The vendor's addresses and the app's client there: Levee asks each member's consent, exchanges their code, keeps and refreshes the grant.
[Settings("AcmeDrive")]
internal sealed partial record AcmeDriveSettings(Uri Url, Uri AuthorizeUrl, Uri TokenUrl, string ClientId, [property: Secret] string ClientSecret, Uri RedirectUrl);

internal static class AcmeDriveSetup
{
    [AdapterSetup]
    internal static void AddAcmeDrive(IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeProvider<AcmeDriveApi, AcmeDriveSettings>(settings => settings.Url)
            .AddLeveeAuthorizationCode<AcmeDriveSettings>(
                settings => new AuthorizationCodeClient(settings.AuthorizeUrl, settings.TokenUrl, settings.ClientId, settings.ClientSecret, settings.RedirectUrl),
                options =>
                {
                    // As Acme spells it, and what Acme needs to issue a refresh token.
                    options.Scope = "files.read offline_access";
                    options.Parameters["access_type"] = "offline";
                });
}
```
<!-- end-snippet -->

The authorization endpoint is the vendor's, from settings like the token endpoint; what's asked is the app's code:
`Scope` as the vendor spells it (space-separated, or `read,write` for a vendor whose scopes are comma-separated), and the
vendor's own parameters in order, such as Google's `access_type=offline` and `prompt=consent` (no refresh token without
them) or Linear's `actor=app`. Levee writes the rest (`response_type`, `client_id`, the redirect URI byte for byte as the
code's exchange names it again, `state`, and PKCE's `S256` challenge), and refuses a parameter or an endpoint query that
names one of them. Two providers Levee begins consents for have callbacks of their own: a redirect URI path they share
is refused at start.

A developer without the vendor's client registration still starts the Host in Development: where the client id or secret is
missing from the settings, the start logs why, and every consent begun or finished, and every grant refreshed, is refused
with that message, nothing spent or sent; its addresses are still held as above. Anywhere else the start is refused. The
settings record declares those two `string?` (`string? ClientId, [property: Secret] string? ClientSecret`), so they're no
setting it requires, and the factory passes them as they are
([the decision](decisions/a-consent-providers-client-missing-in-development.md)).


The port takes the grant as it is; the adapter begins, finishes and disconnects through `AuthorizationCode<TClient>`, and
its actions send the grant:

<!-- snippet: consent-port -->
```csharp
// What's needed of the member's Drive: the port takes the connection's grant as it is, which only the adapter sends with.
[Port]
public interface IDrive
{
    Task<Result<OAuthConsentRequest>> BeginConsentAsync(OAuthGrant grant, CancellationToken ct);

    Task<Result<Unit>> FinishConsentAsync(OAuthConsentCallback callback, CancellationToken ct);

    Task DisconnectAsync(OAuthGrant grant, CancellationToken ct);

    Task<Result<int>> CountFilesAsync(OAuthGrant grant, CancellationToken ct);
}
```
<!-- end-snippet -->

<!-- snippet: consent-adapter -->
```csharp
// The consent begun, finished and let go through Levee, which keeps the grant; the sends carry it.
internal sealed class AcmeDrive(AcmeDriveApi drive, AuthorizationCode<AcmeDriveApi> consents) : IDrive
{
    public Task<Result<OAuthConsentRequest>> BeginConsentAsync(OAuthGrant grant, CancellationToken ct) => consents.BeginAsync(grant, ct);

    public Task<Result<Unit>> FinishConsentAsync(OAuthConsentCallback callback, CancellationToken ct) => consents.FinishAsync(callback, ct);

    public Task DisconnectAsync(OAuthGrant grant, CancellationToken ct) => consents.DisconnectAsync(grant, ct);

    public async Task<Result<int>> CountFilesAsync(OAuthGrant grant, CancellationToken ct) => (await drive.FilesAsync(grant, ct)).Map(f => f.Count);
}
```
<!-- end-snippet -->

<!-- snippet: consent-client -->
```csharp
// Sent with the token Levee has for the member's consent: the action takes the grant, never a token.
[Provider("acme_drive", Naming = JsonKnownNamingPolicy.SnakeCaseLower, Dev = DevUses.Real, Because = "A user's Drive is reached under their own consent, and Acme's sandbox has no consent screen to grant one")]
internal sealed partial class AcmeDriveApi(ProviderClient<AcmeDriveApi> drive)
{
    [ProviderAction("files.list", Acts.Reads)]
    public Task<Result<AcmeFiles>> FilesAsync(OAuthGrant grant, CancellationToken ct) =>
        drive.SendAsync<AcmeFiles>(ProviderRequest.Get("files").WithCredential(ProviderCredential.Granted(grant)), ct);
}

internal sealed record AcmeFiles(int Count);
```
<!-- end-snippet -->

The connect operation is the member's write, gated by its access word as any write is, and answers Levee's
`OAuthConsentRequest`; the callback's operation takes the `OAuthConsentCallback` the web's mapping checked, an External write
in the scope the consent was begun in:

<!-- snippet: consent-contract -->
```csharp
// The consent's start, as the member asks: Levee's authorization request for their connection, and a repeat begins anew.
[Operation("drive.connect", "member", Summary = "Starts connecting the member's Acme Drive: where their browser goes to consent.",
    Effects = Effects.Write, Idempotency = Idempotency.None, Errors = ["drive.unknown_connection"])]
public sealed record ConnectDrive(Guid Connection, string Tenant) : IOperation<OAuthConsentRequest>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}

// The callback's: what the vendor sent the member back with, as the web's mapping checked it, in the scope it was begun in.
[Operation("drive.consent", "member", Summary = "Finishes connecting the member's Acme Drive with the code it sent them back with.",
    Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent)]
public sealed record ConsentDrive(OAuthConsentCallback Callback) : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Callback.Scope;
}
```
<!-- end-snippet -->

<!-- snippet: consent-handler -->
```csharp
// The start: the member's connection, made the first time and flushed so its grant is saved, and the consent begun for it.
internal sealed class ConnectDriveHandler(IDriveConnections connections, IFlush flush, IDrive drive) : IOperationHandler<ConnectDrive, OAuthConsentRequest>
{
    public async Task<Result<OAuthConsentRequest>> HandleAsync(ConnectDrive operation, OperationContext context, CancellationToken ct)
    {
        if (await connections.FindAsync(operation.Connection, ct) is not { } connection)
        {
            connections.Add(connection = DriveConnection.Start(operation.Connection, operation.Tenant, context.Principal.Subject));
            await flush.FlushAsync(ct);
        }
        return connection.Belongs(context.Principal.Subject)
            ? await drive.BeginConsentAsync(connection.Grant, ct)
            : Error.NotFound("drive.unknown_connection", "The member has no such Drive connected.");
    }
}

// The callback, as the browser's mapping checked it: Levee finishes the attempt this member began, or none.
internal sealed class ConsentDriveHandler(IDrive drive) : IOperationHandler<ConsentDrive, Unit>
{
    public Task<Result<Unit>> HandleAsync(ConsentDrive operation, OperationContext context, CancellationToken ct) =>
        drive.FinishConsentAsync(operation.Callback, ct);
}
```
<!-- end-snippet -->

`BeginAsync` is called from the handler of a write that loaded the connection (or made it, once flushed): it makes the
request, a `state` and a PKCE verifier, and keeps the attempt in that operation's transaction, so it commits or rolls back
with it. A grant has one attempt waiting, the latest begun: beginning again ends the one before (a repeat of the connect
operation is a new attempt, so it declares `Idempotency.None`), as does a disconnect, and an attempt ends unfinished after
`AttemptLifetime` (ten minutes). The attempt is the caller's: `FinishAsync` takes it only for the member who began it, in
the scope it was begun in, holding the holder it held, while the row still names its grant and is held as it was, and
with the client and redirect URI it named; anything else answers `provider.consent_unknown` and spends nothing. Taking it,
recording the code as spent and the consent's turn are one commit, so a callback delivered twice exchanges once, and a
disconnect is either before it (no attempt) or fences it. Its verifier is sealed under everything the attempt is bound to
and never leaves the platform: not to the web, not to the browser.

The browser's side is one call, `MapLeveeConsent`, in a web (`Levee.Web`) or a Host part (`Levee.AspNetCore`). It maps
three endpoints at the app's own paths, under its mount: at the form's path, a `GET` that is the form's page and a `POST`
that is the begin; at the callback's, the vendor's way back. The connect operation is whatever the begin returns from what
the request binds (its route's values, its query, its form's fields), as a [public API](clients.md#a-public-api)'s route
returns its operation:

<!-- snippet: consent-web -->
```csharp
// Levee makes the authorization request and keeps the attempt; this web binds the member's browser to it and back. The
// form's page is the web's own, at the member's connection; its POST there sends the connect operation, from the route's
// values, and the browser comes back to that page. Acme's way back is the redirect URI's path.
public static IEndpointRouteBuilder MapDriveConsent(this IEndpointRouteBuilder app)
{
    app.MapLeveeConsent<DriveConsentForm>("/{tenant}/drive/{connection:guid}", (string tenant, Guid connection) => new ConnectDrive(connection, tenant),
        "/connections/drive/callback", callback => new ConsentDrive(callback));
    return app;
}
```
<!-- end-snippet -->

The form's page is the app's own component, named by the call (`T : LeveePage<ConsentFormState>`), so each vendor's form
is worded for it, in the app's layout. Its state is the form, `Connect`, which `<PostForm>` renders: its action this page's
own address as the browser reads it (beneath the mount, its path escaped as it came, its query kept) and its antiforgery
token for the session the begin acts for. No one signed in is sent to sign in first.

<!-- snippet: web-consent-form-page -->
```razor
@* The page whose form begins a member's Drive consent, in the web's layout. A browser that came from another site without
   its antiforgery cookie is offered one same-site step first: links alone, so the layout is Plain, its forms left out. *@
@inherits LeveePage<ConsentFormState>
<Shell Plain="@(State.Connect is null)">
    <main class="mx-auto flex max-w-md flex-col gap-4 p-4">
        <h1 class="font-heading text-2xl font-semibold">Connect Acme Drive</h1>
        @if (State.Connect is { } connect)
        {
            <PostForm To="connect"><button class="rounded-control border border-input px-3 py-1">Connect</button></PostForm>
        }
        else
        {
            <p><a href="@State.Continue" data-no-prefetch class="underline">Continue</a></p>
        }
    </main>
</Shell>
```
<!-- end-snippet -->

A browser that comes to the page from another site (the vendor's return, a link in a mail) doesn't send its Strict
antiforgery cookie, and a token minted then would replace the one every other open form of the app's carries. So the page
takes one same-site step first: a refresh to itself, its query marked `levee-consent-step` (a name Levee reserves; the
app's own query goes on as it came) and the step proven by a nonce in a Strict cookie of its own. A browser that holds a
cookie keeps it; one that holds none is given its first. A step that didn't hold (a browser that keeps no cookie, a link
made elsewhere) is the page with `Continue`, a link to take it, and no form: links alone, so the layout renders none.

The begin is held before anything of the request is bound: no one signed in answers 401 (`SignInRequired`), and a token
that doesn't hold (a form rendered before its person signed in, or for someone else) answers 400 (`FormExpired`) and logs
why (`Levee.Consent`, `ConsentFormRefused`); either way nothing is begun. Levee checks the token itself, so the host's own
antiforgery (`UseAntiforgery`, a web's) never answers first. It then sends the connect operation, sets a cookie of the
attempt's own (named by a digest of its `state`, so a second consent begun in another tab leaves the first's) carrying the
`state`, its scope and where to come back to, protected and until the attempt ends, sent only to the callback's path, and
sends the browser to the vendor. Where to come back to is the begin's `returnUrl` (`?returnUrl=` on the form's address, or
on a form of the app's own that posts there), else the form's page, held beneath the mount: under `/app`, an address
outside it goes to `/app/`. The vendor's redirect URI is held to the callback this call maps: one naming another path
begins nothing the browser is sent on with, answers `NotBegun` 500, and logs the two paths (`ConsentCallbackElsewhere`).

The callback answers 400 and sends nothing unless it carries one `state` and one code or error, arrives on the path the
attempt named, and its `state` is this browser's, compared in constant time; then it sends the finish and sends the browser
back. A vendor's `error` (a member who said no) sends the browser back with nothing sent. A key ring or a store that didn't
answer (`provider.credential_unavailable`, `store.unavailable`) leaves the cookie for the same link to be tried again,
which is safe whatever was spent: the store takes an attempt once, and a retry of one taken says to begin again. Anything
else says to begin again, and forgets that attempt's cookie alone. The callback is a literal path (one per provider, the
path its redirect URI names), refused as the app starts otherwise, as is a second consent whose callback is at the same
path.

Another form beginning the same consent (a member's own Drive and the workspace's install, at one redirect URI) is added
to the call, `.Form<TPage>(path, begin)`: one callback, one finish, every form beneath it. A convention added to what the
call returns (`.RequireHost(...)`) holds for every endpoint it maps, its forms' included.

Each refusal a person reads is the app's page, at the refusal's status: `o.Pages.ConsentRefused<T>()` where the web
composes (`T : LeveePage<ConsentRefusedState>`), which `MapLeveeConsent` refuses to start without. Its state says why
(`Refusal`: `SignInRequired` 401, `FormExpired` 400, `NotBegun` and `NotFinished` at the operation's status,
`NotThisBrowsers` 400), where to go on (`Back`: the return the begin was given, else the mount's root, so a return carries
nothing the page mayn't show; else the form's page), whether the same address may finish yet (`Retryable`, a callback whose attempt was kept),
and the trace; never the callback's code or state, nor, outside Development, what the operation said: in Development
alone, `Reason` is the operation's refusal, its code and message (`scope.member: …`), so the person building the app sees
why where they are, and the plain text carries it too. It's sent `no-store` and
`Referrer-Policy: no-referrer` (the callback's address carries its code), and leaves the browser's antiforgery cookie as
it was. A request that doesn't ask for HTML (a script's) gets the same status as plain text, such as `This form expired. Go
back to the page it was on, reload it, and connect again.`

<!-- snippet: web-consent-refused-page -->
```razor
@* A consent that refused the browser, at its status: why, and links alone, so the layout is Plain, its forms left out. *@
@inherits LeveePage<ConsentRefusedState>
<Shell Plain="true">
    <main class="mx-auto flex max-w-md flex-col gap-4 p-4">
        <h1 class="font-heading text-2xl font-semibold">Not connected</h1>
        <p>
            @(State.Refusal switch
            {
                ConsentRefusal.SignInRequired => "Sign in to connect it.",
                ConsentRefusal.FormExpired => "This form expired. Go back to its page and connect again.",
                ConsentRefusal.NotThisBrowsers => "This browser didn't begin that connection, or it ended. Begin again.",
                _ when State.Retryable => "The connection may not have finished. Try this page again in a moment.",
                _ => "The connection couldn't be made. Begin again.",
            })
        </p>
        @if (State.Reason is { } reason)
        {
            @* Development alone: why the operation refused it. *@
            <p class="text-sm"><code>@reason</code></p>
        }
        <p><a href="@State.Back" data-no-prefetch class="underline">Back</a></p>
        <p class="text-sm text-muted-foreground">Trace id: <code>@State.TraceId</code></p>
    </main>
</Shell>
```
<!-- end-snippet -->

The finish reads the attempt under its caller's cancellation and
its job's deadline: one that leaves, or runs out, before the attempt is taken spends nothing, and a lookup the store didn't
answer in time is `store.unavailable` with nothing spent. Once the attempt is being taken, the spend and the exchange run
whatever the caller does.

An app with no web maps the same call in its Host (or a Host part), from `Levee.AspNetCore`, each step sent as the caller
the browser's own session makes: a vendor's redirect carries no bearer token. The session is named by its scheme and made
the app's person by a mapper. Where its people sign in on Levee's pages, the scheme is `LeveeIdentitySession.Scheme`:
Identity's cookie, held as a sign-in is (its stamp as it is now, not locked out, not a guest's account), in a person's
token's claims, so the app's generated `LeveeSignIn.Principal` makes its person, the sign-in's `sid` included. Only the
consent's endpoints read it; the operations keep their bearer tokens.

<!-- snippet: consent-host -->
```csharp
// The form's page at the member's connection, its begin there and Acme's way back, each as the browser's session (Identity's
// cookie, never a bearer token a browser doesn't send): the page is the app's component, the routes the app's paths.
public static IEndpointRouteBuilder MapDriveConsent(this IEndpointRouteBuilder app)
{
    app.MapLeveeConsent<Components.ConnectDriveForm>("/{tenant}/drive/{connection:guid}", (string tenant, Guid connection) => new ConnectDrive(connection, tenant),
        "/connections/drive/callback", callback => new ConsentDrive(callback), LeveeIdentitySession.Scheme, LeveeSignIn.Principal);
    return app;
}
```
<!-- end-snippet -->

The form's page is the Host's component, written as a web's is:

<!-- snippet: consent-host-form -->
```razor
@using Levee.Web
@* The page whose form begins a member's Drive consent, in the app's own layout: its token is for the session the begin acts
   for. A browser that came from another site without its antiforgery cookie is offered one same-site step first. *@
@inherits LeveePage<ConsentFormState>
<!DOCTYPE html>
<html lang="en">
<head><meta charset="utf-8" /><meta name="viewport" content="width=device-width, initial-scale=1" /><title>Connect Drive</title></head>
<body>
    <main>
        @if (State.Connect is { } connect)
        {
            <PostForm To="connect"><button type="submit">Connect Drive</button></PostForm>
        }
        else
        {
            <p><a href="@State.Continue">Continue</a></p>
        }
    </main>
</body>
</html>
```
<!-- end-snippet -->

The refusal's page is named where the Host composes, the same page and state as a web's; naming it composes Razor
components, which a Host's own form page needs too, and with them the antiforgery the begin checks its form by:

<!-- snippet: consent-host-page -->
```csharp
// A consent that refused the browser is the app's page, at the refusal's status; not named, it's Levee's plain text. Naming
// it composes Razor components, and the antiforgery the begin checks with them.
builder.Services.AddLeveeHostPages(o => o.ConsentRefused<Components.ConsentRefused>());
```
<!-- end-snippet -->

The form's page is authorized for that scheme (whatever the app's fallback or a group's policy names), and its token
minted for the session the scheme reads, never another scheme's caller merged in: no one signed in is sent to that
scheme's sign-in page, under the mount. A token holds for the sign-in it was rendered for: under `Levee.Identity.Session`,
or a scheme of the app's forwarding to it, the person and that one sign-in of theirs, so one rendered before they signed in
again is refused as expired; under a scheme of the app's own, the person as it names them (`sub`) and whatever the app's
own antiforgery data adds. One rendered before signing in, or for another person, is refused as expired. The vendor's
return is a navigation from another site, which carries no Strict antiforgery cookie: Levee's callback keeps the one the
browser holds, but the app's page it then returns to is the app's own, and middleware of the app's minting a token on
every request may replace the cookie there, as it would for any link from another site, expiring a form open in another
tab. Mint the token on the pages that render forms. The
app's sign-in decision (`o.SignIn.Decides`) isn't asked: it decides who signs into a client, and the Host's own route is
none. The cookie proves the account; the connect operation's access policy decides whether it may connect. A Host whose
browsers sign in some other way names its own cookie's scheme and maps its principal.

A Host that renders no components names no page: `MapLeveeConsent` without one is Levee's plain form (a button that
begins it), and every refusal Levee's plain text. It registers antiforgery itself (`services.AddAntiforgery()`), which the
call refuses to map without. A Host part (a library the Host maps) takes the page as the Host's choice, a type parameter of
its own it hands on, `MapDriveConsent<TForm>(...) where TForm : LeveePage<ConsentFormState>`.

A connection that's the tenant's (a workspace's install) is begun the same way, by whoever its connect operation's access
word admits, and finished only by them. A holder's grant (an agent's connection) is begun and finished by a call holding
that holder, or, for a holder with no browser, by a person consenting for it
([a person's consent for a holder](#a-persons-consent-for-a-holder)); an operation reaching every holder
(`Holders = Holders.Any`) begins none, and disconnects any.

An app on the shape before 0.17 (its own authorization request, `state`, verifier and callback, handing the code to
`ConsentAsync`) keeps running, and every grant it consented to keeps sending and refreshing, but no longer builds
([LEVEE250](rules.md#levee250-a-users-authorization-request-is-begun-by-levee),
[LEVEE251](rules.md#levee251-a-users-pkce-verifier-is-made-and-kept-by-levee)). The move: the settings gain the
authorization endpoint and the options the scope; the port's consent becomes `BeginConsentAsync` and `FinishConsentAsync`;
the connect operation answers `OAuthConsentRequest` and the consent operation takes `OAuthConsentCallback`; the row's
attempt, and its `Restart` and `Finish`, go, as do the web's two routes, for `MapLeveeConsent`'s one call; and
Levee's schema is upgraded (`migrationBuilder.UpgradeLeveeSchema()`) and its grants run again, which keep the attempts.

An app on 0.17's shape (its form's page and its begin's route of its own, `LeveeConsent.Begin`, and the callback mapped
alone) no longer builds ([LEVEE253](rules.md#levee253-a-consents-form-begin-and-callback-are-mapped-by-one-call)): its
three routes become the one call at the form's path, the begin the operation its route returned, and its form's page a
`LeveePage<ConsentFormState>`. Its callback's path, cookie and attempts are as they were, so a consent begun before the
deploy finishes after it.

Levee records the code as spent before it leaves, across every scope, so a callback delivered twice exchanges it once
(the second answers `provider.consent_unknown`, its attempt already taken), and keeps what it got only if no newer consent or disconnect came
meanwhile. From then on whether a token may be sent is one decision of the store's, made with the grant held: no token is
kept in the process, a send carries only one the store chose under the consent the call holds, and each attempt is asked
again as it's handed to the wire, a retry's included, so a reconnect or a disconnect committed before then holds for it on
every node (`provider.consent_superseded`, or after a 401 the first answer standing). An access token within a minute of its
end (`AuthorizationCodeOptions.ExpirySkew`), or one the vendor answers 401 to, is refreshed by one node at a time, its
claim committed before the form leaves and ended on no caller's time: a call whose time runs out answers
`provider.unavailable` and the refresh is still kept for the next. The others wait for it, and the send after a 401 is
one more, as a retry of the first, under the same consent or not at all. What a refresh had is sent only as the store's
answer to its end; an end the store never answered sends nothing. A refresh that may have reached the vendor with
no answer it could keep (none, one cut off, a 5xx, a 200 that isn't a token, `invalid_grant`) leaves its token spent: never
sent again, by a retry, a job or another node, since a reuse is one the vendor may answer by revoking the grant. The
connection then answers `provider.consent_required` until the member consents again. Only a form never written (a
connection never made) or the vendor's refusal of the app's client (`invalid_client`, `provider.credential_refused`) puts
the refresh token back. A vendor that issues no refresh token is sent its token until it ends or is refused.

The token endpoint is `<provider>_authorization_code`, its pipeline Levee's alone: no handler or configuration of the
app's reaches it, its transport reuses no connection and answers no challenge, so a form is written once and what's read
is the wire's own answer. Its client is read from the settings once for each exchange, and held to the origin the Host
started with: settings that move it are refused before anything is spent. A test fakes it with
`AddLeveeVendorWire("<provider>_authorization_code")`, each consent with a code of its own (`$"code-{Guid.NewGuid():N}"`):
a code is spent across every scope, so one another test of the database spent is refused.

A connection's grant is its row's, from a row the operation loaded, never one it made, on a root isolated by scope or by
partition (`EnableScopeIsolation`, `EnableScopePartitionIsolation`; any other is refused): kept under the operation's
scope, or for a root every subscope of a partition shares, the partition, so one consent is sent from every subscope and
a disconnect in any holds in all. A scope spelled other than the row's owner is refused, never a grant of its own; a
platform operation or one at a parent's level holds none. A grant replaced (`Grant = OAuthGrant.New()`) or its row
removed is disconnected in the same operation (`DisconnectAsync`, in its own transaction), or the save is refused: a
node that loaded the connection before then sends nothing with it, and a row made again under the same key starts with
no consent. Whatever removes the row or gives it another grant (an operation, a platform operation that disconnects
nothing, a set-based write, another trigger) retires the grant in that write's transaction, by the trigger
`migrationBuilder.HoldAggregates<AppDbContext>()` puts on every table that maps an `OAuthGrant`: once it commits, an
operation that loaded the row before consents to nothing with that handle (`provider.consent_superseded`, its code spent)
and sends nothing (`provider.consent_required`, or `provider.consent_superseded` for a call already holding the consent).

**Held:** an authorization request, a PKCE verifier or a callback of the app's own, or a refresh token or a code exchanged
by hand, fails the build ([LEVEE250](rules.md#levee250-a-users-authorization-request-is-begun-by-levee),
[LEVEE251](rules.md#levee251-a-users-pkce-verifier-is-made-and-kept-by-levee),
[LEVEE252](rules.md#levee252-a-consents-callback-is-mapped-by-levee),
[LEVEE253](rules.md#levee253-a-consents-form-begin-and-callback-are-mapped-by-one-call),
[LEVEE254](rules.md#levee254-a-persons-consent-for-a-holder-is-begun-and-finished-under-one-access-word),
[LEVEE150](rules.md#levee150-a-users-refresh-token-is-exchanged-by-levee),
[LEVEE151](rules.md#levee151-a-users-authorization-code-is-exchanged-by-levee)); a callback this browser didn't begin, or on
another path, is refused before anything is sent, and the browser goes back to a local address alone; a begin's token is
checked for the session it acts for before anything is bound, and the vendor's redirect URI held to the callback mapped; a
form's page reached from another site never replaces the browser's antiforgery cookie; an attempt is
finished once, by the caller who began it, in its scope and holding its holder, with its row and client as they were, its
verifier sealed in Levee's store and taken with its code in one commit; a grant begun outside a write, sent or consented
to outside the operation that loaded it or in the one that made it, a consent outside an External operation, or a grant
replaced or removed without its disconnect is refused as it runs ([run-time checks](reference/run-time-checks.md#vendor-calls));
a row removed or given another grant by any write retires its grant and its attempt in that write's transaction, and a
disconnect ends its attempt; a consent finished pending is sent nothing but its reads of who consented, each once, until
the app confirms it in its own write. **You decide:** the vendor's authorization endpoint, the scope and its own parameters, the
connection and whose it is (its connect operation's access word), the form's page and its path, the callback's path, where
the browser comes back to, whether a consent waits for the app's decision (and what it checks before confirming it), and
what `provider.consent_required` tells the member.

## A consent the app confirms

A consent can reach a vendor account the app didn't mean: another of the member's accounts, or, for an agent's
connection, one the agent mustn't use. Finished with `FinishPendingAsync` in place of `FinishAsync`, the callback's code
is spent and exchanged as before, and what the vendor answered is kept beside the consent that stands, which goes on
being sent: nothing else is sent under the new one until the app decides. It's read to learn who consented by the actions
marked `ReadsWhoConsented = true` (`Acts.Reads` ones, of the grant's own provider or those sharing it), each sent
`ProviderCredential.Pending(pending)` once: a vendor's user info for who signed in, and its mailbox's profile for where
the mailbox's history begins, both before anything else is sent; the app then confirms it with
`ConfirmAsync`, in the callback operation's own transaction, so it commits, or rolls back, with what the app wrote of it,
or rejects it with `RejectAsync`, beside that transaction, so it's forgotten whatever the operation then answers:

<!-- snippet: agent-consent-client -->
```csharp
// An agent's Drive, its client at Acme the app's own for agents, with a callback of its own: who a consent reached is read
// once, with its token, before the app confirms it; everything else is sent under the consent that stands.
[Settings("AcmeAgentDrive")]
internal sealed partial record AcmeAgentDriveSettings(Uri Url, Uri AuthorizeUrl, Uri TokenUrl, string ClientId, [property: Secret] string ClientSecret, Uri RedirectUrl);

[Provider("acme_agent_drive", Naming = JsonKnownNamingPolicy.SnakeCaseLower, Dev = DevUses.Real, Because = "An agent's Drive is reached under its owner's consent, and Acme's sandbox has no consent screen to grant one")]
internal sealed class AcmeAgentDriveApi(ProviderClient<AcmeAgentDriveApi> drive)
{
    [ProviderAction("me", Acts.Reads, ReadsWhoConsented = true)]
    public Task<Result<AcmeDriveUser>> MeAsync(PendingConsent pending, CancellationToken ct) =>
        drive.SendAsync<AcmeDriveUser>(ProviderRequest.Get("me").WithCredential(ProviderCredential.Pending(pending)), ct);
}

internal sealed record AcmeDriveUser(string Id);

internal static class AcmeAgentDriveSetup
{
    [AdapterSetup]
    internal static void AddAcmeAgentDrive(IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeProvider<AcmeAgentDriveApi, AcmeAgentDriveSettings>(settings => settings.Url)
            .AddLeveeAuthorizationCode<AcmeAgentDriveSettings>(
                settings => new AuthorizationCodeClient(settings.AuthorizeUrl, settings.TokenUrl, settings.ClientId, settings.ClientSecret, settings.RedirectUrl),
                options => options.Scope = "files.read profile offline_access");
}
```
<!-- end-snippet -->

<!-- snippet: agent-consent-adapter -->
```csharp
// The owner's consent for the agent: finished pending, read once, then confirmed in the app's write or rejected beside it.
internal sealed class AcmeAgentDrive(AcmeAgentDriveApi drive, AuthorizationCode<AcmeAgentDriveApi> consents) : IAgentDrive
{
    public Task<Result<OAuthConsentRequest>> BeginConsentAsync(OAuthGrant grant, CancellationToken ct) => consents.BeginAsync(grant, ct);

    public Task<Result<PendingConsent>> FinishConsentAsync(OAuthConsentCallback callback, CancellationToken ct) => consents.FinishPendingAsync(callback, ct);

    public async Task<Result<string>> AccountAsync(PendingConsent pending, CancellationToken ct) => (await drive.MeAsync(pending, ct)).Map(a => a.Id);

    public Task<Result<ConsentGeneration>> ConfirmAsync(PendingConsent pending, CancellationToken ct) => consents.ConfirmAsync(pending, ct);

    public Task<Result<ConsentGeneration>> ConfirmContinuingAsync(PendingConsent pending, ConsentGeneration replaced, CancellationToken ct) =>
        consents.ConfirmContinuingAsync(pending, replaced, ct);

    public Task RejectAsync(PendingConsent pending, CancellationToken ct) => consents.RejectAsync(pending, ct);
}
```
<!-- end-snippet -->

The callback's operation declares `Effects.Write | Effects.External`, and its handler checks who consented, keeps it, and
confirms last:

<!-- snippet: agent-consent-handler -->
```csharp
// The start: the agent's connection, made the first time (held to the agent, as the database holds the owner's call to it,
// which sees no other agent's) and flushed so its grant is saved, and the consent begun for it.
internal sealed class ConnectAgentDriveHandler(IAgentDriveConnections connections, IFlush flush, IAgentDrive drive)
    : IOperationHandler<ConnectAgentDrive, OAuthConsentRequest>
{
    public async Task<Result<OAuthConsentRequest>> HandleAsync(ConnectAgentDrive operation, OperationContext context, CancellationToken ct)
    {
        if (await connections.FindAsync(operation.Connection, ct) is not { } connection)
        {
            connections.Add(connection = AgentDriveConnection.Start(operation.Connection, operation.Tenant, context.Scope.Holder!));
            await flush.FlushAsync(ct);
        }
        return await drive.BeginConsentAsync(connection.Grant, ct);
    }
}

// The callback: nothing is sent under the new consent until the account it reached is checked and kept, and the consent
// confirmed in this write; otherwise it's rejected, and the agent's Drive goes on as it was.
internal sealed class ConsentAgentDriveHandler(IAgentDriveConnections connections, IAgentDrive drive) : IOperationHandler<ConsentAgentDrive, Unit>
{
    public async Task<Result<Unit>> HandleAsync(ConsentAgentDrive operation, OperationContext context, CancellationToken ct)
    {
        var finished = await drive.FinishConsentAsync(operation.Callback, ct);
        if (!finished.IsSuccess)
        {
            return finished.Error;
        }
        var pending = finished.Value;
        var account = await drive.AccountAsync(pending, ct);
        var connection = await connections.GetAsync(pending.Connection, ct);
        if (!account.IsSuccess || !connection.Reaches(account.Value))
        {
            await drive.RejectAsync(pending, ct);
            return account.IsSuccess
                ? Error.Conflict("agents.drive_other_account", "That consent reached another Acme account than the agent's Drive had: connect it to the same one.")
                : account.Error;
        }
        // The account its last consent reached, read again: this one continues that one, so what's read of the Drive under it
        // goes on from where it was; one standing no longer (disconnected since) is confirmed afresh.
        var replaced = connection.Account == account.Value && connection.Consent is { } kept ? ConsentGeneration.Parse(kept) : (ConsentGeneration?)null;
        connection.Reached(account.Value, pending.Generation);
        var confirmed = replaced is { } continues ? await drive.ConfirmContinuingAsync(pending, continues, ct) : await drive.ConfirmAsync(pending, ct);
        if (confirmed.Error?.Code == LeveeErrors.ProviderConsentDiscontinued)
        {
            confirmed = await drive.ConfirmAsync(pending, ct);
        }
        return confirmed.IsSuccess ? Unit.Value : confirmed.Error;
    }
}
```
<!-- end-snippet -->

While it waits, the consent before goes on being sent and refreshed. Confirmed, it's the one sent from then on, and every
send and refresh under the one before is fenced: none of theirs is sent after it commits. Rejected, or its confirming
transaction rolled back, the one before still stands. A newer consent supersedes one still waiting
(`provider.consent_superseded` to a late confirm, and a late reject touches nothing), as does a disconnect or the row
retired, which end both; and one no one decided on is forgotten once its attempt's lifetime (`AttemptLifetime`) has
passed, by the store's clock, swept by Levee's jobs and by `LeveeSchema.SweepExpiredKeys` alike. A confirm answers
`provider.consent_superseded` too where its row was given another holder since. The pending consent is good in the
operation that finished it alone: each read is sent once, as one handoff to the wire (sent again only before the wire,
never after a 401, which answers `provider.credential_refused`), and nothing after a decision; a second send of the same
read, a second decision, a send to an action not marked, and a send of the same grant after a confirm in the same
operation (whose transaction holds the grant) are refused as they run. The token's own identity claims (an OpenID
Connect identity token's) aren't read: [an open decision](decisions/a-pending-consents-identity-token-claims.md). It
names the row it's for (`Connection`, the row's key) and the
scopes the vendor said it granted (`Scopes`).

What a consent reached is kept with its generation (`ConsentGeneration`): which consent of the grant it is, a count of the
grant's own that grows with each consent and each disconnect, of that very grant (its provider, its row, and the grant as
`OAuthGrant.New()` made it, so one made again on the row counts apart). `ConfirmAsync` answers it, the pending consent
names it (`Generation`), and `AuthorizationCode<T>.GenerationAsync(grant)` reads the one that stands, opening nothing. The
app keeps its text (`ToString()`, read back by `ConsentGeneration.Parse`); a send made with
`ProviderCredential.Granted(grant, generation)` goes only under that very consent, `provider.consent_superseded` and
nothing sent once another stands.

A consent that reaches the same account as the one it replaces (a person reconnecting after the vendor stopped honouring
the refresh, the same mailbox read again) is confirmed with `ConfirmContinuingAsync(pending, replaced)`, as the handler
above does: `replaced` is the generation the app kept with this connection's account, and the call is the app's assertion,
made after its read of who consented, that the new consent reached that same account. Levee can't check an account: it
holds the declaration to the grant (a generation of another provider, row or grant is a bug, thrown with its fix; two
tables' rows sharing a key and a grant value it can't tell apart) and to the consent standing, the one that stood as the
callback took its turn (FinishPendingAsync), since a newer turn, a disconnect or the row retired supersedes the pending
one. Confirmed so, it does all `ConfirmAsync` does, and in the same transaction a [poll cursor](inbound.md#a-cursor-bound-to-its-consent)
bound to the consent it replaces carries over to it, so the feed resumes where it was rather than reading the account again
from nothing. Where `replaced` isn't the consent standing (the connection disconnected or its grant retired before this
consent began, never consented to, or another consent standing) it answers `provider.consent_discontinued`, nothing changed
and the pending consent still waiting: the same handler confirms it with `ConfirmAsync`, its cursors starting afresh, or
rejects it. A confirm otherwise refused answers as `ConfirmAsync`'s.

## A person's consent for a holder

A holder with no browser (an agent) can't consent at a vendor. A person can, for it: an operation declaring
`Holders = Holders.Consent` names the holder in its input (`IHeldOperation.HolderKey`, the finish's from its callback,
`Callback.Holder`) and runs in its partition's scope, its caller signed in, holding none, and naming the sign-in it came
from (`ISessionPrincipal`); a caller holding a holder, that one among them, is refused `scope.holder` before anything of
the consent runs, and one naming no sign-in too. The database then shows the call that holder's rows, so it may make the
holder's connection, flush it and begin its consent in the same operation, and finish it at the callback:

<!-- snippet: agent-consent-root -->
```csharp
// An agent's Acme Drive, held to the agent: the row, and its grant's tokens, are the agent's, never a sibling agent's. The
// agent has no browser, so an owner of the tenant consents for it; which account their consent reached is kept with that
// consent's generation, so a later one that reaches another account is told apart.
public sealed class AgentDriveConnection : IAggregateRoot
{
    private AgentDriveConnection(Guid id, string tenant, string agent)
    {
        Id = id;
        Tenant = tenant;
        Agent = agent;
        Grant = OAuthGrant.New();
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public string Agent { get; private set; }

    public OAuthGrant Grant { get; private set; }

    public string? Account { get; private set; }

    public string? Consent { get; private set; }

    public uint Version { get; private set; }

    public static AgentDriveConnection Start(Guid id, string tenant, string agent) => new(id, tenant, agent);

    /// <summary>Whether a consent that reached <paramref name="account"/> may stand: the account the agent's Drive reached before, or a first.</summary>
    public bool Reaches(string account) => Account is null || Account == account;

    public void Reached(string account, ConsentGeneration consent)
    {
        Account = account;
        Consent = consent.ToString();
    }
}
```
<!-- end-snippet -->

<!-- snippet: agent-consent-contract -->
```csharp
// An owner connects one of the tenant's agents to Acme Drive by their own consent, for the agent, which has no browser: both
// steps consent for the agent the input names (Holders = Holders.Consent), under one access word, and the owner's call holds
// no agent of its own.
[Operation("agents.drive_connect", "owner", Summary = "Starts connecting an agent's Acme Drive by the owner's own consent: where their browser goes.",
    Effects = Effects.Write, Idempotency = Idempotency.None, Holders = Holders.Consent)]
public sealed record ConnectAgentDrive(string Tenant, Guid Agent, Guid Connection) : IOperation<OAuthConsentRequest>, IScopedOperation, IHeldOperation
{
    string IScopedOperation.ScopeKey => Tenant;

    string? IHeldOperation.HolderKey => $"agent:{Agent}";
}

// The callback's: the scope and the agent it was begun for, as the mapping checked them.
[Operation("agents.drive_consent", "owner", Summary = "Finishes connecting an agent's Acme Drive, once the account it reached is the one it had.",
    Effects = Effects.Write | Effects.External, Idempotency = Idempotency.Idempotent, Holders = Holders.Consent,
    Errors = ["agents.drive_other_account"])]
public sealed record ConsentAgentDrive(OAuthConsentCallback Callback) : IOperation<Unit>, IScopedOperation, IHeldOperation
{
    string IScopedOperation.ScopeKey => Callback.Scope;

    string? IHeldOperation.HolderKey => Callback.Holder;
}
```
<!-- end-snippet -->

<!-- snippet: agent-consent-web -->
```csharp
// An owner connects one of the tenant's agents: the same one call, its begin and its finish both consenting for the agent
// (LEVEE254), the form's page at the agent's connection and Acme's way back its own path.
public static IEndpointRouteBuilder MapAgentDriveConsent(this IEndpointRouteBuilder app)
{
    app.MapLeveeConsent<DriveConsentForm>("/{tenant}/agents/{agent:guid}/drive/{connection:guid}",
        (string tenant, Guid agent, Guid connection) => new ConnectAgentDrive(tenant, agent, connection),
        "/connections/agent-drive/callback", callback => new ConsentAgentDrive(callback));
    return app;
}
```
<!-- end-snippet -->

It acts for the holder, never as it. Its begin, finish and disconnect reach a grant held by exactly that holder, never one
another holds nor an unheld one; its finish is pending, always (`FinishAsync` and `ConsentAsync` are refused), its reads
of who consented the only sends it makes; and it opens no credential, sends nothing to any vendor, issues no key,
enqueues no job, starts no process, opens and reads no subscription, sends no operation on, and keeps no read for the
holder ([run-time checks](reference/run-time-checks.md#security)). No job, process or other operation sends it. Its attempt
is bound to the person (their subject), the sign-in they began it in, the access word it was begun under and the holder:
a callback another person sends, the same person from another sign-in, or a call holding the holder, finds none
(`provider.consent_unknown`), spends nothing, and leaves it for the one who began it. Its tokens are sealed under the
holder, as the holder's own consent's are: confirmed, they're sent by a call holding that holder, and opened by no other's.
Its begin and finish both consent for the holder, under one access word, and the mapping that pairs them is refused
otherwise ([LEVEE254](rules.md#levee254-a-persons-consent-for-a-holder-is-begun-and-finished-under-one-access-word)); each
is authorized as it's sent, so a person whose access was taken between the begin and the callback is refused at the
finish, nothing spent. One provider's callback sends one finish, so a vendor that members connect themselves and that a
person connects agents to is two providers, each with its own redirect URI.

A sign-in a principal names is the app's mapper's to make from the authenticated session: Levee's generated sign-in fills a
record's `string SessionId` from the token's `sid`, and the record declares `: ISessionPrincipal`; an app on another
identity provider maps its session's id the same way. A Host of 0.20 finishes no consent for a holder: roll every Host to
0.21 before mapping one.

## One consent, several hosts

A vendor whose one consent reaches several hosts (Google's mail, contacts and documents, each at its own `googleapis.com`
host) is a provider for each host, and one of them owns the grant: it's registered with `AddLeveeAuthorizationCode`, and
the others with `AddLeveeGrantOf<TOwner>()`, sending the connection's grant as the owner's actions do:

<!-- snippet: consent-hosts -->
```csharp
// Acme's documents are at another host, under the member's one consent to Acme: a provider of its own, its own origin, sending
// the Drive's grant. The Drive's provider owns it: it's consented to, refreshed and disconnected there.
[Settings("AcmeDocs")]
internal sealed partial record AcmeDocsSettings(Uri Url);

[Provider("acme_docs", Naming = JsonKnownNamingPolicy.SnakeCaseLower, Dev = DevUses.Real, Because = "A user's documents are reached under their own consent to Acme Drive")]
internal sealed class AcmeDocsApi(ProviderClient<AcmeDocsApi> docs)
{
    [ProviderAction("documents.list", Acts.Reads)]
    public Task<Result<AcmeFiles>> DocumentsAsync(OAuthGrant grant, CancellationToken ct) =>
        docs.SendAsync<AcmeFiles>(ProviderRequest.Get("documents").WithCredential(ProviderCredential.Granted(grant)), ct);
}

internal static class AcmeDocsSetup
{
    [AdapterSetup]
    internal static void AddAcmeDocs(IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeProvider<AcmeDocsApi, AcmeDocsSettings>(settings => settings.Url).AddLeveeGrantOf<AcmeDriveApi>();
}
```
<!-- end-snippet -->

The grant is the owner's: kept once, under the owner's provider name, refreshed one exchange at a time at the owner's
token endpoint, so a refresh one host made is the token the other sends next. It's begun, finished and disconnected
through `AuthorizationCode<TOwner>` alone, and a disconnect or a newer consent holds for every host. What each send is
stays its own provider's: it goes only to the origin that provider was registered with as the Host started (a sharer
whose client is configured onto a sibling's origin, or any other, sends nothing), within its own timeouts, logged,
traced, billed and told to `ICredentialOpenings` as its own provider and action; a 401 refreshes the grant and sends once
more, as a retry of its own send. A redirect is an answer, never followed.

The owner's provider name is the grant's identity: renaming it, or making another provider the owner, orphans every
consent kept under it, and each member consents again.

**Held:** a sharer registered with a credential of its own (`AddLeveeKey`, client credentials,
`AddLeveeAuthorizationCode`) is refused as it's registered; one naming an owner that isn't registered with grants, or
that shares another's, or one whose address isn't https, is refused as the Host starts; a sharer's send goes to its own
startup origin alone ([the decision](decisions/one-consent-sent-to-a-vendors-several-hosts.md)). **You decide:** which
host's provider owns the consent, and which hosts share it.

## A tenant's endpoint

The mirror of [inbound from a connection](inbound.md#from-a-connection): the platform sends to a URL the tenant gives (its
webhook, its own service serving the app's contract). The endpoint is a `TenantEndpoint` on the connection, never a
string a handler passes, so a send goes only where the connection the operation loaded points. Its origin is kept in the
clear; its path and query are sealed on its row as a credential is, since a catch-hook's URL is itself one and no app can
tell which are. Every sealed credential on the same row is held to the endpoint's origin: changed, by the app or by hand
in the database, they no longer open, so whoever can edit the endpoint can't send its secret to their own host. A vendor's
key belongs on a connection of its own.

<!-- snippet: endpoint-root -->
```csharp
// Where a tenant has the platform send its events: the endpoint, its path and query sealed on this row, and the secret each send
// is signed by, held to the endpoint's origin. Pointed elsewhere, the old secret no longer opens: the tenant is issued a new one.
public sealed class TenantWebhook : IAggregateRoot
{
    private TenantWebhook(Guid id, string tenant, TenantEndpoint endpoint)
    {
        Id = id;
        Tenant = tenant;
        Endpoint = endpoint;
    }

    public Guid Id { get; private set; }

    public string Tenant { get; private set; }

    public TenantEndpoint Endpoint { get; private set; }

    public Sealed<WebhookSecret>? SecretA { get; private set; }

    public Sealed<WebhookSecret>? SecretB { get; private set; }

    public bool NewestSecretIsB { get; private set; }

    public uint Version { get; private set; }

    public static TenantWebhook Point(Guid id, string tenant, TenantEndpoint endpoint, WebhookSecret secret)
    {
        var webhook = new TenantWebhook(id, tenant, endpoint);
        webhook.Rotate(secret);
        return webhook;
    }

    // Pointed elsewhere with a secret of its own: one held to the old origin wouldn't open there.
    public void Repoint(TenantEndpoint endpoint, WebhookSecret secret)
    {
        Endpoint = endpoint;
        (SecretA, SecretB, NewestSecretIsB) = (Sealed.Of(secret), null, false);
    }

    // Both slots sign while the tenant moves to the newer: a rotation writes the one that isn't the newest.
    public void Rotate(WebhookSecret next)
    {
        NewestSecretIsB = SecretA is not null && !NewestSecretIsB;
        if (NewestSecretIsB)
        {
            SecretB = Sealed.Of(next);
        }
        else
        {
            SecretA = Sealed.Of(next);
        }
    }
}
```
<!-- end-snippet -->

The URL is taken in `[property: Secret]`, and judged by its syntax alone as `TenantEndpoint.Of(url)` makes it: https, no
user info or fragment, no IP literal in a range below, `provider.endpoint_refused` otherwise. No lookup: what the host
resolves to is judged as each connection is made.

<!-- snippet: endpoint-intake-contract -->
```csharp
// The tenant's endpoint, taken in once: a catch-hook's URL is itself a credential, so it's written, never answered back, kept out
// of the audit, and its path and query sealed where it's kept.
[Operation("webhooks.point", "member", Summary = "Points the tenant's webhook at its endpoint, signed by the secret it was issued.",
    Effects = Effects.Write, Idempotency = Idempotency.Idempotent, Errors = [LeveeErrors.ProviderEndpointRefused])]
public sealed record PointWebhook(Guid Webhook, string Tenant, [property: Secret] string Url, [property: Secret] string Secret)
    : IOperation<Unit>, IScopedOperation
{
    string IScopedOperation.ScopeKey => Tenant;
}
```
<!-- end-snippet -->

The client is registered for tenants' endpoints, with no address of its own, and its action signs as Standard Webhooks
do: `webhook-id`, `webhook-timestamp` and `webhook-signature`, the outbound twin of
`InboundSignatures.StandardWebhooks`, computed at the last handler before the wire for each attempt, so the secret opens
in no code of the app's. Every live slot of a rotation signs. A write is `Acts.ByKey` and its `webhook-id` is its key,
made where the app decided to send, the same across retries and reruns; a read's is minted for the call. Deduplicating on
it is the tenant's, which the app's published contract says.

<!-- snippet: endpoint-client -->
```csharp
// Tenants' endpoints, sent the app's events: no address of its own, each send to the endpoint it's handed, signed by the secrets
// held to it, its webhook-id the send id the tenant deduplicates on.
[Provider("tenant_webhooks", Dev = DevUses.Drop)]
internal sealed class TenantWebhooksApi(ProviderClient<TenantWebhooksApi> webhooks)
{
    [ProviderAction("events.send", Acts.ByKey, KeyHeader = "webhook-id")]
    public Task<Result<Unit>> SendAsync(TenantEndpoint endpoint, WebhookEvent body, [SendId] string sendId, ProviderCredential signature, CancellationToken ct) =>
        webhooks.SendAsync<Unit>(ProviderRequest.Post(endpoint, body).WithIdempotencyKey(sendId).WithCredential(signature), ct);
}

internal sealed class WebhookDeliveries(TenantWebhooksApi webhooks) : IWebhookDeliveries
{
    public Task<Result<Unit>> SendAsync(TenantEndpoint endpoint, IReadOnlyList<Sealed<WebhookSecret>?> secrets, string sendId, string kind, CancellationToken ct) =>
        webhooks.SendAsync(endpoint, new WebhookEvent(kind), sendId, ProviderCredential.Signed(secrets, s => s.Secret), ct);
}

internal static class TenantWebhooksSetup
{
    [AdapterSetup]
    internal static void AddTenantWebhooks(IServiceCollection services, IConfiguration configuration) =>
        services.AddLeveeEndpointProvider<TenantWebhooksApi>();
}
```
<!-- end-snippet -->

<!-- snippet: endpoint-send -->
```csharp
// The webhook loaded in the operation that sends: its endpoint and secrets go down the port as they are, so the send goes only
// where this row points.
internal sealed class SendWebhookHandler(ITenantWebhooks webhooks, IWebhookDeliveries deliveries) : IOperationHandler<SendWebhook, Unit>
{
    public async Task<Result<Unit>> HandleAsync(SendWebhook operation, OperationContext context, CancellationToken ct) =>
        await webhooks.FindAsync(operation.Webhook, ct) is { } webhook
            ? await deliveries.SendAsync(webhook.Endpoint, [webhook.SecretA, webhook.SecretB], operation.SendId, operation.Kind, ct)
            : Error.NotFound("webhooks.unknown", "The tenant has no such webhook.");
}
```
<!-- end-snippet -->

As each connection is made, every address the host resolves to is judged, so a name that rebinds after it was saved is
refused then: loopback, private, link-local, CGNAT (`100.64/10`), `240/4`, multicast, unspecified, the cloud's metadata
(`169.254.169.254`, `fd00:ec2::254`), unique-local (`fc00::/7`), and IPv6 forms of IPv4 (mapped, translated, `64:ff9b::/96`,
`2002::/16`, Teredo). One refused refuses the send, `provider.destination_refused`, never retried. Nothing of the
platform's goes with it: no redirect followed, no proxy, cookie, client certificate, handler of the app's or default header
of its client, and a credential's headers and the endpoint's path go on only at the wire. Records, logs and spans name the
origin and the connection, never the path, and so does each attempt's product event, metered as any provider's is
([Product events](events.md#a-vendors-sends)). An action the platform pays for is declared `Billed = true` as any
vendor's is, and its record names the origin it went to, `BilledSend.Origin`, never the path ([A send the vendor bills
for](providers.md#a-send-the-vendor-bills-for)). `localhost: true` lets an endpoint resolve to loopback, in Development
alone: the Host doesn't start with it anywhere else, Testing included. A test answers the host itself:

<!-- snippet: endpoint-test -->
```csharp
[Fact]
public async Task An_event_reaches_the_webhooks_endpoint_signed_by_its_secret()
{
    var ada = NewMember();
    var webhook = Guid.CreateVersion7();
    pipeline.Endpoints.Resolves("hooks.example.com", "93.184.216.34");
    pipeline.Webhooks.Answers(HttpStatusCode.NoContent);
    var sendId = $"evt-{Guid.CreateVersion7():N}";

    var pointed = await Dispatcher.SendAsync(new PointWebhook(webhook, ada.Tenant, "https://hooks.example.com/in/c-91?token=t-91", Secret), ada, Ct);
    var sent = await Dispatcher.SendAsync(new SendWebhook(webhook, ada.Tenant, sendId, "invoice.paid"), ada, Ct);

    Assert.True(pointed.IsSuccess, pointed.Error?.Message);
    Assert.True(sent.IsSuccess, sent.Error?.Message);
    var delivered = Assert.Single(pipeline.Webhooks.Sent, s => s.SendId == sendId);
    Assert.Equal(("{endpoint}", delivered.Key), (delivered.Path, delivered.Header("webhook-id")));
    Assert.True(delivered.SignedWith(Secret));
}
```
<!-- end-snippet -->

`services.AddLeveeEndpointResolver().Resolves(host, address)` beside the faked wire: each send's host is resolved and
judged as production's connection would, so `Resolves(host, "10.0.0.7")` is refused there too.

**Held:** the URL judged by its syntax as `TenantEndpoint.Of` makes it, and every address its host resolves to as each
connection is made (`provider.destination_refused`); a credential on the row held to the endpoint's origin; two
endpoints on one entity, a token on its client, or loopback outside Development refused at start; one sent from no row,
outside the operation that loaded it, or with a credential not held to it, refused as it runs
([run-time checks](reference/run-time-checks.md#vendor-calls)). **You decide:** which capabilities a tenant may point
elsewhere, the action and envelope it's sent as, and what's done with an endpoint that keeps failing.

## Where it's opened

A sealed credential opens only as it's sent: before the billed send's record, any exchange or the wire, and only

- **from a row:** loaded with its entity (tracked or not). A column read alone (`Select(c => c.Account)`) is no row's, and
  is refused, so is one set on another entity: ciphertext doesn't move;
- **in the operation that loaded it:** one kept past its operation, carried into another or sent from a check is refused;
- **once it's committed:** one sealed by this unit of work, however it's had again (a query after a flush), is refused
  in that unit; the first send is a job the operation enqueues;
- **to its provider's origin:** the https base address the provider was registered with; a later configuration of its
  named client that moves it is refused.

A stand-in for the vendor on a developer's machine is https too, so a credential sent to it takes the path production's
does: its certificate issued by a development CA that the provider's own `SocketsHttpHandler` trusts, named in
`appsettings.Development.json` alone, and the provider registered at the stand-in's https address there. A faked wire
(`AddLeveeVendorWire`) replaces the transport, so a test needs no stand-in. An authorization-code provider's token
endpoint is the exception: Levee reaches it on a transport of its own, never the provider's handler, so the development
CA that handler trusts doesn't reach it, and a stand-in for that endpoint needs a certificate the machine trusts
(`dotnet dev-certs https --trust`, or a CA added to the system's store).

<!-- snippet: connection-stand-in -->
```csharp
// Acme's API, sent each tenant's sealed account. On a developer's machine it may be a stand-in: https all the same, its
// certificate issued by a development CA this client alone trusts, named in appsettings.Development.json and nowhere else.
// Without it, the system's roots are trusted as ever.
internal static class AcmeLookupsSetup
{
    [AdapterSetup]
    internal static void AddAcmeLookups(IServiceCollection services, IConfiguration configuration)
    {
        var standIn = configuration["AcmeLookups:DevelopmentCa"];
        services.AddLeveeProvider<AcmeLookupsApi>(http => http.BaseAddress = new Uri(configuration["AcmeLookups:Url"] ?? "https://api.acme.example/"))
            .ConfigurePrimaryHttpMessageHandler((primary, _) =>
            {
                if (standIn is { Length: > 0 } && primary is SocketsHttpHandler sockets)
                {
                    // A development CA publishes no revocation list to check.
                    sockets.SslOptions.CertificateChainPolicy = new X509ChainPolicy
                    {
                        TrustMode = X509ChainTrustMode.CustomRootTrust,
                        CustomTrustStore = { X509CertificateLoader.LoadCertificateFromFile(standIn) },
                        RevocationMode = X509RevocationMode.NoCheck,
                    };
                }
            });
    }
}
```
<!-- end-snippet -->

A sealed credential an app's own exchange (`ProviderCredentialExchange`) hands back is opened the same way; one that goes
to what isn't an HTTP send is handed to an adapter marked for it ([Handed to what isn't HTTP](#handed-to-what-isnt-http)).

A webhook key the connection keeps is opened by Levee alone, as a vendor's delivery is accepted, never as it's processed:
in a read-only transaction of its own, under its own row's slot, its bytes handed only to the source's `Verify`
([From a connection](inbound.md#from-a-connection)). Its `Connect` opens nothing by hand
([LEVEE126](rules.md#levee126-a-webhook-key-the-connection-keeps-is-opened-by-levee)).

What reaches the wire is held there as every per-call credential is, and the provider's own `DelegatingHandler`s, which
the app registers on the provider, run with the request as it will be sent: they're trusted with what's on it, as for any
credential. The guarantee is that the adapter's action and the app's other code never hold the plaintext; a vendor's webhook key is
held only by the source's `Verify`, which is trusted with it the same way.

A credential that doesn't open (its key gone from the ring, its ciphertext changed or copied from another row, its
database restored or renamed) answers `provider.credential_unreadable`, `Forbidden` and never retried, nothing recorded,
exchanged or sent, logged as its connection; so does one that opens without a member the send puts on the wire, or with
one the wire can't carry (a control character in a header, a username with a colon in HTTP Basic, a path segment of
dots). The tenant takes it in again; it's never copied. A key the ring can't reach now (its store, or the KMS
protecting it, not answering) answers `provider.credential_unavailable`, `Unavailable` and transient, nothing recorded
or sent, so a job tries it again after its backoff. Both are Levee's own codes, so the operation declares neither, and
the app maps them as it maps any: the first to "reconnect your account", the second to "try again". A connection's own
client is judged the same way, before any token is looked up, so a token held fresh isn't sent for a credential that no
longer opens. `provider.credential_refused` stays the vendor's answer to a credential it doesn't know.

The send's answer is the judgement: there's no way to open a credential to see whether it would, which would be a read
of the plaintext by the app's code ([held](decisions/a-sealed-credential-judged-before-its-send.md)).

**Held:** a credential opened only from a row, in the operation that loaded it, once committed, to its provider's https
origin ([run-time checks](reference/run-time-checks.md#connections)); a primary `HttpClientHandler` refused before
anything is sent, so a stand-in's trust goes in the provider's own `SocketsHttpHandler`; a webhook key opened by hand in
`Connect` fails the build ([LEVEE126](rules.md#levee126-a-webhook-key-the-connection-keeps-is-opened-by-levee)).
**You decide:** the development CA and the stand-in's https address, named in `appsettings.Development.json` alone.

## Who opened it

Every credential Levee opens, or tries to, is told to the app's `ICredentialOpenings`: at a send, with its provider,
action, operation, scope and caller; as a vendor's delivery is accepted, with its source and the connection's own
caller, before its signature is verified; and as it's handed, with the adapter, and the operation or the long step, its
scope and caller. Each says the row and column it's kept in and how it came out (`Opened`,
`Unreadable`, `Unavailable`), never the credential:

<!-- snippet: credential-openings -->
```csharp
// Every open of a tenant's credential, kept where the platform keeps its access log: the connection, what opened it and
// the caller's subject, each named, never the record or the principal whole, which may carry more than its subject.
internal sealed partial class CredentialOpeningsLog(ILogger<CredentialOpeningsLog> log) : ICredentialOpenings
{
    public Task OpenedAsync(CredentialOpening opening, CancellationToken ct)
    {
        Opened(log, opening.Connection, opening.Column, opening.Outcome, opening.Operation?.Name ?? opening.Source, opening.Caller?.Subject);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Connection} {Column}: {Outcome}, for {Use} as {Subject}")]
    private static partial void Opened(ILogger logger, string connection, string column, CredentialOpened outcome, string? use, string? subject);
}

public static class CredentialOpeningsComposition
{
    public static IServiceCollection AddCredentialOpeningsLog(this IServiceCollection services) =>
        services.AddScoped<ICredentialOpenings, CredentialOpeningsLog>();
}
```
<!-- end-snippet -->

It's told after the open is judged, off the send's path: never awaited by the send, with none of the send's context, in a
DI scope of its own, every hook in turn within `LeveeOptions.CredentialOpeningTimeout` together. A hook that throws or
overruns is logged and the send stands, so an access log is never what stops a send, and an opening told as a process
stops may be lost.

## Handed to what isn't HTTP

A credential that goes to what isn't an HTTP send (a CLI the platform runs, with the key in its environment; a socket's
handshake; a grant minted for a machine) is handed to the adapter that uses it, marked `[Adapter(TakesCredentials = true)]`,
through `ICredentialHandover`: trusted with it, as a provider's handlers are with what's on the wire, and nothing else of the
app's is ever handed it ([LEVEE152](rules.md#levee152-a-credential-is-handed-only-to-an-adapter-marked-for-it)). Work that runs
for minutes is a process's long step ([A step that runs for minutes](jobs.md#a-step-that-runs-for-minutes)), whose port takes
the connection's id:

<!-- snippet: handover-port -->
```csharp
// A deploy runs for minutes on Acme's CLI as the tenant's own account: the port takes the connection's id, never its key.
[Port(RunsLong = true)]
public interface IAcmeDeploys
{
    Task<Result<Deployed>> DeployAsync(Guid connection, string commit, CancellationToken ct);
}

public sealed record Deployed(string Release);
```
<!-- end-snippet -->

<!-- snippet: handover-process -->
```csharp
internal sealed record DeployDue(Guid Connection, string Commit);

internal sealed class DeployRelease : IProcess<DeployDue>
{
    public async Task RunAsync(DeployDue due, ProcessContext context, CancellationToken ct)
    {
        // The step hands its port the connection's id; the adapter is handed its key, and answers what it deployed.
        var deployed = await context.LongStepAsync<IAcmeDeploys, Deployed>("deploy",
            (deploys, t) => deploys.DeployAsync(due.Connection, due.Commit, t), ct);
        if (!deployed.IsSuccess)
        {
            throw new InvalidOperationException($"{deployed.Error.Code}: {deployed.Error.Message}");
        }
    }
}
```
<!-- end-snippet -->

The adapter asks for the connection's credential by its key, the members it uses selected, and is handed it in a call of its
own:

<!-- snippet: handover-adapter -->
```csharp
// Marked for what it's handed: the tenant's account, read as the step's caller and opened into this adapter's own call, which
// puts it in the CLI's environment and answers what it deployed, never the key.
[Adapter(TakesCredentials = true)]
internal sealed class AcmeCliDeploys(ICredentialHandover handover) : IAcmeDeploys
{
    public Task<Result<Deployed>> DeployAsync(Guid connection, string commit, CancellationToken ct) =>
        handover.OpenAsync(this, connection, (TenantConnection c) => c.Account, [a => a.Account, a => a.Key],
            (account, t) => RunAsync(account, commit, t), ct);

    private static async Task<Result<Deployed>> RunAsync(HandedCredential<AcmeAccount> account, string commit, CancellationToken ct)
    {
        using var cli = new Process { StartInfo = new ProcessStartInfo("acme", ["deploy", commit]) { RedirectStandardOutput = true } };
        cli.StartInfo.Environment["ACME_ACCOUNT"] = account.Of(a => a.Account);
        cli.StartInfo.Environment["ACME_KEY"] = account.Of(a => a.Key);
        cli.Start();
        try
        {
            var release = await cli.StandardOutput.ReadToEndAsync(ct);
            await cli.WaitForExitAsync(ct);
            return cli.ExitCode == 0 ? new Deployed(release.Trim()) : Error.Unavailable("deploys.failed", $"acme deploy exited {cli.ExitCode}.");
        }
        catch (OperationCanceledException)
        {
            cli.Kill(entireProcessTree: true);
            await cli.WaitForExitAsync(CancellationToken.None);
            throw;
        }
    }
}
```
<!-- end-snippet -->

- **As the step's caller.** It's read as the process runs, in its scope, held as a call the process sends is (its credential's
  limits, its confinement, its membership), in a short transaction of its own that holds the run's attempt and the table's
  isolation, and has ended before the adapter is handed anything. A row the caller doesn't reach, or none, is
  `provider.credential_unreadable`.
- **Only to the step's adapter.** The adapter resolved for the step, handing it to itself (`this`), while the step runs: a
  task it left running, or the step ending or cancelled while the read waits, is handed nothing, and a rescued run's superseded
  attempt is refused. What the adapter does outside may run twice, as a long step's may.
- **Judged before it's handed.** Each selected member there and more than whitespace, or `provider.credential_unreadable`;
  a key the ring can't reach, `provider.credential_unavailable`; told once, as the adapter's, before any of its code runs.
  One held to a tenant's endpoint is never handed: only a provider's send to that endpoint holds it there.
- **Kept nowhere.** What's handed (`HandedCredential<T>`, and each member `Of` reads) lives only while the call runs: never
  returned, kept, handed to a delegate the adapter didn't make, or put in an error
  ([LEVEE153](rules.md#levee153-whats-handed-stays-in-the-call-its-handed-to)); a long step's result that carries a handed
  secret is refused before it's recorded.

An HTTP handshake inside the call (a socket's URL fetched first) goes through the provider as any send does, with the plain
form, `ProviderCredential.Bearer(credential.Connection, credential.Of(c => c.<YourToken>))`, which names the connection.

Work of seconds an `External` operation's handler does itself, with the credential it loaded, handed down the port as it is,
judged as a send's is (in the operation that loaded it, never one that sealed it); its transaction stays open while the
adapter runs:

<!-- snippet: handover-handler-port -->
```csharp
// An export Acme's CLI makes in seconds, within an External operation: the port takes the credential the operation loaded.
[Port]
public interface IAcmeExports
{
    Task<Result<string>> ExportAsync(Sealed<AcmeAccount> account, string ledger, CancellationToken ct);
}
```
<!-- end-snippet -->

<!-- snippet: handover-handler-adapter -->
```csharp
// In the External operation that loaded the connection, its transaction open while the CLI runs: work for seconds, not minutes.
[Adapter(TakesCredentials = true)]
internal sealed class AcmeCliExports(ICredentialHandover handover) : IAcmeExports
{
    public Task<Result<string>> ExportAsync(Sealed<AcmeAccount> account, string ledger, CancellationToken ct) =>
        handover.OpenAsync<AcmeAccount, string>(this, account, [a => a.Key], async (key, t) =>
        {
            using var cli = new Process { StartInfo = new ProcessStartInfo("acme", ["export", ledger]) { RedirectStandardOutput = true } };
            cli.StartInfo.Environment["ACME_KEY"] = key.Of(a => a.Key);
            cli.Start();
            var exported = await cli.StandardOutput.ReadToEndAsync(t);
            await cli.WaitForExitAsync(t);
            return cli.ExitCode == 0 ? exported.Trim() : Error.Unavailable("exports.failed", $"acme export exited {cli.ExitCode}.");
        }, ct);
}
```
<!-- end-snippet -->

**Held:** `ICredentialHandover` taken only by an adapter marked `[Adapter(TakesCredentials = true)]`, handing to itself
([LEVEE152](rules.md#levee152-a-credential-is-handed-only-to-an-adapter-marked-for-it)); what's handed never kept,
returned or put in an error ([LEVEE153](rules.md#levee153-whats-handed-stays-in-the-call-its-handed-to)); an adapter not
the step's own, one asked outside a running step or an `External` operation, or a long step's result carrying what was
handed refused as it runs ([run-time checks](reference/run-time-checks.md#connections),
[a long step's](reference/run-time-checks.md#long-step-handed)). **You decide:** the members the
adapter selects, what it does with them in its call, and whether the work is a long step's (minutes) or an `External`
operation's (seconds).

## The key ring

A credential is sealed under the app's [Data Protection](https://learn.microsoft.com/aspnet/core/security/data-protection/configuration/overview)
key ring, the one Oxbow's `AddArgsEncryption` seals jobs with: every node that saves or sends a connection shares it,
under one application name, persisted, its keys protected at rest however the app chooses (a KMS key, Key Vault, a
certificate). Levee reads no vault itself. A Host whose model keeps a sealed credential doesn't start without a ring that
seals and opens.

Each sealed value is bound to its database, the schema its table resolves to there (the table itself, whatever the search
path), its table, its column and its row's key, each apart. So copied anywhere else,
it doesn't open; a database renamed or restored under another name, or a table or column renamed, needs its credentials
taken in again. Two stores that may hold the same rows (a copy, a template cloned per tenant) each use a ring or an
application name of their own. A row's tenant isn't in what it's bound to: a connection moved to another tenant would keep
its key, which is why the example's never is.

## Coming from a plaintext column

The app's own migration: a sealed column beside the old one, a backfill that loads each connection and sets its credential
from the old column's value through the aggregate's method (each an operation, so each is sealed by the unit of work and
audited), then the old column dropped. No schema of Levee's changes.

## The platform's own connection

A vendor account the platform holds, not a tenant (a lookup every tenant asks alike), is a connection too: its aggregate's
table `migrationBuilder.ShareAcrossScopes("<your_table>")`, which every scope reads and only a platform operation writes.
Its credential is the one a [read kept for every tenant](caching.md#kept-for-every-tenant) may be sent with: as the
read's transaction begins, and that of anything it sends, Levee proves the table's policies are `ShareAcrossScopes`'s,
and marks each credential loaded from it, in the column its entity maps there, the platform's. Any other connection's
credential under such a read is refused before it opens. The proof costs the fill's transaction, and each it sends, a share
lock and a catalog query per such table; a migration that moves the table off `ShareAcrossScopes` waits for the
transactions that proved it, and the next one sees it. A read the fill sends that queues behind that migration is
answered `store.contention`, transient, once its bound passes; the fill returning it ends its transaction, so the
migration commits and the read tried again reads past it ([Per operation](postgres.md#per-operation)). Sent again
inside the same fill, it queues behind the migration again.

## What holds it

- **The build:** a credential record is a sealed partial record of text with a secret, printed without it, and a
  `Sealed<T>`'s `T` is one, printed by Levee where it's declared ([LEVEE125](rules.md#levee125-a-sealed-credential-is-a-record-of-secrets));
  a read answers no `[Secret]` ([LEVEE116](rules.md#levee116-a-read-answers-no-secret)).
- **At start:** a sealed credential or a grant in a complex value, on an entity of no table of its own, or keyed by anything
  but one UUID the app assigns; two grants on one entity; no key ring, or one that doesn't seal and open; a provider with
  both its own client and each connection's, or with users' grants and a client; grants with no durable store
  ([startup checks](reference/startup-checks.md#connections)).
- **A user's consent:** a refresh token or code exchanged by hand ([LEVEE150](rules.md#levee150-a-users-refresh-token-is-exchanged-by-levee),
  [LEVEE151](rules.md#levee151-a-users-authorization-code-is-exchanged-by-levee)); as it runs, a grant sent or consented to
  outside the operation that loaded it, in the one that made it, without one where the provider takes grants, a consent
  outside an External operation, a grant replaced or removed without its disconnect, a token endpoint's transport that
  isn't Levee's; a pending consent sent to any action but its reads of who consented, to one of them twice, outside the
  operation that finished it, or decided twice ([run-time checks](reference/run-time-checks.md#vendor-calls)).
- **A person's consent for a holder:** a begin and finish that don't both consent for it under one access word
  ([LEVEE254](rules.md#levee254-a-persons-consent-for-a-holder-is-begun-and-finished-under-one-access-word)), one that names
  no holder or partition ([LEVEE215](rules.md#levee215-a-holder-named-by-the-input-is-the-platforms-own-operations)); as it
  runs, a caller holding a holder or naming no sign-in, a grant held by another holder or none, a finish that isn't pending,
  and anything of the holder's used ([run-time checks](reference/run-time-checks.md#security)).
- **As it runs:** a credential not yet sealed reaching the database, set from another row or from no row, sent before it's
  saved, outside the operation that loaded it or in the one that sealed it, to an address that isn't https, or without a
  key ring; a selection that isn't one of the record's members; a connection's client sent
  to a provider without a token endpoint for one, or sealed as another record ([run-time checks](reference/run-time-checks.md#connections)).
- **A handover:** taken only by a marked adapter, handed to itself, kept nowhere
  ([LEVEE152](rules.md#levee152-a-credential-is-handed-only-to-an-adapter-marked-for-it),
  [LEVEE153](rules.md#levee153-whats-handed-stays-in-the-call-its-handed-to)); as it runs, an adapter not marked or not the
  step's own, one asked for outside a running step or an `External` operation, a table whose isolation isn't Levee's, a
  credential held to an endpoint, and a long step's result that carries what was handed
  ([run-time checks](reference/run-time-checks.md#connections)).
- **A tenant's endpoint:** two on one entity refused at start; as it runs, one sent before it's saved, from no row, outside
  the operation that loaded it or in the one that set it, to a vendor's registration, with a credential not held to it, or
  through a transport, handler or header of anyone else's; a credential held to an endpoint sent anywhere else; a token on
  its client, and loopback outside Development, refused at start
  ([run-time checks](reference/run-time-checks.md#vendor-calls)).
- **The database:** the column holds ciphertext alone, under the table's row-level security, and the audit keeps
  `[secret]` for it, changed or not.

## Your choice

The aggregate: who owns a connection, whether it's on, what else it holds (the vendor's settings for the tenant, a product
it's linked to), and which one a call uses, a router over [`IAdapters<TPort>`](decisions/adapter-chosen-per-call.md) where
a tenant's own falls back to the platform's. The platform's own key stays a [setting](shape.md#settings), a send made with
it naming no connection. Where the ring lives and what protects its keys, and how many connections' tokens a process keeps.
What `provider.credential_unreadable`, `provider.credential_unavailable` and `provider.consent_required` say to the tenant; a
user's consent's authorization request (its scopes, `state`, PKCE); and what's kept of each
opening (an `ICredentialOpenings`). For a tenant's endpoint: which capabilities a tenant may point elsewhere, the action and
envelope it's sent as, and what's done with an endpoint that keeps failing.

## Not here

- [A connection table kept by Levee](decisions/a-connection-table-kept-by-levee.md): declined; the connection is the app's
  aggregate, its credential Levee's value.
- [A secret referenced in a vault](decisions/a-secret-referenced-in-a-vault.md): held; the platform's own key is a setting
  its configuration reads from the vault.
- [A sealed credential judged before its send](decisions/a-sealed-credential-judged-before-its-send.md): held; the send
  answers `provider.credential_unreadable` or `provider.credential_unavailable`, which is the judgement.
- [An organization's own connection](decisions/a-scope-at-the-parent-level.md): built on a table its members write
  (`EnableScopeParentWrites`); a table holding a vendor's credential stays the platform's to write unless the app opens it.
