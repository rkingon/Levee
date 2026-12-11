# Changelog

## 0.12.1 (2026-12-10)

What 0.12.0's published trial found, answered. The brief's index names each shape 0.12.0 added, a seeded tenant's first member and a vendor's stand-in among them, and no page sends a reader to Levee's source: `dotnet levee docs` opens the decisions a page links and what has moved, and reads the changelog at the release's own tag. An upgrade is the steps every app runs, in order, on Deploying; from 0.12.0 there's no migration, since 0.12.1 changes no SQL, and a 0.12.0 Host runs beside a 0.12.1 one. A child its converter can't read no longer holds back its siblings' poll, a child's `where` may read its version, and a refused poll's back-off is answered as an accept's. Levee's own refusals at the token endpoint carry no OpenIddict page, the start's refusal of an aggregate's unheld tables gives one fix in the schema Levee is in, and the pages say what a read-only partition's writes are answered, how a webhook's record takes a member the vendor may leave out, how a provider's stand-in is trusted in development, and how the docs' Tool seeds a tenant's first member.

**Upgrading:**

- **An upgrade's steps, in order, are on [Deploying](docs/deploying.md#upgrading):** the tool and the packages to one
  version (`dotnet nuget locals http-cache --clear` where a restore answers `NU1102`), what the release's notes ask of
  the app, the release's migration, the Tool as the owner before any Host rolls, then the Hosts. From 0.11.0, one
  migration upgrades Levee's schema then holds the aggregates again; from 0.12.0, there's none.

### Levee
- **A refused poll whose back-off can't be written is answered as an accept is:** `Failed`, its claim given up for the next
  tick, rather than an exception out of the poll; and one whose child changed while it read is `Lost`, with nothing backed off.
- **A webhook's payload that doesn't read names both fixes:** a default on a member the vendor may leave out
  (`string? Phone = null`), or the vendor's naming.
- **Revoking or demoting a partition's last top-role holder says what it would leave:** no one holding the top role, which
  `scope.last_owner`'s reference says too, its last member's revoke included.

### Levee.EntityFrameworkCore
- **A child's `where` may read its version:** a root polled per child whose child's `where` reads the aggregate's `Version`
  (`xmin`) lists and polls it, where it failed the whole fan-out.
- **The start's refusal of an aggregate's unheld tables names the schema Levee is in:** `UpgradeLeveeSchema("<schema>")`,
  `HoldAggregates<T>("<schema>")` and `dotnet levee db grants <app-role> --schema <schema>`, where an installation isn't in
  `public`.
