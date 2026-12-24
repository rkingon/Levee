---
bump: minor
---

## Upgrading
- **0.22 has a release migration:** a new migration of the app's (`dotnet ef migrations add Levee022`) whose `Up` is
  `migrationBuilder.UpgradeLeveeSchema()` (`UpgradeLeveeSchema("<schema>")` where Levee is in a schema of the app's), run
  before the Tool installs the modules: it adds a consent's line to Levee's grants and the confirm that continues one, and
  carries the fence at generation 0 below. Until it runs, Hosts start and poll as before, and a confirm declared continuing
  is refused with this fix ([From 0.21 to 0.22](docs/deploying.md#from-021-to-022)).
- **The inbound module's schema binds its cursors (version 4):** run the Tool's modules, as every deploy does. A polled
  cursor kept before has no binding: one of a root with an OAuth grant is read from nothing at its first claim (each such
  cursor, each child's, reads its first page again, once), one without a grant is adopted. Through the rolling deploy a 0.21
  Worker never claims a cursor a 0.22 one bound to a grant, and its fan-out sweeps only cursors none bound; roll every
  Worker to 0.22 for the guarantees to hold for every cursor ([the decision](docs/decisions/a-poll-cursor-bound-to-its-consent.md)).
- **A send fenced at generation 0** (`ProviderCredential.Granted(grant, generation)` with a generation read before any
  consent) is answered `provider.consent_required` while none stands, no longer `provider.consent_superseded`; it's still
  `provider.consent_superseded` once one does.

## Levee
- **`LeveeErrors.ProviderConsentDiscontinued`** (`provider.consent_discontinued`): a confirm declared as continuing a consent
  that isn't the one standing; nothing confirmed, the pending consent still waiting.
- **`LeveeErrors.ProviderRequestTooLarge`** (`provider.request_too_large`): a document's body larger than its provider sends
  in a call; nothing was recorded or sent.

## Levee.Http
- **A document sent as its bytes, or as parts:** `ProviderRequest.Post`, `Put` and `Patch` take a `ProviderContent`, to a
  path or a tenant's endpoint, with any credential, a grant's included: `ProviderContent.Bytes(mediaType, bytes)`,
  `ProviderContent.Related(...)` (`multipart/related`, a file's metadata `ProviderPart.Json(record)` then its bytes
  `ProviderPart.Bytes(mediaType, bytes)`, as Google's uploads take them) and `ProviderContent.FormData(...)` (each part
  `.Named(name, fileName)`). Written once per call, so every attempt and the send after a 401 carry the same bytes; held to
  every hold of a send; never logged. `ProviderOptions.MaxRequestBytes` (32 MiB) bounds it as written; a key in a member of a
  document is refused with where it goes instead. A stand-in reads it as `StandInRequest.Bytes`, `ContentType` and `Parts`,
  each a `SentPart` ([A document, sent as its bytes](docs/providers.md#a-document-sent-as-its-bytes),
  [the decision](docs/decisions/a-document-sent-as-its-bytes.md)).
- **A confirm that continues the consent it replaces:** `AuthorizationCode<T>.ConfirmContinuingAsync(pending, replaced)`,
  the app's assertion after its read of who consented that the same account was reached, confirms as `ConfirmAsync` does
  and carries the poll cursors bound to the replaced consent over to the new one in the same transaction, so a reconnect
  of the same account resumes its feed. Only the consent standing is continued: one disconnected, retired or never consented
  to answers `provider.consent_discontinued`, nothing changed ([A consent the app confirms](docs/connections.md#a-consent-the-app-confirms)).

## Levee.Inbound
- **A poll's cursor bound to its consent, kept when its root leaves the filter:** a cursor of a root with an OAuth grant is
  bound to the grant and the consent it was claimed under, never read or advanced under another whatever the Worker saw (a
  disconnect, a reconnect, a pending consent confirmed, the grant replaced), its read held to that consent, its page kept
  only under it; a root `where` leaves out keeps its cursor and resumes from it. A cursor is swept only when its row is gone
  or moved, its consent superseded, or a child's child no longer listed under a listed root
  ([A cursor bound to its consent](docs/inbound.md#a-cursor-bound-to-its-consent)).
- **A poll that loses its connection releases its claim:** a page read as its root left `where` (or moved) answered `Lost`
  and left its claim to its lease, so every poll until then answered held; its claim is released now, as the docs said.
- **A cursor carried by a continuing confirm** is claimed under the new consent and read on from where it was; a page read
  while the consent was continued is kept nowhere and read again from the cursor.

## Levee.Testing
- **`VendorSend.Parts`:** a multipart body's parts as they arrived, each its `ContentType`, a form's `Name` and `FileName`,
  and its `Bytes`.

## Levee.Analyzers
- **LEVEE023** holds a multipart's `ProviderPart.Json` record to the rule for a vendor's body.

## Docs
- Open, with why: a barrier at a process's step (a wait through the injected `TimeProvider` is a fake clock's to end); a read that records a write of its own; a read that waits on a lock and sees what committed meanwhile;
  LEVEE216 refusing a held row's grant handed to a port at build time; a held socket bound to its consent.
