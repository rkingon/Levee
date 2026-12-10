# Roadmap

What's planned for the next releases; each item becomes a decision in `docs/decisions/` once it ships. A release's
section leaves once it ships: what shipped is in [the changelog](../CHANGELOG.md), its earlier releases in
[docs/changelog](https://github.com/rkingon/Levee/tree/main/docs/changelog), and the decisions.

## 0.12.0

Organizations and identity: what a business-to-business app writes around a parent, its people and its clients, and the
inbound and data shapes a consumer found still missing.

### Wave 0: firmer ground

Ground 0.11.0 left soft, made firm before the release's features build on it: the brief, Levee's own tests, and a
connection's consent.

- **The brief restructured:** each rule one line, its number and what it holds, its fix staying in the build's message
  and `dotnet levee explain`; each need trimmed to its call, its `page#heading` carrying the depth; the stance, the
  roles, the pipeline and the error codes whole. About 80k characters under the same 140k budget, proven by fresh agents
  building from the new brief against the old ([its decision](decisions/the-brief-restructured.md)).
- **The tests held to what the code promises:** all but one of the flakes 0.11.0 found were the test's, in four shapes
  (real time in place of a controlled clock, observation across the process catching another test's output, a substring
  matched in random hex, an order the code doesn't promise), each fixed everywhere and refused where a check can see it;
  the CLI and integration suites made faster, and the repository's own test infrastructure, so parallel runs neither
  starve nor kill each other ([its decision](decisions/the-tests-held-to-what-the-code-promises.md)).
- **A stale handle sends nothing:** an operation that loaded a connection's row before another removed it or replaced
  its grant can't consent or send with it ([its decision](decisions/a-stale-connection-handle-sends-nothing.md)).

### What 0.11.0's published trial found

What a trial of 0.11.0 from nuget.org and the published site found, most severe first. Nothing blocked a consumer.

- **A member's job runs as its member in a new app:** the scaffold writes the `IJobPrincipals` its member needs, so a
  member's first job or process step isn't refused `access.unconfigured`, and that refusal names `IJobPrincipals`, not
  the access policy ([its decision](decisions/a-new-apps-member-job-runs-as-its-member.md)).
- **`dotnet levee dev` serves what `generate` writes into a new folder,** as it does a file in an existing one
  ([its decision](decisions/dev-sees-a-file-in-a-new-folder.md)).
- **A connection's source in an app made without a Composition project:** inbound says the registration is
  Composition's, and LEVEE013's fix says how to add one
  ([its decision](decisions/a-connections-source-without-a-composition.md)).
- **`Oxbow.DataProtection` named where a sealed source needs it:** in the start check's `Fix:` and inbound's "You write"
  ([its decision](decisions/a-sealed-source-names-the-package-that-seals-it.md)).
- **An Ed25519 source tested through the Host's route:** a test signer, or the two-part shape shown
  ([its decision](decisions/an-ed25519-source-tested-through-the-hosts-route.md)).
- **A signed-out visitor posting a member's form is taken to sign in,** not reloaded to an empty form
  ([its decision](decisions/a-signed-out-visitors-post-of-a-members-form.md)).
- **A generated form's refusal takes focus to its field,** not its submit button
  ([its decision](decisions/a-generated-forms-refusal-takes-focus.md)).
- **A cancelled job logged as cancelled,** not as a failed attempt at Warning
  ([its decision](decisions/a-cancelled-job-logged-as-cancelled.md)).
- **A job's id taken from the caller:** whether a rule refuses it
  ([its decision](decisions/a-job-id-taken-from-the-caller.md)).
- **The docs' own slips:** the wrong keyed send on providers labeled as wrong; the streamed answer's test written with
  `EventData`, since a vendor's records are internal to its Adapter project; a Projection project's csproj shown on
  shape; a rule page's link to another rule's section made to its page; `http://127.0.0.1:0` no longer a link; and the
  messages worded right: `generate adapter`'s stream refusal naming the type as the port declares it, a kept SDK
  transport refused once by LEVEE023 rather than three times, "an `HttpClient`, in an Adapter project", and `new`'s
  next steps aligned.

### What wave 0's trial found

What fresh agents building one app from the brief, before and after its restructuring, met whichever brief they read.

- **Verified addresses without Levee.Identity:** registered in Levee's shape, and a pipeline test of an acceptance has
  its double ([its decision](decisions/verified-addresses-without-levee-identity.md)).
- **A new app's caller is a member,** not one fixed to a tenant, so its first membership needs no rewrite
  ([its decision](decisions/a-new-apps-caller-is-a-member.md)).
- **A typed id asked for at the build:** whether a rule refuses a versioned operation keyed by an id type two roots
  share, where today the Host refuses to start ([its decision](decisions/a-typed-id-asked-at-the-build.md)).
- **LEVEE127 and LEVEE128 agree on a subscription's test** ([its decision](decisions/levee127-and-levee128-agree-on-a-subscription.md)).
- **Time held to its `TimeProvider`:** `LeveeLive`'s push deadline, the once recorder and a stream's idle timeout, so
  their tests move a clock rather than race one ([its decision](decisions/time-held-to-its-timeprovider.md)).

### Membership at the parent level

- **The platform administers an organization's membership.** Platform or staff operations that invite by email (a first
  owner with no account yet included), grant, revoke and list an organization's members and invitations
  ([its decision](decisions/the-platform-administers-an-organizations-membership.md)).
- **An organization's members imported by the Tool,** as `GrantMembershipAsync` does for partitions, for an app adopting
  Levee from an existing installation ([its decision](decisions/an-organizations-members-imported-by-the-tool.md)).
- **The sign-in decision sees the subject's memberships and invitations,** for an app that admits a web only to members
  ([its decision](decisions/the-sign-in-decision-sees-memberships-and-invitations.md)).
- **Staff granted by the platform.** A staff registry Levee keeps, matched at first sign-in by a vouched address or a
  domain rule, revoked from the next call; today `Decides` can't write, so an app can't link its staff to a subject
  ([its decision](decisions/staff-granted-by-the-platform.md)).
- **A quota counted across an organization or the platform** for a caller-scoped operation
  ([its decision](decisions/a-quota-counted-across-a-parent-or-the-platform.md)).
- **A read-only partition:** the platform writes, the partition reads ([its decision](decisions/a-read-only-partition.md)).

### Sessions and keys

- **A person's session ended everywhere:** revoked by `sid` across every client, `sid` on `SignInAttempt`, a hook at
  `connect/endsession`, and an ended session's access tokens refused per request, as a registered client's are
  ([its decision](decisions/a-session-ended-everywhere.md)).
- **Certificate rollover:** several signing and encryption certificates, the newest signing, the older still validating
  ([its decision](decisions/several-certificates-the-newest-signing.md)).

### Registered clients

- **An existing client adopted:** registered with the app's id and an existing secret's hash, for an app moving from
  another provider ([its decision](decisions/an-existing-client-adopted.md)).
- **A client pending until the app's hand-over write,** its secret delivered out of band (a secrets manager, a vault)
  before it's let in ([its decision](decisions/a-client-pending-until-its-hand-over.md)).
- **A token narrowed by its request's `scope=`** to a subset of the client's access words
  ([its decision](decisions/a-token-narrowed-by-its-scope.md)).
- **A client at the parent level:** one server credential for an organization, reaching the partitions it names
  ([its decision](decisions/a-client-at-the-parent-level.md)).

### Inbound

- **A cursor per child of a root:** an account polled per number, mailbox or channel under it
  ([its decision](decisions/a-cursor-per-child-of-a-connection.md)).
- **One source over several root types,** for connections kept in more than one table
  ([its decision](decisions/one-source-over-several-root-types.md)).
- **A parent-bound delivery writing into a partition's subscopes,** the mirror of 0.10's rule for partition-bound ones
  ([its decision](decisions/a-parent-bound-delivery-writing-into-a-partitions-subscopes.md)).
- **A status poll per sent item:** each outbound item's status tracked with its vendor by its age, the poll's
  bookkeeping allowed to write ([its decision](decisions/a-sent-items-status-polled-by-its-age.md)).

### Data

- **A held root named by its entity type,** for kinds of root that share one id type
  ([held](decisions/a-held-root-named-by-its-entity-type.md)).
- **A kept read across scopes with a platform credential exchanged over OAuth** (0.10's "not yet")
  ([its decision](decisions/a-platforms-oauth-client-under-a-read-kept-for-everyone.md)).
- **`[Unit]` published in JSON Schema, OpenAPI and MCP,** not only the catalog
  ([its decision](decisions/a-unit-in-json-schema-openapi-and-mcp.md)).

### What 0.11.0's audit left

Findings in areas 0.11.0's release audit reached a third time, left for a design of their own rather than a fourth patch.

- **LEVEE142 held to every way a long step's port is reached:** a port handed through its base interface, a port's task
  left unawaited, `nameof` in a capture refused by mistake, and the step's name read by position so a named argument
  hides it from `levee diff` ([its decision](decisions/levee142-holds-every-way-a-long-steps-port-is-reached.md)).
- **A live push held to the session as it is now:** a push past the `Recheck` interval still uses the token its stream
  opened with ([its decision](decisions/a-live-push-held-to-the-session-as-it-is-now.md)).
- **An authorization code exchanged exactly as registered:** the token request's path kept as configured, and the
  redirect URI sent as registered rather than normalized
  ([its decision](decisions/an-authorization-code-exchanged-exactly-as-registered.md)).
