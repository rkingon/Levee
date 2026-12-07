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
public interface IAccountPrices
{
    Task<Result<decimal>> MedianAsync(Zip3 area, Sealed<AcmeAccount> account, CancellationToken ct);

    Task<Result<decimal>> BalanceAsync(string ledgerAccount, Sealed<AcmeLedgerClient> client, CancellationToken ct);
}
```
<!-- end-snippet -->

<!-- snippet: connection-read -->
```csharp
// The connection loaded in the operation that sends: its credential goes down the port as it is, opened by the adapter.
internal sealed class FindAccountPriceHandler(ITenantConnections connections, IAccountPrices prices) : IOperationHandler<FindAccountPrice, decimal>
{
    public async Task<Result<decimal>> HandleAsync(FindAccountPrice operation, OperationContext context, CancellationToken ct) =>
        await connections.FindAsync(operation.Connection, ct) is { Enabled: true } connection
            ? await prices.MedianAsync(new Zip3(operation.Zip3), connection.Account, ct)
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
internal sealed class AcmeAccountPrices(AcmeLookupsApi lookups, AcmeTenantLedgerApi ledger) : IAccountPrices
{
    public async Task<Result<decimal>> MedianAsync(Zip3 area, Sealed<AcmeAccount> account, CancellationToken ct) =>
        (await lookups.LookupAsync(area.Value, ProviderCredential.Headers(account, ("X-Acme-Account", a => a.Account), ("X-Acme-Key", a => a.Key)), ct))
            .Map(price => price.MedianPrice);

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

## A tenant's own OAuth client

A vendor that authenticates each tenant's own client (client credentials, RFC 6749 §4.4) is registered once with the
deployment's token endpoint and which of the credential's members are the client's id and secret; an action sends
`ProviderCredential.ClientCredentials(sealed)`:

<!-- snippet: connection-client-credentials -->
```csharp
// Acme's ledger, through each tenant's own client there: the token endpoint is the deployment's, which members are the
// client's is declared once, and Levee has each connection's token, keeps it for that connection, and has it again.
[Provider("acme_tenant_ledger", Naming = JsonKnownNamingPolicy.SnakeCaseLower)]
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

## Where it's opened

A sealed credential opens only as it's sent: before the billed send's record, any exchange or the wire, and only

- **from a row:** loaded with its entity (tracked or not). A column read alone (`Select(c => c.Account)`) is no row's, and
  is refused, so is one set on another entity: ciphertext doesn't move;
- **in the operation that loaded it:** one kept past its operation, carried into another or sent from a check is refused;
- **once it's committed:** one sealed by this unit of work, however it's had again (a query after a flush), is refused
  in that unit; the first send is a job the operation enqueues;
- **to its provider's origin:** the https base address the provider was registered with; a later configuration of its
  named client that moves it is refused.

A sealed credential an app's own exchange (`ProviderCredentialExchange`) hands back is opened the same way.

A webhook key the connection keeps is opened by Levee alone, as a vendor's delivery is accepted, never as it's processed:
in a read-only transaction of its own, under its own row's slot, its bytes handed only to the source's `Verify`
([From a connection](inbound.md#from-a-connection)). Its `Connect` opens nothing by hand
([LEVEE126](rules.md#levee126-a-webhook-key-the-connection-keeps-is-opened-by-levee)).

What reaches the wire is held there as every per-call credential is, and the provider's own `DelegatingHandler`s, which
the app registers on the provider, run with the request as it will be sent: they're trusted with what's on it, as for any
credential. The guarantee is that the adapter's action and the app's other code never hold the plaintext; a vendor's webhook key is
held only by the source's `Verify`, which is trusted with it the same way.

A credential that doesn't open (its key gone from the ring, its ciphertext changed or copied from another row) answers
`provider.credential_unreadable`, `Forbidden` and never retried, nothing recorded, exchanged or sent, logged as its
connection; so does one that opens without a member the send puts on the wire, or with one the wire can't carry (a
control character in a header, a username with a colon in HTTP Basic, a path segment of dots). The tenant takes it in
again; it's never copied. A key the ring can't reach now (its store, or the KMS protecting it, not answering) answers
`provider.credential_unavailable`, `Unavailable` and transient, nothing recorded or sent, so a job tries it again after
its backoff. Both are Levee's own codes, so the operation declares neither, and the app maps them as it maps any:
the first to "reconnect your account", the second to "try again". A connection's own client is judged the same way,
before any token is looked up, so a token held fresh isn't sent for a credential that no longer opens.
`provider.credential_refused` stays the vendor's answer to a credential it doesn't know.

The send's answer is the judgement: there's no way to open a credential to see whether it would, which would be a read
of the plaintext by the app's code ([held](decisions/a-sealed-credential-judged-before-its-send.md)).

## Who opened it

Every credential Levee opens, or tries to, is told to the app's `ICredentialOpenings`: at a send, with its provider,
action, operation, scope and caller, and as a vendor's delivery is accepted, with its source and the connection's own
caller, before its signature is verified. Each says the row and column it's kept in and how it came out (`Opened`,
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

## What holds it

- **The build:** a credential record is a sealed partial record of text with a secret, printed without it, and a
  `Sealed<T>`'s `T` is one, printed by Levee where it's declared ([LEVEE125](rules.md#levee125-a-sealed-credential-is-a-record-of-secrets));
  a read answers no `[Secret]` ([LEVEE116](rules.md#levee116-a-read-answers-no-secret)).
- **At start:** a sealed credential in a complex value, on an entity of no table of its own, or keyed by anything but one
  UUID the app assigns; no key ring, or one that doesn't seal and open; a provider with both its own client and each
  connection's ([startup checks](reference/startup-checks.md#connections)).
- **As it runs:** a credential not yet sealed reaching the database, set from another row or from no row, sent before it's
  saved, outside the operation that loaded it or in the one that sealed it, to an address that isn't https, or without a
  key ring; a selection that isn't one of the record's members; a connection's client sent
  to a provider without a token endpoint for one, or sealed as another record ([run-time checks](reference/run-time-checks.md#connections)).
- **The database:** the column holds ciphertext alone, under the table's row-level security, and the audit keeps
  `[secret]` for it, changed or not.

## Your choice

The aggregate: who owns a connection, whether it's on, what else it holds (the vendor's settings for the tenant, a product
it's linked to), and which one a call uses, a router over [`IAdapters<TPort>`](decisions/adapter-chosen-per-call.md) where
a tenant's own falls back to the platform's. The platform's own key stays a [setting](shape.md#settings), a send made with
it naming no connection. Where the ring lives and what protects its keys, and how many connections' tokens a process keeps.
What `provider.credential_unreadable` and `provider.credential_unavailable` say to the tenant, and what's kept of each
opening (an `ICredentialOpenings`).

## Not here

- [A connection table kept by Levee](decisions/a-connection-table-kept-by-levee.md): declined; the connection is the app's
  aggregate, its credential Levee's value.
- [A secret referenced in a vault](decisions/a-secret-referenced-in-a-vault.md): held; the platform's own key is a setting
  its configuration reads from the vault.
- [A sealed credential judged before its send](decisions/a-sealed-credential-judged-before-its-send.md): held; the send
  answers `provider.credential_unreadable` or `provider.credential_unavailable`, which is the judgement.
- [OAuth's authorization-code and refresh-token grants](decisions/oauth-authorization-code-and-refresh-token-grants.md):
  held; the adapter's, its token sent per call as a `ProviderCredential`.
- [An organization's own connection](decisions/a-scope-at-the-parent-level.md): held; a parent's rows are the platform's,
  and a member's writes a partition's.
