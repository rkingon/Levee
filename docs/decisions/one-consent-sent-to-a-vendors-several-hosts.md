---
status: built
release: 0.21.0
from: a consumer
---

# One consent sent to a vendor's several hosts

Built: a vendor whose one consent reaches several hosts (Google's `gmail`, `people` and `docs` at `*.googleapis.com`) is a
provider per host, one of them the grant's owner (`AddLeveeAuthorizationCode`), each other registered
`.AddLeveeGrantOf<TOwner>()` and sending `ProviderCredential.Granted(grant)` as the owner's actions do. The grant is the
owner's: one row in Levee's store keyed by the owner's provider name, one refresh at a time, one generation, so a refresh
one host made is the token the other sends, and a disconnect or a newer consent, through `AuthorizationCode<TOwner>`
alone, holds for every host. What's the sender's stays its own: each provider is held to the origin it was registered
with as the Host started, so a sharer whose named client was moved to a sibling's origin sends nothing; its call budget
holds its wait on a refresh; its sends are logged, traced, billed and told (`ICredentialOpenings`) as its own provider
and action; and its 401 is refreshed and sent once more as a retry of its own send. A redirect is never followed. A
sharer has no credential of its own, no callback, and names an owner that's registered with grants and shares no one's
itself, or the Host doesn't start.

**Why:** one provider is one origin everywhere a credential is held to where it goes (its base address, a send's
origin check, its Development stand-in, its catalog entry, its billed records), so a provider with several origins would
loosen each of those; several providers sharing one grant keeps every one of them as it was. The owner's provider name is
the grant's identity in the store: renaming it, or moving the grant to another owner, orphans every consent kept under it,
and each member consents again.
