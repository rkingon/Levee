---
bump: patch
---

## Levee.Identity.Host
- **Every provider action acts for the account the browser's cookie presented:** authorizing a client, approving a
  device, answering a consent, the connected apps page, staff's pages, the account's own pages, signing out, and
  `MapLeveeConsent`'s session (`Levee.Identity.Session`) read the account from the provider's cookie as the cookie
  handler read it, before the Host's claims transformation. A transformation returning another account's whole principal,
  its stamp still valid, got a web's token, a device, or another account's consents as that account before.
- **One consent per staff sign-in, however its proof is spelled:** the consent a staff connection's sign-in opens is
  named by an attempt kept inside its protected proof, never the proof's text, which other spellings of the same bytes
  (its padding written out) gave another consent each.
- **Two first visits of one sign-in's way back at once open the same consent:** the one that waited on the other's
  keeping it read that consent in a statement of its own, where before it saw nothing and asked for a fresh sign-in.

## Levee
- **`IConsents` asked from a credential's call refuses the call:** a delegate's, a staff connection's, a key's or a
  client's call reaching `IConsents` answers `access.not_granted` (403) with the check's message and its Fix, the whole
  call refused whatever its handler makes of it, where it answered 500 `internal`.

## Levee.Web
- **A refused consent says why in Development:** `ConsentRefusedState.Reason` is the operation's refusal, its code and
  message (`scope.member: …`), in Development alone, and the plain-text answer carries it there too; in any other
  environment it's null and nothing the operation said is shown, as before. Levee.AspNetCore's Host-side consent alike.
