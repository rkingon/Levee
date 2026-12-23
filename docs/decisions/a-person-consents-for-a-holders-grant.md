---
status: built
release: next
from: a consumer
---

# A person consents for a holder's grant

Built: a holder with no browser (an agent) has its grant consented to by a person, for it. An operation declaring
`Holders = Holders.Consent` names the holder in its input (`IHeldOperation`; the finish's is `Callback.Holder`, which
`OAuthConsentRequest` and `OAuthConsentCallback` now carry and `MapLeveeConsent`'s cookie keeps) and runs in its
partition's scope. Its caller holds no holder and names the sign-in it came from; a caller holding one, the holder itself
among them, is refused `scope.holder` before anything of the consent runs. The database shows the call the holder's rows,
so it may make the holder's connection, flush it, and begin its consent in one operation. It acts for the holder, never as
it: it begins, finishes and disconnects a grant held by exactly that holder, finishes pending alone
([a consent the app confirms](a-consent-confirmed-by-the-app.md)), and opens no credential, sends to no vendor but its one
read of who consented, issues no key, enqueues no job, starts no process, reads no subscription, sends no operation on and
keeps no read for the holder; nothing sends it but the person's browser. Its attempt is bound to the person, their sign-in,
the access word it was begun under and the holder, so another person, the same person in another sign-in, or a call
holding the holder finds none and spends nothing. Its tokens are sealed under the holder's purpose, as the holder's own
consent's are: opened by the holder's calls alone. The catalog shows it (`consents for a holder`) and `dotnet levee diff`
names a change to it breaking. LEVEE215 passes such an input, and fires where one names no holder or partition; LEVEE254
refuses a mapping whose begin and finish don't both consent for the holder under one access word.

The sign-in is a port any identity provider answers: `ISessionPrincipal.SessionId`, made by the app's principal mapper from
the authenticated session (a signed-in record taking `string SessionId`, which Levee's generated mapper fills from the
token's `sid`, declares the interface), and checked against a proven credential's session where Levee validates the mapping. A consent for a holder
fails closed without it; an ordinary consent binds none, as before.

0.20's attempts are ordinary, keep no sign-in, and are read and finished as before: an attempt in flight across the
upgrade, and its cookie (which carries no holder), finish after it. 0.20's SQL writers of an attempt and of a consent's end
are kept for this release as wrappers over 0.21's, reaching ordinary attempts and consents kept at once alone, so a 0.20
Host still rolling finishes what it began; a Host of 0.20 finishes no consent for a holder, so every Host rolls to 0.21
before one is mapped.

**Why:** an agent's connection could be consented to only by a call holding the agent, and an agent has no browser: no held
grant could be consented at all. Letting a person act as the holder would erase the line between acting for an agent and
being it (its credentials, its jobs, its keys), and a person's call reaching every holder (`Holders.Any`) manages and opens
nothing by design. A fourth state, acting for one holder to manage its consent alone, with the consent confirmed before
anything is sent under it, keeps both lines where they were.
