---
bump: minor
---

## Upgrading
- **Levee's schema stages consents and binds a holder's:** upgrade it (`migrationBuilder.UpgradeLeveeSchema()`) and run its
  grants again, as every deploy does. 0.20's writers of an attempt and of a consent's end are kept as wrappers for this
  release, so a 0.20 Host still rolling finishes the consents it began; roll every Host to 0.21 before mapping a person's
  consent for a holder ([the decision](docs/decisions/a-person-consents-for-a-holders-grant.md)).

## Levee
- **`ConsentGeneration`:** which consent of a grant stands (`Value`), of that very grant; kept as its text (`ToString`,
  `ConsentGeneration.Parse`) ([A consent the app confirms](docs/connections.md#a-consent-the-app-confirms)).
- **`PendingConsent`:** a consent exchanged and waiting for the app's decision: its row (`Connection`), the generation it
  becomes (`Generation`) and the scopes the vendor granted (`Scopes`); carried through an Application port.
- **`Holders.Consent`:** a signed-in person holding no holder consents for the holder its `IHeldOperation` input names, and
  does nothing else of the holder's; shown in the catalog, breaking to change in `dotnet levee diff`
  ([A person's consent for a holder](docs/connections.md#a-persons-consent-for-a-holder),
  [the decision](docs/decisions/a-person-consents-for-a-holders-grant.md)).
- **`ISessionPrincipal`:** a principal naming the sign-in it came from (`SessionId`), which a person's consent for a holder
  is held to, refused without one; an app's signed-in record taking `string SessionId` declares it (`: ISessionPrincipal`).
- **A signed-in record whose `SessionId` defaults to none is made of a token naming none:** `string SessionId = ""` (or
  `string? SessionId = null`) holds none where the token carries no `sid`, as 0.18.1 said, where the generated mapping
  answered it 401; never of a token naming it blank or twice, and a required `SessionId` is still made only of one. A
  person's consent for a holder still refuses a principal naming no sign-in.
- **`OAuthConsentRequest.Holder`, `OAuthConsentCallback.Holder`:** the holder a person's consent was begun for, left out of
  their JSON where none; their positional constructors and deconstructors are as they were.

## Levee.Http
- **A consent the app confirms:** `AuthorizationCode<T>.FinishPendingAsync(callback)` keeps what the vendor answered beside
  the consent that stands, sent nothing but its reads of who consented, each marked action once (a user info and a
  mailbox's profile both, `[ProviderAction(..., Acts.Reads, ReadsWhoConsented = true)]`, `ProviderCredential.Pending(pending)`), until
  `ConfirmAsync(pending)` makes it the one sent in the app's own write, or `RejectAsync(pending)` forgets it beside it
  ([A consent the app confirms](docs/connections.md#a-consent-the-app-confirms),
  [the decision](docs/decisions/a-consent-confirmed-by-the-app.md)).
- **`AuthorizationCode<T>.GenerationAsync(grant)`** reads the generation that stands, opening nothing, and
  **`ProviderCredential.Granted(grant, generation)`** sends only under that consent.
- **One consent sent to a vendor's several hosts:** a provider registered `.AddLeveeGrantOf<TOwner>()` sends the grant
  `TOwner` keeps (`AddLeveeAuthorizationCode`) with `ProviderCredential.Granted(grant)`, to its own origin alone, on its own
  timeouts, logged, traced, billed and told as its own; one consent, one refresh at a time and one disconnect, through
  `AuthorizationCode<TOwner>`, hold for every host. A sharer with a credential of its own, one naming an owner without grants
  or one sharing another's is refused ([One consent, several hosts](docs/connections.md#one-consent-several-hosts),
  [the decision](docs/decisions/one-consent-sent-to-a-vendors-several-hosts.md)).
- **A 401 to a grant's token is logged as the grant's:** "answered 401 to its OAuth grant's token", where it named a
  client-credentials token.
- **`dotnet levee brief`** teaches one consent sent to a vendor's several hosts (`AddLeveeGrantOf<TOwner>()`), and its
  consent entry names a consent the app confirms and a person's consent for a holder.

## Levee.Testing
- **`LeveePostgres.BilledSendsHoldingAsync(scope, holder)`:** a held call's billed sends, read as that holder's call reads
  them (its own and those no holder's call made), where `BilledSendsAsync(scope)` reads as a call holding none; the
  scaffold's `PipelineFixture` has it too.

## Levee.EntityFrameworkCore
- **Consents no one decided on, and attempts, past their lifetime are swept** by Levee's jobs and by
  `LeveeSchema.SweepExpiredKeys` alike.

## Levee.Analyzers
- **LEVEE254:** a person's consent for a holder is begun and finished by operations that both declare
  `Holders = Holders.Consent`, under one access word, checked for every begin a consent mapping maps
  ([LEVEE254](docs/rules.md#levee254-a-persons-consent-for-a-holder-is-begun-and-finished-under-one-access-word)).
- **LEVEE215** passes a person's consent for a holder, and fires where one names no holder or partition.

## Repository
- **The release before's schema is a snapshot of its own:** `tests/Levee.IntegrationTests/Upgrades/0.20.1`, upgraded twice
  to this release's.

## Docs
- **Open: a pending consent's identity token claims** (`sub`, `email`, `email_verified`, validated), and why it waits on
  validating the vendor's identity token ([the decision](docs/decisions/a-pending-consents-identity-token-claims.md)).
