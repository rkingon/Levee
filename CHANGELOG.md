# Changelog

## 0.12.2 (2026-12-10)

What a consumer's stage and connectors found wrong in 0.12, fixed. Levee's scope functions are no longer anyone's to run but the roles Levee grants them to, so a login an app grants `SELECT` on its tables (a reporting or CDC reader) can't read across partitions by setting Levee's settings; and `Postgres:Logins:<login>:MaxConnections` holds a login's connections within a Host to one ceiling, across the pools Levee makes for it. A connector asking `openid`/`profile` is taken as OpenID Connect defines them, a bearer token is read from the header alone so a signed form callback keeps its bytes, and the provider answers an error it can't send back, a sign-out with nowhere to return and a web's failed callback with pages of its own. A post fragment's nullable field binds, a web's start checks its own images, a live page whose subscription is done stops reopening it, and an open dialog survives a morph. 0.13.0's roadmap, from the same consumer's list, is on the roadmap.

**Upgrading:**

- **A bearer token goes in the `Authorization` header:** a client of a Host on Levee.Identity that sent its access token as
  a form field or in the query (`access_token=`), which Levee never documented, sends it as `Authorization: Bearer`; it's
  otherwise unauthenticated.
- **A login of the database's own that read an isolated table is refused once the owner's grants run:** `levee_scope()`
  and `levee_platform()` are revoked from PUBLIC, so such a login (a reporting or CDC reader that set `levee.scope` or
  `levee.platform`) read every tenant's rows, and its read is now denied; it reads through an operation, or, for what
  the app did, a drain's product events. A role that owns a writer of Levee's apart from the functions' owner is granted
  them first (`grant execute on function levee_scope(), levee_platform() to <role>`), or its next write in a scope is
  refused. The grants, and `UpgradeLeveeSchema()`, refuse while another role's grant still lets PUBLIC run either, naming the fix
  ([why](docs/decisions/a-login-not-levees-reads-no-isolated-row.md)).

