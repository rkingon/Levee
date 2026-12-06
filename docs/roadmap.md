# Roadmap

What's planned for the next releases; each item becomes a decision in `docs/decisions/` once it ships.

## 0.0.1-alpha.5

- **Product analytics, first-party:** built, [its decision](decisions/product-analytics-first-party.md).

## 0.0.1-alpha.5.1

Fixes from the alpha.5 published trial.

- **A billed send records itself:** built, [its decision](decisions/billed-provider-sends.md). A
  `[ProviderAction(..., Billed = true)]` send from an operation's handler commits its record before it leaves, in a
  transaction of its own under the operation's scope, and its outcome after; `IBilledSends` reads them back, and
  `SendIdHeader` sends the id to the vendor. One outside any handler is refused (a test of an adapter alone records it
  with `Levee.Testing`'s recorder), and a Host with a billed action doesn't start until the database has the record.
- **A record that outlives its operation's rollback, compiled:** docs, [its decision](decisions/vendor-call-record-as-internal-operation.md).
  An internal operation a Composition class sends as the system, the caller's subject in its input, with an example
  and a test in `docs/Examples`.
- **A link's route in the Host:** open, [its decision](decisions/link-route-in-the-host.md); the docs say the token
  is the caller's principal, in a Host too.
- **A send id made where it's sent:** open, [its decision](decisions/key-made-where-its-sent.md); the docs say the
  operation that decides to send makes it, and their own example does.
- **A stale refusal isn't logged as a failed query:** built.
- **The brief's unlisted needs are Levee's gaps, not features to leave out:** built.
- **Product events lead with what's already there:** built; staff left out by `WithoutSubjects(SubjectKind.Operator)`,
  and LEVEE119 refuses a subject's kind compared by its text.
- **An API reference:** built, generated from each package's public API and XML docs.
- **A read that makes a billed send stays a read:** built; its record is Levee's write, in its own transaction.
- **A keyed vendor action tested alone:** built, `AdapterOperation.Enter()` in `Levee.Testing`, which only a test may
  reference (LEVEE002).
- **Oxbow's schema and grants from a Tool:** built, `LeveeJobsSchema` (`Levee.Oxbow`), which `dotnet levee db` prints.
- **A child of a root that is its scope:** built, isolated on its key to the root, with no copy of the scope.
- **An owner's bootstrap write across scopes:** built, `LeveeOwner.AcrossScopesAsync`, a Tool's alone (LEVEE018).

## 0.0.1-alpha.6

- **The web:** built. A `Web` role a web is held to whatever it renders with, and `Levee.Web`, the stack it may opt into
  (Razor rendered on the server, typed htmx, custom elements, Tailwind, Vite, live pages pushed over the stream), with
  `dotnet levee dev` and the generators. [The web guide](web.md) has it; its decisions start at
  [a web is a driving adapter](decisions/a-web-is-a-driving-adapter.md) and
  [scripts are elements](decisions/web-scripts-are-elements.md).

## 0.0.1-alpha.6.5

- **A public API's routes and their OpenAPI document:** built,
  [its decision](decisions/a-public-apis-routes-answered-and-documented-from-the-contract.md). Next: which code answers
  which status (each code's kind declared beside it, the access policy's and admissions' refusals too, and the dispatcher
  holding a failure to its declared kind), and the document published beside `catalog.json`, `levee diff` failing on a
  change that breaks a partner.

## 0.0.1-alpha.6.6

A consumer's gaps, from an SMS context: vendor sends billed, inbound texts by webhook, delivery as jobs.

- **A credential in several headers:** built, [its decision](decisions/a-vendor-credential-in-several-headers.md).
  `ProviderCredential.Headers(connection, (name, value)...)`: one connection on the billed send, every part held to
  the wire and kept out of logs, spans, exceptions and `VendorSend`, refused as a whole by `reply.CredentialRefused()`
  and had again whole by a `ProviderCredentialExchange`.
- **Where an action's key goes:** built, [its decision](decisions/where-an-actions-key-goes.md). `Acts.ByKey`'s key in
  a header, a query parameter or a body member, as the action declares, held to the wire as the header is.
- **A job's deadline and its discard:** built, [the deadline](decisions/a-jobs-deadline.md) and [the
  end](decisions/a-jobs-end-recorded-once-with-its-discard.md). A deadline on an enqueued job, after which it isn't
  run again; an operation the app declares, sent once per job as its enqueuer in its scope when the job is discarded
  (attempts run out, deadline passed, cancelled), carrying its input, its last `Error`, and whether a billed send of
  it may have reached the vendor.
