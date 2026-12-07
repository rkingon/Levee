# Changelog

## 0.10.0 (2026-12-07)

What a consumer was blocked on is now Levee's. An organization has members of its own, granted, revoked and invited at its level and reaching every project under it, and staff sign in as staff, never as a tenant's member; the app decides who signs into which web at every sign-in token Levee issues. A tenant issues its own OAuth clients in its write, read on every call and admitted by the app at the token endpoint. Inbound work reaches a partition's subscopes, and a delivery the platform receives hands itself to the one partition the app routes it to. A billed send to a tenant's endpoint names its origin, a quota counts by an input's member under a keyed digest, and a unit rides on a value object and a list's numbers. Around them: a drain's rejected events replayed on the owner's ask, and `dotnet levee dev` giving each checkout a database of its own. Several are coordinated upgrades: the schema and grants first, then every Host, in the order the notes below give.

**Upgrading:**

- **Run `UpgradeLeveeSchema` and the grants again, before deploying:** a Host with a billed action doesn't start until
  the installation's billed-send writers name a tenant endpoint's origin, and a read of `IBilledSends` (a reconciling
  Host's, with no billed action of its own) fails until then. An instance of 0.9.x still running through the upgrade
  keeps recording by its own writer, which names none.
- **Run `LeveeSchema.Upgrade` (`migrationBuilder.UpgradeLeveeSchema()`), then the grants:** the inbox keeps a delivery bound
  to a partition apart from one bound to a scope (`bound_partition`), and `levee_inbound_accept` and
  `levee_inbound_poll_accept` take it; it records where a platform's delivery was handed (`handed_to`) and which wrote at
  the platform's level. A Host with an inbound source over an inbox from before 0.10.0 doesn't start, and one of 0.9.x
  over the upgraded inbox answers every webhook 503 (the vendor retries) and polls nothing, so upgrade every Host that
  accepts or processes deliveries with it; one an older worker refused `inbound.binding_changed` in between is replayed
  with `IInboundDeliveries.ReplayAsync`.
- **A connection whose root's table is isolated by partition (`EnableScopePartitionIsolation`) now sends into any scope of
  its partition,** where it sent into the partition's own key alone: the access policy still grants each operation, and
  Levee still refuses another partition. A delivery kept before the upgrade is processed as it was accepted, in the
  partition's own key.
- **Run every Host and worker on this release before an organization's first member is granted**, after
  `migrationBuilder.UpgradeLeveeSchema()` and the runtime role's grants (`dotnet levee db grants`), as for any release: an
  earlier one pins a project's own members alone, so it refuses, and a worker cancels, what an organization's role admits.
- **A partition under a parent is taken**: a founding write (`Joins = Join.Found`) of a partition the parent mapping
  already names answers `scope.taken`, where it made its founder the owner of a project the platform had made.
- **An accepting write (`Joins = Join.Invited`) joins and does nothing more**: a grant, a revoke, an invitation or its revoke
  from its handler fails it, so no invitation grants more than it names.
- **LEVEE124 is "A parent's level reads, and writes only its memberships"**, and its message says "runs at a parent's
  level" where it said "at its caller's parent's level".
- **`dotnet levee dev` makes each checkout a database of its own, `levee-<app>-dev-<checkout>`, set up afresh on its first
  run:** the app-wide `levee-<app>-dev` isn't used, copied or removed, since a checkout on an earlier Levee still uses
  it. Dev names it with how to retire it once none does: `docker rm --force --volumes levee-<app>-dev`, then
  `docker volume rm levee-<app>-dev` when its data is that volume (dev says so); a volume of that name left alone carries
  nothing that says it's dev's, so dev never names it (`docker volume inspect` it before removing it).
- **To replay a drain's rejections, run `LeveeSchema.Upgrade` (`migrationBuilder.UpgradeLeveeSchema()`), then the drains'
  grants again (`dotnet levee db drain <role>`):** the upgrade adds the owner's requests (`levee_event_replay`) and the two
  functions the drain's role settles them through. Until then a drain drains as before, and one whose role isn't granted
  them says so as it runs.
- **A platform's delivery accepted before 0.10.0 is handed nowhere:** it's taken to have written at the platform's level,
  so a hook calling `HandToAsync` ends it refused `inbound.handed_elsewhere`, and a replay does too. Let pending ones
  settle before deploying a hook that hands work to a partition.
- **A quota counted by a member needs the schema of 0.10.0:** `migrationBuilder.UpgradeLeveeSchema()` as the owner, then
  Levee's grants; a Host declaring one doesn't start until its role may run `levee_quota_take_value`. A quota by subject
  or scope keeps every count it has.
- **Deploy this release to every replica before declaring `o.SignIn.Decides`:** an earlier replica's token endpoint makes
  every grant that isn't a guest's a person, a staff session's included.
- **A `[SignedIn]` record that takes `string SessionId` is made only from a token carrying `sid`:** access tokens issued
  before the upgrade carry none, so they're answered 401 until their session's next refresh (a web's within `Recheck`).
  A record without it is made as before.
- **Run the Tool's `LeveeIdentitySetup.MigrateAsync`, then `LeveeIdentitySetup.Grants`, before deploying the identity
  provider:** sign-in's store keeps when each external login was attached and its provider's last answer
  (`identity.levee_login_evidence`), written as any login is attached, whether or not a provider vouches for it.
  `UpgradeLeveeSchema` doesn't make it.
- **Run every Host that validates or introspects a token on this release before a tenant registers a client
  (`IRegisteredClients`):** one from before doesn't read the client's row, so it honors a revoked client's token until
  it expires.
- **A `switch` over `Caller` meets `Caller.Staff`, and `User.LeveeCaller()` can answer it.**

### Levee
- **`BilledSend.Origin`:** the origin of the tenant's endpoint a billed send went to (its scheme, host and port), never
  its path or query; null for a send to a provider's own address and for every send recorded before
  ([decision](docs/decisions/a-billed-send-names-its-endpoints-origin.md)).
- **`InboundDelivery.Partition` and `InboundPoll.Partition`:** the partition a connection's root is bound to, so the hook
  names the subscope it writes into, `WorkScope.Partitioned(delivery.Partition, "live")`, and a poll's read the one it's
  billed in. See [Three levels](docs/inbound.md#three-levels).
- **A `[Cached]` read keys a delivery's caller by the binding it's held to:** one held to a partition's own key isn't
  answered what one held to the whole partition read.
- **Membership on an organization**: `IParentScopedOperation` names the organization an operation runs at
  (`Level = ScopeLevel.Parent`), held by the database to its caller's own membership there; `IMemberships` and
  `IInvitations` at that level read and change the organization's members and invitations, never leaving it without a
  holder of the top role. A role there reaches every project under the organization, added to the project's own
  (`OperationContext.ParentRole`). See [Security](docs/security.md#membership-at-a-parents-level).
- **`IMemberships.FoundParentAsync(parent, subject)`**: an organization's first owner, from the platform's write that makes it.
- **`Membership.Level` and `PendingInvitation.Level`**: `MineAsync` lists organizations beside partitions, told apart.
- **`MembershipRoles.ParentInvitations(...)`**: an organization's invitation email, declared apart from a tenant's
  (`InvitationDelivery.Level`).
- **A write at a parent's level saves, signals, sends, enqueues and starts nothing**: each refused with its fix.
- **`[Unit("cent")]` on a value object written as a number** counts it wherever a contract carries it: published once in
  `catalog.json`, on its type beside its scalar, and held by `dotnet levee diff` at every member, list item and result
  that carries it ([decision](docs/decisions/a-unit-on-a-value-objects-type.md)).
- **`[property: Unit("USD")]` on a list of numbers** counts its items, published on the member as a number's
  ([decision](docs/decisions/a-unit-on-a-lists-items.md)).
- **`EventBatch.Id` of a replay is its own,** `{drain}.{source}.replay.{first}.{hash}`, from every event it holds: a sink
  keyed by the batch writes a replay beside the batches it was rejected from, never over one.
- **`InboundSender.HandToAsync(partition)`:** a delivery bound to the platform (one short code, or one polled inbox, every
  project shares) hands itself to the one partition the app's routing chose, and everything it sends from there runs in
  that partition's own key or one of its subscopes, as the system. Recorded once, so a retry or a replay hands it to the
  same partition; another, or one after a write at the platform's level, ends the delivery refused
  `inbound.handed_elsewhere`. Once handed, a job isn't enqueued and a process isn't started from it. A platform's delivery
  accepted before 0.10.0 is taken to have written at the platform's level, and is handed nowhere. See
  [Handed to one partition](docs/inbound.md#handed-to-one-partition).
- **A `[Cached(Shared = true)]` read keys a vendor's delivery by its binding too:** what another caller's read reached
  isn't answered to a delivery its binding would refuse it.
- **`[Quota(..., By = QuotaBy.Member, Member = nameof(Address))]`** counts each value of an input's member, whoever sends
  it (sign-ups per address): in the scope the operation runs in, or across the platform for one in none. A `string`,
  `Guid`, `int` or `long`, or a value object written as one, never nullable; counted as Levee writes it, so wire values
  that read alike count alike. Operations sharing the quota count a member of one type in one kind of place, or the Host
  doesn't start ([decision](docs/decisions/a-quota-counted-by-an-input-member.md)).
- **`IRegisteredClients`: a tenant registers its own server's OAuth client** in its scope's write, as `IApiKeys` issues a
  key: bound to the scope key whole, limited to the access words it's issued and to what its issuer holds (an
  organization's role included), its secret answered once and kept as a SHA-256 hash in `levee_registered_client`.
  `ListAsync` answers each with its `State`: `Pending` until its first token, `Active`, `Revoked`
  ([decision](docs/decisions/oauth-clients-registered-in-a-scopes-write.md)).
- **`Caller.Staff`:** the platform's own staff, signed in as people are, a token's `levee_caller` of `staff`, mapped to
  the app's `[SignedIn(Caller.Staff)]` record: no member, holding no membership, granted by the access policy, recorded as
  an operator. See [Sign-in](docs/sign-in.md#staff-and-who-signs-into-which-web).
- **`SignInAs`:** what the app's sign-in decision answers: `Person`, `Staff`, `Guest` or `Refused`.
- **`LeveeClaims.SessionId` (`sid`):** the provider's sign-in a person's, staff's or guest's token came from, which their
  record may take as `string SessionId`.

### Levee.EntityFrameworkCore
- **`levee_billed_send.origin`**, written by `levee_billed_send_begin`'s new form (and its job's); 0.9.x's forms forward
  to it, naming none.
- **A partition's root binds its deliveries and polls to the partition:** `ConnectionInScope`, its scope the partition,
  runs in the bare key or any subscope; the dispatcher refuses another partition, every scope, no one's and a parent's
  level `scope.violation`, and `levee_inbound_hold` refuses a write outside the partition. A scope of the partition lists
  and replays its deliveries.
- **An organization's members and invitations**, Levee's tables beside a partition's, and the audit's `parent` column,
  naming the organization a member's write there changed.
- **`LeveeSchema.ReplayRejected(drain, eventIds)`:** the owner asks for a drain's rejected events again, every one (no ids)
  or each named; the drain's next run delivers each as it was kept. See
  [Replaying what a drain rejected](docs/events.md#replaying-what-a-drain-rejected).
- **`LeveeSchema.DrainGrants` grants `levee_event_replay_take` and `levee_event_replay_settle`:** the drain's role takes and
  settles what the owner asked, and can neither ask nor erase a rejection nobody asked about.
- **The inbox holds a platform's delivery to the platform's level or the one partition it was handed to, never both:**
  `levee_inbound_hold` refuses a write anywhere else, and `levee_inbound_hand` records the partition by the running
  attempt alone.
- **A member's count is kept under a keyed digest, never the value:** the Host sends the value's SHA-256, and
  `levee_quota_take_value` counts its HMAC by a secret made with Levee's schema (`levee_quota_secret`, the owner's alone),
  keyed with the quota's name and the scope, so every Host counts one value alike. A Host counting by a member starts
  only where its role may run the function.
- **`LeveeSchema` keeps the registered clients' table**, reached by the app's role through Levee's functions alone;
  `LeveeSchema.Upgrade` adds it to an earlier installation, and its grants follow once it's there.
- **A table keeping a sealed credential is proven `ShareAcrossScopes` or not, held for share, as a read kept across
  scopes, or anything it sends, begins its transaction**, and a credential loaded from such a table there is marked the
  platform's.
- **`IBilledSends` and Levee.Testing's reader read a send's record one way**, so a test reads back what a handler does.

### Levee.Oxbow
- **A drain's run replays what the owner asked:** each event as it was kept, its id and source preserved (an observed one
  too), to the drain as it is now: what its filter no longer takes is let go, what it can't place or its receiver refuses
  is rejected again, at rest until asked again. A replay's batch has a key of its own (`EventBatch.Id`,
  `{drain}.{source}.replay.{first}.{hash}`) and is kept in flight before it's delivered, so a retry after a lost answer is
  the same batch; it waits for an ordinary batch in flight, and one that fails is sent again next run, holding back
  nothing past the cursor.
- **A record a type-filtered drain can't place names the command that replays it,** `dotnet levee db replay <drain>
  --event <id>`, where it said to send it again from `levee_event_rejected`.
- **`IJobs.StartAsync`, `IJobs.EnqueueAsync` and `IPlatformJobs.EnqueueAsAsync` from a delivery handed to a partition**
  are refused: each would run later where nothing holds it to the partition.

### Levee.Identity
- **A registered client takes its token at `connect/token` by client credentials:** its first request that presents its
  secret hands it to the provider, and every token request and every call with one of its tokens reads its row, so a
  client revoked stops at once, at the Host, at introspection and on a stream it opened.
- **`o.SignIn.AdmitsClients(attempt => new <YourAdmission>(attempt.ScopeKey))`:** the app's internal read in the client's
  own scope, asked for every client-credentials token of a scope's client (the Tool's too), so a suspended tenant or a
  mode not served is issued none.
- **A refused bearer is never an anonymous MCP call on a Host without API keys**: `AddLeveeIdentity` registers the
  request's refusal as `AddLeveeApiKeys` did.
- **`LeveeIdentitySetup` refuses to make a client a scope registered its own.**
- **`o.SignIn.Decides(attempt => new <YourDecision>(...))`:** who signs into which client, as what, the app's internal,
  unscoped read, asked as someone signs into a client (authorize, a device's approval) and for every token issued, with
  the subject, the client, how the sign-in was proved and the external login's claims (`SignInAttempt`,
  `ExternalSignIn`). A refusal or another kind ends the session for good; a decision that can't answer is
  `temporarily_unavailable`. Checked at start: internal, unscoped, a read, never `[Cached]`.
- **Every person's, staff's and guest's token carries `sid`**, in its identity token too and told at introspection: the
  provider's sign-in, the same across refreshes, a device's approval its own. Signing out at once with a hint holds its
  `sid` to the browser's sign-in.
- **A guest's browser approves no device, and an approval holds the account as authorizing does** (its stamp, lockout).
- **A pending external login too large for its cookie is refused** on the page, rather than lost.
- **The app's sign-in decision (`o.SignIn.Decides`) holds 0.9.1's ways in too:** a member's consent to a third-party
  client is asked at the consent and at every token after it, with `SignInAttempt.ThirdParty` set, and admitted only as a
  person, a refusal revoking the consent; a native app's guest grant is asked before a guest starts and at each refresh
  ([decision](docs/decisions/who-signs-into-which-web-is-the-apps.md)).
- **A native app's guest grant carries `sid`,** a new one per grant kept across its refreshes; a delegate's token carries
  none ([decision](docs/decisions/the-session-id-on-a-signed-in-record.md)).
- **A consent in a project is held to the member's role there and their organization's together,** at the consent and at
  each refresh ([decision](docs/decisions/membership-at-a-parents-level.md)).
- **`o.SignIn.ExternalLogins().EmailVouchedBy("<scheme>", login => ...)`:** an external login's provider the app trusts
  vouches for an email an invitation matches (`IVerifiedAddresses`), and for nothing else: it never finds, signs into or
  links an account, and it isn't the account's confirmed address. The provider's last answer is kept on its login's row,
  removed with it, replaced only by a later one, and judged by the app's delegate each time an invitation is matched. A
  scheme it names that the sign-in page doesn't offer refuses the Host's start
  ([decision](docs/decisions/a-providers-vouched-email-matches-an-invitation.md)).
- **`LeveeIdentitySetup.MigrateAsync` adds `identity.levee_login_evidence`**, where those answers are kept.

### Levee.Web
- **`User.LeveeCaller()` answers `Caller.Staff`**, and a refresh answered `temporarily_unavailable` keeps the session on
  the token it has, asked again at the next request.

### Levee.Http
- **A tenant's endpoint takes a billed action:** `AddLeveeEndpointProvider` no longer refuses
  `[ProviderAction(..., Billed = true)]` at start; each send is recorded as a vendor's is, naming its endpoint's origin
  ([guide](docs/providers.md#which-connection-it-was-made-with)).
- **A read kept `AcrossScopes` is sent with a credential sealed on a connection the platform holds**, its table
  `ShareAcrossScopes`, proven from its policies in the fill's own transaction as an inbound root's table is; any other connection's credential, an
  exchange and a tenant's endpoint are refused under it as before
  ([decision](docs/decisions/a-platforms-connection-sent-under-a-read-kept-for-everyone.md)).
- **A billed action's brief names `LeveePostgres.BilledSendsAsync`** for a pipeline test's read of its sends.

### Levee.Mcp
- **A refused credential's `tools/list` is refused `unauthenticated`,** as its calls and `GET /ops` are, where it listed
  what the anonymous caller would see (a revoked or unknown API key, a registered client's token that doesn't verify).

### Levee.Cli
- **`dotnet levee diff` holds a number's unit wherever it's said:** at a list's items (`amounts[]`) and at every place a
  value object's type is carried; where it's said (the member, or the type) is no change. A catalog whose member and
  value object disagree on a unit is refused.
- **A database per checkout:** `dotnet levee dev`, `dev tool` and `--reset-database` use the checkout's own Postgres, the
  hash of the app root's real path, so two worktrees of one app run side by side, each on its own data; the container
  and its volume carry the app's, the checkout's and the machine's labels, and one of their name without them is refused,
  never used or removed ([decision](docs/decisions/dev-makes-a-database-per-checkout.md)).
- **`<LeveeDevPostgresImage>`:** the image dev's Postgres runs (`pgvector/pgvector:pg17` for an app that needs pgvector),
  as each Host evaluates the property, `postgres:17-alpine` where none names one; data another image wrote is refused,
  with `--reset-database` as the fix ([Postgres](docs/postgres.md#in-development)).
- **`dotnet levee dev down`:** stops the checkout's Postgres, its data kept.
- **`dotnet levee dev prune`:** removes the app's containers and volumes whose checkout is gone (its directory confirmed
  not there, made on this machine), read by their labels, never their names; every checkout still there keeps its own.
- **`dotnet levee dev` gives each Host and the Tool every web's URL as `Levee:Webs:<Web>`:** by the name dev lists the
  web by (`Levee:Webs:Site`), where it listens this run, else the URL dev last gave it (kept in `.levee/dev-urls.json`),
  else its `launchSettings.json`'s;
  `dotnet levee dev tool` gives the Tool the same, so it registers each web's sign-in redirects where the web runs
  ([the decision](docs/decisions/dev-gives-each-host-every-webs-url.md)).
- **`dotnet levee db replay <drain> [--event ID]... [--schema S]`:** prints the owner's request for a drain's rejected
  events again, every one or each named; any other argument is refused rather than widening it to every rejection.
- **`dotnet levee new`'s `PipelineFixture` has `BilledSendsAsync(tenant)`**, the tenant's billed sends read as above.

### Levee.Testing
- **`BilledSendRecorder` records the origin** as the database does.
- **`LeveePostgres.BilledSendsAsync(scope)` reads a scope's billed sends** in a pipeline test, as the `BilledSend` an
  `IBilledSends` read gets, read as the app's role and held to that scope by row-level security: no SQL on Levee's
  table as the owner ([decision](docs/decisions/levee-testing-reads-a-scopes-billed-sends.md)).
- **`LeveePostgres` makes the drains' role before `Migrate`:** `DrainRole` is made with the app's and the jobs role, so a
  migration that names it finds it; its grants still follow Levee's, after the migration
  ([decision](docs/decisions/testing-makes-every-role-before-migrate.md)).

### Levee.Analyzers
- **LEVEE131: An operation that names its parent runs at its level.**
- **LEVEE124** allows a write at a parent's level whose input names the parent, and refuses its `Effects.External`;
  **LEVEE129** allows `Join.Invited` there and refuses `Join.Found`.
- **LEVEE104 and LEVEE119 take a `[Unit]` on a list of numbers and on a numeric value object**, and refuse one on a value
  object not written as a number, on a record's type, naming nothing (`null` too), or a member's that disagrees with its
  value object's.
- **LEVEE044 holds a staff record's shape:** `(string Subject)`, none of `IMemberPrincipal`, `IScopedPrincipal`,
  `IParentScopedPrincipal` or `IAccessLimitedPrincipal`, its `Kind` `SubjectKind.Operator`; a person's, staff's or
  guest's record may take `string SessionId`, mapped from `sid`.
- **LEVEE044 maps staff and delegates side by side,** and refuses a `[SignedIn(Caller.Delegate)]` record taking
  `SessionId`, or a staff record that's an `IDelegatePrincipal`.

### Docs
- [Value objects](docs/value-objects.md#on-the-wire) and [Product events](docs/events.md#in-the-catalog) show a unit on a
  list and on a value object's type, and where the catalog publishes each.
- **The docs' Tool registers the web's client from `Levee:Webs:Site`**, its redirect `/signin-oidc` and signed-out
  address `/signout-callback-oidc` under it, rather than two typed addresses ([Sign-in](docs/sign-in.md#clients)).
- **[Replaying what a drain rejected](docs/events.md#replaying-what-a-drain-rejected),** and
  [the decision](docs/decisions/a-drains-rejected-events-replayed.md).
- [Operations](docs/operations.md#counted-by-a-member-of-the-input) shows a quota counted by a member: what's one value,
  where it's counted, what's kept, and what holds one limit across a deploy.
- [Sign-in](docs/sign-in.md#registered-clients) shows a scope's registered clients and their admission, and
  [revoking](docs/sign-in.md#revoking-and-whats-immediate) what's immediate for them.
- **The platform's own connection:** [Connections](docs/connections.md#the-platforms-own-connection) shows the platform's own connection;
  [Caching](docs/caching.md#kept-for-every-tenant) says what a read kept for every tenant may be sent with, and that a
  vendor's licence for keeping its answer is the app's.
- **[Staff, and who signs into which web](docs/sign-in.md#staff-and-who-signs-into-which-web)**, and the decisions it
  records.
- [Testing](docs/testing.md#what-the-database-holds) and [Vendor calls](docs/providers.md#testing-an-adapter) read a
  pipeline test's billed sends with `BilledSendsAsync`.
- **Sign-in: an invitation accepted by an email a trusted provider vouches for**, with Google's example
  ([sign-in](docs/sign-in.md#an-invitations-first-sign-in)).
- **The roadmap's 0.10.0 section leaves:** each of its items is a built decision
  ([a billed send names its endpoint's origin](docs/decisions/a-billed-send-names-its-endpoints-origin.md),
  [a quota counted by an input's member](docs/decisions/a-quota-counted-by-an-input-member.md),
  [a unit on a list's numeric items](docs/decisions/a-unit-on-a-lists-items.md)). What 0.9.1 slotted into 0.10.0 and it
  didn't take stays held: [`levee new --sign-in`](docs/decisions/levee-new-with-sign-in.md) and
  [a delegate in a sub-scope](docs/decisions/a-delegate-in-a-sub-scope.md).
- **[Kinds of root sharing one id](docs/decisions/a-held-root-named-by-its-entity-type.md) are held:** each kind keys its
  root by a typed id of its own, as [a root's id of its own type](docs/decisions/a-roots-id-of-its-own-type.md) has it.
- **What 0.10.0 left is named in its decisions' "Not yet":** a job a partition's delivery enqueues and the poll hook,
  each not yet held to the partition
  ([its decision](docs/decisions/a-partitions-connection-writing-into-its-subscopes.md)); a table put ahead on the
  search path inside a fill's transaction, and the platform's own OAuth client and a signed rotation sent under a fill
  ([its decision](docs/decisions/a-platforms-connection-sent-under-a-read-kept-for-everyone.md)).

### Repository
- **0.9.1's installation is an upgrade the suite proves:** its `db schema` and `db grants` in
  `tests/Levee.IntegrationTests/Upgrades/0.9.1/`, upgraded to what 0.10.0 installs.
- **The solution packs without warnings:** the Web SDK's projects that don't pack (the examples' Host and web, the web
  sample) no longer warn that they can't be packaged.

## 0.9.1 (2026-12-07)

Two callers that couldn't reach a Levee app now can. A third party a member consents to (Claude's and ChatGPT's MCP connectors, any MCP client) connects through `Levee.Identity`: discovered from the resource's 401, its client id a metadata document fetched through the same checks as a tenant's endpoint, a consent page that grants access words no wider than the member holds, a `Caller.Delegate` whose token is bound to its one resource and named in the audit, and consents the member lists and revokes. A native app's guest builds before anyone signs in: a guest grant at the token endpoint, held per address or per attested device, carried into the system browser's sign-in by a single-use proof so the member keeps what the guest made. Both are opt-in; an app that turns neither on pays for neither. Around them, what a trial of both found: `dotnet levee dev` honours the launch profile's https URLs, a third-party client's loopback redirect may change its port, and a compiled example opens an MCP server to connectors.

**Upgrading:**

- **Third-party clients are opt-in:** an app that doesn't call `o.ThirdPartyClients()` changes nothing. One that does deploys
  this release to every replica of its identity provider first, then turns them on, so no replica issues a person's token
  to a client a newer one made.
- **A Host that takes third-party clients starts only with a `[SignedIn(Caller.Delegate)]` record** where it marks its
  others; without one, every delegate's call was refused.
- **The audit has a `client` column**, made by the Tool's next run of Levee's schema: null for every record but a
  delegate's.

### Levee
- **`[SignedIn(Caller.Delegate)]` and `IDelegatePrincipal`:** a third-party client acting for a member, held to the
  partition and the access words they consented to; the audit names the client beside the member
  ([Sign-in](docs/sign-in.md#third-party-clients)).
- **`IConsents`:** a person's consents, listed and revoked by their own unscoped operations.

### Levee.EntityFrameworkCore
- **`LeveeAuditRecord.Client`:** the third-party client a delegate's write was made through.

### Levee.Identity
- **A native app's client, `LeveeIdentitySetup.NativeClientAsync(owner, id, displayName, redirect, guests, ct)`:** a public client signing a person in through the system browser by the authorization code flow with PKCE, sent back to a claimed `https` link or a private-use scheme the app owns (RFC 8252); any other redirect is refused as it's registered ([guide](docs/sign-in.md#a-native-app)).
- **A native app's guest:** with `guests: true` and `Guests(...)` declared, the app starts the same guest a web does at the token endpoint, no browser (`grant_type=urn:levee:params:oauth:grant-type:guest`), and carries it into its sign-in with a proof it mints by the guest's token (`POST connect/guest/proof`: once, five minutes, its client and session) and opens after the `#` of `/Identity/Account/GuestHandoff`, where the sign-in promotes or merges it as a web's guest is ([decision](docs/decisions/a-guest-in-a-native-app.md)).
- **`IGuestAttestation` and `GuestsPerDevicePerHour`:** a guest grant is counted per client address, or, where the app's attestation vouches for a device, per device (its key kept as a keyed HMAC); refused starts none, and past either count the grant answers 429.
- **A web's guest (`levee_guest`) is a confidential client's alone:** a public client asking it at the authorization endpoint is sent to sign in, never started as a guest.
- **Third-party clients a member consents to:** `o.ThirdPartyClients()` and `.LeveeResource(name, access)` on an endpoint
  (an MCP server), per the MCP authorization specification: protected-resource metadata and a 401 naming it, discovery
  from the issuer alone, client metadata documents fetched through a tenant's endpoint's checks, dynamic registration
  opt-in, a consent page and a connected-apps page, and a token bound to its one resource
  ([Sign-in](docs/sign-in.md#third-party-clients)). An MCP tool a delegate wasn't consented to answers 403
  `insufficient_scope`, naming the word.
- **A loopback redirect matches on any port** (`http://127.0.0.1` and `http://[::1]`, as RFC 8252 has it, and
  `http://localhost`, which it discourages), so a local client listening on a new port each run connects; every other
  redirect is held exactly.
- **`t.PartitionNames(partition => new <YourNamePartition>(partition))`:** the consent page and Connected apps name a
  member's partitions by the app's own read, sent in each, the key where it names none.
- **`ThirdPartyClients(..., localhost: builder.Environment.IsDevelopment())`:** a client's metadata document served from
  this machine, in Development alone with the provider on loopback; the loopback refusal's Fix names it.
- **A sign-in code the hourly cap refused is logged at Warning**, naming the cap and never the address; the Code page
  states the cap to everyone, and still answers alike whether this address reached it.

### Levee.Cli
- **`dotnet levee dev` listens where the Host's launch profile says, https included**, the `Project` profile `dotnet
  watch` runs, every port of it kept from the app's Postgres; a port it picks is said as it's picked
  ([cli](docs/reference/cli.md)).
- **`dotnet levee dev` names its database** beside its server and roles, and says each project as its first build finishes
  it.
- **`dotnet levee generate operation` refuses a name the scaffold's build refuses** (CA1716: `me.who` would write a
  namespace `Me`), and writes nothing.
- **The scaffold's MCP server runs each call as its request's caller**, through the same `Authentication.Principal(user)`
  as `/ops`, where it ran every call as anonymous.
- **The scaffold logs EF's commands at Warning**, so a Host's log isn't its sweeps' SQL.
- **The scaffold's `AGENTS.md` and the brief point at `docs/Examples`**, never Levee's own test fixtures.

### Levee.Analyzers
- **LEVEE044 knows the delegate's shape:** `(string Subject, string ScopeKey, string Client, IReadOnlySet<string> Access) :
  Principal(Subject), IDelegatePrincipal`, each of its credential's values the positional parameter's own.

### Docs
- **[Sign-in](docs/sign-in.md#a-native-app): a native app**, its client, its guest, the proof that carries it into the sign-in, and the attestation hook.
- **[Third-party clients](docs/sign-in.md#third-party-clients)**, and why an MCP server apart from the identity provider is
  held: an MCP server over HTTP as each request's caller, the delegate's record (`ConnectedApp`), `IConsents`' operations
  and a partition's name, compiled; developing a connector over https; and why a delegate reaches no sub-scope yet.
- **[From the scaffold](docs/sign-in.md#from-the-scaffold):** moving a scaffolded app to Levee.Identity, step by step,
  each building; `levee new --sign-in` is held for 0.10.0.

### Repository
- **A release publishes when it merges:** Publish runs KeyBump's actions on every push to main and publishes each
  release `CHANGELOG.md` has that no tag does, then tags it and makes its GitHub release; it no longer waits for a tag
  pushed by hand. See [RELEASING.md](RELEASING.md).