### Levee.EntityFrameworkCore
- **PUBLIC loses its default execute on Levee's scope functions:** the schema, its upgrade and the grants each revoke it,
  so a role runs them only where it's granted them (the runtime role, by the grants) or owns them; a shared table stays
  readable by a login granted it ([Footholds](docs/security.md#footholds)).
- **`Postgres:Logins:<login>:MaxConnections` holds a Host's process to that many of a login's connections:** split
  between the operations' pool and one connection kept for Levee's writes beside an operation, at least 3; the start
  refuses two data sources of one login, and `LeveeDataSource.Create` refuses a ceiling over an unpooled data source or
  a host list. Unset, nothing changes ([A login's connections](docs/postgres.md#a-logins-connections)).
- **A context's connection is judged and held as the data source that made it, never by its settings:** one
  `SetDbConnection` puts in place, from a pool of identical settings, takes neither its provider's `VerifiedElsewhere`
  nor its place under the ceiling; a separate context's, the signal listener's and the start's isolation check's are
  judged for TLS before they open, as an operation's is.
- **The connection Levee writes beside an operation's is its data source's twin wherever the provider took the data
  source from:** a context configured with `UseNpgsql()` and a registered data source took a clone instead.

### Levee.AspNetCore
- **A subscription's stream ends with `completed`** when its handler ended it on its own: never for a failure, nor while
  the host stops ([Subscriptions](docs/subscriptions.md#over-http)).

### Levee.Identity
- **A connector asking `openid` and `profile` connects:** they're never access words, so one asking only those is asked
  for the resource's every word, as one asking none is; `openid` granted gives it an ID token naming the member by `sub`
  alone, with `auth_time`, its `sid` the consent's, so it signs no browser out unasked; `profile` adds nothing. A client already registered or kept from its
  metadata document asks for them as it is ([why](docs/decisions/a-connector-asking-openid-and-profile.md)).
- **A bearer token is read from the `Authorization` header alone:** never from a form body or the address, so a vendor's
  form-encoded callback keeps the bytes its signature is over; a token sent in a form or the address authenticates no
  one ([why](docs/decisions/a-bearer-token-read-from-its-header-alone.md)).
- **An error at `connect/authorize` or `connect/endsession` that can't go back to its client is a page to a browser:** the
  error, its description and the trace id on the sign-in layout, with OpenIddict's status, where it was bare text
  ([why](docs/decisions/a-provider-error-with-no-client-to-return-to.md)).
- **A sign-out that names nowhere to return lands on the provider's signed-out page** (`/Identity/Account/SignedOut`),
  where it landed on `/`, a 404 on a Host; its confirmation page is reached under the Host's path base
  ([why](docs/decisions/signing-out-with-nowhere-to-return.md)).
- **With third-party clients, the identity login's least is 4:** sign-in's sweep holds a connection for its run while it
  takes another, as a consent does for its turn, so a Host whose identity login has a ceiling and pools fewer than three
  for sign-in is refused as it starts ([A login's connections](docs/postgres.md#a-logins-connections)).

### Levee.Client
- **`LeveeClient` reads `completed` as a subscription's end**, telling a subscription that's done from a stream that
  closed.

### Levee.Web
- **A sign-in that doesn't finish at `/signin-oidc` is a page to start again from:** the provider's refusal, or a
  callback without its state, is a page of the web's with a link back to where it began (a guest's as a guest's) and the
  trace id, 400, or 502 where the provider was out of reach or failed, where it was a 500 ([why](docs/decisions/a-provider-error-at-a-webs-callback.md)).
- **A post fragment's nullable field (`int?`, `DateOnly?`) binds:** sent, it's read as its type; sent empty, it's null;
  not sent, the parameter is left as it was. A repeated field's empty values are null in place, and fields a base
  component declares bind too ([the decision](docs/decisions/a-post-fragments-nullable-field.md)).
- **A web's start is held to its own images:** its project's, its root component's and those of the Web projects they
  reference, not the process's entry assembly's (unless its application is named for no assembly), so a test project
  that references two webs starts each ([the decision](docs/decisions/a-webs-start-held-to-its-own-images.md)).
- **A live page whose subscription is done stops for good:** what changed before is sent, then `levee/completed`, which
  the runtime closes the stream on with nothing shown, rather than open it again after every retry
  ([the decision](docs/decisions/a-live-page-whose-subscription-is-done.md)). A browser that says it's someone else
  as the last push renders is sent none of it, and its stream closes as any caller changed does.
- **An open modal `<dialog>` stays open across a morph:** its `open` is the browser's, so a push into the region it's in
  no longer hides it while it's still modal, leaving the page inert; a nonmodal dialog's `open` is still the server's
  ([the decision](docs/decisions/a-dialog-open-across-a-morph.md)).

### Docs
- **[Roadmap](docs/roadmap.md):** 0.13.0 takes a caller's verified addresses read by kind and who holds one found, a person
  made by the Tool, an access word described once, and `login_hint`; a feed's pending rows and a cursor at now, one fill per
  kept read, a billed send from a long step and a read on one snapshot if there's room. Each is an open decision; what a
  consumer asked that Levee already gives a way to, or that one app alone needs, is held, each linked from its guide.
- **[Sign-in](docs/sign-in.md):** a sign-in page an app replaces at its path is its own, handlers and all: a Login of the
  app's posts its code forms to Levee's Code page and has no password or passkey handler; the layout restyles every page.
- **[Roadmap](docs/roadmap.md):** 0.13.0 takes a fragment's post parameter it can't bind, refused as the web starts, an
  open decision.
- **Deploying says what 0.12.2 asks of an upgrade:** no migration; the Tool's grants close the scope functions.
- **[`dotnet levee dev` failing with many worktrees on macOS](docs/decisions/dev-with-many-worktrees-on-macos.md):**
  held as the SDK's: macOS's file-system event streams, shared by every process, run out, and `dotnet watch` retries
  without end; `DOTNET_USE_POLLING_FILE_WATCHER=1` where `dev` runs.

### Repository
- **The development-CA stand-in example's test holds its certificate within its authority's validity,** so it no longer
  fails when the clock crosses a second between the two.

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
