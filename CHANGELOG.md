# Changelog

## 0.29.0 (2026-12-29)

A registered client's scopes can be changed in place, its secret kept: words added arrive with its next token, and a word removed stops every token it holds at once. The consent page is grouped, with Select all, and a staff reconnection starts from what was granted last time; a call handing out words its connection lacks asks for them instead of failing. And a paid or slow vendor lookup keeps its answer for as long as its reply says, so asking again sends nothing.

**Upgrading:**

- **Edit a client's access only once every Host runs 0.29.0, and after the owner has run this release's `LeveeSchema.Modules`
  (API access' version 5) and the grants.** A 0.28 Host refuses a changed client's token requests (`invalid_client`), and
  refuses every token of a client a word was taken from, rather than honor a word the app took away. Clients never changed
  work on 0.28 and 0.29 Hosts alike.
- **The owner's module install can lose a deadlock to a credential write running on a 0.28 Host** (it takes the receipts,
  then the leads, which such a write takes the other way round): Postgres aborts one side. Rerun the install whole if it's the
  one aborted (it's idempotent); a request aborted answers `contention`, and its client retries.
- **Sign-in's store has a migration (`20261228000000_StaffChoices`):** run the Tool before 0.29 Hosts start; a Host on a store
  without it doesn't start.
- **A delegate's MCP call of a tool its token lacks is challenged only where consenting again can give it the word**, its
  `scope` now that word beside what its consent holds; otherwise (a word the resource doesn't offer that caller, or its
  member's roles don't grant) the call answers its own refusal, as `tools/call`'s error, rather than `403`.
- **A provider that keeps answers needs this release's schema:** `LeveeSchema.Upgrade` (and the grants after it) adds
  `levee_kept_token` and its three functions; a Host with a kept action doesn't start on an installation without them, nor
  without a Data Protection key ring. Nothing changes for a provider that keeps nothing.

### Levee
- **`IRegisteredClients.ChangeAccessAsync(id, add, remove, ct)` and `ChangeAccessAsync(CredentialTarget, id, add, remove, ct)`:**
  a client's access words changed in place, its secret kept. Words to add and to remove, never a whole set; only the added
  ones are held to the caller (`access.unknown`, `access.reserved`, `access.beyond_issuer`); `input.invalid` for a change
  naming no word, a word both ways, or leaving none; `false` where there's no such client unrevoked. A removal stops every
  token the client holds at once (the Host, introspection, a stream at its recheck); an addition arrives with its next token
  ([A client's access changed](docs/sign-in.md#a-clients-access-changed)).
- **`[property: HandsOutAccess]`:** on the input carrying the access words an operation hands out; a connected client
  lacking one its person could consent to is answered `403 insufficient_scope` naming it, so it asks and calls again
  ([guide](docs/sign-in.md#a-call-handing-out-words-its-connection-lacks)).

### Levee.Admin.Contracts
- **`levee.clients.change_access` (`ChangeClientAccess`):** staff change a client's words at a scope key or an organization;
  destructive, so a person approves the very call, and it answers no receipt. Its `Add` is marked `[HandsOutAccess]`, so a
  staff connection lacking a word it adds is challenged for it, as the issuances are; a removal hands nothing out.
- **`levee.keys.issue` and `levee.clients.issue` mark the words they hand out:** a staff connection consented before them is
  challenged for them rather than refused `access.beyond_issuer` ([admin](docs/admin.md#credentials-asked-by-the-model-taken-by-the-person)).

### Levee.ApiAccess
- **API access' schema version 5:** a client's access generation, raised by each removal, and the words an adoption made it
  with, which `LeveeOwner.AdoptClientAsync`'s rerun now compares, so it keeps a change made since. Every write of a key or a
  client takes the receipts first, then the leads, as the module's install and an organization's ending do, so a platform
  write composing several (a revoke, a change, a receipt) waits for an ending, or the ending for it. A write that reads a
  credential table (a list) before it changes one can still meet the owner's install in a deadlock Postgres breaks: rerun
  whichever side it aborted.

### Levee.EntityFrameworkCore
- **`levee_kept_token`:** the tokens every kept answer's key holds, read in the operation's transaction and replaced by a
  forget, through `levee_kept_tokens`, `levee_kept_forget` and `levee_kept_refresh` alone.
- **Kept answers in the app's shared store, or this process's memory:** where HybridCache keeps in no `IDistributedCache`
  (none registered, or only .NET's in-memory one, a web Host's default), each process keeps its own; an answer over the
  shared store's largest entry isn't kept, logged once a process.

### Levee.Http
- **`[ProviderAction(..., Acts.Reads, Keeps = true)]`:** a vendor's answer kept for the time its reply decides
  (`reply.Read<T>().KeepFor(time)`, `reply.KeepFor<T>(value, time)`), looked up at the send after every hold and the
  credential judged, so asking again sends nothing whatever's been written since; keyed by scope, holder, the credential's
  row (never its secret), the action, the request and the record's shape, sealed in the `IDistributedCache` HybridCache
  keeps in (the keyed one `HybridCacheOptions.DistributedCacheServiceKey` names, else the app's own); a billed hit told as
  `saved` ([Vendor calls](docs/providers.md#a-vendors-answer-kept)).
- **`ProviderRequest.Fresh()`, `ProviderClient<T>.ForgetAsync`:** ask again and replace what's kept; forget by credential
  row or by request, committed with the forgetting write.
- **`KeepsAcrossScopes`, `KeepsVersion`:** one row's answer shared across scopes (the holder still apart); every key of an
  action moved when its read maps differently.

### Levee.Identity.Host
- **A registered client's token carries the generation of its access it was issued at**, and is refused once a word is
  removed from the client. A token request activates the client only while it holds the words and generation its admission
  was asked against, asking again (three tries, then `temporarily_unavailable`) if a change committed meanwhile. The
  provider's copy is brought to exactly the client's words, a word removed included.
- **The default consent page, grouped and selectable without script:** words grouped by what's before their first dot, each
  by its line, writes marked; Select all and Select none for the page and each group, and a count beside Allow, none needing
  script, none answering the consent ([decision](docs/decisions/a-consent-page-a-person-can-read.md)).
- **A staff reconnection starts from what was granted last time:** same client, resource and grant; a word new since is
  marked, a write ticked only if it was one then; revoking on Connected apps forgets it. `ConsentWord.New` and
  `ConsentWord.Group`, and `ConsentState.Select` with `SelectField`, for an app's own page ([decision](docs/decisions/a-staff-reconnection-starts-from-its-last-choices.md)).
- **A write is granted only from the page that showed it as one:** the consent's form carries what it showed, sealed.
- **The consent page appends its framing policy to the Host's `Content-Security-Policy`** rather than replacing it.

### Levee.Testing
- **`AddLeveeVendorWire` keeps a kept action's answers in memory:** an adapter's test sees its second call answered, and
  forgets at once.

### Levee.Analyzers
- **LEVEE290, LEVEE291, LEVEE292:** only a read keeps its answer; its time is said by `KeepFor` in the kept action's own
  static read; a kept request carries no secret but its credential.

### Docs
- **A staff connection's own role in an organization:** held ([decision](docs/decisions/a-staff-connections-own-role-in-an-organization.md)).
- **Caching and Vendor calls say when to keep a read's result and when a vendor's answer**
  ([decision](docs/decisions/a-vendors-answer-kept-at-its-action.md)).

## 0.28.0 (2026-12-28)

A live page outlives its access token. A stream whose token ran out was ended as though its caller had signed out, so a page
following signals or a feed showed a failure and stopped until it was reloaded; now the browser opens it again with a
refreshed session, and the person sees nothing. What ends a stream for good is what should: a sign-out, a revoked
credential, access lost, and a page refused as it opens its stream again now says so. Nothing to do but upgrade the Host.

### Levee
- **`LeveeErrors.CredentialExpired` (`stream.credential_expired`), transient:** the access token a stream opened with expired,
  and nothing it was issued under ended. Open the stream again with a fresh token
  ([the decision](docs/decisions/a-live-stream-outlives-its-token.md)).

### Levee.AspNetCore
- **A live page no longer shows a failure once its access token expires.** The recheck ended a stream whose token had only
  run out as `unauthenticated`, for good, so a page following signals or a feed stopped updating until it was reloaded. It
  ends with `stream.credential_expired` now, and the browser opens it again with a refreshed session. A revoked credential, an
  ended sign-in, lost access and an expired API key still end it for good. Upgrading the Host alone mends an older web's pages.
- A reader of its own (`LeveeClient`) that treated `unauthenticated` as its token expiring reads `stream.credential_expired`
  instead: take a fresh token and open the stream again.

### Levee.Identity.Host
- **A staff connection that refreshes keeps its streams past each access token:** they're opened again until the
  connection's own deadline.

### Levee.Web
- **A live page whose caller lost access while its stream was closed is told.** Opened again and refused, the stream closes
  with the refusal, which `<levee-failure>` shows, where the page kept trying and said nothing.
