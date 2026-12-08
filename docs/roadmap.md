# Roadmap

What's planned for the next releases; each item becomes a decision in `docs/decisions/` once it ships. A release's
section leaves once it ships: what shipped is in [the changelog](../CHANGELOG.md), its earlier releases in
[docs/changelog](https://github.com/rkingon/Levee/tree/main/docs/changelog), and the decisions.

## 0.11.0

What an app that drives long-running work outside the platform still writes by hand: a run it stops, a run that takes
minutes, a credential that run needs, an answer it streams, and the vendors it reaches by SDK, by socket and by a user's
consent. With it, what a consumer found still open that's small: three holes, and what adopting Levee with a vector
column needs.

### Jobs

- **A running job cancelled by a write.** A write that makes a running job pointless (a newer request superseding it, an
  undo, a stop) cancels it in its own transaction, on whichever node runs it. Oxbow's client is no app code's
  (LEVEE018), so today an app polls for it from the job. `IJobs.CancelAsync`, held to the canceller's scope and
  committed with its write ([its decision](decisions/a-running-job-cancelled-by-a-write.md)).
- **A step that runs for minutes.** A process that drives work outside the platform (a CLI, a build, a model's loop)
  calls it from a step, through a port, outside any transaction: cancellable, alive by `ProcessContext.HeartbeatAsync`,
  rescued from a dead node. The only shape that compiles today is an `External` operation that holds its transaction
  open for the whole run ([its decision](decisions/a-step-that-runs-for-minutes.md)).
- **A drain not held back by a vendor's wait.** A handler waiting on a vendor holds a transaction open, and a drain read
  only below the oldest one running. A drain reads in passes, each up to a snapshot, and reads a transaction running then
  once it commits ([its decision](decisions/a-drain-not-held-back-by-a-vendors-wait.md)).

### Vendor calls

- **A credential handed to what isn't HTTP.** A sealed credential opened into an adapter marked for it (a process's
  environment, a socket's handshake, a machine's grant), from an `External` operation or a step that runs for minutes,
  told to `ICredentialOpenings`, never answered to the app's code. Today such an app writes a reader that opens any
  connection for anything ([its decision](decisions/a-credential-handed-to-what-isnt-http.md)).
- **A vendor's answer streamed.** A provider action whose answer is read as it arrives (server-sent events, a model's
  tokens), held to an idle timeout and a byte cap instead of the call's total timeout and `MaxAnswerBytes`
  ([its decision](decisions/a-vendors-answer-streamed.md)).
- **A vendor's SDK on a provider's pipeline.** The provider's pipeline handed to an SDK as its transport, so a vendor
  reached only by its SDK has the provider client's timeouts, retries, failures and logs
  ([its decision](decisions/vendor-sdk-that-takes-an-httpclient.md)).
- **A vendor's connection held open.** A socket a vendor pushes over, held by a job per connection for a bounded time,
  started again by a supervisor, its envelopes into the inbox with their acceptance fenced, so a superseded holder's is
  refused and never acknowledged ([its decision](decisions/a-vendors-socket-held-for-a-term.md)).
- **OAuth's authorization-code and refresh-token grants.** A user's consent exchanged and its grant kept and refreshed
  between nodes, to what [the first build's reviews](decisions/oauth-authorization-code-and-refresh-token-grants.md)
  found it must hold.
- **An idempotency key for a vendor account tenants share.** A key one tenant's send makes can name another's at the
  vendor when several tenants send through one account. The key namespaced by the send's scope
  ([its decision](decisions/an-idempotency-key-for-a-vendor-account-tenants-share.md)).
- **Ed25519 webhook signatures.** A vendor that signs its deliveries with Ed25519 (beside the HMAC and Standard Webhooks
  helpers), verified over the raw body ([its decision](decisions/ed25519-webhook-signatures.md)).

### Inbound

- **A delivery's binding held through its jobs and its poll hook.** What a delivery's handlers enqueue, and what a poll's
  hook sends, run held to the binding the delivery was accepted under, as its handlers' own sends already are (0.10's
  "not yet") ([its decision](decisions/a-deliverys-binding-held-through-its-jobs-and-its-poll.md)).

