# Changelog

## 0.12.0 (2026-12-10)

Organizations and identity: what a business-to-business app writes around a parent, its people and its clients, is Levee's. The platform administers an organization's membership (an owner invited before they have an account, members granted, revoked and listed, imported by the Tool), a quota is counted across an organization or the platform, and a partition reads what only the platform writes. Who signs in is the platform's to grant as staff, the sign-in decision sees a person's memberships and invitations, a session ends everywhere it reached, and certificates roll over. A registered client is adopted from another provider, pending until its hand-over, narrowed by its token's `scope=`, or an organization's own. With them, the inbound and data shapes a consumer found missing: a cursor per child of a connection, one source over several root types, a sent item's status polled by its age, a platform's OAuth client under a read kept for everyone, and `[Unit]` in JSON Schema, OpenAPI and MCP; and what 0.11.0's trial and audit left: a new app's caller a member whose jobs run as it, LEVEE142 held to every way a long step's port is reached, a live push held to the session as it is now, time held to its `TimeProvider`, and an authorization code exchanged exactly as registered. An installation upgrades from 0.11.0; read **Upgrading** before deploying, since the schema upgrade is required to start and several changes take a deploy of their own.

**Upgrading:**

- **A Host declaring `o.SignIn.Guests` or `o.SignIn.SignsOut` with an `IdempotencyKeyLifetime` under 20 minutes refuses
  to start:** keep it at 20 minutes or more (24 hours by default).
- **The owner upgrades the schema, then re-runs `HoldAggregates`, before a Host keeping OAuth grants starts on 0.12.0:**
  `LeveeSchema.Upgrade` (`migrationBuilder.UpgradeLeveeSchema()`), then a new migration calling
  `migrationBuilder.HoldAggregates<AppDbContext>()`, which puts the trigger that retires a grant on every table mapping an
  `OAuthGrant`. Until both have run, such a Host doesn't start. A row removed, or regranted, before the trigger was
  installed retires nothing; only an operation in flight across the migration could still hold its handle.
- **A token endpoint written with a raw space, a letter outside ASCII, a `%` that begins no escape, or a fragment stops
  the Host at the start,** where .NET escaped or dropped it as it sent: write the setting the way the vendor documents
  it, percent-encoded and with no fragment.
- **A long step's port handed on as anything but itself, or its task left unawaited, no longer builds (LEVEE142):** pass
  it to a helper's parameter of the port's own type, not an interface it extends, `object` or a type parameter; await
  `port.Call(..., ct)` where it's called, or return it from a function that isn't async, not kept in a local, discarded,
  or handed to `Task.WhenAll` or `ContinueWith`; and make a helper it's handed to return a `Task`, not `async void` or an
  iterator. A long step's port is named, never a type parameter (LEVEE143). A long port declares only methods and indexers:
  a property or an event, its own or one it inherits, is refused, since its accessors can't take the step's token; make
  it a method that does. An indexer takes the token among its parameters. A long port's method answers `Task`,
  `Task<T>`, `ValueTask` or `ValueTask<T>`: one declared `void` (or answering anything else) no longer builds, so no
  adapter implements it `async void`; declare it `Task` and `await` in the adapter.
- **The owner upgrades the schema before a Host starts on 0.12.0:** `LeveeSchema.Upgrade`
  (`migrationBuilder.UpgradeLeveeSchema()`), then the runtime role's grants (`LeveeSchema.Grants`). A Host starts only where
  its runtime role can run every function it reaches registered clients through, and otherwise doesn't, naming the
  registered clients' hand-over: before the upgrade, always; after it, where its grants never ran or one was revoked since,
  until they run again. Where they ran before, the upgrade grants those functions to the role they named. A client
  registered before is let in as it was issued, and keeps its id, its secret and its tokens.
- **The Tool runs once on 0.12.0 before its clients narrow:** each scope and platform client is permitted its own access
  words as scopes as it's saved again. A registered client's copy is brought up at its next token request.
- **While a Host from before 0.12.0 still issues tokens,** a token it issues carries every word its client was registered
  for, whatever `scope=` asked: take a fresh one once none does, for anything that relies on narrowing.
- **The Tool refuses a client id leading `lvs/`,** the subject an adopted client's tokens carry, and one a registered
  client's row holds, before its first token too.
- **A `RegisteredClient` you build yourself** is let in as issued (`HandedOverAt` is its `IssuedAt`) unless you set
  `HandedOverAt = null`.
- **An app made before keeps its caller as it wrote it.** To take the new scaffold's shape: `Member(string Subject)` marked
  `[SignedIn(Caller.Person)]` and an `IMemberPrincipal`, `Authentication.Principal` reading `sub` alone, the roles on
  `AddLeveeOperations` (`o.Membership(m => m.Role("owner", "owner", "member").Role("member", "member"))`), the policy
  granting `("member", Member)`, and `("owner", Member)` in a tenant or at a parent's level, never across every scope nor
  on a write that makes its caller a member
  (`when (request.Scope.Key ?? request.Scope.Parent) is not null && request.Operation.Joins == Join.None`), each web's
  Development sign-in asking for `sub` alone. A web `generate web` adds to an app whose Host still reads a `tenant` claim asks for it too.
- **The Tool's `LeveeIdentitySetup.MigrateAsync` adds `identity.levee_ended_sessions`**, then `LeveeIdentitySetup.Grants`
  gives it to the identity role, as every deploy runs them.
- **A sign-in ends for every client from when the provider and every Host run 0.12.0:** a revocation or sign-out a
  0.11.0 provider handles during the rolling deploy records no ended `sid`, then or later, so the sign-in's other clients
  go on; a 0.11.0 Host or provider honors an ended sign-in's tokens as 0.11.0 did.
- **A Host that polls needs the schema's 0.12.0 inbox** (a cursor per child of a connection): run `LeveeSchema.Upgrade`,
  then the grants, before it starts; 0.11.0's poll functions stay, so a 0.11.0 Host polls through the upgrade.
