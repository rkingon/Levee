---
status: built
release: 0.13.0
from: a consumer
---

# A caller's verified addresses read by kind, and who holds an address found

Built: `ICallerAddresses.MineAsync` in a handler answers the verified addresses of the person sending it (an
`IMemberPrincipal`; a subject is never asked for), each a `VerifiedAddress`: in the form sign-in keeps it (an email
lower-cased, a phone number its `+` and digits), its `Kind` its form's (`Email` where it has an `@`, `Phone` where it
doesn't), and how it's held, `Confirmed` on the account (by a code, or made so by the Tool's
[`PersonAsync`](a-person-made-by-the-tool.md)) or `Vouched` by a provider the app trusts, which two people may share; an
address held both ways is answered once, confirmed. It's the same read on every provider, since `IVerifiedAddresses`
answers typed now: Levee.Identity's confirmed email and phone and what `EmailVouchedBy` vouches for, another provider's
(`AddLeveeVerifiedAddresses`, each address its delegate reads from the caller the provider's word, vouched), and
Levee.Testing's book (`Verify` confirmed, `Vouch` vouched). What invitations, their listing and declining, sign-in's
standing and staff grants match is unchanged: each address as `Canonical` compares it, an email upper-cased.

`IAddressHolders.HolderAsync(address)` answers the subject of the one account holding an address confirmed, compared as
sign-in finds the account a code signs into: never by an address only vouched for, nor an account holding an email
spelled otherwise that Identity normalizes alike. It's Levee.Identity's, registered by `AddLeveeIdentity`; on another
provider nothing is registered, since that provider's own directory is who holds an address.
The lookup checks its own caller, whatever the access policy grants, since `Platform = true` only chooses the scope and
`Internal = true` only keeps it out of generated clients: from an operation declared both, sent by the system (a
`SystemPrincipal`, or a system job of no scope), staff (`[SignedIn(Caller.Staff)]`) or the platform's client
(`[SignedIn(Caller.Platform)]`), never by a record that only says it's an operator. Neither read is kept: what verifies an
address (a code, a provider's word) commits in no partition a kept answer is dropped by, so each is refused in a `[Cached]`
read or anything its handler or admissions send, a subscription's admissions send as it opens one, or a subscription's
handler sends as it reads one, at build where the handler is the cached read's
([LEVEE162](../rules.md#levee162-a-cached-read-reads-no-verified-address)) and as it runs.

An app that implements `IVerifiedAddresses` itself answers `VerifiedAddress`es (`new VerifiedAddress(email,
AddressVerification.Vouched)` for another provider's word).

**Why:** a profile's phone, a vendor's check of a number the person already proved, and a suppression keyed by an address
each need the address sign-in verified, and on Levee.Identity only Levee can ask for it, so an app kept a copy that drifts
from what sign-in holds. How it's held is said as what's held, not as a code redeemed, because a persona the Tool makes
holds a confirmed address no code ever reached; and a vouched address is said apart, since two accounts may share one, so
it never names a holder. Levee requires no channel: an app declaring only passkeys or email codes has no phone to read.