- **The brief's index names a seeded tenant's first member** (`LeveeOwner.GrantMembershipAsync` in a verb of the Tool's).
- **A child its converter can't read no longer holds back its siblings' poll:** a root polled per child reads a row through
  the model's mapping only once its query (query filters and `where`) takes it and its owner fits, so a retired row holding a
  value its converter refuses stops no other child ([decision](docs/decisions/a-child-a-converter-cant-read-holds-back-its-siblings.md)).
- **The start's refusal of an aggregate's unheld tables gives one fix for any installation:**
  `migrationBuilder.UpgradeLeveeSchema()` then `migrationBuilder.HoldAggregates<YourDbContext>()` in the owner's migration,
  then the runtime role's grants. It named the upgrade for an installation from before 0.9.0 alone, which a 0.11.0 one
  keeping OAuth grants needs too ([why](docs/decisions/the-trigger-checks-fix-for-an-earlier-installation.md)).

### Levee.AspNetCore
- **`AddLeveeDevelopment()`'s reference says what it does with another request:** no result and no forwarding, so as the
  default scheme it's the only one read; a Host on Levee.Identity takes the provider's tokens alone, a command line's
  person signing in as a device does ([why](docs/decisions/development-authentication-beside-levee-identity.md)).
- **The brief's development sign-in says it's never beside Levee.Identity,** where a command line signs a person in as a
  device does (`LeveeDeviceSignIn`).

### Levee.Identity
- **Levee's own refusals at `connect/token` and `connect/authorize` carry no `error_uri`:** a client asking for an access
  word it wasn't registered for, a refresh after its sign-in ended and an account the sign-in decision refuses keep their
  `error` and `error_description`, and no longer point at OpenIddict's generic ID2024 or ID2015 page. OpenIddict's own
  refusals keep theirs ([why](docs/decisions/levees-own-token-refusals-carry-no-openiddict-page.md)).

### Levee.Http
- **`ProviderRequest.Get`, `Delete` and `Post` of a path say so** in the API reference, which read them as a tenant's
  endpoint's.
- **A send whose token couldn't be had names which:** its client-credentials token, or its OAuth grant's.
- **A sealed credential that doesn't open names a restored or renamed database** among its causes.
- **The brief's index names a provider's stand-in on a developer's machine:** https under a development CA its handler trusts.

### Levee.Cli
- **The brief's index names each shape 0.12.0 added:** a cursor per child, a status polled by its age, one source over
  several roots, a sign-in ended for every client, `scope=`, an organization's own server, the platform administering an
  organization and its first owner, a partition's read-only rows, and `QuotaBy.Parent`.
- **`dotnet levee docs` opens a decision** as a page links it (`decisions/a-read-only-partition.md`) or as the site
  serves it (`decisions/#<its title's anchor>`), and `dotnet levee docs decisions` lists them.
- **The brief and a new app's `AGENTS.md` no longer send an agent to Levee's repository** for a shape a page shows too
  little of: it reads the section whole and what it links, then names what's missing as Levee's gap.
- **The brief's `[SignedIn]` records give a credential's kinds their access words** (`IReadOnlySet<string> Access`,
  `IAccessLimitedPrincipal`), as LEVEE044 takes them: a platform's, a client's and an organization's client's.
- **`dotnet levee docs` opens a link to what has since moved** where the site sends it (a decision a release listed under
  Why not, a page renamed), keeping the fragment of a page moved whole, and a status's heading on the decisions page lists its
  decisions.
- **A page's link to the changelog names the release's tag** in the tool, as on the site, so an upgrade reads the notes of
  the version it's moving to rather than `main`'s.
- **`dotnet levee --version`** prints the tool's version, as `dotnet levee version` does.

### Docs
- **The pages no longer point at Levee's source:** the docs' Tool's files (broken links on the site), the Postgres
  fixture, the sample app's adapter and its test, LEVEE023's shared source.
- **Postgres & RLS: what a partition's write to a read-only partition table is answered:** an insert `scope.violation`,
  a tracked update or delete `store.stale`, a set-based one no row.
- **Postgres & RLS shows the docs' Tool's `first-member` verb,** compiled: a seeded tenant's first member,
  `LeveeOwner.GrantMembershipAsync` in the owner's own transaction, run with `dotnet levee dev tool -- first-member
  <tenant> <subject>`.
- **The docs' Tool's `first-member` seeds only a tenant with no member and no parent whose members it inherits,** and a verb
  short of an argument is refused before any deploy step runs.
- **Inbound:** a source over several roots polls each whole unless `PolledPer` names it, read by `InboundPoll.Root`; which rows
  are a root's children is its query's answer against the key as stored, a name's converter writes back the value it read,
  and a query filter reading another table isn't held until the page commits; a member whose absence rejects a payload is
  a constructor parameter without a default, or a `required` property.
- **Deploying:** Hosts on Levee.Identity share one public origin (or name one issuer, `o.Issuer`), or each refuses the
  other's tokens.
- **Sign-in, from the scaffold:** a production Tool references `Levee.Oxbow` for the queue's schema and grants.
- **Connections:** each consent in a test takes a code of its own; Providers links a vendor's stand-in.
- **Aggregates:** an aggregate's version is Postgres's `xmin`, which a query compares by `==` and `!=` alone.
- **Two decisions of one title are each linked at their own anchor** on the site (the held one at `-1`, as the tool opens
  it): a link to the earlier, and the later's "supersedes", no longer land on the later.
- **A member a webhook's payload may leave out has a default** (`string? Phone = null`); without one the delivery is
  rejected `inbound.unreadable` though answered 2xx, so a test asserts how it ended
  ([decision](docs/decisions/a-member-a-webhooks-payload-may-leave-out.md)).
- **The inbound page's `Oxbow.DataProtection` XML pastes as it stands:** no `--` in its comment, its version 1.0.0
  ([decision](docs/decisions/the-inbound-pages-package-xml-pasted-as-it-stands.md)).
- **A provider's stand-in in Development** is https under a development CA its `SocketsHttpHandler` trusts, named in
  `appsettings.Development.json` alone ([decision](docs/decisions/a-providers-stand-in-in-development.md)).
- **[Sign-in, from the scaffold](docs/sign-in.md#from-the-scaffold), step 5:** a production deploy's Tool also makes the
  roles, the queue's tables and the runtime roles' grants, which the scaffold's leaves to `dotnet levee dev`
  ([why](docs/decisions/the-scaffolds-tool-on-levee-identity-in-production.md)).
- **[Testing](docs/testing.md#you-write) shows a test's own operation,** declared in the Test project and added in the
  fixture's `ConfigureTestServices` with `services.AddLeveeTestOperations()`, compiled
  ([why](docs/decisions/a-tests-own-operations-in-its-fixture.md)).
- **[Testing](docs/testing.md#through-the-dispatcher-as-a-principal): the verified-address book replaces the provider's
  addresses for sign-in too,** staff grants and invitations alike, so a fixture whose tests sign in through Levee.Identity
  leaves it out ([why](docs/decisions/the-verified-address-book-beside-a-sign-in-through-the-provider.md)).

### Repository
- **An installation of 0.12.0 is upgraded in the tests:** its `db schema --jobs`, `db grants` and `db drain` as the 0.12.0 CLI
  prints them, upgraded twice and granted, are what 0.12.1 installs. 0.12.1 changes no SQL.
- **A partition's EF writes to a table it only reads are tested as they're answered:** `ExecuteUpdate` and `ExecuteDelete`
  change no row, and a tracked update or delete fails its save with EF's concurrency exception, answered `store.stale`
  ([why](docs/decisions/a-read-only-partitions-write-answered-as-it-is.md)).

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