- **A source's roots, or the children it polls per, change as a deploy of their own:** every Host running the source switches
  together, or the source's queue isn't worked across it. A Host on the older configuration sweeps a new root's or child's
  cursor (read again from the start, what's kept answered as duplicates while the inbox keeps them) and spends a new root's
  deliveries' attempts (replayable).
- **The owner upgrades the schema, then re-runs the runtime role's grants, before a Host counting a quota across a parent
  or the platform starts on 0.12.0, and before a table is made a partition's read-only one:** `LeveeSchema.Upgrade`
  (`migrationBuilder.UpgradeLeveeSchema()`), then `LeveeSchema.Grants` (`dotnet levee db grants`). Until then such a Host
  doesn't start, and `EnableScopePartitionReadOnly` refuses to run.
- **The platform's calls naming an organization need this release's schema and grants:** `LeveeSchema.Upgrade`
  (`migrationBuilder.UpgradeLeveeSchema()`), then the runtime role's grants (`LeveeSchema.Grants`, `dotnet levee db grants`).
  Until both have run, or after an earlier release's grants are rerun, each such call is refused with that fix; nothing else
  changes.

### Levee
- **`IRegisteredClients.IssueForHandOverAsync` and `HandOverAsync`:** a client whose secret goes to a vault first, let in only
  by the app's own write; `RegisteredClient.HandedOverAt`, apart from its first token (`ActivatedAt`), and
  `RegisteredClientState.AwaitingHandOver` ([guide](docs/sign-in.md#registered-clients)).
- **A client at an organization's level:** `IRegisteredClients` in a member's write at the organization's level registers
  one client for every project under it, each call naming its project and held to one under the organization
  (`Caller.ParentClient`, `LeveeClaims.Parent`, `ParentClientAdmitter`) ([guide](docs/sign-in.md#registered-clients)).
- **A number's `[Unit]` in every JSON schema:** `GET /ops`, the OpenAPI document and each MCP tool's input carry it where
  the number is, as `"x-levee-unit": "USD"` (a member, a list's `items`, a value object's schema wherever it's carried),
  as `catalog.json` does ([its decision](docs/decisions/a-unit-in-json-schema-openapi-and-mcp.md)).
- **A list or a map of value objects shows each as its wire's scalar** in those schemas, where it said nothing of them.
- **`o.PolledPer<TRoot, TChild>(c => c.<RootKey>, c => c.<VendorName>, where, age)`:** a connection polled per child of its
  own (a number, a mailbox, a channel), each its own cursor, lease and back-off, named to the poll as `InboundPoll.Child`;
  a child is polled only where its owner is its connection's, and what it finds is kept in the connection's namespace
  ([decision](docs/decisions/a-cursor-per-child-of-a-connection.md)).
- **One source over several roots,** each named (`o.ConnectFrom<TRoot, TKey>("<root>", ...)`, `o.PollFrom<TRoot>("<root>", where)`),
  told to the hook and the poll as `InboundDelivery.Root` and `InboundPoll.Root`; a kept delivery is processed against the
  root its namespace names, and a poll job names its root and namespace
  ([decision](docs/decisions/one-source-over-several-root-types.md)).
- **`o.PolledBy<TPoll>(InboundCadence.ByAge((until, every), ...))`:** each sent item's status polled by its age until it
  settles, its status written by the hook through the inbox
  ([decision](docs/decisions/a-sent-items-status-polled-by-its-age.md)).
- **A root polled alone whose table seals nothing is read:** its schema resolved where Postgres finds its name, not only
  where a sealed column's is.
- **`QuotaBy.Parent` and `QuotaBy.Platform`:** a quota counted across every project of one organization (in any subscope,
  and at the organization's own level), or once across the platform. The parent is the one the database pins the call's
  transaction to; a call under none is refused `scope.parent`, never run uncounted.
- **`o.Staff()` and `IStaff`:** the platform's staff, granted by address or email domain in the platform's write
  (`GrantAsync`, `GrantDomainAsync`), revoked (`RevokeAsync`) and listed (`ListAsync`), a list no read that reaches it,
  however many sends up, keeps (`[Cached]`), since a sign-in changes whom a grant matched outside any operation. A
  `StaffGrant` is to one target: `Target` (`StaffTarget.Address` or `StaffTarget.Domain`) and `To`, never both.
- **The platform administers an organization's membership by naming it:** from a platform operation (`Platform = true`),
  `IMemberships.ListAsync(parent)`, `GrantAsync(parent, subject, role)`, `RevokeAsync(parent, subject)`, and
  `IInvitations.InviteAsync(parent, address, role, expiresAt)`, `RevokeAsync(parent, id)`, `ListAsync(parent)`, whoever the
  access policy lets send it (staff, a back-office client, the system). The same rules as a member's calls at its level:
  `scope.last_owner`, invitations refreshed by address and delivered through `ParentInvitations`, and
  `access.beyond_issuer` for a role beyond a limited credential's access. An organization with no member is invited its first
  owner by address, who accepts at its level. Refused, with the fix, from any other operation, from a read, and sent from
  inside another operation's handler; a write that made such a change sends no other write until it commits.
- **`services.AddLeveeVerifiedAddresses<YourPerson>(p => [p.VerifiedEmail])`:** an app on another provider matches
  invitations against the addresses its Host's delegate put on the caller's record, read from the caller rather than the
  request, so a send through the dispatcher matches as a request does. `VerifiedAddressRequest.Principal` is the caller
  Levee asks for.
- **A write at a parent's level sends nothing from its handler, and is never sent from inside another operation,** as
  its run-time checks have said since 0.10.0: both read the running handler after the call's own observation had
  already set it aside, so neither fired. They now read the sender the call was observed with, and refuse as the bug
  they describe, before the sent call opens a transaction that could wait on its sender's membership rows.
- **A sealed source with no args protector names `Oxbow.DataProtection`,** at start and as it runs, in its `Fix:`
  ([its decision](docs/decisions/a-sealed-source-names-the-package-that-seals-it.md)).
- **`dotnet levee dev` serves what's written into a new folder:** each project with a Levee role watches its whole folder
  under `dotnet watch`, so a file in a folder that wasn't there rebuilds the Host as one in an existing folder does
  ([its decision](docs/decisions/dev-sees-a-file-in-a-new-folder.md)).

### Levee.EntityFrameworkCore
- **A connection's handle loaded before its row was removed or its grant replaced consents to nothing and sends
  nothing** once that change commits, whatever made it: an operation, a platform operation that disconnects nothing, a
  set-based write, or another trigger. The table's trigger retires the grant in the change's own transaction; a stale
  consent answers `provider.consent_superseded` with its code spent, a stale send `provider.consent_required` (or
  `provider.consent_superseded` for a call already holding the consent), and a delayed disconnect never makes it
  consentable again.
- **`LeveeOwner.AdoptClientAsync`:** the Tool adopts a client a tenant's server already sends, under its own id and its
  secret's SHA-256, for an app moving from another provider ([guide](docs/sign-in.md#adopting-an-existing-installation)).
- **`LeveeOwner.GrantParentMembershipAsync(transaction, parent, subject, role, ct)`:** a Tool imports an organization's
  members in the owner's transaction, as `GrantMembershipAsync` does a partition's: under the key its column spells, a member
  already there kept as they are, and every kept read dropped as it commits. Import its owner too.
- **A child polled per row keyed by bytes (`bytea`) is polled:** the rows its `where` takes are compared by content, where
  every such child was left out and its cursor swept.
- **A child's age kept through an EF converter (Unix seconds in a `bigint`) is read through it:** every poll of the source's
  fan-out threw an `InvalidCastException`.
- **A partition's read-only rows: `EnableScopePartitionReadOnly(table, column)`** (`LeveeSchema.PartitionReadOnly`), read
  by every subscope of the partition its column names and written by the platform alone. Granted and held at start as
  Levee's other isolations; a delivery from a row of it is bound to its partition, a fill kept for every tenant refuses its
  credential, a scope's write held to a root on it is refused at start, and a row the platform wrote takes its partition
  from a founding.
- **`EnablePlatformOnly` moves every kept read on,** as the other isolations that narrow a table do.
- **Staff kept in Levee's schema:** `levee_staff` and its links, reached through Levee's functions alone; a Host declaring
  staff starts only where `LeveeSchema.Upgrade` and the runtime role's grants have run.
- **A connection, and a child polled per row, is a row its model's query takes, its query filters with `where` or
  without:** a root or child left without a `where` was read past its entity's global query filter, so a row the model hides
  (a line turned off, a retired number) was a connection a delivery was accepted for and a poll read, or a child listed and
  polled, and supplying a `where` changed which existed.
- **A Host starts only where its runtime role can run every function it reaches registered clients through,** the one list
  the upgrade and the grants give it: any of them revoked refuses the start, naming the registered clients' hand-over,
  rather than the first client it reads.
- **A connection's OAuth grant on a partition's read-only table is refused naming it:** the platform writes those rows and
  a grant is never the platform's, so none is kept there. The refusal said only that the table wasn't isolated.
- **`LeveeOwner.AdoptClientAsync` refuses an id another schema's registered client holds** before that client's first token
  too: its look into the other schemas never found a row there, so two schemas could each adopt the same id, and their
  tokens the same subject. It now looks where the Tool's save of a client does, by the same lookup.
- **`scope.last_owner` says both of its cases and its fix:** a change that takes the top role from its last holder, or a
  lesser role granted where no one holds it yet (an organization with no owner), which removes no one.
- **A child polled per row is read as the model maps it, its key, name and age alike:** a key kept as `timestamptz` with a
  `where` threw an `InvalidCastException` on every poll of the source's fan-out, and a name kept through a converter was
  listed and polled as its stored text.

### Levee.Oxbow
- **A delivery whose write lost a race to another delivery is retried** with its attempts, as a failure that may pass is:
  `store.stale` (the aggregate changed since it read it) or `conflict` (a duplicate of a key the other created first). A
  page's deliveries run at once, so a status or a sender's first text was refused for good where a fresh run would have
  read what won. A `conflict` the app declares under its own code, and `store.constraint`, still end it refused
  ([decision](docs/decisions/a-delivery-that-lost-a-race-is-retried.md)).
- **A job or a process cancelled by `IJobs.CancelAsync` as it runs is logged as cancelled,** at Information, never as
  Oxbow's failed attempt at Warning ([its decision](docs/decisions/a-cancelled-job-logged-as-cancelled.md)).
- **A delivery whose write duplicates a unique key is retried once, then refused `conflict`:** a lost race resolves on that
  fresh run, so a duplicate there is the write's own, where every attempt was spent and the delivery ended
  `inbound.attempts_spent`, its code hidden. A race still lost on the last attempt ends refused with its code, too
  ([decision](docs/decisions/a-delivery-that-lost-a-race-is-retried.md)).

### Levee.AspNetCore
- **`MapLeveeWebhook<TSource>(pattern, root)`:** a route per root of a source over several; a route naming none, for a source
  with several roots that take webhooks, stops the app as it's mapped.

### Levee.Identity
- **A guest's promotion or a confirmed sign-out's operation that fails is sent again by the provider's sweep while the
  dispatcher still answers it as its first:** the sweep, every ten minutes, takes it once it's had five to settle, each
  sweep every sign-out and promotion waiting, once (a send that fails waits for the next, and one past the window holds
  back none after it), and a lifetime too short for a sweep to come inside that window refuses the start rather than
  leave the app never told.
- **A client's token narrowed by its request's `scope=`** to some of its access words, which the dispatcher then holds it to;
  OpenIddict's own checks refuse a word that isn't the client's ([guide](docs/sign-in.md#registered-clients)).
- **`o.SignIn.AdmitsParentClients(...)`:** whether an organization's client is issued a token, asked at its organization.
- **A sign-in (`sid`) ends for every client it reached** when a web revokes its refresh token or its person signs out:
  every token carrying it is refused as it's used (a request, a stream, introspection, a refresh), and its cookie signs no
  one in. `SignInAttempt.Session` is the `sid` the decision's tokens carry.
- **`o.SignIn.SignsOut(ended => new <YourSignedOut>(ended.Subject, ended.Session))`:** the app's operation, sent once per
  confirmed sign-out.
- **Every token held to one rule where it's used:** its guest, its registered client, its sign-in and its staff grant, at
  the Host, at introspection, at its refresh and in a stream's recheck.
- **Several signing and encryption certificates** (`Identity:Signing:0:Path` and on, beside `Identity:Signing:Path`): the
  newest signs and encrypts, every one validates and decrypts. A certificate not yet valid refuses to start (OpenIddict
  picks the one it uses once, as the Host starts, so add a replacement once it's valid, and restart or deploy), and so
  does an older one that outlives, or expires with, the newest; an older one already expired is tolerated.
- **A person matched to the platform's staff grant as they sign in** (`SignInAttempt.Staff`), by a verified address or its
  domain, a provider-vouched email's included; every grant a sign-in matches is recorded, so an address's grant made for
  someone already staff by a domain is theirs alone. Admitted as staff, their session is held to the grant, a refresh
  keeping it whatever grant matches since, and refused from the next call once it's revoked.
- **`SignInAttempt.Memberships` and `SignInAttempt.Invitations`:** the person's partitions and organizations, and the
  invitations pending to their verified addresses, read as they are each time the decision is asked, so an app that admits
  a web only to members admits an invitee before their first membership.
- **`Microsoft.AspNetCore.Identity.EntityFrameworkCore` 10.0.16 and `Microsoft.Bcl.Cryptography` 10.0.16 at least,** past
  [CVE-2026-136581](https://github.com/advisories/GHSA-47j5-f64q-w7xc) and CVE-2026-128145.
- **A device the person allows while the sign-in decision can't answer stays pending,** the page saying to try again,
  instead of being denied for good: the same `temporarily_unavailable` the token endpoint answers, on the approval page.
- **`SignInAttempt.Memberships` and `SignInAttempt.Invitations` are read as of one moment:** read one after the other, an
  invitation accepted between them was in neither, so a decision admitting members or invitees refused the person, and a
  refresh it refused revoked their authorization. An acceptance committing as they're read now shows its invitation or the
  membership it became.
- **A registered client is taken as bound to its scope key or its parent where its row is read,** one or the other, so
  its admission and its token each answer from that one binding; a row bound to both or neither is refused there. A
  client-credentials token's caller claim and the claim that binds it (`levee_scope`, `levee_parent`, or neither for the
  platform's client) are written from it together.

### Levee.Web
- **`Microsoft.Bcl.Cryptography` 10.0.16 at least,** past [CVE-2026-128145](https://github.com/advisories/GHSA-jhxf-6qff-p2jg):
  `Microsoft.IdentityModel.Tokens`, which OpenID Connect brings, asks only for 10.0.2, which an app's restore refused
  (NU1903) where warnings are errors.
- **A refusal takes focus to its first refused field** from wherever else in the form it was, the submit button htmx gave
  it back to by its id included, as `generate form` writes one, and focus already on a refused field stays there, never
  taken by a `[data-focus]` heading the answer brought
  ([its decision](docs/decisions/a-generated-forms-refusal-takes-focus.md)).
- **A live page's push is rendered with the session's token as it is now:** a stream that pushes ends at the sign-in's
  `Recheck` after the session's last refresh, as well as near its token's expiry, and the browser opens it again with a
  request that refreshes the session (or signs in again). It held its opening token until near that token's expiry,
  past the `Recheck` that bounds how long any other request goes on after the provider ended the session.
  A burst whose render crosses that deadline sends none of it, a render refused past it included, and a push rendered in
  time but whose turn to be written comes past it, behind a browser slow to read, isn't sent. A stream whose callback
  makes its pushes (`Live(subscription, each)`) is held to the deadline from its first push as a stream of named pushes
  is, so it ends when due though it's idle, rather than at its next push.
  `LeveeWebOptions.LiveRecheck` asks only who the browser is signed in as: its answer never extends the push deadline.
  A refresh's answer that left the refresh token as it was, naming none or the same one back, is shared no longer than
  `Recheck`, so a stream opened a recheck after it is refreshed anew rather than ended at once. The session's cookie keeps
  its last refresh, and its end, to the tick, as the shared answer and the push deadline count them: kept in whole
  seconds, a stream opened short of a recheck after a refresh between seconds was due, handed the answer still shared,
  and ended without its push. The tick rides beside the Unix seconds 0.11.0 reads and writes, so in a rolling deploy a
  session holds on either version whichever refreshes it: a cookie 0.11.0 wrote or renewed is read in its seconds.
- **A signed-out visitor's post the platform refuses for no caller goes to the web's sign-in and back to the page**
  (`HX-Redirect`), Development's or Levee.Identity's, under a path base too, where it reloaded the page to the same form,
  empty; Development's sign-in form posts under the path base
  ([its decision](docs/decisions/a-signed-out-visitors-post-of-a-members-form.md)).
- **A live page's stream keeps its time on the app's `TimeProvider`:** its push deadline, coalescing, keep-alive and
  recheck, where its deadline was read from the session's clock and compared with the wall clock's.

### Levee.Http
- **A code's exchange names the redirect URI exactly as written** in `AuthorizationCodeClient`, not .NET's canonical
  form of it (a host's case, a default port, an escape), so a vendor comparing it byte for byte with the authorization
  request's takes the code.
- **A token request is written to the token endpoint's path and query exactly as given,** an authorization code's and a
  client-credentials token's: dot segments, escapes and empty segments kept, and a colon in the first segment sent as a
  path. A token endpoint with a fragment, or a character a request carries only escaped, stops the Host at the start
  ([decision](docs/decisions/an-authorization-code-exchanged-exactly-as-registered.md)).

### Levee.Cli
- **`dotnet levee generate operation ... --parent-by Organization`** writes an operation at a parent's level
  (`Level = ScopeLevel.Parent`, its input an `IParentScopedOperation`), its handler and its tests; a subscription there
  is refused ([its decision](docs/decisions/generate-an-operation-at-a-parents-level.md)).
- **The scaffold's access policy says a member sending a platform operation is `scope.member`**, judged before the
  policy is asked, not the policy's refusal.
- **`dotnet levee new` writes its caller as a member:** a person signed in, by `sub` alone, the database holding them to the
  tenants they belong to and their role there; the access policy granting by kind, `AccessPolicyTests` holding it; the
  pipeline fixture's `Owner` and `MemberAsync(tenant, subject, role)` for a test's first membership; each web's
  Development sign-in asking for `sub` alone ([its decision](docs/decisions/a-new-apps-caller-is-a-member.md)).
- **A new app's member's job runs as that member:** `dotnet levee new` writes `JobPrincipals`, its `IJobPrincipals`,
  beside the access policy with its tests, and the policy refuses a job nothing restores naming `IJobPrincipals`, not
  itself ([its decision](docs/decisions/a-new-apps-member-job-runs-as-its-member.md)).
- **`dotnet levee db isolate <table> <column> --partition --read-only`** prints `EnableScopePartitionReadOnly`'s SQL.
- **`dotnet levee brief` is about 84,000 characters, from 136,000:** each rule is one line, its number and what it holds,
  its fix staying in the build's message and `dotnet levee explain`; each need's shape is trimmed to the call to write,
  its wiring and its guard, the `page#heading` it points to carrying the depth. The stance, the roles, the pipeline and
  the error codes are whole. A test holds it under 100,000, so a release's new shapes take their room from the headroom.
- **The scaffold's access policy grants an owner's work at a parent's level too**, `(request.Scope.Key ?? request.Scope.Parent)
  is not null`, where it refused every organization owner's write (registering its client, granting at its level); never
  across every scope. Its `AccessPolicyTests` holds both. An app scaffolded before writes the same in its `AccessPolicy`.
- **`dotnet levee dev` gives each web the Host's URL as its `Identity:Authority`** where the Host references
  Levee.Identity, `http://localhost:<port>` as the provider issues its tokens
  ([its decision](docs/decisions/dev-gives-each-web-its-identity-authority.md)). Whether it does, for that and for the
  identity role dev makes, is read from the Host's references as MSBuild evaluates them (a package's or a project's),
  not its text, where a comment naming Levee.Identity counted as signing in.
- **`generate operation --result SignInAs`** answers Levee's own type, declaring no record of the app's beside it that
  every file it writes would find ambiguous. Levee's types are told by name and arity, as C# tells them: `--result
  FeedPage` declares the app's own `FeedPage`, where it declared nothing, and `FeedPage<NoteRow>` answers Levee's. The
  app's own types are found by name and arity too: a generic the Contracts project declares with that arity is reused
  (`FeedPage<int,string>` beside its `FeedPage<TItem, TCursor>`), and one it doesn't is refused before anything's
  written, with the record to declare, where it declared `record FeedPage()` and the contract failed CS0308.
- **`generate operation reports.create Reports.CreateReport`** says the type's namespace comes from the operation
  name's prefix and gives the command with the type named alone, where it said only that the type wasn't a type name.
- **`generate` touches a project it wrote into a new folder of,** its time of last write and nothing else, so a running
  watch on Linux, which misses a file written into a folder the instant it's made, evaluates the project again and finds
  it, and an edit of the project file saved meanwhile isn't lost.
- **`generate adapter`'s refusal names a type as the port declares it** (`Task<Result<IAsyncEnumerable<string>>>`).
- **`new`'s next steps line up,** each comment in one column.

### Levee.Testing
- **`SignInCallers.ParentClientAdmission(parent)`:** the caller an organization's client's admission is sent as, for a test.
- **`AccessRequests.For(access, principal, scope, joins)`:** a policy's test of a write that makes its caller a member.
- **`LeveeEd25519Webhook.Delivery(path, privateKey, body, signatureHeader, text, timestampHeader, separator)` and
  `LeveeEd25519Webhook.PublicKey(privateKey)`:** an Ed25519 delivery a test signs at the Host's time, as Telnyx or Discord
  signs it, to post through the Host's route
  ([its decision](docs/decisions/an-ed25519-source-tested-through-the-hosts-route.md)).
- **`VendorWire.PollAsync(source, connection, root, child, ct)`:** one poll of a named root's connection, or one of its children.
- **`VendorWire.Reset()`:** drops every answer still queued, an `EveryTime()` included, and what the wire was sent; a test of
  a Host its collection shares calls it first, so an answer a failed test left answers none of the next test's sends
  ([decision](docs/decisions/a-faked-wires-answers-left-for-the-next-test.md)).
- **`InboundPollEnd.Held` says it's a child polled by its age whose step hasn't passed** since its last kept poll, too.
- **`services.AddLeveeVerifiedAddressBook()`:** a pipeline test's verified addresses, `book.Verify(subject, address)`, in
  place of the provider's.
- **`InboundCallers.InScope(...)` and `UnderParent(...)` say what their `table` is:** the root's table as the database names
  it, schema first (`public.tenant_connections`), never the entity's name.
- **`AddLeveeOnceRecorder()`'s recorder runs on the composition's `TimeProvider`,** not the wall clock, so a test that
  registers a `FakeTimeProvider` moves its markers' leases and waits with the calls'. It still returns the instance it
  registers.

### Levee.Analyzers
- **LEVEE142 holds one model of a long step's port:** it goes on only as itself, by an argument, a conversion, a method
  or delegate handed as the step's run, or a pattern's local, and its task only to an await, so the step never ends,
  disposing its adapter, while the port still runs. `nameof` names the port without being refused. A long port declares
  only methods and indexers, its own or those it inherits: an indexer's accessor is held as a method is (it takes the
  token, is called only in the step, and its task is awaited where it's read), and a property or an event, whose
  accessors can't take the token, is refused. Each method answers a task (`Task`, `Task<T>`, `ValueTask`,
  `ValueTask<T>`), so no adapter's is `async void`, returning while the step disposes it. The rule holds a port's
  instance members: a static member runs no adapter, and is declared and called as any is. A task returned from inside
  a `foreach` that disposes its enumerator is returned where cleanup runs first, as from a `finally` or a `using` (one
  over an array, a string or a span disposes nothing). The step's token is written however C#'s data flow reads a write:
  a deconstruction (`(t, n) = (CancellationToken.None, 1)`) or a `ref` taken to it, as an assignment or `out` is.
- **A step's name is read by its `name` parameter,** so `context.StepAsync(run: ..., name: "read", ct: ct)` publishes
  `read` in the catalog, as positional arguments do, and `dotnet levee diff` holds it.
- **LEVEE044 maps `[SignedIn(Caller.ParentClient)]`,** `(string Subject, string ParentKey, IReadOnlySet<string> Access)`, an
  `IParentScopedPrincipal` whose `ParentKey` is the positional parameter's own; every other kind's token names no parent.
- **LEVEE004 refuses the app's SQL calling a parent's membership or invitation functions** (`levee_parent_membership_*`,
  `levee_parent_invitation_*`) as it does a partition's, and a Levee function called in a `VALUES` as in a query.
- **LEVEE013's fix says where the Host's wiring goes:** into the Composition project it references, or, for an app made
  without one, the Composition project to add and how
  ([its decision](docs/decisions/a-connections-source-without-a-composition.md)).
- **LEVEE128 counts a code asserted on what `SubscribeAsync` answered,** inline or from the local it initializes, as it
  counts a send's, so a subscription's test written as LEVEE127's fix names it holds its refusal. LEVEE128's fix names
  `SubscribeAsync` or `SendAsync` as the asserted result's type says, and both, with when each applies, where it can't.
- **A kept SDK transport is refused once by LEVEE023,** as the transport kept, not again as a held `HttpClient` and its use.
- **LEVEE023's message reads "an `HttpClient`, in an Adapter project",** its articles as the words take them.
- **LEVEE127's fix for an unanswered status names `AnswersJson`,** with the body the adapter reads, beside `Answers`.

### Docs
- **[Connections](docs/connections.md#a-users-consent):** the window a stale handle had is gone; what retires a grant,
  and what each stale call answers.
- **Decisions:** [an existing client adopted](docs/decisions/an-existing-client-adopted.md),
  [a client pending until its hand-over](docs/decisions/a-client-pending-until-its-hand-over.md),
  [a token narrowed by its scope](docs/decisions/a-token-narrowed-by-its-scope.md) and
  [a client at the parent level](docs/decisions/a-client-at-the-parent-level.md).
- **[Sign-in](docs/sign-in.md#staff-granted-by-the-platform):** the first staff grant is sent by the platform's own
  server, its client registered by the Tool (`PlatformClientAsync`).
- **[Sign-in, from the scaffold](docs/sign-in.md#from-the-scaffold):** each web moves to `AddLeveeSignIn` too, and the
  Tool registers it; a web left on Development's sign-in signs no one in to the Host.
- **[Clients, over HTTP](docs/clients.md#over-http):** `POST /ops/{name}`, the input as the body, the answer and the
  problem a refusal is.
- **`EnableScopeParents`** names the policies its table may be under (`EnableScopePartitionReadOnly`,
  `EnableScopeParentIsolation`, `ShareAcrossScopes`), as the database holds it.
- **Held:** a PascalCase provider `Naming`, and a `Levee.Testing` helper proving a staff match.
- **[Quickstart](docs/quickstart.md), [Webs](docs/web.md), [Sign-in](docs/sign-in.md#from-the-scaffold),
  [Testing](docs/testing.md#the-access-policys-own-tests):** the scaffold's member, its first membership and its
  Development token (`dotnet levee token sub=ada`).
- **[Sign-in](docs/sign-in.md#signing-out):** signing out, and what's immediate.
- **[Postgres](docs/postgres.md#setup-as-the-owner):** an adopting app's organizations' members imported by the Tool.
- **A parent-bound delivery writing into a partition's subscopes,** held by a test through the real delivery path
  ([decision](docs/decisions/a-parent-bound-delivery-writing-into-a-partitions-subscopes.md)).
- **[A status by its age](docs/inbound.md#a-status-by-its-age):** a page's deliveries run at once, the losing write retried;
  a find-or-create over a unique key; how a test polls a child polled by its age; the status read has a shape of its own
  (`ReadAcmeStatuses`).
- **Held:** [`generate adapter` for a port that both sends and reads, or takes a sealed credential](docs/decisions/generate-adapter-acts-per-method-and-a-sealed-port.md),
  [a `Sealed<TCredential>` for an adapter's test of its own](docs/decisions/a-sealed-credential-in-a-standalone-adapter-test.md),
  [a Projection project in a new app](docs/decisions/a-projection-project-in-the-scaffold.md).
- **[Postgres](docs/postgres.md#setup-as-the-owner):** a partition's read-only rows.
- **[Operations](docs/operations.md#counted-across-an-organization-or-the-platform):** a quota counted across an
  organization or the platform.
- **[Sign-in](docs/sign-in.md#certificates):** replacing a certificate.
- **[Sign-in](docs/sign-in.md#staff-granted-by-the-platform):** staff granted by the platform, an operation per target,
  each sent with its own body (`{"address": ...}`, `{"domain": ...}`); a provider-vouched email matches a staff grant as
  well as an invitation; a revoked grant refuses its session's next call once every Host that validates or introspects
  its tokens runs 0.12.0.
- **[Needs](docs/reference/needs.md)** regenerated from the trimmed shapes; the quickstart and the CLI reference no
  longer say the brief carries every rule's fix.
- **[Security](docs/security.md#the-platform-administers-an-organization):** the platform's calls naming an organization,
  and its first owner invited by address.
- **[Sign-in](docs/sign-in.md#staff-and-who-signs-into-which-web):** what the decision is asked with.
- **[Security](docs/security.md#verified-addresses):** verified addresses read from the caller on another provider, and
  [Testing](docs/testing.md#through-the-dispatcher-as-a-principal) the book a test of an acceptance gives them with.
- **[Sign-in](docs/sign-in.md#you-write):** the back office the Tool registers holds every word the top role grants
  beside its own (`PlatformAccess`), so it invites and grants an organization's first owner; a client limited to
  `platform-admin` is refused `access.beyond_issuer`
  ([Security](docs/security.md#the-platform-administers-an-organization) says which words a role takes).
- **[Postgres, the Tool whole](docs/postgres.md#the-tool-whole):** `OwnerWork.RunAsync` printed whole.
- **[Aggregates](docs/aggregates.md#you-write):** the repository's port, `ITeams`, declared before its adapter.
- **[Deploying](docs/deploying.md#every-replica):** a signed-in web's session cookie is about 10 KB, past a proxy's
  default 8 KB header limit; nginx's settings to raise.
- **[Webs, the dev loop](docs/web.md#the-dev-loop):** a new fragment's route is mapped as the web starts, so it needs a
  restart.
- **Held:** a new fragment routed without a restart, a person signed in from the command line in development on
  Levee.Identity, a `Guid` scope key from `generate operation`, and a slimmer session cookie.
- **[A child its converter can't read](docs/decisions/a-child-a-converter-cant-read-holds-back-its-siblings.md):**
  held for 0.12.1; until then a child row whose value the model's converter refuses stops its root's poll.
- **[From a connection](docs/inbound.md#from-a-connection):** its registration is Composition's;
  [LEVEE013](docs/rules.md#levee013-the-host-reaches-the-application-only-through-the-dispatcher) has the steps to add one.
- **[Sign-in](docs/sign-in.md#a-device):** a decision that can't answer denies no device.
- **[Jobs](docs/jobs.md#not-here):** no rule refuses a job's id taken from the caller; why, and what to write
  ([its decision](docs/decisions/a-job-id-taken-from-the-caller.md)).
- **[Web](docs/web.md#live-pages):** which recheck governs what a live page's stream sends.
- **[Registered clients](docs/sign-in.md#registered-clients) and
  [a client at the parent level](docs/decisions/a-client-at-the-parent-level.md):** a call naming a project outside its
  organization is answered `scope.parent`, the code `LeveeErrors.ParentElsewhere` is.
- **[A vendor's deliveries](docs/inbound.md#you-write):** the package, its lines and the key ring beside a source's
  registration.
- **[A typed id asked for at the build](docs/decisions/a-typed-id-asked-at-the-build.md) is held:** which roots an id
  keys is the finished EF model's, so a versioned operation keyed by an id two roots share stays refused as the Host
  starts, its fix the typed id in Kernel, linked from [Derived values](docs/derived.md#not-here).
- **[Sign-in](docs/sign-in.md#you-write):** `LeveeSignIn.Principal` is the generated one, `using Levee.Generated;`, a type
  apart from `Levee.Web.LeveeSignIn`; `access.not_granted` is asked once the policy grants the call.
- **[The Tool, whole](docs/postgres.md#the-tool-whole):** its host, what it reads (`Postgres:Logins:*`, `Identity:Web:*`,
  `Identity:Platform:*`), its migrations and the owner's connection every other snippet uses; it registers the
  platform's client too.
- **[Membership at a parent's level](docs/security.md#membership-at-a-parents-level):** the access policy grants a
  member's work there, where the scope's `Parent` is set and its `Key` null.
- **Held:** a `--joins` flag on `generate operation`, a development stand-in delivering sign-in codes, quieting EF Core's
  error for a declared refusal, and `Levee.Testing` helpers for an organization's member and a client's token.
- **The roadmap's 0.12.0 section is retired into its decisions;** its published addresses (`roadmap#0120` and each of
  its sections) lead to the built decisions.
- **[Roadmap](docs/roadmap.md):** 0.12.0 takes what 0.11.0's published trial found, most severe first: a member's
  first job in a new app refused `access.unconfigured`; `dotnet levee dev` missing a file in a new folder; a
  connection's source needing a Composition project; `Oxbow.DataProtection` named nowhere a sealed source needs it; no
  way to sign an Ed25519 delivery in a test; a signed-out visitor's member form; a generated form's focus after a 422; a
  cancelled job logged as a failed attempt; and a job's id taken from the caller compiling. Each is an open decision;
  the docs' own slips and the messages' wordings share one entry.
- **[Roadmap](docs/roadmap.md):** 0.12.0 takes what wave 0's trial found: verified addresses without Levee.Identity, a
  new app's caller as a member, a typed id asked for at the build, LEVEE127 and LEVEE128 agreeing on a subscription's
  test, and three of Levee's waits held to their `TimeProvider`. Each is an open decision.
- **[Roadmap](docs/roadmap.md):** 0.12.0 opens with a wave 0, what 0.11.0 left its features to build on: the brief
  restructured to about 80k, each rule one line; Levee's tests held to what the code promises, faster, on the
  repository's own test infrastructure; and a connection's handle loaded before its grant changed fenced from consenting
  and sending. Each is an open decision.
- **[Inbound](docs/inbound.md#testing-it):** a test polls one child of a connection by naming it; a Projection that only
  polls references Contracts alone.
- **[A vendor's deliveries](docs/inbound.md#you-write):** what a hook sends names no connection; its handler takes the
  caller's (`context.PrincipalAs<ConnectionInScope>().Connection`), since a foreign key finds any tenant's connection, and
  `InboundDelivery.Connection` stays text ([decision](docs/decisions/a-deliverys-connection-as-a-guid.md)).
- **[A status by its age](docs/inbound.md#a-status-by-its-age):** the item keeps the latest status by the vendor's own time
  or sequence on each, not a fixed ranking, so a carrier's failed, then delivered, ends delivered.
- **[Per child](docs/inbound.md#per-child):** a connection polled per two kinds of child (its numbers, its sent messages) is
  two sources over the one root, each `PollFrom` with its own `PolledPer`.
- **[Vendor calls](docs/providers.md#every-action-is-sent-again):** an idempotency key is a string, so a `Guid` part is
  interpolated, `.WithIdempotencyKey($"{orderId}")`.
- **[Vendor calls](docs/providers.md):** the wrong keyed send labeled wrong; the streamed answer's test written with
  `EventData`, as the vendor writes the wire, since its records are internal to the adapter.
- **[The shape of an app](docs/shape.md#roles):** a Projection project's csproj.
- **The site:** a rule page's link to another rule's section goes to that rule's page; `http://127.0.0.1:0` is no link.
- **[Testing](docs/testing.md#you-write):** the docs' app holds its `Member` to a tenant; a new app's member is a person
  the fixture makes a member (`pipeline.MemberAsync`), refused another tenant `scope.member`. `LeveeSchema` stays on
  beside the app's first migration, which adds Levee's schema all the same.
- **[Inbound](docs/inbound.md#you-write):** where `Oxbow.DataProtection`'s version is read from.
- **[LEVEE004](docs/rules.md#levee004-only-the-dispatcher-saves-and-commits)** says a Test project's SQL may set what
  row-level security trusts, to prove a policy holds; a staff grant's `To` is canonical as an invitation's address is;
  a generated operation's test is kept in step with its contract, since `dev` builds the Test project.
- **[Providers](docs/providers.md#timeouts-and-retries):** a stream's idle timeout is moved in a test by the composition's
  `FakeTimeProvider`, once the events before the silence are read.

### Repository
- **A docs snippet may hold others,** its copy leaving their markers out, so a method is shown whole and its steps apart.
- **`LiveTests`' rechecks run on the stream's own clock:** a `FakeTimeProvider` moved a recheck at a time, where a
  50 ms `LiveRecheck` raced the test thread, so a recheck no longer depends on how fast a loaded machine runs it, and a
  stream that waited on the wall clock would fail them.
- **A read kept for everyone sent with the platform's own OAuth client is proven through the pipeline:** a client sealed
  on a table only the platform writes, sent `ProviderCredential.ClientCredentials`: loaded by the fill itself, it's sent
  once and every caller is answered from it; loaded by a platform read the fill sends, which keeps nothing, it's sent for
  each caller under one token. Its token is exchanged once and its sends are recorded under the platform's connection; a tenant's own client under the same fill, after the platform's token is held, is still refused before
  anything is exchanged or sent
  ([decision](docs/decisions/a-platforms-oauth-client-under-a-read-kept-for-everyone.md)).
- **Tests hold to what Levee promises, not a margin of time, another test's telemetry, or a coincidence in random hex:**
  the client's two "not waited for" tests run on a clock that never moves, where they raced a stopwatch; the outcome
  recorder that blocks, or is slow to build, holds its thread until the test lets it go, so the dispatcher answering
  while it's held is the proof, where a 3-second sleep raced a 2-second stopwatch. `TransportResendTests`,
  `JobRetryTests` and `SealedCredentialTests`' span listeners keep only their own test's trace (or the spans linked to
  it), as `Traced` does. The provider's no-body-in-logs test looks for the card number whole, and `InboundPollTests` for
  its unread value as a word, not digits a call id's hex beside them can hold.
- **A check refuses those shapes where the source shows them:** `TestShapesTests` (Levee.Docs.Tests) fails naming the
  file, line and fix for a `Thread.Sleep` or `Stopwatch` in any test project, and for a span listener or measurement
  callback registered in a member that compares no `TraceId`. `FragmentSignInTests`' slow render is excepted, with why,
  until `LeveeLive` holds a push to the session's end on the session's `TimeProvider`.
- **The integration suite shares one Postgres server per run,** a database of its own per class, set up one at a
  time; a class that changes the server's roles, settings or backends, or waits out the transactions every database of
  it shares (a feed, a drain), keeps a server of its own. Every server a run starts takes one of the machine's few
  slots, so test runs side by side in several worktrees queue for Docker rather than starve it.
- **CI's CLI suite runs in three shards,** split by class on measured time, the last everything the first two don't
  name.
- **The tests of a live push's deadline, the once recorder and a stream's idle timeout move a clock rather than race
  one,** and `TestShapes` no longer excepts `FragmentSignInTests`.

## 0.11.0 (2026-12-08)

What an app that drives long-running work outside the platform used to write by hand is Levee's: a running job cancelled by the write that makes it pointless, a step that runs for minutes outside any transaction, a sealed credential handed to what isn't an HTTP send, a vendor's answer read as it streams, a vendor reached only by its SDK on a provider's pipeline, a vendor's socket held open by one node at a time, and OAuth's authorization-code and refresh-token grants, with every send of a grant's token decided by one authority in the store. With them, what a consumer found still open: a delivery's binding held through its jobs and its poll, a fragment held by the web's sign-in, a catalog listed through the app's admission, Ed25519 signatures, a vendor key no two tenants can share, drains no vendor's wait holds back, aggregates on a model with a provider plugin, tests on the app's own Postgres, a web's keyed retry, and every Host's URL in development; and a polled inbox or held socket whose node dies mid-run no longer stops for an hour. An installation upgrades from 0.10.0 or 0.10.1 alike (0.10.1 changed no schema); read **Upgrading** before deploying, since keyed sends' keys, the poll and the drain's cursor change once.

**Upgrading:**

- **A design-time factory in the context's assembly is made by `HoldAggregates` too**, given no arguments, as each migration
  that calls it runs: one that reads its arguments gets none there, so it configures the provider alone, as the docs' does.
- **Run `LeveeSchema.Upgrade` before a Host whose jobs declare a discard starts:** a job's end keeps the binding of the
  vendor's delivery that enqueued it, and a schema from before it keeps none, so such a Host doesn't start until it's
  upgraded.
- **Upgrade every process that works a queue before any that enqueues:** an earlier worker ignores a job's binding and
  runs it as it would have. A job or a process a delivery enqueued or started before the upgrade carries none either; let
  it drain, or cancel it, before relying on the hold.
- **A job or a process a delivery enqueues or starts that wrote outside the delivery's binding is now refused**
  `scope.violation` as it runs, and one that sends as another caller (a Composition service sending as the system) throws,
  as the delivery's own handler's does. Send what the delivery may do from the delivery, or as the platform's own work.
- **A unique job's key now includes the binding of the delivery that enqueued it:** an equal job enqueued by no delivery
  is another job.
- **`dotnet levee dev` refuses two projects that listen whose names it lists alike, ignoring case, a Host's and a web's
  included** (a Host `src/Acme.Site` beside a web `src/Site`), where it refused only two webs: dev runs each by that name
  (`dotnet levee dev Site`, `--port Site=`). Rename one of the projects.
- **`dotnet levee dev` refuses a Host that listens whose name has `__`**, which the variable `Levee__Hosts__<Host>` would
  split into sections, as it refused such a web. Rename the project without `__`.
- **Run the grants again before a write cancels a job** (`LeveeJobsSchema.Grants`, or what `dotnet levee db grants
  <app_role> --jobs-role <jobs_role>` prints): they make `levee_oxbow_cancel_job` and grant it to the app's role; until
  then `IJobs.CancelAsync` is refused, saying so.
- **An implementation of `IJobs` of the app's own (a test's fake) adds `CancelAsync`.**
- **Upgrade every process that works a queue before a write cancels a job:** an earlier one can run again a job a rescue
  let go before its cancel committed.
- **A job queued before the upgrade is cancelled by the platform's write alone**, unless it's a process (cancelled from
  the scope it was started in) or an unsealed operation's job with a declared discard (from the scope that keeps): what else was
  queued then records no scope it was authorized in.
- **The owner upgrades the schema, then the grants, before a polled source's Host starts on 0.11.0** (`LeveeSchema.Upgrade`,
  then `LeveeSchema.Grants`): a poll's fan-out takes the lease a running poll is held to and the cursors it listed, and a
  Host that polls doesn't start on an inbox without it. A node still on 0.10.0 fails its fan-outs once the schema is
  upgraded, and polls nothing until it's replaced; one on 0.11.0 polls every connection.
- **Every `Acts.ByKey` action's key changes once.** The vendor is sent a key made of the send id and the operation's scope,
  so a send made before the upgrade and sent again after it is a new act at the vendor. To upgrade without that, set
  `ProviderOptions.UnscopedKeys = true` where each keyed provider's options are set, deploy, then switch: pause what decides
  keyed sends, let every started send finish, reconcile or retire every intent already sent that could be sent again (a
  failed job, an operator's rerun), set it off on every node, resume (docs/providers.md, "Upgrading to scoped keys").
- **The owner upgrades the schema and grants** (`LeveeSchema.Upgrade`, then `LeveeSchema.Grants`): a Host with a keyed
  action, its keys scoped, doesn't start until `levee_vendor_key_secret()` is there and granted.
- **A keyed SDK call hands the SDK the key its call is handed:** `SendAsync(async (key, t) => await sdk.ChargeAsync(..., key, t), sendId, ct)`,
  in place of the send id.
- **An adapter's test reads the send id as `VendorSend.SendId`;** `VendorSend.Key` is what the vendor read. A test sending a
  keyed action with neither `AddLeveeVendorWire` nor `AddLeveePostgres` registers no secret, and its send is refused: register
  the wire.
- **A fixture that names no `Image` runs the app's `<LeveeDevPostgresImage>`**, where it ran `postgres:17-alpine`: an app
  that names one for `dotnet levee dev` and wants its tests elsewhere sets `LeveePostgresOptions.Image`. The property is
  read from the Test project's evaluation, so one named in a Host's project alone moves to `Directory.Build.props`.
- **A fixture on Postgres before 16 is refused as its container starts** (Levee's schema never ran there): an image the
  fixture names, or `<LeveeDevPostgresImage>`, moves to 16 or later.
- **Run Levee's schema upgrade for drains to read by passes** (`migrationBuilder.UpgradeLeveeSchema()`,
  `LeveeSchema.Upgrade(schema)`, or what `dotnet levee db schema` prints): it adds the pass's columns to
  `levee_event_cursor` and, last, the trigger that holds them. Until then a drain reads as before, below the oldest running
  transaction. The drain's role needs no grant again.
- **Going back to an earlier Levee, let a 0.11.0 worker end each drain's pass first:** an earlier worker that takes a
  drain in the middle of one is refused before it delivers anything. Clearing a pass by hand delivers it again from its
  start, regrouped: the owner, holding the drain's lock (events.md, The cursor), clears it whole in one statement,
  `update levee_event_cursor set pass = null, pass_txid = null, pass_id = null, pass_pending_txid = null,
  pass_pending_id = null where drain = '<drain>'`; the table refuses clearing `pass` while a position or a batch of it is
  left.
- **A drain's `BatchSize` under one is refused as the app starts.**
- **Hold a socket only once every process that works its source's delivery queue runs 0.11.0:** the owner upgrades the
  schema and grants, then those processes, then the Host that holds the source. A worker from before 0.11.0 takes a
  socket's delivery for a webhook's, and settles it `inbound.binding_changed` where its connection has no webhook key.
- **Levee's schema of 0.11.0 keeps connections' OAuth grants:** `migrationBuilder.UpgradeLeveeSchema()` as the owner, then
  Levee's grants. Nothing uses them until a provider authenticates by a connection's consent; a Host that has one doesn't
  start before both have run.
- **Levee.EntityFrameworkCore takes `Microsoft.AspNetCore.DataProtection`** (it took its abstractions), so a grant's key ring
  is checked as the Host starts; `Microsoft.Extensions.Hosting.Abstractions` moves to 10.0.15 with it.
- **An app scaffolded before answers a caller who isn't signed in 403 `access.unconfigured`** on its members'
  operations, where `new` now answers 401, and a member of another tenant `access.unconfigured`, where it now answers
  `access.denied`. To take the same: in the app's `AccessPolicy` (the Host's, or the Composition project's), after the
  member's grant, add `(var access, AnonymousPrincipal) => Error.Unauthenticated(...)` and
  `("member", Member) => Error.Forbidden("access.denied", ...)`, declare it (`[Refuses("access.denied",
  "access.unconfigured")]`), then `dotnet levee catalog --write`
  ([decision](docs/decisions/the-scaffolds-policy-answers-no-caller-401.md)).

### Levee
- **A delivery's binding is held through the jobs its handlers enqueue and the processes they start**, as they run:
  what their handlers or steps send, a job they enqueue next and a discard of their end included, refused
  `scope.violation` outside the scope, partition, parent or platform level the delivery was accepted under
  ([guide](docs/inbound.md#processed-as-the-connection),
  [decision](docs/decisions/a-deliverys-binding-held-through-its-jobs-and-its-poll.md)).
- **A poll's hook is held as a delivery's hook is:** a Composition service it calls that sends as its own is refused
  before that send runs, and so is one from a task a delivery's or a poll's hook left running
  ([guide](docs/inbound.md#polled)).
- **`IJobs.CancelAsync(jobId, ct)`:** a job or a process cancelled by the write that makes it pointless, from that write's
  handler and committed with it: one waiting never runs (`JobCancelled.Waiting`), a running one's cancellation token is
  signalled on whichever node runs it once the write commits (`JobCancelled.Running`). Held to the jobs of the write's
  own scope, as each was authorized; another scope's answers `JobCancelled.None`
  ([guide](docs/jobs.md#a-job-cancelled-by-a-write), [decision](docs/decisions/a-running-job-cancelled-by-a-write.md)).
- **A node that dies mid-poll no longer stops its source being polled for up to an hour (since 0.9.0):** a polled
  source's fan-out is unique within its `every`, not for as long as one runs, so one stranded `running` by its node's
  death no longer blocks every later one until Oxbow rescues it (an hour by default). A connection whose poll was
  stranded the same way is polled again once that poll's lease lapses, not once it's rescued; still never by two at once.
  Two fan-outs that overlap sweep only a cursor that hasn't changed since they listed, never one a later poll made.
- **A Test project carries `<LeveeDevPostgresImage>` into its run** (its runtimeconfig), where `LeveePostgres` reads it.
- **`IAdmission.ListsAsync` and `ListingContext`:** an admission leaves out of a listing (`GET /ops`, MCP's
  `tools/list`) what it would refuse the caller whatever the input (a suspended tenant's key, an operator no longer
  kept). Asked once per listing with every operation the policy listed, all admissions in one read-only unit of work at
  the caller's own scope, so a long catalog is one transaction; nothing opens where no admission answers. It only hides:
  a call is judged as before ([decision](docs/decisions/a-catalog-listed-through-the-apps-admission.md)).
- **`[Adapter(TakesCredentials = true)]` and `ICredentialHandover`:** a sealed credential handed to what isn't an HTTP send
  (a CLI's environment, a socket's handshake), in the marked adapter's own call, the members it uses selected and judged
  first: in a process's long step by its row's key, read as the step's caller in a short transaction of its own that holds
  the run's attempt and the table's isolation and has ended before the adapter uses it, handed only to that step's adapter
  while it runs; in an `External` operation's handler, as that operation loaded it. Told to `ICredentialOpenings`, whose
  `CredentialOpening` names the `Adapter` and the long `Step`. A long step's result that carries a handed secret is refused
  before it's recorded ([decision](docs/decisions/a-credential-handed-to-what-isnt-http.md)).
- **`InboundSignatures.Ed25519`:** a vendor that signs with Ed25519 (Telnyx, Discord's interactions) verified over its
  timestamp, its separator and the raw body, `Ed25519(envelope, material, now, signatureHeader, signatureText,
  timestampHeader, separator, tolerance)`, in a window (5 minutes unless given another), any of the connection's public
  keys verifying while one rotates, a key that isn't one matching nothing; `Ed25519(publicKey, signature, parts)` for a
  message built otherwise. `InboundSignatureText` says how the vendor writes its signature (base64 or hex), and
  `InboundKeyText.Hex` reads a public key issued as hex. .NET has no Ed25519, so core verifies with its own, verification
  alone, held to RFC 8032's vectors and Wycheproof's corpus and as strict as libsodium, with no package
  ([decision](docs/decisions/ed25519-webhook-signatures.md)).
- **A vendor's socket held open, by one node at a time:** `o.HoldFrom<TRoot>(where)` and `o.HeldBy<TPort>(term, queue)` on
  `AddLeveeInbound`, `TPort` a port of the app's over `IInboundSocket`, marked `[Port(RunsLong = true)]`, whose adapter
  connects with the connection's credential (`ICredentialHandover`), hands each envelope to `InboundSocket.AcceptAsync`,
  acknowledged only once it's kept, and reconnects until its term ends. A supervisor starts, replaces and succeeds holders,
  each a long step on the holders' own queue, and sweeps claims no root names. Registration refuses a socket from settings,
  one named by its body's hash, a port not marked to run long, a term outside a minute to a day, and a holders' queue any
  source delivers on; a Host whose socket port isn't bound, or whose root is isolated under a parent, doesn't start
  ([decision](docs/decisions/a-vendors-socket-held-for-a-term.md)).
- **A held socket's long step is handed its own connection's credential alone:** asking for another's is refused.
- **`[Port(RunsLong = true)]` and `ProcessContext.LongStepAsync<TPort, T>(name, run, ct)`:** a process's
  step that runs for minutes outside the platform (a CLI, a build, a model's loop), outside any transaction, its adapter
  resolved for the step alone and disposed as it ends, the run kept alive as it goes and cancelled with it, rescued from a
  dead node, its result recorded and replayed as a step's is. What it changes in the platform is still an operation it
  sends. It refuses, before it acts, a start inside an operation's call, a port not marked to run long (a set, a
  repository) and a result declaring a `[Secret]`, sealed process or not
  ([decision](docs/decisions/a-step-that-runs-for-minutes.md)).
- **A user's consent, kept for the connection:** `OAuthGrant`, a value of the app's connection aggregate made with
  `OAuthGrant.New()` as the row is (a `uuid` column `AddLeveeConventions()` maps), whose tokens Levee keeps sealed in its own
  store, never on the row. A grant replaced, or its row removed, is disconnected in the same operation, or the save is
  refused; a row made again under the same key starts with no consent.
- **`provider.consent_required`** (the connection's grant can't be sent with: never consented, disconnected or spent) and
  **`provider.consent_superseded`** (a code delivered before, or a consent changed during the call).
- **LEVEE150, LEVEE151:** a refresh token or an authorization code exchanged by a form of the app's is refused; Levee
  exchanges both.
- **A delivery from a vendor's socket held open is processed as a poll's is**, with its connection's root and `where`
  but no webhook key.
- **An `OperationFailedException` a handler lets go is its result**, held to its contract and rolled back as a returned
  failure is, and a subscription's handler that throws one ends with its error, held to its contract, rather than `internal`.
- **A node that dies mid-supervision no longer holds up its held sockets' replacement:** a held source's supervisor is
  unique within a lease, not for as long as one runs. A supervisor stranded `running` by its node's death blocked every
  later one until Oxbow rescued it (an hour by default), so a dead holder's connection waited that long to be held again,
  not a lease.

### Levee.EntityFrameworkCore
- **`HoldAggregates<TContext>` builds the model from the context's design-time factory** in its assembly, so a
  column a provider plugin maps (pgvector's `UseVector`) no longer stops the migration that holds the aggregates. A
  context with no factory is built on the bare provider as before; one whose model needs a plugin is refused, naming the
  factory as the fix ([guide](docs/postgres.md#migrations),
  [decision](docs/decisions/aggregates-held-on-a-model-with-a-provider-plugin.md)).
- **`levee_vendor_key_secret`:** made once with the schema, read by the runtime role through `levee_vendor_key_secret()`
  alone; a start check for a Host with a keyed action.
- **A long step's handover reads its one column as the step's caller**, the table held for share and its isolation proven
  (Levee's own policies, `EnablePlatformOnly`'s included) in that transaction.
- **`levee_event_cursor` keeps a drain's pass** (`pass`, `pass_txid`, `pass_id`, `pass_pending_txid`, `pass_pending_id`),
  its trigger refusing a worker from before 0.11.0 while one is open, as `levee_event_replay_take` does; a 0.11.0 worker's
  replay waits on a pass's batch in flight.
- **The inbox holds a socket's term:** its claim's end of term (`held_until`), no lease live past it, a fence its
  credential's read holds, and the supervisor's due holders and sweep; an inbox from before it doesn't start a Host with a
  held source.
- **The grant store's read says whether a refresh token is kept, and a grant with none is retired once it's refused or has
  ended; a refresh's end says whether the consent changed since its claim:** `levee_oauth_grant_read`,
  `levee_oauth_refresh_begin` and `levee_oauth_refresh_end` change in place within 0.11.0's schema.
- **Connections' OAuth grants, kept between nodes:** `levee_oauth_grant` and `levee_oauth_code`, which the runtime role
  holds no privilege on, reaching them only through Levee's writers, each held to its transaction's scope and refusing a
  platform's or a parent's. Every token is sealed under the app's Data Protection key ring before the store sees it,
  bound to its database, row, scope, provider, consent and part. A consent's generation only grows; a refresh is claimed
  and committed before anything is exchanged and ended only under its live claim, so a lease that ran out writes nothing
  and its refresh token, which may have reached the vendor, is never handed out again; an authorization code is recorded
  as spent before it's handed over, and its consent's end is fenced by any newer consent or disconnect; a disconnect
  commits or rolls back with its operation's write.
- **A Host keeping grants starts only on what keeps them:** Levee's schema of 0.11.0 and its grants, the runtime role
  reaching neither table nor in a predefined role that reads every table; a key ring that's Data Protection's own and seals
  what it opens; and, outside Development, the ring kept in a repository every node reads, under an application name of
  the app's, not its directory.
- **The inbox keeps a vendor's socket held open by one holder at a time** (what a held connection, Slack's Socket Mode or
  Discord's gateway, is accepted under): `levee_inbound_socket` keeps each connection's claim and the cursor its envelopes
  committed, and `levee_inbound_socket_accept` keeps envelope after envelope under one claim, each with the root held, as
  a webhook's delivery is kept. A successor takes the claim over once the accepts in flight under it commit; from then a
  superseded holder's accept keeps nothing and is answered nothing it could acknowledge, a duplicate included. A
  delivery's `via` admits `socket`, processed with its root and `where` but no webhook key. The next
  `LeveeSchema.Upgrade` and grants install it; a Host with a held socket's source doesn't start until both have run.
- **A grant is its row's:** on a root every subscope of a partition shares, one consent is sent from every subscope and a
  disconnect or replacement in any holds in all (each subscope kept a grant of its own). A grant on a root that isn't
  isolated by scope or by partition, or asked from a scope spelled other than the row's owner, is refused. A row handed
  another row's grant value is removed or regranted only once its own grant is disconnected.
- **The grant store's answers are a closed type:** `levee_oauth_grant_decide`, answering `levee_oauth_verdict`, replaces
  `levee_oauth_grant_read`, `levee_oauth_refresh_begin` and `levee_oauth_refresh_end`, and the consent and disconnect writers
  take the row's table, key and grant; within 0.11.0's own schema, so nothing upgraded from 0.10.0 changes.

### Levee.Oxbow
- **A job or a process a delivery enqueued or started keeps the delivery's binding**, in its envelope and its end.
- **A job's row keeps the scope it was authorized in** (`levee:target`): an operation scoped by its input, or the
  platform's job enqueued from a tenant's write, is where its input or its target points, not where its enqueuer was.
  A job runs only there: one whose row says otherwise is refused, not run.
- **A job a rescue let run again before its cancel committed isn't run:** it ends cancelled.
- **A drain isn't held back by a transaction held open:** it reads in passes, each up to a snapshot it takes as it opens,
  and a transaction running then (a job's handler waiting on a vendor under its attempt's lock) is read by a later pass
  once it commits, never skipped. `levee.events.held` stays 0 once the schema is upgraded
  ([decision](docs/decisions/a-drain-not-held-back-by-a-vendors-wait.md)).
- **A held socket's supervisor and holders:** a periodic job per held source on its delivery queue, and a job per
  connection's term on its holders' queue, alive by its long step's heartbeat.
- **A process's long step heartbeats as often as Oxbow writes one** (a tenth of `RescueStuckJobsAfter`, at most every 30
  seconds), and is handed the run's token whatever the process passes.

### Levee.Client
- **`SendAsync(operation, key, ct)` sends a write under the caller's own idempotency key**, kept across its retries, so
  a write resent after its answer was lost gets the first one's. A key a header can't carry intact, or any key on a
  client with `IdempotencyKeys` off, is `idempotency.invalid_key` before it's sent.

### Levee.Web
- **A fragment is held by the web's sign-in as a page is.** A session that ends on a fragment's request (its refresh
  refused, its lifetime over, its cookie no longer holding, or no access token in it) sends the browser to sign in again
  and back to the page it was on, as the page's own request does: htmx is answered 401 with `HX-Redirect` to
  `/_levee/sign-in?returnUrl=<the page>` (`LeveeSignIn.SignInPath`, mapped by `MapLeveeSignIn`), where it was told to
  reload with the cookie already cleared and so showed the page as no one. A live page's stream opened on an ended
  session is answered `levee:sign-in`, and its recheck 401 with where to sign in, on whichever replica it lands; the
  runtime goes there and back. A refresh answered with no access token ends the session rather than send it on as no one
  ([decision](docs/decisions/a-fragment-held-by-the-webs-sign-in.md)).
- **A live page's push carries a token that holds.** Under `AddLeveeSignIn`, a stream pushes nothing once its session's
  token is due a refresh it can't make: it ends there, the browser opens it again, its request refreshes the session, and
  the page is brought up to date. It used to push with the token it opened with until the platform refused it and closed
  the stream for good.
- **A form sent again after its answer was lost gets the first answer:** `HxForm` carries an idempotency key, kept
  across its own 422, and a signed-in visitor's post sends its writes under it, with no change to the post fragment.
- **A signed-out visitor's write through a web is no longer refused:** the web's `LeveeClient` sends it with no
  idempotency key, which the platform refuses from an anonymous caller (`idempotency.invalid_key`), and sends it once,
  never retried; a signed-in caller's write still carries its key and is retried under it
  ([decision](docs/decisions/a-signed-out-visitors-write-goes-with-no-key.md)).

### Levee.Http
- **An idempotency key for a vendor account several tenants share:** two tenants' equal send ids reach the vendor as two
  keys, an HMAC of the send id and the scope under the installation's secret, a 36-character UUID that says nothing of
  either; one send id in one scope is one key on every node, run and release. A key in a body's member is carried there by
  Levee, every other byte as written. `ProviderOptions.UnscopedKeys` keeps keys as before for an upgrade's deploy.
- **A send id that isn't well-formed text is refused** by `WithIdempotencyKey` and the SDK's keyed `SendAsync`
  (`ArgumentException`): an unpaired surrogate is written as U+FFFD, so two such send ids would be one key.
- **OAuth's authorization-code and refresh-token grants:** `AddLeveeAuthorizationCode<TSettings>(s => new AuthorizationCodeClient(...))`
  on a provider; the adapter takes `AuthorizationCode<TClient>` to `ConsentAsync` (the code recorded spent before it
  leaves, so a callback delivered twice exchanges it once) and `DisconnectAsync`, and sends
  `WithCredential(ProviderCredential.Granted(connection.Grant))`. Every send reads the grant from the store; an ended or
  refused token is refreshed by one node at a time, its claim committed before the form leaves and ended on no caller's
  time; a 401's retry is under the consent the call read, or not sent. A refresh that may have reached the vendor with no
  usable answer is spent, never sent again. The token endpoint's pipeline is Levee's alone, its transport reusing no
  connection and answering no challenge, and held to the origin the Host started with: settings that move it are refused
  before a code or refresh token is spent.
- **Levee's start checks run where a provider keeps grants** whether or not `AddLeveePostgres` registers its runner.
- **A vendor's SDK on a provider's pipeline:** `ProviderClient<T>.Transport()` is handed to the SDK (its `HttpClient`, or
  returned from its HTTP client factory, as AWS's asks), and each SDK call is made in an action,
  `SendAsync(t => <the SDK's call>, ct)`, or `SendAsync((key, t) => <the SDK's call with key>, sendId, ct)` where it's keyed,
  the SDK handed the key Levee makes of the send id: its one request has the
  provider's timeouts, retries, failures, billed record and logs. Whatever Levee doesn't answer is handed back to the SDK
  to read, its trailers included; a 401 is `provider.credential_refused`, a redirect `provider.unexpected_response`. A request outside any action,
  a second in one call (the SDK's own retry), or an SDK call of an `Acts.Once` action is refused before anything leaves
  ([decision](docs/decisions/a-vendors-sdk-on-a-providers-pipeline.md)).
- **An answer to HEAD keeps its `Content-Length`**, past `MaxAnswerBytes`: it's the object's, not a body.
- **`StreamAsync<T>(request, ct)`: a vendor's answer read as it arrives**, its server-sent events each read into the
  vendor's record, answered as a `ProviderStream<T>` to enumerate once. `StreamAsync(request, read, ct)` with
  `reply.Events(e => ...)` reads events by name, each answering an `EventRead<T>`: an item (`e.Read<T>()`, with `Map` and
  `Bind`, or `EventRead<T>.Item(value)`), `e.Skip()`, `e.End()`, or a failure, any `Error` (`e.BrokeOff(why)`,
  `e.Unexpected()`); `e.DataIs("[DONE]")` compares a sentinel, and `endsWithEvent: true` is for a vendor that always ends
  with a last word.
- **A streamed answer is sent again only before its first byte**, by Levee's retries, a handler of the provider's or a
  credential had again alike, then held to `ProviderOptions.StreamIdleTimeout` (30 s)
  and `MaxStreamBytes` (16 MiB) in place of the call's total timeout and `MaxAnswerBytes`, which still bound its refusals.
  It asks for `text/event-stream`. A failure mid-stream is thrown as `OperationFailedException` with Levee's code
  (`provider.unavailable` for a break, a silence or a cut-off; `provider.unexpected_response` past the cap or for an event
  its read refuses). Its call's span and log carry its events and bytes, never its data.
- **A read that opens a stream's events and answers something else is refused** at run time: nothing would read them.
- **An attempt is a call's one hand-off where its action may not be sent again:** a billed action and one done once are
  retried only before the wire, and a handler that hands one attempt to the wire
  twice is refused there; what's read whole, a streamed answer, a request someone else built and what each send did at
  the wire are one send path's, settled before streaming, a vendor's SDK and OAuth's grants build on it.
- **Whether a connection's OAuth token may be sent is one decision, the store's:** every send, wait, 401 retry and refresh's
  end is decided with the grant held, against the consent the call holds and the grant's state, and a send carries only a
  token the store chose. Each attempt is asked again as it's handed to the wire, a retry's included, so a reconnect or a
  disconnect committed before then holds for it on every node. A refresh's end the store never answered sends nothing
  (it sent the former account's token after a reconnect); a disconnect after a call read the grant answers
  `provider.consent_superseded` on every node (it answered `provider.consent_required` on another); a refresh claimed as a
  call runs out is ended on its own, the call answering `provider.unavailable` on time and the next sending what it got.
- **Whether an attempt may go on the wire is decided once, directly before the transport,** from what the call holds:
  past any handler of the provider's or wrapper of its primary handler, a request leaves only within its attempt and its
  call, before its total timeout, its attempt's and its job's deadline on the provider's clock (a timer that hasn't fired
  yet no longer lets it through), uncancelled by its caller whatever token a handler forwards, and never once its
  streamed answer's first bytes arrived, which is now told there, so a wrapper of the primary can't send an opened stream
  again. A handler that sends after its attempt or call returned, hands a call to Levee's retries twice, or sends
  synchronously is refused before anything leaves; a refusal of the credential is sent again only where the vendor
  answered it at the wire ([guide](docs/providers.md#what-an-attempt-is)).
- **An SDK's request is held to its action:** sent under the action's cancellation and ended with it whatever token the
  SDK passes, refused once its call's total timeout has run, and its answer handed back keeps the request it made
  (`RequestMessage`) ([guide](docs/providers.md#a-vendor-reached-by-its-sdk)).

### Levee.Mcp
- **`tools/list` asks the caller where only an admission answers listing**, and answers `cacheScope: private`, as it
  does where the policy answers it.

### Levee.Cli
- **`dotnet levee dev` gives each Host and the Tool every listening Host's URL as `Levee:Hosts:<Host>`** (the variable
  `Levee__Hosts__Api`), its own included, beside every web's `Levee:Webs:<Web>`, chosen as a web's is: where it listens
  this run, else where dev last gave it, else its `launchSettings.json`'s, unless dev gave that port to anything else. A
  gateway calling the API, or a worker calling the platform, reads it instead of a port typed into its settings
  ([decision](docs/decisions/dev-gives-each-host-every-hosts-url.md)).
- **An `--acts once` adapter's scaffolded test holds on a loaded machine:** its `Calls:TotalTimeout` is 2 seconds, not
  0.2, and it waits 2.1 before sending again. Its second ask must land inside the first's whole timeout from the
  hand-off to be in flight; a stall of a fifth of a second between the two asks took it past, so its read found none and
  it sent again, failing the test now and then. Levee kept its promise each time.
- **`generate adapter` refuses a port method answering a stream** (`Task<Result<IAsyncEnumerable<T>>>`), naming the
  hand-written shape (an action answering `ProviderStream<T>` from `StreamAsync`), where it wrote an action answered
  whole, which would wait out the vendor and read the stream at once.
- **`generate operation --result` takes C#'s keyword for a scalar** (`int`, `string?`, `IReadOnlyList<long>`,
  `IReadOnlyDictionary<string, decimal?>`), declaring nothing for it; a lowercase name that isn't one, a keyword given
  type arguments and a type nullable twice are refused.
- **`new`'s scaffold answers a caller who isn't signed in 401 on what needs one, and a member of another tenant 403
  `access.denied`**, its `AccessPolicyTests` holding both
  ([decision](docs/decisions/the-scaffolds-policy-answers-no-caller-401.md)).
- **`new --web` installs the webs' packages before its build** where Node.js runs Vite and pnpm (or corepack) is there,
  as `dotnet levee dev` installs them, so the first build holds their scripts to the rules rather than warning they
  didn't run.
- **`new`'s next steps name `dotnet levee dev`** to run the app, with a web or without, not `dotnet run`.

### Levee.Testing
- **`VendorSend.SendId`:** the key the action was handed; `AddLeveeVendorWire` registers a fixed secret for an adapter's test.
- **`LeveePostgres` on the app's development Postgres:** `LeveePostgresOptions.Image` defaults to the image
  `dotnet levee dev` runs, so an extension the app's image carries (pgvector) is there in its tests
  ([the decision](docs/decisions/tests-on-the-apps-dev-postgres.md)).
- **An image on Postgres before 16 is refused as its container starts**, naming where it was named, rather than failing in
  Levee's schema.
- **`VendorSocket`:** a vendor's push socket faked on loopback, for an app's socket adapter's test: started alone
  (`VendorSocket.StartAsync`) for its Host's holders to run on their own, or registered (`services.AddLeveeVendorSocket()`)
  for a test to hold a connection's term itself (`HoldAsync`), playing the vendor on each connection the adapter opens.
- **`AddLeveeVendorWire("<provider>_authorization_code")`** fakes a token endpoint a user's consent is exchanged at.
- **`VendorWire.Streams(status, events => ...)`**: a streamed answer faked, `Event(record, name)` or `EventData(json, name)`
  in order, then its end, `BreaksOff()` or `GoesIdle()`; its status credited as any answer's (LEVEE127).

### Levee.Analyzers
- **LEVEE004 refuses SQL that sets `levee.job_bound`**, the binding a job's end keeps.
- **LEVEE022 refuses SQL that calls `levee_<prefix>cancel_job`:** a job is cancelled through `IJobs.CancelAsync`, from a
  write's handler. LEVEE117 and LEVEE018 name cancelling among what a check doesn't do and what `IJobs` does.
- **LEVEE152:** a credential is handed only to an adapter marked for it: `ICredentialHandover` taken in its constructor,
  handed to itself (`this`) into its own code, never made a delegate.
- **LEVEE153:** what's handed stays in the call it's handed to: never returned, kept beyond its body's locals, handed to a
  delegate it didn't make, or put in an error or an exception.
- **LEVEE142** holds `IInboundSocket` as it holds a port marked to run long: never held or called outside a long step.
- **LEVEE142:** a port that runs long is called only from a long step, with the token it was handed, which a helper it's
  handed to is handed beside it: held nowhere (a
  member, a local, a lambda's or local function's capture, a factory's answer, a locator, an adapter made by hand), never
  made a delegate.
- **LEVEE143:** a long step calls a port marked to run long through an adapter of its own (no set, repository, singleton,
  shared adapter or hand registration), directly, from a process no other project derives from; the catalog publishes its
  result for `levee diff`.
- **LEVEE144:** a long step's result carries no secret.
- **LEVEE023 allows the transport handed straight to a vendor's SDK and nothing looser**: kept, used or handed to anything
  else it's refused. An SDK call is a send, held to an action, its key to the key language, never `Acts.Once`, and
  `Error.Unavailable` in it only with the vendor's wait.
- **LEVEE023 holds a streamed answer's events to the vendor's records** (`StreamAsync<T>`, `reply.Events<T>()`,
  `ProviderEvent.Read<T>`), and an event's read, with a message of its own, to answering a vendor's break with
  `e.BrokeOff(...)`, not `Error.Unavailable`.
- **LEVEE023 finds a send by the action the compiler names**, not by the name `SendAsync`, so a send of another shape is
  held the same, and its message names the method called; a vendor's body is a send's that reads a 2xx as its record.
- **LEVEE127 credits a status a test answers on a vendor's wire by any of the wire's ways of answering**, not by name.

### Docs
- [Jobs & processes](docs/jobs.md#a-job-cancelled-by-a-write) gains "A job cancelled by a write"; `docs/Examples` keeps
  a reminder's job and cancels it when the reminder is called off. [Security](docs/security.md) says what the app's role
  may cancel.
- [What a caller is shown](docs/security.md#through-the-apps-admissions) has an admission's listing; the operator
  admission in [Postgres](docs/postgres.md) answers it.
- [A tenant's vendor connection](docs/connections.md#handed-to-what-isnt-http) shows a credential handed to a CLI from a
  long step, and from an `External` operation's handler.
- **[Signed with Ed25519](docs/inbound.md#signed-with-ed25519):** a Telnyx source and its registration, Discord's
  interactions as a hand-written route, and a source tested against a vector signed apart from the app where the vendor
  publishes none.
- [Webs](docs/web.md#signing-in) says what each request is answered when its session ends, and
  [Live pages](docs/web.md#live-pages) that a push carries a token that holds.
- [A vendor's deliveries](docs/inbound.md#a-held-socket) shows a socket held open, and [Testing](docs/testing.md) its fake.
- [Jobs](docs/jobs.md#a-step-that-runs-for-minutes) shows a step that runs for minutes: the port, the process, the CLI's
  adapter, and what it does when rescued or cancelled.
- [Vendor calls](docs/providers.md#a-vendor-reached-by-its-sdk) shows S3 reached by AWS's SDK.
- [Vendor calls](docs/providers.md#a-streamed-answer) has a streamed answer: its send, its bounds, its failures and its test.
- [Clients](docs/clients.md#a-typed-client) says what a caller's key answers and refuses;
  [Failures and 422](docs/web.md#failures-and-422) what a form sent twice gets, and a button's.
- **[Roadmap](docs/roadmap.md):** 0.12.0 takes what 0.11.0's release audit left for a design of its own: LEVEE142
  held to every way a long step's port is reached, a live push held to the session as it is now, and an authorization
  code exchanged exactly as registered.
- **The brief, tightened:** the same shapes, conventions and fixes in fewer words (each need's shapes, the rules'
  fixes, the error codes, the shape of an app, an operation's path and every kind of failure), its introduction a
  line a paragraph, leaving room under its size and its index's for what's next.
- [Vendor calls](docs/providers.md#what-an-attempt-is) says what a call and an attempt are, and who sends one again.
- **A release's site links main's files on GitHub at its own tag**, as its relative links already did: its quickstart's
  changelog, its roadmap's earlier releases.

### Repository
- **The grant ledgers' conformance kit** (`src/Shared/OAuthGrantLedgers.cs`) checks every ledger Levee ships through what a
  send uses, on two nodes over one store: Postgres's across two hosts as the runtime role, and an in-memory one.
- **Tests that failed now and then under load hold what Levee promises, not a timing or a coincidence:** `LiveTests`
  answers a recheck as it's written, as a browser does, where an answer from the test's thread could miss the next 50 ms
  recheck, which rightly ended the stream unanswered. `SquadTests`' marked column and `PipelineTests`' two secret-input
  job tests look for the secret quoted, its quotes escaped or not, or the whole tax id, not for four digits that the hex
  of a tenant or an id beside it can hold.
- **`HeldSocketTests`' killed holder dies mid-supervision every run:** its supervisor is held waiting on the source's lock
  as its node is cut, so the replacement is proved with a supervisor left running, which CI hit only now and then.
- **A process cancelled mid-write is seen cancelled wherever it hears its token:** the cancel commits once the step's
  write does, so a run can hear it while that step's result is still being recorded, before its wait between writes;
  `JobCancelTests`' mid-write case asserted it was heard only in that wait, and failed now and then under load. Levee
  kept its promise each time: the cancel waited for the write, and the run ended cancelled without sending its second.
- **A provider test hears only its own trace's spans:** the provider and vendor-trace tests that listened to every span
  of Levee's (and asserted one by name) took a span of another test running at once; each now holds to its own root's
  trace, as `Traced` does, so `Levee.Tests` no longer fails now and then on a span that isn't its own.
- **A trial runs in fresh `NUGET_PACKAGES`, `NUGET_HTTP_CACHE_PATH` and `DOTNET_CLI_HOME`** ([releasing](RELEASING.md)):
  the SDK's tool-resolver cache otherwise runs a local build of the version a published trial is of.
- **An upgrade from 0.10.0 is tested:** `ReleaseUpgradeTests` brings what v0.10.0's CLI printed (`db schema --jobs`,
  `db grants app --jobs-role jobs`, `db drain drain`) up to this release's installation, and a drain started on it reads
  past a running transaction once upgraded, as the role 0.10.0 granted.