### Webs and clients

- **A fragment held by the web's sign-in.** A fragment is held as a page is: while a session exists, it's never sent as
  no one ([its decision](decisions/a-fragment-held-by-the-webs-sign-in.md)).
- **A catalog listed through the app's admission.** An `IAdmission` answers `ListsAsync` too, so a caller it refuses
  isn't shown what it can't call ([its decision](decisions/a-catalog-listed-through-the-apps-admission.md)).
- **A web retrying a lost write.** `LeveeClient.SendAsync` takes an idempotency key, so a web resends a write whose
  answer never came and gets the first one's ([its decision](decisions/a-web-retries-a-lost-write-by-its-key.md)).

### Postgres and development

- **Aggregates held on a model that needs a provider plugin.** `HoldAggregates<TContext>` builds the context's model
  with the app's provider plugins (pgvector's `UseVector`), so a vector column doesn't stop the migration that holds
  them ([its decision](decisions/aggregates-held-on-a-model-with-a-provider-plugin.md)).
- **Tests on the app's own Postgres.** `LeveePostgres` runs the image the app declares for development
  (`<LeveeDevPostgresImage>`) and its server settings (`max_connections`), so development and tests run one database
  ([its decision](decisions/tests-on-the-apps-dev-postgres.md)).
- **Every Host's URL in development.** `dotnet levee dev` gives each Host and the Tool every Host's URL, not only the
  webs' ([its decision](decisions/dev-gives-each-host-every-hosts-url.md)).

## 0.12.0

Organizations and identity: what a business-to-business app writes around a parent, its people and its clients, and the
inbound and data shapes a consumer found still missing.

### Membership at the parent level

- **The platform administers an organization's membership.** Platform or staff operations that invite by email (a first
  owner with no account yet included), grant, revoke and list an organization's members and invitations.
- **An organization's members imported by the Tool,** as `GrantMembershipAsync` does for partitions, for an app adopting
  Levee from an existing installation.
- **The sign-in decision sees the subject's memberships and invitations,** for an app that admits a web only to members.
- **Staff granted by the platform.** A staff registry Levee keeps, matched at first sign-in by a vouched address or a
  domain rule, revoked from the next call; today `Decides` can't write, so an app can't link its staff to a subject.
- **A quota counted across an organization or the platform** for a caller-scoped operation.
- **A read-only partition:** the platform writes, the partition reads.

### Sessions and keys

- **A person's session ended everywhere:** revoked by `sid` across every client, `sid` on `SignInAttempt`, a hook at
  `connect/endsession`, and an ended session's access tokens refused per request, as a registered client's are.
- **Certificate rollover:** several signing and encryption certificates, the newest signing, the older still validating.

### Registered clients

- **An existing client adopted:** registered with the app's id and an existing secret's hash, for an app moving from
  another provider.
- **A client pending until the app's hand-over write,** its secret delivered out of band (a secrets manager, a vault)
  before it's let in.
- **A token narrowed by its request's `scope=`** to a subset of the client's access words.
- **A client at the parent level:** one server credential for an organization, reaching the partitions it names.

### Inbound

- **A cursor per child of a root:** an account polled per number, mailbox or channel under it.
- **One source over several root types,** for connections kept in more than one table.
- **A parent-bound delivery writing into a partition's subscopes,** the mirror of 0.10's rule for partition-bound ones.
- **A status poll per sent item:** each outbound item's status tracked with its vendor by its age, the poll's
  bookkeeping allowed to write.

### Data

- **A held root named by its entity type,** for kinds of root that share one id type
  ([held](decisions/a-held-root-named-by-its-entity-type.md)).
- **A kept read across scopes with a platform credential exchanged over OAuth** (0.10's "not yet").
- **`[Unit]` published in JSON Schema, OpenAPI and MCP,** not only the catalog.
