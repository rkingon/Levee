# The platform's administration

## Levee decides

Every platform's staff end up doing the same few acts: found an organization, grant and revoke its members, invite one,
issue and revoke a tenant's credentials, retry a stuck job, replay a delivery, read who did what. Levee ships them as
operations of its own, the staff's alone, each composed by the module that holds what it reaches, so staff run them at the
Host or through an AI's client they connect (MCP) with the same guards: a read's word apart from a write's, a destructive
call approved by a person, a credential's secret taken by the person and never by the model.

## You write

A reference per module, from the project that declares the app's context, as any module is composed
([A module](modules.md)): `Levee.Organizations` for organizations and their members; `Levee.Invitations`, `Levee.ApiAccess`,
`Levee.Oxbow`, `Levee.Inbound`, `Levee.Webhooks` and `Levee.Events` bring their own operations with them.

```xml
<!-- In the project that declares the app's context: -->
<PackageReference Include="Levee.Organizations" />
<PackageReference Include="Levee.ApiAccess" />
```

Staff take the credentials they ask for on the Host's own page, which Levee.Identity's Host side serves where the app
declares the platform's staff ([A credential staff take](sign-in.md#a-credential-staff-take)), and for a client they connect
([Staff through any MCP client](sign-in.md#staff-through-any-mcp-client)).

Staff are the app's `[SignedIn(Caller.Staff)]` record, as the app's sign-in decision makes them ([Staff](sign-in.md)); the
access policy grants the words to them:

<!-- snippet: admin-policy -->
```csharp
// Levee's own administration, to the staff and the clients they connect: a read's word apart from a write's, and nothing but staff passes its gate.
("levee.directory.read" or "levee.credentials.read" or "levee.jobs.read" or "levee.deliveries.read" or "levee.audit.read" or "levee.events.read", Staff or StaffConnection) => null,
("levee.directory.write" or "levee.credentials.write" or "levee.jobs.write" or "levee.deliveries.write" or "levee.events.write", Staff or StaffConnection) => null,
```
<!-- end-snippet -->

Through a client staff connect ([Staff through any MCP client](sign-in.md#staff-through-any-mcp-client)), the resource
offers staff these words (a read-only resource its reads alone): a connection makes a role only holding every word of it.
So where its connections found organizations it offers every word the top role grants too (`levee.orgs.found` makes the
organization's owner, of the top role), and where they invite, every word of the roles they invite to
(`levee.invitations.invite`: a member's words to invite a member, the top role's to invite an owner). Without them, each is
refused `access.beyond_issuer`:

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

An organization's invitation is emailed through the app's operation declared for parents, apart from a partition's:
`o.Invitations(i => i.Deliver(...).DeliverToParents(...))` ([An invitation by address](security.md#an-invitation-by-address)).
A Host serving `levee.invitations.invite` with `Deliver` alone doesn't start, since an organization's invitation would never
be sent.

Nothing else: the operations are in the catalog, at `/ops`, in `Levee.Client` and over MCP wherever their module is composed,
and nowhere it isn't.

## The operations

Each operation's word is its set's read or write, `levee.<set>.read` or `levee.<set>.write`: a person consenting to a client
selects them one by one, so a client may read and change nothing. Every operation names what it reaches (`Platform = true`).

| Set | Read (`.read`) | Write (`.write`) | Composed by |
|---|---|---|---|
| directory | `levee.orgs.list`, `levee.members.list`, `levee.invitations.list` | `levee.orgs.found`, `levee.members.grant`\*, `levee.members.revoke`\*, `levee.invitations.invite`, `levee.invitations.revoke`\* | Levee.Organizations, Levee.Invitations |
| credentials | `levee.keys.list`, `levee.clients.list` | `levee.keys.issue`, `levee.keys.revoke`\*, `levee.clients.issue`, `levee.clients.change_access`\*, `levee.clients.revoke`\* | Levee.ApiAccess |
| jobs | `levee.jobs.list`, `levee.jobs.inspect` | `levee.jobs.retry`\*, `levee.jobs.cancel`\* | Levee.Admin |
| deliveries | `levee.inbound.list`, `levee.webhooks.list` | `levee.inbound.replay`\*, `levee.webhooks.replay`\* | Levee.Inbound, Levee.Webhooks |
| audit | `levee.audit.query` | — | Levee.Admin |
| events | `levee.events.drains`, `levee.events.rejected` | `levee.events.replay`\* | Levee.Events |

\* Destructive: each call runs only once a person has approved that very call (its operation, its whole input, its caller);
until then it's refused `approval.required`, with the receipt the person approves it by on the Host's page. Sent again
unchanged once approved, it runs; changed in any way, it's another call.

A list answers a page at a time, up to `Take` rows (1 to 100, 50 unless asked): the next page is asked with the `Before` the
last one answered as `Next`. The jobs and audit operations come with `Levee.Admin`, referenced from the project that declares
the app's context; a Host that registers no Levee jobs (`AddLeveeOxbow(...).AddLeveeJobs()`) or no store answers them with
the fix.

## Organizations and their members

`levee.orgs.list` is Levee's own record of the organizations: every one with a member, a project under it, or a pending
invitation, in the order of their keys, a page at a time (`After`, `Limit` up to 100), each with its count of members, some
of its owners, its projects and its pending invitations. An organization invited its first owner and no member yet is
listed; one with only an expired invitation, only a registered client, or only a row in the app's tables isn't. What the app
keeps of an organization, its name or its plan, is the app's to show beside it.

`levee.members.list`, `.grant` and `.revoke` change a member as the organization's own owner would: never leaving it without
an owner (`scope.last_owner`), and a role named only if the app declares it or the organization defined it. A member's roles,
listed and granted, and an invitation's, are one list of kinds: a role the app declares is `{"$type": "declared", "name":
"<role>"}`, one the organization defined `{"$type": "tenant", "id": "<role id>"}` ([Roles a tenant
defines](security.md#roles-a-tenant-defines); `role.unknown` for one it didn't), and `.grant` and `levee.invitations.invite`
name at least one, a grant the member's whole set.

### An organization founded by staff

`levee.orgs.found` makes its owner the organization's first member, as its top role; one with a member already is refused
`scope.taken`. Where the app keeps a row of its own for an organization, its founding hook makes it in the same transaction,
so a founding refused leaves no row, and a row the app refuses founds nothing, answered `orgs.refused` with the app's message:

<!-- snippet: admin-parent-founding -->
```csharp
// The app's own row for an organization staff found through Levee's levee.orgs.found: in the founding's transaction, so a
// founding refused leaves no row, and a row refused founds nothing.
internal sealed class OrganizationFounding(AppDbContext db) : IParentFounding
{
    public async Task<Result<Unit>> FoundAsync(string parent, string owner, OperationContext context, CancellationToken ct)
    {
        await db.Database.ExecuteSqlAsync($"insert into organizations (id, created_by) values ({parent}, {owner})", ct);
        return Unit.Value;
    }
}

public static class OrganizationFoundingRegistration
{
    public static IServiceCollection AddOrganizationFounding(this IServiceCollection services) => services.AddScoped<IParentFounding, OrganizationFounding>();
}
```
<!-- end-snippet -->

**Held:** the founding hook runs in the founding's transaction, and a refusal on either side rolls both back; Levee refuses
an owner role the caller's connection doesn't hold every word of (`access.beyond_issuer`). **You decide:** what the app's
row holds, and whether to keep one at all.

## Credentials: asked by the model, taken by the person

`levee.keys.issue` and `levee.clients.issue` make nothing and answer no secret: they answer a receipt. The staff person who
asked takes the credential on the Host's own page, signed in afresh, within 15 minutes: the page shows what was asked (the
kind, where it's bound, its words, its expiry, the client that asked) and answers the secret there, once, while their staff
grant still holds, and, for one a client of theirs asked for, the consent they gave that client. Only then is the credential made; a receipt never taken makes none, and a revocation's needed only for what was taken.

A key is named by its scope key, whole (mode and all), and a holder there if it's a holder's; a client by its scope key or its
organization. `Request` is the caller's own id for what it asks, the same across its retries: asked again, it answers the
same receipt; reused for anything else, `idempotency.mismatch`.

The words a credential is issued are held as any issuance is: each one an operation declares (`access.unknown`), and the
asking caller's own (`access.beyond_issuer`); and never one of Levee's own administration (`access.reserved`), whoever
asks, in a scope's own write, by the platform, or adopted by the owner. A back office of the app's names a target and takes
the secret itself with `IApiKeys.IssueAsync(CredentialTarget, ...)` and `IRegisteredClients.IssueAsync(CredentialTarget, ...)`
from its own platform write.

Both mark the words they hand out (`[property: HandsOutAccess]`): a connected client whose token lacks one its person could
consent to is answered `403 insufficient_scope` naming it beside what it holds, so it asks for them and calls again, rather
than being refused `access.beyond_issuer` ([A call handing out words its connection lacks](sign-in.md#a-call-handing-out-words-its-connection-lacks)).

`levee.clients.change_access` changes a client's words where it's bound, its secret kept, so its server needs nothing new:
`Add` and `Remove`, never a whole new set. It answers no receipt, since nothing secret is made, and it's destructive: it can
widen a credential whose secret is already out, so a person approves that very call. Only the words added are held to the
caller (`access.unknown`, `access.reserved`, `access.beyond_issuer`); a word removed stops every token the client holds at
once, and one added arrives with its next token. `Add` is marked as the words it hands out, so a connection lacking one is
asked for it as the issuances' are. It's `false` where there's no such client unrevoked, and refused
(`input.invalid`) where it would leave the client no word: revoke it instead
([A client's access changed](sign-in.md#a-clients-access-changed)).

## Jobs

`levee.jobs.list` lists every job, newest first, a page below a job id (up to 100), by state, queue or scope: what it runs,
its queue and state, its attempts, when it was made, scheduled, attempted and finished, where it was authorized, who
enqueued it, whether a cancel was asked, the end Levee recorded, and how its last attempt ended. An error is how the attempt
ended and its exception's type, with Levee's own code and trace: never its message, never the job's arguments.
`levee.jobs.inspect` adds every attempt's.

`levee.jobs.retry` and `.cancel` name the attempt the caller saw (`AttemptedAt`, as listed): another since answers `moved`,
look again. A retry makes the job available now, its attempts and errors kept, one more attempt where it was out of them; it
runs as whoever enqueued it, authorized again as it runs, never as staff. It answers `retried`, `moved`, `running`, `waiting`,
`completed` (a success is never run again), `ended` (Levee decided its end, or decides it: a job declaring a discard, or a
sealed one queued before 0.18.0, once Oxbow ended it), `spent` (a retry would only discard it),
`duplicate` (a newer live job holds its unique key) or `not_found`. A cancel commits with the staff's write: one rolled back
cancels nothing.

## Deliveries

`levee.inbound.list` lists every received delivery, newest first, by source, scope or state: its source and connection, its
state and attempts, how it came, when it was received and settled, what it's bound to, and until when it may be replayed.
Never its payload, the vendor's key or a hook's reason. `levee.inbound.replay` processes one again under the binding it was
accepted with: `replayed`, `unfinished`, `processed`, `expired` (past its source's `ReplayFor`), `unknown_source`,
`not_found`.

`levee.webhooks.list` lists every tenant's outbound deliveries, newest first: the endpoint's origin alone, the event, its
state, attempts and last outcome (`ok` or Levee's code). Never its body or a secret. `levee.webhooks.replay` names the tenant
with the delivery, as the tenant's own replay does: the same webhook id, a whole attempt budget; `held_off` while its
endpoint is off, `retired` once it's unsubscribed, `not_found` for another tenant's.

## Who did what

`levee.audit.query` reads one bucket at a time (a tenant's scope, an organization's level, or the platform's own) over a
window of at most 31 days, newest first: each write's time, scope, holder, subject and its kind, operation, how it came
(HTTP, MCP, a job), the client a delegate acted through, its credential's kind, its trace, the app's version, and the names of
the events it recorded, which are what a drain reads. Never its input, result or event properties: those stay with the
drain's receiver. Reads aren't audited, and observed events aren't history.

`levee.events.drains` shows each drain's place (the record its cursor names, a batch in flight), its rejected count and
replays asked; a cursor past a record means the drain read it, not that its receiver took it. `levee.events.rejected` lists a
drain's rejected events, never why; `levee.events.replay` asks the drain to deliver one again, as `dotnet levee db replay`
does.

## What holds it

- **The staff's alone.** Each operation is a module's own (its handler the module's, registered as its package declares), and
  the dispatcher runs it only for the app's staff record or a staff person's connection, whatever the policy grants
  (`access.staff_only`), unless the app opens one with `o.BeyondStaff<TOperation>()`. An app's own operation or word can't
  take a `levee.` name ([LEVEE261](rules.md#levee261-levees-own-operations-are-named-for-levee)).
- **A person approves what can't be taken back**, each call by its whole input (`approval.required`). A caller no one approves
  for (one that isn't staff, where the app opened the operation beyond staff) is refused with no receipt: nothing is kept.
- **A connection's words are its ceiling.** A staff person's connection runs only the words they consented to, and grants,
  invites or founds no role, and asks for no credential, beyond them (`access.beyond_issuer`).
- **A secret only the person sees.** No credential exists before its receipt is redeemed; the redemption is sent in-process
  by the Host's Credentials page alone, as the staff person who asked, freshly signed in under a live grant: no client, and no
  other caller app code sends it as, staff included, sees, takes or declines a receipt (`levee.credentials.*` are internal,
  never at `/ops` or over MCP), and a key or client is never issued a `levee.` word (`access.reserved`). App code that sends
  one anyway, as a caller the policy lets through, is answered as for no receipt of its own: `levee.credentials.cancel`
  `false`, `.redeem` `credential.receipt_unavailable`, `.pending` none; the receipt is untouched.
- **What the database refuses.** The directory, receipts and named credentials reach the tables through Levee's functions
  alone, refused outside the platform's transaction and a change in a read; the queue's, deliveries' and drains' admin
  functions refuse any transaction but the platform's that Levee's own port marks for its one call. The app's SQL calls none
  of them ([LEVEE004](rules.md#levee004-only-the-dispatcher-saves-and-commits)). A stolen runtime-role login could set that mark
  as it can set the platform's today: what it reaches is in [Who trusts what](security.md).

## Your choice

Which staff are granted which words (the access policy, by the staff record); which operation, if any, is opened beyond
staff (`o.BeyondStaff<TOperation>()`); the organization's own row (`IParentFounding`); and which modules the app composes.

## Not here

None yet.