- **A webhook's caller from its raw body:** built, [its decision](decisions/a-webhooks-caller-from-its-raw-body.md).
  The caller delegate verifying a signature over the request's bytes, which the route's `LeveeBody<T>` still reads:
  documented, with its size held.
- **A feed that never skips a row:** built, [its decision](decisions/a-feed-that-never-skips-a-row.md). "Everything
  after this cursor" over an app's own rows, never skipping a row that commits late, as a drain reads the audit; no
  order of commit is promised.
- **Work handed from a parent to one of its partitions:** built, [its
  decision](decisions/work-handed-from-a-parent-to-one-of-its-partitions.md). A webhook authenticated for an
  organization's connection writing into the project routing chose, under row-level security and with no widened read,
  deduplicated across the organization; [writes at the parent's level](decisions/a-scope-at-the-parent-level.md) stay
  open.

## 0.0.1-alpha.6.7

A vendor's deliveries, from a consumer's inbound texts: kept before they're acknowledged, processed through the pipeline.

- **A webhook's delivery kept before it's acknowledged:** built, [its decision](decisions/a-webhooks-delivery-kept-before-its-acknowledged.md).
  A source declared once where the app composes (how a connection's delivery is verified, its event's key, the binding
  it runs under); the delivery verified from its raw body, kept in Levee's inbox with its processing in one transaction,
  and answered 2xx only once that commits, a redelivery a duplicate. Processed after, as the connection, each write a
  step whose result commits with it, so a crash or a replay never writes twice; a reassigned connection's delivery is
  refused rather than run as its new owner. Looked at and replayed through `IInboundDeliveries`, and tested with
  `LeveeStandardWebhook`.
- **A vendor polled into the same inbox:** open, [its decision](decisions/a-vendor-polled-into-the-inbox.md), next.
- **A vendor's held connection:** open, [its decision](decisions/a-vendors-held-connection.md).

## 0.0.1-alpha.6.8

From a consumer's financial plans: a value computed from a root's inputs, sometimes slowly, kept append-only. Levee adds
the three pieces every such app ends up writing; the value, its fingerprint and when it's stale stay the app's.

- **A write held to a root it only read:** built, [its decision](decisions/a-write-held-to-a-root-it-only-reads.md).
  `IReadVersionedOperation<TId>` names the root it read and the version it read it at, and its commit is refused
  `store.stale` if the root has moved since, so a slow, older recompute never lands over a newer one.
- **A job's timeout:** built, [its decision](decisions/a-jobs-timeout.md). `JobOptions.Timeout`, per enqueue, for an
  operation's job and a process, so a long process isn't held to the one global `JobTimeout`;
  `ProcessContext.HeartbeatAsync` for a step that computes without sending.
- **A backfill a page at a time:** built, [its decision](decisions/a-backfill-a-page-at-a-time.md).
  `ProcessContext.EachPageAsync` walks every root a page at a time, each page one operation that enqueues a job per root
  on a queue of its own, whose workers set the rate.
- **The pattern, documented:** built, [the guide](derived.md), and [Levee keeping the value itself declined](decisions/a-derived-value-kept-by-levee.md).
  A value derived from an aggregate, built from the three: the fingerprint, the staleness rule and the recompute stay
  the app's.
- **Oxbow's metrics, documented:** built. The queue's instruments beside Levee's, in [Telemetry](telemetry.md#the-queues-metrics).

## 0.0.1-alpha.6.9

From a consumer whose CMS is the platform's own account: a webhook no tenant holds, kept and processed through the inbox.

- **A vendor account the platform holds:** built, [its decision](decisions/a-vendor-account-the-platform-holds.md).
  `InboundBinding.Platform(namespace)`, as a `SystemPrincipal`: its deliveries send only `Platform` or `Unscoped`
  operations, held there by the dispatcher and, for each write, by the database.
- **A delivery's caller through its hook and its streams:** open, [its decision](decisions/a-deliverys-caller-through-its-hook-and-its-streams.md).

## 0.0.1-alpha.6.10

What every app with tenants that bring a vendor account writes: the connection stays the app's aggregate, and its
credential becomes Levee's value on it.

- **A tenant's vendor connection, its credential kept sealed:** built, [its decision](decisions/a-tenants-vendor-connection-kept-sealed.md),
  [the guide](connections.md). `Sealed<TCredential>` on the app's aggregate, a `[Credential]` record (LEVEE125), sealed as
  it's saved and bound to its row, opened only as an adapter sends it, in the operation that loaded it, the send naming the
  row; a tenant's own OAuth client exchanged and its token kept per connection (`AddLeveeConnectionClientCredentials`).
- **A connection table kept by Levee:** declined, [its decision](decisions/a-connection-table-kept-by-levee.md).
- **A secret referenced in a vault:** open, [its decision](decisions/a-secret-referenced-in-a-vault.md).
- **Inbound deliveries from a connection:** open, [its decision](decisions/inbound-from-a-connection.md).

## 0.0.1-alpha.6.11

From a consumer whose CMS webhook (the platform's account) and SMS vendors' (an organization's, a project's) each looked up
the connection's secret by hand: inbound from the connection the app keeps sealed.

- **Inbound deliveries from a connection:** built, [its decision](decisions/inbound-from-a-connection.md).
  `o.ConnectFrom<TRoot, TKey>(...)`: the root read by Levee, its delivery bound where the row's isolation puts it, its
  caller made by Levee, its webhook keys opened only as a delivery is accepted; LEVEE126.
- **A secret referenced in a vault:** still open, [its decision](decisions/a-secret-referenced-in-a-vault.md).

## 0.0.1-alpha.6.12

From a consumer moving its connections onto `Sealed<T>`: what a send makes of a credential that won't open, HTTP Basic,
and a record of every open.

- **A sealed credential that doesn't open answered as a declared error:** built, [its decision](decisions/a-sealed-credentials-open-answered.md).
  `provider.credential_unreadable` (`Forbidden`) and `provider.credential_unavailable` (`Unavailable`), nothing sent.
- **A sealed credential judged before its send:** held, [its decision](decisions/a-sealed-credential-judged-before-its-send.md).
- **HTTP Basic from a sealed credential:** built, [its decision](decisions/http-basic-from-a-sealed-credential.md).
- **Every open of a sealed credential told:** built, [its decision](decisions/every-credential-opening-told.md).

## 0.0.1-alpha.6.13

From a consumer whose pipeline tests started a container for each of a dozen Hosts.

- **A fixture's database on a server the run shares:** built, [its decision](decisions/a-database-per-fixture-on-a-shared-server.md).
  `LeveePostgresOptions.Shared`.
- **A fixture's database cloned from one migrated once:** held, [its decision](decisions/a-migrated-template-cloned-per-fixture.md).

## 0.7.0

Levee's numbering leaves the alphas, and its changelog is written a change at a time.

- **The changelog by release:** built, [its decision](decisions/the-changelog-a-change-at-a-time.md). `.keybump/`, by
  KeyBump; releases before the newest two in `docs/changelog/`.

## 0.8.0

Each item ships in a 0.8.x patch release of its own, once it's built.

### Web

- **A component's images are the component's.** An image beside a `.razor` component (`Features/Tickets/TicketCard.razor`,
  `empty-state.png`) is built by Vite like a script (hashed, compressed, a few widths in modern formats, in the manifest),
  and the component gains a typed member for it (`TicketCard.Images.EmptyState`, carrying its URL, variants and intrinsic
  size), so a renamed or deleted image fails the build wherever it's used. `<Picture>` renders it (`<picture>`, `srcset`,
  `sizes`, `width` and `height`, so nothing shifts as it loads); an `<img src>` naming a co-located file by hand is
  refused with a LEVEE id and its `Fix:`. A shared Web project's images reach every web, as its elements do.

### Identity

- **Sign-in composed, not assembled.** ASP.NET Core Identity and OpenIddict keep the crypto and the protocol (hashing
  and rehash, lockout, 2FA, passkeys, external logins, the token endpoints, client credentials); Levee composes them
  into the Host the same way every time, as `[Cached]` composes HybridCache. Their tables live in their own context and
  role, so a handler's connection can't read a password hash. A tenant's membership (user, tenant, role) is Levee's
  table under row-level security, since Identity's users are global. The claims-to-`IScopedPrincipal` mapping is
  generated. `UserManager` or `SignInManager` in a handler or adapter is refused with a LEVEE id and its `Fix:`: sign-in
  is the Host's, and an operation sees only a principal. Reopens
  [the held decision](decisions/production-sign-in-through-an-identity-provider.md), whose page didn't hold the shape.
- **API keys built.** ASP.NET has no key store or key handler, so every app writes its own. A conventional key table
  (prefix, SHA-256 hash, tenant, scopes, `expires_at`, `revoked_at`, `last_used_at`); issuing returns the key once as a
  `[Secret]` result; an authentication scheme in the Host resolves it by prefix through an internal operation into an
  `IScopedPrincipal`, the path client credentials already takes. A key is high-entropy, so a fast hash is the right
  one, not a hand-rolled password store.

### Testing

- **What the catalog declares, a test asserts.** Strictness holds the shape; nothing yet holds that behavior survives an
  agent deleting its tests. What must be tested follows from what's declared: each operation sent through the
  dispatcher, each error code it declares asserted by its kind and code, and each status a vendor action maps answered
  by `AddLeveeVendorWire`. A rule in the test project's compilation reads the operations and adapters of the projects
  it references and fails the build naming each declared outcome no test asserts, with its `Fix:`. Coverage is read
  from what a test asserts through `Levee.Testing` (the operation sent, the code compared), never from a label an
  agent can keep while deleting the test. A test project deleted whole fires nothing, so coverage is in the catalog
  too, and `levee diff` fails when it drops, as a removed public member is a deliberate diff.

### Containerized

From a consumer that runs everything in containers.

- **Dev makes the app's roles.** `dotnet levee dev` makes the roles the Hosts name (`Postgres:Logins:app:Username`,
  `Postgres:Logins:jobs:Username`, wherever dev reads a Host's settings), not `app` and `jobs` alone: one pair for the
  database, a Host that names none inherits it, and two that disagree refuse the run. The Tool is given the same keys. A
  Tool that grants is the one that grants, and dev's own grant steps aside; a kept database granted to another role is
  refused, with `--reset-database` as the fix.
- **A seed is the Tool's.** Dev already runs the Tool as the owner every run, with no verb: a Tool's run without one is
  its owner setup, migrating and, in Development, seeding. Documented, not a step of dev's.
- **Dev provisions no second store.** A cache has no setup of Levee's, and `[Cached]` holds without a shared store, keeping
  fewer hits. The guide gives the order for an app's own: its compose service, its endpoint in the Hosts' Development
  settings, then `dotnet levee dev`.
- **Deploying, documented.** A guide, not a generated image: untrimmed (EF Core, System.Text.Json and Levee reflect),
  the Tool's migration a release task before the Hosts roll and its failure the rollout's stop, the database's CA in the
  image, a writable `TMPDIR` under a read-only root, a key ring every replica shares. `check` scans no published output:
  LEVEE037 already refuses a `[Secret]` setting in any appsettings file, and what else an image copies is the image's.
- **Expired keys swept by Levee's jobs.** The process keys' sweep, which Oxbow already runs, removes expired keys too:
  no new job kind or grant, active once the owner upgrades the schema. `SweepExpiredKeys()` stays for an app with no
  queue worker; no `dotnet levee db sweep`, since the CLI isn't in the image.

### Housekeeping

- **Every open decision decided.** Each decision still `open` is slotted into a release, held or declined, with why.
- **The roadmap is what's next.** A shipped release's section leaves it; what shipped is in the changelog and the
  decisions.
- **The repository's sample apps under `tests/Fixtures`.** `tests/Sample`, the sample web and the identity stand-in move
  out from among the test suites; the brief and the guides that point an agent at `tests/Sample` follow it.

