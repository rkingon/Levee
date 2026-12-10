---
bump: major
---

## Upgrading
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

## Levee
- **`IRegisteredClients.IssueForHandOverAsync` and `HandOverAsync`:** a client whose secret goes to a vault first, let in only
  by the app's own write; `RegisteredClient.HandedOverAt`, apart from its first token (`ActivatedAt`), and
  `RegisteredClientState.AwaitingHandOver` ([guide](docs/sign-in.md#registered-clients)).
- **A client at an organization's level:** `IRegisteredClients` in a member's write at the organization's level registers
  one client for every project under it, each call naming its project and held to one under the organization
  (`Caller.ParentClient`, `LeveeClaims.Parent`, `ParentClientAdmitter`) ([guide](docs/sign-in.md#registered-clients)).

## Levee.EntityFrameworkCore
- **`LeveeOwner.AdoptClientAsync`:** the Tool adopts a client a tenant's server already sends, under its own id and its
  secret's SHA-256, for an app moving from another provider ([guide](docs/sign-in.md#adopting-an-existing-installation)).

## Levee.Identity
- **A client's token narrowed by its request's `scope=`** to some of its access words, which the dispatcher then holds it to;
  OpenIddict's own checks refuse a word that isn't the client's ([guide](docs/sign-in.md#registered-clients)).
- **`o.SignIn.AdmitsParentClients(...)`:** whether an organization's client is issued a token, asked at its organization.

## Levee.Testing
- **`SignInCallers.ParentClientAdmission(parent)`:** the caller an organization's client's admission is sent as, for a test.

## Levee.Analyzers
- **LEVEE044 maps `[SignedIn(Caller.ParentClient)]`,** `(string Subject, string ParentKey, IReadOnlySet<string> Access)`, an
  `IParentScopedPrincipal` whose `ParentKey` is the positional parameter's own; every other kind's token names no parent.

## Docs
- **Decisions:** [an existing client adopted](docs/decisions/an-existing-client-adopted.md),
  [a client pending until its hand-over](docs/decisions/a-client-pending-until-its-hand-over.md),
  [a token narrowed by its scope](docs/decisions/a-token-narrowed-by-its-scope.md) and
  [a client at the parent level](docs/decisions/a-client-at-the-parent-level.md).
